"""Private bug reports. Run behind the same-origin HTTPS nginx reverse proxy."""
import argparse
import base64
import hashlib
import hmac
import io
import json
import os
import re
import secrets
import sqlite3
import threading
import time
import warnings
from contextlib import contextmanager
from collections import OrderedDict
from http.cookies import SimpleCookie
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit, parse_qs

try:
    from PIL import Image, ImageOps
except ImportError:
    Image = ImageOps = None

API = '/api/bug-reports/v1'
STATUSES = ('new', 'triaged', 'in_progress', 'fixed', 'closed')
MAX_IMAGE = 2 * 1024 * 1024
MAX_BODY = 3 * 1024 * 1024
if Image is not None:
    Image.MAX_IMAGE_PIXELS = 12_000_000


def clean(value):
    value = str(value)
    value = re.sub(r'(?im)\b(authorization|cookie|set-cookie)["\']?\s*[:=][^\r\n]*', r'\1=[removed]', value)
    value = re.sub(r'(?i)\b(?:bearer|basic)\s+[a-z0-9+/_.=:-]+', '[authorization removed]', value)
    value = re.sub(r'(?i)(https?|socks5h?)://[^\s<>"\']+', lambda m: m[1] + '://[address removed]', value)
    value = re.sub(r'(?i)\b(access_token|refresh_token|api[_-]?key|password|passwd|secret|token|state|code|code_verifier|authorization|cookie|license(?:key)?)\b["\']?\s*[:=]\s*(?:"[^"\r\n]*"|\'[^\'\r\n]*\'|[^\s,;]+)', r'\1=[removed]', value)
    value = re.sub(r'(?i)DAGAMI-(?:[A-Z0-9]+-)*[A-Z0-9]+', '[license removed]', value)
    value = re.sub(r'(?i)[a-z]:\\Users\\[^\\\r\n]+', r'C:\\Users\\[user]', value)
    value = re.sub(r'/(?:home|Users)/[^/\s]+', '/home/[user]', value)
    value = re.sub(r'[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}', '[email removed]', value)
    return value.replace('\x00', '')


def password_hash(password, salt=None):
    salt = salt or secrets.token_hex(16)
    return salt + '$' + hashlib.pbkdf2_hmac('sha256', password.encode(), bytes.fromhex(salt), 600_000).hex()


class Failure(Exception):
    def __init__(self, status, message):
        self.status, self.message = status, message


class Reports:
    def __init__(self, database, admin_hash, origin='https://dns.dagami.ru', secure=True, max_reports=5000, admin_channel_required=False, request_slots=16, image_slots=2, auth_slots=2):
        self.database, self.admin_hash, self.origin, self.secure = str(database), admin_hash, origin, secure
        self.max_reports = max_reports
        self.admin_channel_required = admin_channel_required
        self.admin_origins = ('http://localhost:3093', 'http://127.0.0.1:3093')
        self.sessions = {}
        self.rate_buckets = {}
        self.global_rates = {}
        self.lock = threading.Lock()
        self.request_slots = threading.BoundedSemaphore(request_slots)
        self.image_slots = threading.BoundedSemaphore(image_slots)
        self.auth_slots = threading.BoundedSemaphore(auth_slots)
        self.slots = self.request_slots
        Path(database).parent.mkdir(parents=True, exist_ok=True)
        with self.connect() as db:
            db.execute('PRAGMA journal_mode=WAL')
            db.execute('''CREATE TABLE IF NOT EXISTS reports(
              id TEXT PRIMARY KEY, receipt_hash TEXT NOT NULL, payload_hash TEXT NOT NULL,
              created INTEGER NOT NULL, updated INTEGER NOT NULL, status TEXT NOT NULL,
              title TEXT NOT NULL, description TEXT NOT NULL, contact TEXT NOT NULL,
              version TEXT NOT NULL, platform TEXT NOT NULL, logs TEXT NOT NULL, image BLOB)''')
            db.execute('CREATE INDEX IF NOT EXISTS reports_created ON reports(created)')
            db.execute('CREATE INDEX IF NOT EXISTS reports_status_created ON reports(status, created DESC, id)')
            db.execute('''CREATE TABLE IF NOT EXISTS route_statistics(
              day INTEGER NOT NULL, version TEXT NOT NULL, service TEXT NOT NULL,
              mode TEXT NOT NULL, outcome TEXT NOT NULL, transport TEXT NOT NULL,
              duration TEXT NOT NULL, attempts INTEGER NOT NULL, probes_passed INTEGER NOT NULL,
              apply_failures INTEGER NOT NULL,
              PRIMARY KEY(day,version,service,mode,outcome,transport,duration))''')
            db.execute('''CREATE TABLE IF NOT EXISTS reports_meta(
              id INTEGER PRIMARY KEY CHECK(id=1),
              report_count INTEGER NOT NULL,
              total_bytes INTEGER NOT NULL)''')
        self._init_meta_and_triggers()

    def _init_meta_and_triggers(self):
        with self.connect() as db:
            db.execute('BEGIN IMMEDIATE')
            meta = db.execute('SELECT 1 FROM reports_meta WHERE id=1').fetchone()
            if meta is None:
                row = db.execute('''
                    SELECT count(*), coalesce(sum(length(cast(logs AS blob)) + length(cast(description AS blob)) + coalesce(length(image), 0)), 0)
                    FROM reports
                ''').fetchone()
                db.execute('INSERT INTO reports_meta(id, report_count, total_bytes) VALUES(1, ?, ?)', (row[0], row[1]))
            db.execute('''CREATE TRIGGER IF NOT EXISTS reports_meta_ai AFTER INSERT ON reports
            BEGIN
              UPDATE reports_meta
              SET report_count = report_count + 1,
                  total_bytes = total_bytes + length(cast(NEW.logs AS blob)) + length(cast(NEW.description AS blob)) + coalesce(length(NEW.image), 0)
              WHERE id = 1;
            END''')
            db.execute('''CREATE TRIGGER IF NOT EXISTS reports_meta_ad AFTER DELETE ON reports
            BEGIN
              UPDATE reports_meta
              SET report_count = MAX(0, report_count - 1),
                  total_bytes = MAX(0, total_bytes - (length(cast(OLD.logs AS blob)) + length(cast(OLD.description AS blob)) + coalesce(length(OLD.image), 0)))
              WHERE id = 1;
            END''')
            db.execute('''CREATE TRIGGER IF NOT EXISTS reports_meta_au AFTER UPDATE OF logs, description, image ON reports
            BEGIN
              UPDATE reports_meta
              SET total_bytes = MAX(0, total_bytes
                  - (length(cast(OLD.logs AS blob)) + length(cast(OLD.description AS blob)) + coalesce(length(OLD.image), 0))
                  + (length(cast(NEW.logs AS blob)) + length(cast(NEW.description AS blob)) + coalesce(length(NEW.image), 0)))
              WHERE id = 1;
            END''')

    def recalc_meta(self):
        with self.connect() as db:
            db.execute('BEGIN IMMEDIATE')
            row = db.execute('''
                SELECT count(*), coalesce(sum(length(cast(logs AS blob)) + length(cast(description AS blob)) + coalesce(length(image), 0)), 0)
                FROM reports
            ''').fetchone()
            db.execute(
                'INSERT INTO reports_meta(id, report_count, total_bytes) VALUES(1, ?, ?) '
                'ON CONFLICT(id) DO UPDATE SET report_count=excluded.report_count, total_bytes=excluded.total_bytes',
                (row[0], row[1]),
            )
            return row[0], row[1]

    @contextmanager
    def connect(self):
        db = sqlite3.connect(self.database, timeout=10, isolation_level=None)
        db.row_factory = sqlite3.Row
        try:
            try:
                yield db
            except BaseException:
                if db.in_transaction:
                    db.execute('ROLLBACK')
                raise
            else:
                if db.in_transaction:
                    db.execute('COMMIT')
        finally:
            db.close()

    def rate(self, key, limit, period):
        now = time.monotonic()
        is_global = isinstance(key, tuple) and len(key) >= 2 and key[1] == ''
        with self.lock:
            if is_global:
                if len(self.global_rates) > 1000:
                    expired = [k for k, v in self.global_rates.items() if v[1] <= now]
                    for k in expired:
                        self.global_rates.pop(k, None)
                count, expiry = self.global_rates.get(key, (0, now + period))
                if expiry <= now:
                    count, expiry = 0, now + period
                self.global_rates[key] = (count + 1, expiry)
            else:
                bucket = self.rate_buckets.setdefault(period, OrderedDict())
                while bucket and next(iter(bucket.values()))[1] <= now:
                    bucket.popitem(last=False)
                item = bucket.get(key)
                if item is None or item[1] <= now:
                    if item is not None:
                        bucket.pop(key, None)
                    count, expiry = 0, now + period
                    bucket[key] = (1, expiry)
                    if len(bucket) > 10000:
                        bucket.popitem(last=False)
                else:
                    count, expiry = item
                    bucket[key] = (count + 1, expiry)
            if count >= limit:
                raise Failure(429, 'Слишком много запросов. Повторите позже.')

    def count_route_search(self, payload):
        choices = {
            'service': ('Gemini', 'Antigravity', 'Codex', 'Claude', 'Cursor', 'ChatGPT'),
            'mode': ('manual', 'recovery'),
            'outcome': ('applied', 'saved', 'no_match', 'apply_failed', 'cancelled', 'timeout',
                        'configuration_changed', 'error'),
            'transport': ('none', 'direct', 'dns', 'custom', 'managed', 'public'),
            'duration': ('under_5s', '5_15s', '15_30s', '30_60s', 'over_60s'),
        }
        version = payload.get('version')
        failures = payload.get('apply_failures')
        passed = payload.get('passed_probe')
        if (set(payload) != {'version', 'apply_failures', 'passed_probe', *choices}
                or not isinstance(version, str)
                or not re.fullmatch(r'[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,4}(?:-(?:alpha|beta|rc)(?:\.[0-9]{1,3})?)?', version)
                or type(failures) is not int or not 0 <= failures <= 8
                or type(passed) is not bool
                or any(payload[key] not in options for key, options in choices.items())):
            raise Failure(400, 'Некорректное событие подбора.')
        day = int(time.time()) // 86400
        dimensions = (day, version, *(payload[key] for key in choices))
        with self.connect() as db:
            db.execute('BEGIN IMMEDIATE')
            present = db.execute("""
                UPDATE route_statistics SET attempts=attempts+1, probes_passed=probes_passed+?,
                  apply_failures=apply_failures+?
                WHERE (day,version,service,mode,outcome,transport,duration)=(?,?,?,?,?,?,?)
            """, (int(passed), failures, *dimensions))
            if not present.rowcount:
                if db.execute('SELECT count(*) FROM route_statistics WHERE day=?', (day,)).fetchone()[0] >= 4096:
                    raise Failure(429, 'Достигнут дневной лимит групп статистики.')
                db.execute('INSERT INTO route_statistics VALUES(?,?,?,?,?,?,?,1,?,?)',
                           (*dimensions, int(passed), failures))

    def submit(self, payload):
        def field(name, maximum, minimum=0):
            value = payload.get(name, '')
            if not isinstance(value, str) or not minimum <= len(value.strip()) <= maximum:
                raise Failure(400, 'Проверьте поле: ' + name)
            return value.strip()
        ident = field('id', 36, 36)
        if not re.fullmatch(r'[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}', ident):
            raise Failure(400, 'Некорректный номер отчёта.')
        token = field('receipt_token', 128, 40)
        if not re.fullmatch(r'[A-Za-z0-9_-]{40,128}', token):
            raise Failure(400, 'Некорректный ключ отчёта.')
        values = [clean(field('title', 160, 3)), clean(field('description', 12000, 10)),
                  field('contact', 200), clean(field('version', 100)), clean(field('platform', 200)),
                  clean(field('logs', 65536))]
        image = payload.get('image_base64', '')
        if not isinstance(image, str) or len(image) > (MAX_IMAGE * 4 // 3 + 4):
            raise Failure(413, 'Картинка должна быть не больше 2 МБ.')
        # Hash the submitted content, not a decoder-dependent image encoding.
        digest = hashlib.sha256(json.dumps([values, image], ensure_ascii=False).encode('utf-8')).hexdigest()
        receipt = hashlib.sha256(token.encode('utf-8')).hexdigest()
        with self.connect() as db:
            old = db.execute('SELECT receipt_hash,payload_hash FROM reports WHERE id=?', (ident,)).fetchone()
            if old:
                if not hmac.compare_digest(receipt.encode('utf-8'), old[0].encode('utf-8')) or not hmac.compare_digest(digest.encode('utf-8'), old[1].encode('utf-8')):
                    raise Failure(409, 'Этот номер уже использован другим отчётом.')
                return {'id': ident, 'duplicate': True}
        picture = None
        if image:
            if Image is None:
                raise Failure(503, 'Обработка изображений временно недоступна.')
            if not self.image_slots.acquire(blocking=False):
                raise Failure(503, 'Сервис занят. Повторите отправку позже.')
            try:
                raw = base64.b64decode(image, validate=True)
                if len(raw) > MAX_IMAGE:
                    raise ValueError()
                with warnings.catch_warnings():
                    warnings.simplefilter('error', Image.DecompressionBombWarning)
                    with Image.open(io.BytesIO(raw)) as im:
                        if im.format not in ('PNG', 'JPEG') or im.width * im.height > Image.MAX_IMAGE_PIXELS:
                            raise ValueError()
                        im.load()
                        # Rebuild pixels: EXIF/XMP/ICC and untrusted trailing bytes never survive.
                        im = ImageOps.exif_transpose(im).convert('RGB')
                        pixels = Image.new('RGB', im.size)
                        pixels.paste(im)
                        out = io.BytesIO()
                        pixels.save(out, format='PNG')
                        picture = out.getvalue()
                        if len(picture) > 6 * 1024 * 1024:
                            raise ValueError()
            except (ValueError, OSError, SyntaxError, Image.DecompressionBombWarning, Image.DecompressionBombError):
                raise Failure(400, 'Нужна корректная PNG/JPEG до 2 МБ и 12 мегапикселей.')
            finally:
                self.image_slots.release()
        now = int(time.time())
        with self.connect() as db:
            db.execute('BEGIN IMMEDIATE')
            # Check duplicate id before quotas so concurrent identical retries succeed at full capacity.
            old = db.execute('SELECT receipt_hash,payload_hash FROM reports WHERE id=?', (ident,)).fetchone()
            if old:
                if not hmac.compare_digest(receipt.encode('utf-8'), old[0].encode('utf-8')) or not hmac.compare_digest(digest.encode('utf-8'), old[1].encode('utf-8')):
                    raise Failure(409, 'Этот номер уже использован другим отчётом.')
                return {'id': ident, 'duplicate': True}
            meta = db.execute('SELECT report_count,total_bytes FROM reports_meta WHERE id=1').fetchone()
            if meta is None:
                report_count, total_bytes = db.execute(
                    'SELECT count(*),coalesce(sum(length(cast(logs AS blob))+length(cast(description AS blob))+coalesce(length(image),0)),0) FROM reports'
                ).fetchone()
            else:
                report_count, total_bytes = meta[0], meta[1]
            if report_count >= self.max_reports:
                raise Failure(503, 'Хранилище отчётов заполнено. Попробуйте позже.')
            if total_bytes + len(picture or b'') + len(values[-1].encode('utf-8')) + len(values[1].encode('utf-8')) > 512 * 1024 * 1024:
                raise Failure(503, 'Хранилище отчётов заполнено. Попробуйте позже.')
            try:
                db.execute('INSERT INTO reports VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?)',
                           (ident, receipt, digest, now, now, 'new', *values, picture))
            except sqlite3.IntegrityError:
                # A concurrent identical retry must behave like a serial retry.
                old = db.execute('SELECT receipt_hash,payload_hash FROM reports WHERE id=?', (ident,)).fetchone()
                if not old or not hmac.compare_digest(receipt.encode('utf-8'), old[0].encode('utf-8')) or not hmac.compare_digest(old[1].encode('utf-8'), digest.encode('utf-8')):
                    raise Failure(409, 'Этот номер уже использован другим отчётом.')
                return {'id': ident, 'duplicate': True}
        return {'id': ident, 'duplicate': False}


def handler(app):
    class Handler(BaseHTTPRequestHandler):
        server_version = 'DagamiReports'
        def log_message(self, *args):
            pass  # Never write report bodies, credentials or contact details to access logs.

        def reply(self, status, value, content_type='application/json; charset=utf-8', cookie=None):
            data = value if isinstance(value, bytes) else json.dumps(value, ensure_ascii=False).encode()
            self.send_response(status)
            self.send_header('Content-Type', content_type)
            self.send_header('Content-Length', str(len(data)))
            self.send_header('Cache-Control', 'no-store')
            self.send_header('Referrer-Policy', 'no-referrer')
            self.send_header('X-Content-Type-Options', 'nosniff')
            self.send_header('Content-Security-Policy', "default-src 'none'; frame-ancestors 'none'")
            if cookie:
                self.send_header('Set-Cookie', cookie)
            self.end_headers()
            self.wfile.write(data)

        def body(self, maximum=MAX_BODY):
            if self.headers.get_content_type() != 'application/json' or self.headers.get('Transfer-Encoding'):
                raise Failure(415, 'Ожидается JSON.')
            try:
                length = int(self.headers.get('Content-Length', '-1'))
            except ValueError:
                raise Failure(400, 'Некорректный размер запроса.')
            if not 0 <= length <= maximum:
                raise Failure(413, 'Слишком большой отчёт.')
            self.connection.settimeout(15)
            try:
                payload = json.loads(self.rfile.read(length))
            except (ValueError, UnicodeError):
                raise Failure(400, 'Некорректный JSON.')
            if not isinstance(payload, dict):
                raise Failure(400, 'Ожидается объект.')
            return payload

        def session(self, csrf=False):
            cookies = SimpleCookie()
            try:
                cookies.load(self.headers.get('Cookie', ''))
                token = cookies['dagami_reports'].value
            except (KeyError, ValueError):
                raise Failure(401, 'Войдите в панель отчётов.')
            with app.lock:
                item = app.sessions.get(token)
            if not item or item[0] < time.monotonic():
                raise Failure(401, 'Сессия истекла. Войдите снова.')
            if csrf and not hmac.compare_digest(self.headers.get('X-CSRF-Token', '').encode('utf-8'), item[1].encode('utf-8')):
                raise Failure(403, 'Обновите страницу и повторите действие.')
            return token, item[1]

        def cookie(self, token, age=28800):
            secure = app.secure and not (app.admin_channel_required and self.private_admin)
            return 'dagami_reports=' + token + '; Path=' + API + '; HttpOnly; SameSite=Strict; Max-Age=' + str(age) + ('; Secure' if secure else '')

        def do_GET(self):
            self.dispatch('GET')

        def do_POST(self):
            self.dispatch('POST')

        def dispatch(self, method):
            if not app.request_slots.acquire(blocking=False):
                self.reply(503, {'error': 'Сервис занят. Повторите отправку позже.'})
                return
            try:
                self.route(method)
            except Failure as ex:
                self.reply(ex.status, {'error': ex.message})
            except (BrokenPipeError, ConnectionResetError, TimeoutError):
                pass
            except Exception:
                self.reply(500, {'error': 'Сервис временно недоступен. Повторите позже.'})
            finally:
                app.request_slots.release()

        def route(self, method):
            split = urlsplit(self.path)
            path = split.path
            if not path.startswith(API + '/'):
                raise Failure(404, 'Не найдено.')
            self.private_admin = self.client_address[0] == '127.0.0.1' and self.headers.get('X-Dagami-Admin-Channel') == 'ssh-loopback'
            admin = path.startswith(API + '/admin')
            if admin and app.admin_channel_required and not self.private_admin:
                raise Failure(404, 'Не найдено.')
            origin = self.headers.get('Origin')
            allowed = app.admin_origins if admin and app.admin_channel_required else (app.origin,)
            if origin and origin not in allowed:
                raise Failure(403, 'Недопустимый источник запроса.')
            if method == 'GET' and path == API + '/health':
                return self.reply(200, {'ok': True})
            if method == 'POST' and path == API + '/route-statistics':
                app.rate(('route-statistics', ''), 240, 60)
                app.count_route_search(self.body(1024))
                return self.reply(202, {'ok': True})
            # Trust only the nginx-supplied header; the service binds loopback.
            ip = self.headers.get('X-Real-IP', self.client_address[0])
            if method == 'POST' and path == API + '/reports':
                app.rate(('report', ip), 12, 3600)
                return self.reply(201, app.submit(self.body()))
            if method == 'POST' and path == API + '/admin/login':
                app.rate(('login', ip), 8, 900)
                app.rate(('login-global', ''), 80, 900)
                body = self.body(2048)
                password = body.get('password', '')
                if not isinstance(password, str) or len(password) > 256:
                    raise Failure(401, 'Неверный пароль.')
                salt = app.admin_hash.split('$')[0]
                if not app.auth_slots.acquire(blocking=False):
                    raise Failure(503, 'Сервис занят. Повторите вход позже.')
                try:
                    valid = hmac.compare_digest(password_hash(password, salt).encode('utf-8'), app.admin_hash.encode('utf-8'))
                finally:
                    app.auth_slots.release()
                if not valid:
                    raise Failure(401, 'Неверный пароль.')
                token, csrf = secrets.token_urlsafe(32), secrets.token_urlsafe(32)
                with app.lock:
                    now = time.monotonic()
                    app.sessions = {k: v for k, v in app.sessions.items() if v[0] > now}
                    if len(app.sessions) >= 100:
                        raise Failure(503, 'Слишком много сессий.')
                    app.sessions[token] = (now + 28800, csrf)
                return self.reply(200, {'csrf': csrf}, cookie=self.cookie(token))
            if path.startswith(API + '/admin/'):
                token, csrf = self.session(method == 'POST')
                if method == 'GET' and path == API + '/admin/session':
                    return self.reply(200, {'csrf': csrf})
                if method == 'POST' and path == API + '/admin/logout':
                    with app.lock:
                        app.sessions.pop(token, None)
                    return self.reply(200, {'ok': True}, cookie=self.cookie('', 0))
                if method == 'GET' and path == API + '/admin/route-statistics':
                    day = int(time.time()) // 86400
                    with app.connect() as db:
                        rows = db.execute("""
                            SELECT version,service,mode,outcome,transport,duration,
                              sum(attempts) AS attempts,sum(probes_passed) AS probes_passed,
                              sum(apply_failures) AS apply_failures
                            FROM route_statistics WHERE day BETWEEN ? AND ?
                            GROUP BY version,service,mode,outcome,transport,duration
                            ORDER BY attempts DESC,version,service,mode,outcome,transport,duration LIMIT 1001
                        """, (day-29, day)).fetchall()
                    return self.reply(200, {'days': 30, 'truncated': len(rows)>1000,
                                            'groups': [dict(row) for row in rows[:1000]]})
                if method == 'GET' and path == API + '/admin/reports':
                    query = parse_qs(split.query)
                    status = query.get('status', [''])[0]
                    try:
                        offset = max(0, min(5000, int(query.get('offset', ['0'])[0])))
                    except ValueError:
                        raise Failure(400, 'Некорректная страница.')
                    if status and status not in STATUSES:
                        raise Failure(400, 'Некорректный статус.')
                    where, args = ('WHERE status=?', [status]) if status else ('', [])
                    with app.connect() as db:
                        if status:
                            total = db.execute('SELECT count(*) FROM reports WHERE status=?', (status,)).fetchone()[0]
                        else:
                            meta = db.execute('SELECT report_count FROM reports_meta WHERE id=1').fetchone()
                            total = meta[0] if meta is not None else db.execute('SELECT count(*) FROM reports').fetchone()[0]
                        rows = db.execute('SELECT id,created,updated,status,title,version,(image IS NOT NULL) AS has_image FROM reports ' + where + ' ORDER BY created DESC,id LIMIT 50 OFFSET ?', [*args, offset]).fetchall()
                    return self.reply(200, {'reports': [dict(row) for row in rows], 'total': total})
                match = re.fullmatch(re.escape(API) + r'/admin/reports/([0-9a-f-]{36})(/image|/status)?', path)
                if match:
                    ident, action = match.groups()
                    if method == 'GET' and action == '/image':
                        with app.connect() as db:
                            row = db.execute('SELECT image FROM reports WHERE id=?', (ident,)).fetchone()
                        if not row:
                            raise Failure(404, 'Отчёт не найден.')
                        if row['image'] is None:
                            raise Failure(404, 'Картинка не приложена.')
                        return self.reply(200, row['image'], 'image/png')
                    if method == 'GET' and action is None:
                        with app.connect() as db:
                            row = db.execute('SELECT id,created,updated,status,title,description,contact,version,platform,logs,(image IS NOT NULL) AS has_image FROM reports WHERE id=?', (ident,)).fetchone()
                        if not row:
                            raise Failure(404, 'Отчёт не найден.')
                        return self.reply(200, {k: row[k] for k in ('id', 'created', 'updated', 'status', 'title', 'description', 'contact', 'version', 'platform', 'logs')} | {'has_image': bool(row['has_image'])})
                    if method == 'POST' and action == '/status':
                        status = self.body(2048).get('status')
                        if status not in STATUSES:
                            raise Failure(400, 'Некорректный статус.')
                        with app.connect() as db:
                            db.execute('BEGIN IMMEDIATE')
                            cursor = db.execute('UPDATE reports SET status=?,updated=? WHERE id=?', (status, int(time.time()), ident))
                            if not cursor.rowcount:
                                raise Failure(404, 'Отчёт не найден.')
                        # Do not acknowledge a mutation until the transaction commits.
                        # A following GET can otherwise race the previous handler.
                        return self.reply(200, {'ok': True})
                raise Failure(404, 'Не найдено.')
            match = re.fullmatch(re.escape(API) + r'/reports/([0-9a-f-]{36})', path)
            if method == 'GET' and match:
                app.rate(('status', ip), 120, 900)
                bearer = self.headers.get('Authorization', '')
                if not bearer.startswith('Bearer '):
                    raise Failure(404, 'Отчёт не найден.')
                with app.connect() as db:
                    row = db.execute('SELECT receipt_hash,status,updated FROM reports WHERE id=?', (match[1],)).fetchone()
                if not row or not hmac.compare_digest(hashlib.sha256(bearer[7:].encode('utf-8')).hexdigest().encode('utf-8'), row[0].encode('utf-8')):
                    raise Failure(404, 'Отчёт не найден.')
                return self.reply(200, {'id': match[1], 'status': row[1], 'updated': row[2]})
            raise Failure(404, 'Не найдено.')
    return Handler


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--hash-password', action='store_true')
    parser.add_argument('--port', type=int, default=3091)
    args = parser.parse_args()
    if args.hash_password:
        import getpass
        password = getpass.getpass('Пароль администратора (не менее 16 символов): ')
        if len(password) < 16:
            parser.error('Нужно не менее 16 символов.')
        print(password_hash(password))
        return
    credential = os.environ.get('REPORTS_ADMIN_HASH', '')
    if not re.fullmatch(r'[0-9a-f]{32}\$[0-9a-f]{64}', credential):
        parser.error('Set REPORTS_ADMIN_HASH using --hash-password; never use a default password.')
    os.umask(0o077)
    app = Reports(os.environ.get('REPORTS_DB', '/var/lib/dagami-reports/reports.sqlite'), credential, admin_channel_required=True)
    ThreadingHTTPServer(('127.0.0.1', args.port), handler(app)).serve_forever()


if __name__ == '__main__':
    main()
