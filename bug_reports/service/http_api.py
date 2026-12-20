"""HTTP request handler for the private bug-report API."""
import hashlib
import json
import re
import secrets
import time
from http.cookies import SimpleCookie
from http.server import BaseHTTPRequestHandler
from urllib.parse import parse_qs, urlsplit

from auth import password_hash, verify_secret
from sanitize import Failure
from storage import STATUSES

API = '/api/bug-reports/v1'
MAX_BODY = 3 * 1024 * 1024


def build_handler(app, api_prefix=API, statuses=STATUSES, max_body=MAX_BODY):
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

        def body(self, maximum=max_body):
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
            if csrf and not verify_secret(self.headers.get('X-CSRF-Token', ''), item[1]):
                raise Failure(403, 'Обновите страницу и повторите действие.')
            return token, item[1]

        def cookie(self, token, age=28800):
            secure = app.secure and not (app.admin_channel_required and self.private_admin)
            return 'dagami_reports=' + token + '; Path=' + api_prefix + '; HttpOnly; SameSite=Strict; Max-Age=' + str(age) + ('; Secure' if secure else '')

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
            if not path.startswith(api_prefix + '/'):
                raise Failure(404, 'Не найдено.')
            self.private_admin = self.client_address[0] == '127.0.0.1' and self.headers.get('X-Dagami-Admin-Channel') == 'ssh-loopback'
            admin = path.startswith(api_prefix + '/admin')
            if admin and app.admin_channel_required and not self.private_admin:
                raise Failure(404, 'Не найдено.')
            origin = self.headers.get('Origin')
            allowed = app.admin_origins if admin and app.admin_channel_required else (app.origin,)
            if origin and origin not in allowed:
                raise Failure(403, 'Недопустимый источник запроса.')
            if method == 'GET' and path == api_prefix + '/health':
                return self.reply(200, {'ok': True})
            if method == 'POST' and path == api_prefix + '/route-statistics':
                app.rate(('route-statistics', ''), 240, 60)
                app.count_route_search(self.body(1024))
                return self.reply(202, {'ok': True})
            # Trust only the nginx-supplied header; the service binds loopback.
            ip = self.headers.get('X-Real-IP', self.client_address[0])
            if method == 'POST' and path == api_prefix + '/reports':
                app.rate(('report', ip), 12, 3600)
                return self.reply(201, app.submit(self.body()))
            if method == 'POST' and path == api_prefix + '/admin/login':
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
                    valid = verify_secret(password_hash(password, salt), app.admin_hash)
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
            if path.startswith(api_prefix + '/admin/'):
                token, csrf = self.session(method == 'POST')
                if method == 'GET' and path == api_prefix + '/admin/session':
                    return self.reply(200, {'csrf': csrf})
                if method == 'POST' and path == api_prefix + '/admin/logout':
                    with app.lock:
                        app.sessions.pop(token, None)
                    return self.reply(200, {'ok': True}, cookie=self.cookie('', 0))
                if method == 'GET' and path == api_prefix + '/admin/route-statistics':
                    day = int(time.time()) // 86400
                    with app.connect() as db:
                        rows = db.execute("""
                            SELECT version,service,mode,outcome,transport,duration,
                              sum(attempts) AS attempts,sum(probes_passed) AS probes_passed,
                              sum(apply_failures) AS apply_failures
                            FROM route_statistics WHERE day BETWEEN ? AND ?
                            GROUP BY version,service,mode,outcome,transport,duration
                            ORDER BY attempts DESC,version,service,mode,outcome,transport,duration LIMIT 1001
                        """, (day - 29, day)).fetchall()
                    return self.reply(200, {'days': 30, 'truncated': len(rows) > 1000,
                                            'groups': [dict(row) for row in rows[:1000]]})
                if method == 'GET' and path == api_prefix + '/admin/reports':
                    query = parse_qs(split.query)
                    status = query.get('status', [''])[0]
                    try:
                        offset = max(0, min(5000, int(query.get('offset', ['0'])[0])))
                    except ValueError:
                        raise Failure(400, 'Некорректная страница.')
                    if status and status not in statuses:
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
                match = re.fullmatch(re.escape(api_prefix) + r'/admin/reports/([0-9a-f-]{36})(/image|/status)?', path)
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
                        if status not in statuses:
                            raise Failure(400, 'Некорректный статус.')
                        with app.connect() as db:
                            db.execute('BEGIN IMMEDIATE')
                            cursor = db.execute('UPDATE reports SET status=?,updated=? WHERE id=?', (status, int(time.time()), ident))
                            if not cursor.rowcount:
                                raise Failure(404, 'Отчёт не найден.')
                        return self.reply(200, {'ok': True})
                raise Failure(404, 'Не найдено.')
            match = re.fullmatch(re.escape(api_prefix) + r'/reports/([0-9a-f-]{36})', path)
            if method == 'GET' and match:
                app.rate(('status', ip), 120, 900)
                bearer = self.headers.get('Authorization', '')
                if not bearer.startswith('Bearer '):
                    raise Failure(404, 'Отчёт не найден.')
                with app.connect() as db:
                    row = db.execute('SELECT receipt_hash,status,updated FROM reports WHERE id=?', (match[1],)).fetchone()
                if not row or not verify_secret(hashlib.sha256(bearer[7:].encode('utf-8')).hexdigest(), row[0]):
                    raise Failure(404, 'Отчёт не найден.')
                return self.reply(200, {'id': match[1], 'status': row[1], 'updated': row[2]})
            raise Failure(404, 'Не найдено.')

    return Handler
