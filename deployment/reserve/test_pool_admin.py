import http.client
import importlib.util
import json
from pathlib import Path
import tempfile
import threading
import time
from unittest.mock import patch
import unittest

spec = importlib.util.spec_from_file_location('pool_admin', Path(__file__).with_name('pool_admin.py'))
pool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pool)


class InventoryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        (self.root / 'base-routes.json').write_text(json.dumps({'source_ip': '1.1.1.1', 'routes': [{'name': 'own', 'proxy': ''}]}))
        self.inventory = pool.Inventory(self.root)

    def test_expiry_removes_credentials_and_route(self):
        identifier = self.inventory.save({'label': 'Fixture', 'url': 'https://fixture:PRIVATE@8.8.8.8:443', 'days': '2'})
        data = json.loads((self.root / 'routes.json').read_text())
        self.assertEqual(data['routes'][-1]['name'], identifier)
        self.assertTrue(data['routes'][-1]['require_foreign'])
        self.inventory.publish(time.time() + 3 * 86400)
        self.assertEqual(self.inventory.rows(), [])
        self.assertNotIn('PRIVATE', (self.root / 'routes.json').read_text())
        self.assertNotIn(b'PRIVATE', (self.root / 'providers.db').read_bytes())

    def test_disable_enable_and_delete(self):
        identifier = self.inventory.save({'label': 'Fixture', 'url': 'socks5://8.8.8.8:1080'})
        self.inventory.change({'id': identifier, 'action': 'disable'})
        self.assertEqual(len(json.loads((self.root / 'routes.json').read_text())['routes']), 1)
        self.inventory.change({'id': identifier, 'action': 'enable'})
        self.assertEqual(len(json.loads((self.root / 'routes.json').read_text())['routes']), 2)
        self.inventory.change({'id': identifier, 'action': 'delete'})
        self.assertEqual(self.inventory.rows(), [])

    def test_separate_fields_and_priority_mode(self):
        identifier = self.inventory.save({'label': 'Fixture', 'protocol': 'socks5', 'host': '8.8.8.8', 'port': '1080', 'username': 'name@host', 'password': 'pass:/word'})
        self.assertEqual(self.inventory.rows()[0]['url'], 'socks5://name%40host:pass%3A%2Fword@8.8.8.8:1080')
        self.inventory.preference('yes')
        self.assertEqual(json.loads((self.root / 'routes.json').read_text())['routes'][0]['name'], identifier)
        self.inventory.preference('no')
        self.assertEqual(json.loads((self.root / 'routes.json').read_text())['routes'][0]['name'], 'own')

    def test_expiry_inputs_and_validation_do_not_expose_credentials(self):
        self.assertEqual(pool.expiry('2', now=10), 172810)
        self.assertEqual(pool.expiry('', '2026-12-18T14:40', now=0), pool.dt.datetime(2026,12,18,9,40,tzinfo=pool.UTC).timestamp())
        for address in ('http://secret@127.0.0.1:80', 'http://secret@100.64.0.1:80', 'file://secret@8.8.8.8:80', 'https://secret@8.8.8.8:443?x=1'):
            with self.assertRaises(ValueError) as raised:
                pool.proxy_url(address)
            self.assertNotIn('secret', str(raised.exception))
        with self.assertRaises(ValueError):
            pool.expiry('1', '2030-01-01')

    def test_dashboard_never_contains_provider_details_and_requires_auth(self):
        self.inventory.save({'label': '<script>fixture</script>', 'url': 'https://user:PRIVATE@8.8.8.8:443'})
        server = pool.ThreadingHTTPServer(('127.0.0.1', 0), pool.Handler)
        server.inventory = self.inventory
        server.password, server.session, server.csrf = 'PASS', 'SESSION', 'CSRF'
        server.health_file = self.root / 'health.json'
        thread = threading.Thread(target=server.serve_forever, daemon=True); thread.start()
        self.addCleanup(server.server_close); self.addCleanup(server.shutdown)
        client = http.client.HTTPConnection('127.0.0.1', server.server_port)
        self.addCleanup(client.close)
        client.request('GET', '/')
        response = client.getresponse(); content = response.read().decode()
        self.assertNotIn('8.8.8.8', content)
        self.assertIn('Пароль панели', content)
        client.request('GET', '/', headers={'Cookie': 'dagami_pool_owner_v2=SESSION'})
        response = client.getresponse(); content = response.read().decode()
        self.assertNotIn('PRIVATE', content); self.assertNotIn('8.8.8.8', content)
        self.assertIn('&lt;script&gt;', content)
        client.request('POST', '/change', 'id=x&action=delete', {'Content-Type': 'application/x-www-form-urlencoded', 'Cookie': 'dagami_pool_owner_v2=SESSION'})
        response = client.getresponse(); response.read()
        self.assertEqual(response.status, 409)
        client.request('GET', '/', headers={'Host': 'evil.test'})
        response = client.getresponse(); response.read()
        self.assertEqual(response.status, 404)
        client.request('POST', '/login', 'password=PASS&csrf=CSRF', {'Content-Type': 'application/x-www-form-urlencoded', 'Origin': 'null'})
        response = client.getresponse(); content = response.read().decode()
        self.assertEqual(response.status, 200)
        self.assertIn('dagami_pool_owner_v2=SESSION', response.getheader('Set-Cookie'))
        self.assertIn('Вход выполнен', content)
        client.request('POST', '/change', 'id=x&action=delete&csrf=CSRF', {'Content-Type': 'application/x-www-form-urlencoded', 'Cookie': 'dagami_pool_owner_v2=OLD_SESSION'})
        response = client.getresponse(); content = response.read().decode()
        self.assertEqual(response.status, 401)
        self.assertIn('Войдите заново', content)
        self.assertNotIn('Запрещено', content)

    def test_failed_publish_rolls_back_db_and_settings(self):
        original_routes = (self.root / 'routes.json').read_text(encoding='utf-8')
        with patch.object(pool, 'atomic', side_effect=OSError('disk full')):
            with self.assertRaises(OSError):
                self.inventory.save({'label': 'RollbackFixture', 'url': 'https://user:SECRET@8.8.8.8:443'})
        self.assertEqual(self.inventory.rows(), [])
        self.assertEqual((self.root / 'routes.json').read_text(encoding='utf-8'), original_routes)
        self.assertEqual(self.inventory.last_publish_error, 'OSError')

        # Save one valid entry, then make preference publish fail and ensure settings.json is untouched.
        identifier = self.inventory.save({'label': 'Kept', 'url': 'socks5://8.8.8.8:1080'})
        self.assertIsNone(self.inventory.last_publish_error)
        self.assertIsNotNone(self.inventory.last_publish_ok_at)
        self.assertFalse((self.root / 'settings.json').exists())
        with patch.object(pool, 'atomic', side_effect=OSError('disk full')):
            with self.assertRaises(OSError):
                self.inventory.preference('yes')
        self.assertFalse((self.root / 'settings.json').exists())
        self.assertEqual(self.inventory.last_publish_error, 'OSError')

        # Exceeding 32 routes rolls back DB mutation as well.
        base = {'source_ip': '1.1.1.1', 'routes': [{'name': f'base_{i}', 'proxy': ''} for i in range(31)]}
        (self.root / 'base-routes.json').write_text(json.dumps(base), encoding='utf-8')
        with self.assertRaises(ValueError):
            self.inventory.save({'label': 'TooMany', 'url': 'socks5://8.8.4.4:1080'})
        self.assertEqual([r['id'] for r in self.inventory.rows()], [identifier])

    def test_drift_detection_and_dashboard_banner(self):
        self.inventory.save({'label': 'Fixture', 'url': 'socks5://8.8.8.8:1080'})
        self.assertIsNone(self.inventory.drift())
        routes_path = self.root / 'routes.json'
        routes_path.write_text('{"source_ip":"1.1.1.1","routes":[]}', encoding='utf-8')
        self.assertIsNotNone(self.inventory.drift())
        routes_path.unlink()
        self.assertIsNotNone(self.inventory.drift())
        self.inventory.publish()
        self.assertIsNone(self.inventory.drift())

        # Dashboard must display an error banner instead of crashing when publish fails.
        server = pool.ThreadingHTTPServer(('127.0.0.1', 0), pool.Handler)
        server.inventory = self.inventory
        server.password, server.session, server.csrf = 'PASS', 'SESSION', 'CSRF'
        server.health_file = self.root / 'health.json'
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        client = http.client.HTTPConnection('127.0.0.1', server.server_port)
        self.addCleanup(client.close)
        with patch.object(self.inventory, 'publish', side_effect=OSError('boom')):
            client.request('GET', '/', headers={'Cookie': 'dagami_pool_owner_v2=SESSION'})
            response = client.getresponse()
            content = response.read().decode('utf-8')
        self.assertEqual(response.status, 200)
        self.assertIn('Расхождение конфигурации', content)
        self.assertIn('OSError', content)

    def test_build_routes_payload_limits(self):
        base = {'source_ip': '1.1.1.1', 'routes': [{'name': f'b{i}', 'proxy': ''} for i in range(32)]}
        with self.assertRaises(ValueError):
            pool.build_routes_payload(base, [{'id': 'paid_1', 'url': 'socks5://8.8.8.8:1080', 'enabled': 1, 'expires': None}], False)
        self.assertEqual(len(base['routes']), 32)
        huge_base = {'source_ip': '1.1.1.1', 'routes': [{'name': 'x' * 70000, 'proxy': ''}]}
        with self.assertRaises(ValueError):
            pool.build_routes_payload(huge_base, [], False)


if __name__ == '__main__':
    unittest.main()
