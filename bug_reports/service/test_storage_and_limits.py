"""Stdlib-only tests for SQLite metadata, duplicate race, rate limits, and headers."""
import concurrent.futures
import hashlib
import json
import os
import secrets
import sqlite3
import statistics
import sys
import tempfile
import threading
import time
import unittest
import uuid
from contextlib import closing
from http.server import ThreadingHTTPServer
from pathlib import Path
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen

SERVICE_DIR = Path(__file__).resolve().parent
if str(SERVICE_DIR) not in sys.path:
    sys.path.insert(0, str(SERVICE_DIR))

import maintenance
import server

PASSWORD = 'test-only-not-a-real-password'
HASH = server.password_hash(PASSWORD)


def make_payload(ident=None, token=None, description='Launch agy from an ordinary terminal', logs='sample log line'):
    return {
        'id': ident or str(uuid.uuid4()),
        'receipt_token': token or secrets.token_urlsafe(32),
        'title': 'Console vanished',
        'description': description,
        'contact': 'test@example.invalid',
        'version': '0.9.0',
        'platform': 'Windows fixture',
        'logs': logs,
        'image_base64': '',
    }


def expected_bytes(description, logs, image=None):
    return len(description.encode('utf-8')) + len(logs.encode('utf-8')) + len(image or b'')


class StorageAndLimitsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='dagami-reports-std-')
        self.addCleanup(self.temp.cleanup)
        self.db_path = Path(self.temp.name) / 'reports.sqlite'

    def start_http(self, app):
        httpd = ThreadingHTTPServer(('127.0.0.1', 0), server.handler(app))
        thread = threading.Thread(target=httpd.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(thread.join)
        self.addCleanup(httpd.server_close)
        self.addCleanup(httpd.shutdown)
        return f'http://127.0.0.1:{httpd.server_port}{server.API}'

    def raw_request(self, url, method='GET', body=None, headers=None):
        req_headers = dict(headers or {})
        raw = None
        if body is not None:
            raw = json.dumps(body).encode('utf-8')
            req_headers.setdefault('Content-Type', 'application/json')
        req = Request(url, data=raw, headers=req_headers, method=method)
        try:
            resp = urlopen(req, timeout=10)
        except HTTPError as err:
            resp = err
        with resp:
            data = resp.read()
            parsed = json.loads(data) if resp.headers.get_content_type() == 'application/json' else data
            return resp.status, parsed, resp.headers

    def test_duplicate_race_at_last_free_slot_returns_201_not_503(self):
        app = server.Reports(self.db_path, HASH, 'http://localhost', False, max_reports=1)
        base_url = self.start_http(app)
        payload = make_payload()
        barrier = threading.Barrier(4)

        def send(_):
            barrier.wait(timeout=5)
            status, data, _ = self.raw_request(base_url + '/reports', 'POST', payload)
            return status, data

        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            results = list(pool.map(send, range(4)))

        statuses = [status for status, _ in results]
        duplicates = [data.get('duplicate') for _, data in results]
        self.assertEqual(statuses, [201, 201, 201, 201], results)
        self.assertEqual(duplicates.count(False), 1, results)
        self.assertEqual(duplicates.count(True), 3, results)

        # A distinct report must still hit quota (503).
        other_status, _, _ = self.raw_request(base_url + '/reports', 'POST', make_payload())
        self.assertEqual(other_status, 503)

        with app.connect() as db:
            count, total = db.execute('SELECT report_count, total_bytes FROM reports_meta WHERE id=1').fetchone()
        self.assertEqual(count, 1)
        self.assertEqual(total, expected_bytes(payload['description'], payload['logs']))

    def test_mixed_ttl_rate_cleanup_and_global_non_eviction(self):
        app = server.Reports(self.db_path, HASH, 'http://localhost', False)
        clock = [1000.0]
        with patch.object(server.time, 'monotonic', side_effect=lambda: clock[0]):
            # Long-lived TTL key (3600s) inserted first.
            app.rate(('report', '198.51.100.1'), 12, 3600)
            # Short-lived TTL keys (60s) inserted afterwards.
            for i in range(5):
                app.rate(('short', f'192.0.2.{i}'), 5, 60)
            self.assertEqual(len(app.rate_buckets[3600]), 1)
            self.assertEqual(len(app.rate_buckets[60]), 5)

            # Advance past 60s, before 3600s: short bucket must expire even though 3600s key is active.
            clock[0] = 1061.0
            app.rate(('short', '192.0.2.99'), 5, 60)
            self.assertEqual(len(app.rate_buckets[60]), 1)
            self.assertIn(('report', '198.51.100.1'), app.rate_buckets[3600])

            # Global key must not be evicted under >10000 unique IPs.
            for _ in range(3):
                app.rate(('login-global', ''), 5, 900)
            for i in range(10500):
                app.rate(('login', f'10.{i // 65536}.{(i // 256) % 256}.{i % 256}'), 8, 900)
            self.assertEqual(len(app.rate_buckets[900]), 10000)
            app.rate(('login-global', ''), 5, 900)
            app.rate(('login-global', ''), 5, 900)
            with self.assertRaises(server.Failure) as raised:
                app.rate(('login-global', ''), 5, 900)
            self.assertEqual(raised.exception.status, 429)

    def test_non_ascii_headers_rejected_cleanly_not_500(self):
        app = server.Reports(self.db_path, HASH, 'http://localhost', False)
        base_url = self.start_http(app)
        payload = make_payload()
        status, _, headers = self.raw_request(base_url + '/reports', 'POST', payload)
        self.assertEqual(status, 201)
        self.assertEqual(headers.get('Referrer-Policy'), 'no-referrer')

        # Non-ASCII Bearer header on public report status endpoint must return 404, not 500 TypeError.
        status, _, _ = self.raw_request(
            f"{base_url}/reports/{payload['id']}",
            'GET',
            headers={'Authorization': 'Bearer \u00e9\u00ff'},
        )
        self.assertEqual(status, 404)

        # Login and test non-ASCII X-CSRF-Token on admin status endpoint -> 403, not 500 TypeError.
        status, login_data, login_headers = self.raw_request(
            base_url + '/admin/login',
            'POST',
            {'password': PASSWORD},
        )
        self.assertEqual(status, 200)
        cookie = login_headers['Set-Cookie'].split(';')[0]
        status, _, _ = self.raw_request(
            f"{base_url}/admin/reports/{payload['id']}/status",
            'POST',
            {'status': 'fixed'},
            headers={'Cookie': cookie, 'X-CSRF-Token': '\u00e9\u00ff'},
        )
        self.assertEqual(status, 403)

    def test_reports_meta_backfill_triggers_recalc_and_rollback(self):
        # Create pre-existing DB without reports_meta or triggers.
        with closing(sqlite3.connect(self.db_path)) as db:
            db.execute('''CREATE TABLE reports(
              id TEXT PRIMARY KEY, receipt_hash TEXT NOT NULL, payload_hash TEXT NOT NULL,
              created INTEGER NOT NULL, updated INTEGER NOT NULL, status TEXT NOT NULL,
              title TEXT NOT NULL, description TEXT NOT NULL, contact TEXT NOT NULL,
              version TEXT NOT NULL, platform TEXT NOT NULL, logs TEXT NOT NULL, image BLOB)''')
            desc1 = 'Описание с юникодом'
            logs1 = 'Лог UTF-8'
            img1 = b'\x01\x02\x03\x04'
            db.execute(
                'INSERT INTO reports VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?)',
                (str(uuid.uuid4()), 'r1', 'p1', 100, 100, 'new', 'Title', desc1, '', '1.0', 'win', logs1, img1),
            )
            db.commit()

        app = server.Reports(self.db_path, HASH, 'http://localhost', False)
        with app.connect() as db:
            idx = db.execute("SELECT 1 FROM sqlite_master WHERE type='index' AND name='reports_status_created'").fetchone()
            self.assertIsNotNone(idx)
            count, total = db.execute('SELECT report_count, total_bytes FROM reports_meta WHERE id=1').fetchone()
        self.assertEqual(count, 1)
        self.assertEqual(total, expected_bytes(desc1, logs1, img1))

        # Insert via submit updates meta through AFTER INSERT trigger.
        p2 = make_payload(description='Second report desc', logs='second log')
        self.assertEqual(app.submit(p2), {'id': p2['id'], 'duplicate': False})
        with app.connect() as db:
            count, total = db.execute('SELECT report_count, total_bytes FROM reports_meta WHERE id=1').fetchone()
        self.assertEqual(count, 2)
        self.assertEqual(total, expected_bytes(desc1, logs1, img1) + expected_bytes(p2['description'], p2['logs']))

        # Update description/logs/image updates meta through AFTER UPDATE trigger.
        new_logs = 'updated logs with extra text'
        new_img = b'abcdef'
        with app.connect() as db:
            db.execute('UPDATE reports SET logs=?, image=? WHERE id=?', (new_logs, new_img, p2['id']))
            count, total = db.execute('SELECT report_count, total_bytes FROM reports_meta WHERE id=1').fetchone()
        self.assertEqual(count, 2)
        self.assertEqual(total, expected_bytes(desc1, logs1, img1) + expected_bytes(p2['description'], new_logs, new_img))

        # Failed transaction must roll back both reports and reports_meta.
        with self.assertRaises(RuntimeError):
            with app.connect() as db:
                db.execute('BEGIN IMMEDIATE')
                db.execute(
                    'INSERT INTO reports VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?)',
                    (str(uuid.uuid4()), 'r3', 'p3', 200, 200, 'new', 'Title', 'rollback desc', '', '1.0', 'win', 'rollback log', None),
                )
                raise RuntimeError('simulated failure')
        with app.connect() as db:
            count_after_rb, total_after_rb = db.execute('SELECT report_count, total_bytes FROM reports_meta WHERE id=1').fetchone()
        self.assertEqual((count_after_rb, total_after_rb), (count, total))

        # Delete updates meta through AFTER DELETE trigger.
        with app.connect() as db:
            db.execute('DELETE FROM reports WHERE id=?', (p2['id'],))
            count, total = db.execute('SELECT report_count, total_bytes FROM reports_meta WHERE id=1').fetchone()
        self.assertEqual(count, 1)
        self.assertEqual(total, expected_bytes(desc1, logs1, img1))

        # Corrupt meta manually and verify recalc_meta() restores it.
        with app.connect() as db:
            db.execute('UPDATE reports_meta SET report_count=999, total_bytes=999999 WHERE id=1')
        self.assertEqual(app.recalc_meta(), (1, expected_bytes(desc1, logs1, img1)))

    def test_maintenance_backup_cleanup_on_error(self):
        app = server.Reports(self.db_path, HASH, 'http://localhost', False)
        now = 1_700_000_000
        old_day = now // 86400 - 40
        keep_day = now // 86400 - 5
        with app.connect() as db:
            db.execute('INSERT INTO route_statistics VALUES(?,?,?,?,?,?,?,1,1,0)',
                       (old_day, '0.9.0', 'Codex', 'manual', 'applied', 'public', 'under_5s'))
            db.execute('INSERT INTO route_statistics VALUES(?,?,?,?,?,?,?,2,2,0)',
                       (keep_day, '0.9.0', 'Codex', 'manual', 'applied', 'public', 'under_5s'))

        with patch.object(maintenance, '_fsync_and_chmod', side_effect=OSError('fsync boom')):
            with self.assertRaises(OSError):
                maintenance.maintain(self.db_path, now=now)
        backup_dir = self.db_path.parent / 'backups'
        self.assertEqual(list(backup_dir.glob('*.partial')), [])
        self.assertEqual(list(backup_dir.glob('*.sqlite')), [])

        maintenance.maintain(self.db_path, now=now)
        self.assertEqual(len(list(backup_dir.glob('*.sqlite'))), 1)
        self.assertEqual(list(backup_dir.glob('*.partial')), [])
        with app.connect() as db:
            days = [row[0] for row in db.execute('SELECT day FROM route_statistics ORDER BY day').fetchall()]
        self.assertEqual(days, [keep_day])

    @unittest.skipUnless(os.environ.get('DAGAMI_RUN_SQLITE_BENCH') == '1',
                         'set DAGAMI_RUN_SQLITE_BENCH=1 to run 100/1000/5000 SQLite benchmark')
    def test_benchmark_insert_and_quota_latency(self):
        app = server.Reports(self.db_path, HASH, 'http://localhost', False, max_reports=10000)
        targets = (100, 1000, 5000)
        inserted = 0
        print('\nBENCHMARK insert+quota latency (ms):')
        for target in targets:
            samples = []
            while inserted < target:
                payload = make_payload(description='Benchmark description text', logs='benchmark log payload ' * 10)
                t0 = time.perf_counter()
                result = app.submit(payload)
                elapsed_ms = (time.perf_counter() - t0) * 1000.0
                self.assertFalse(result['duplicate'])
                samples.append(elapsed_ms)
                inserted += 1
            mean_ms = statistics.mean(samples)
            p95_ms = sorted(samples)[max(0, int(len(samples) * 0.95) - 1)]
            print(f'  n={target}: batch={len(samples)} mean={mean_ms:.3f}ms p95={p95_ms:.3f}ms max={max(samples):.3f}ms')
        with app.connect() as db:
            count = db.execute('SELECT report_count FROM reports_meta WHERE id=1').fetchone()[0]
        self.assertEqual(count, 5000)


if __name__ == '__main__':
    unittest.main(verbosity=2)
