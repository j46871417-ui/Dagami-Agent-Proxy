"""Private bug reports. Run behind the same-origin HTTPS nginx reverse proxy."""
import argparse
import hashlib
import json
import os
import re
import sqlite3
import sys
import threading
import time
from http.server import ThreadingHTTPServer
from pathlib import Path

_SERVICE_DIR = str(Path(__file__).resolve().parent)
if _SERVICE_DIR not in sys.path:
    sys.path.insert(0, _SERVICE_DIR)

from auth import password_hash, verify_secret  # noqa: E402
from http_api import API, MAX_BODY, build_handler  # noqa: E402
from images import MAX_IMAGE, Image, ImageOps, sanitize_image  # noqa: E402
from ratelimit import check_rate  # noqa: E402
from sanitize import Failure, clean  # noqa: E402
from storage import STATUSES, connect_db, init_meta_and_triggers, init_schema, recalc_meta  # noqa: E402

__all__ = [
    'API',
    'STATUSES',
    'MAX_IMAGE',
    'MAX_BODY',
    'Image',
    'ImageOps',
    'Failure',
    'Reports',
    'clean',
    'password_hash',
    'handler',
    'main',
]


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
        init_schema(self.database)

    def _init_meta_and_triggers(self):
        init_meta_and_triggers(self.database)

    def recalc_meta(self):
        return recalc_meta(self.database)

    def connect(self):
        return connect_db(self.database)

    def rate(self, key, limit, period):
        return check_rate(self.lock, self.rate_buckets, self.global_rates, key, limit, period)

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
                if not verify_secret(receipt, old[0]) or not verify_secret(digest, old[1]):
                    raise Failure(409, 'Этот номер уже использован другим отчётом.')
                return {'id': ident, 'duplicate': True}
        picture = sanitize_image(image, self.image_slots, image_mod=Image, image_ops_mod=ImageOps) if image else None
        now = int(time.time())
        with self.connect() as db:
            db.execute('BEGIN IMMEDIATE')
            # Check duplicate id before quotas so concurrent identical retries succeed at full capacity.
            old = db.execute('SELECT receipt_hash,payload_hash FROM reports WHERE id=?', (ident,)).fetchone()
            if old:
                if not verify_secret(receipt, old[0]) or not verify_secret(digest, old[1]):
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
                old = db.execute('SELECT receipt_hash,payload_hash FROM reports WHERE id=?', (ident,)).fetchone()
                if not old or not verify_secret(receipt, old[0]) or not verify_secret(old[1], digest):
                    raise Failure(409, 'Этот номер уже использован другим отчётом.')
                return {'id': ident, 'duplicate': True}
        return {'id': ident, 'duplicate': False}


def handler(app):
    return build_handler(app, api_prefix=API, statuses=STATUSES, max_body=MAX_BODY)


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
