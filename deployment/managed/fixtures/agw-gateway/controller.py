"""Minimal anonymized fixture for controller.py.patch tests."""

import base64
import hashlib
import hmac
import ipaddress
import json
import os
import pathlib
import re
import sqlite3
import threading
import time


def password_hash(password, salt=None):
    if salt is None:
        salt = "00" * 16
    digest = hashlib.scrypt(
        password.encode("utf-8"),
        salt=bytes.fromhex(salt),
        n=16384,
        r=8,
        p=1,
        dklen=32,
    )
    return salt + ":" + digest.hex()


class _Meter:
    def record(self, *args, **kwargs):
        return None


def _pad_to_54():
    return None


# Padding lines to align fixture line numbers with controller.py.patch hunks.
_LINE_PAD_1 = 0
_LINE_PAD_2 = 0
_LINE_PAD_3 = 0
_LINE_PAD_4 = 0
_LINE_PAD_5 = 0
_LINE_PAD_6 = 0
_LINE_PAD_7 = 0
_LINE_PAD_8 = 0
_LINE_PAD_9 = 0
_LINE_PAD_10 = 0
_LINE_PAD_11 = 0
_LINE_PAD_12 = 0
_LINE_PAD_13 = 0
_LINE_PAD_14 = 0


class Controller:
    def __init__(self, config):
        self.config = config
        self.route_count = int(config.get('route_count', 3))
        if self.route_count not in (1, 3) or self.route_count > len(config['nodes']):
            raise ValueError('invalid route count')
        self.lock = threading.Lock()
        self.health = {name: {"up": False} for name in config["nodes"]}
        self.cache = {}
        self.bad_cache = {}
        self.google_networks = [ipaddress.ip_network(n) for n in config.get("google_networks", [])]
        self.google_hosts = set(h.lower() for h in config.get("google_hosts", []))
        self.google_suffixes = tuple(s.lower() for s in config.get("google_suffixes", []))
        self.upstream_auth = config.get("upstream_auth", "")
        self.db = sqlite3.connect(config["database"], check_same_thread=False)
        self.db.execute(
            "CREATE TABLE IF NOT EXISTS accounts ("
            "login TEXT PRIMARY KEY, hash TEXT, subject TEXT, allowed TEXT, "
            "preferred TEXT, fallback TEXT, scope TEXT, expires REAL)"
        )
        self.db.commit()

    def snapshot(self, payload):
        expires = time.time() + float(payload.get("ttl", 30))
        with self.lock:
            self.db.execute("DELETE FROM accounts")
            for acc in payload.get("accounts", []):
                self.db.execute(
                    "INSERT INTO accounts(login,hash,subject,allowed,preferred,fallback,scope,expires) "
                    "VALUES(?,?,?,?,?,?,?,?)",
                    (
                        acc["login"],
                        acc["hash"],
                        str(acc["subject"]),
                        json.dumps(acc["allowed"]),
                        acc.get("preferred", "us"),
                        acc.get("fallback", ""),
                        acc.get("scope", "google"),
                        expires,
                    ),
                )
            self.db.commit()

    def allowed_target(self, target, scope):
        host = target.rsplit(":", 1)[0].strip("[]").lower()
        try:
            addr = ipaddress.ip_address(host)
            if addr.is_loopback or addr.is_private or addr.is_link_local:
                return False
            return any(addr in net for net in self.google_networks)
        except ValueError:
            pass
        if scope == "google":
            return host in self.google_hosts or any(host.endswith(s) for s in self.google_suffixes)
        return False

    def authorize(self, header, target):
        try:
            if len(header)>2048 or not header.lower().startswith("basic "):return 407,{}
            login,password=base64.b64decode(header[6:], validate=True).decode().split(":",1)
            with self.lock:
                row=self.db.execute("SELECT hash,subject,allowed,preferred,fallback,scope,expires FROM accounts WHERE login=?",(login,)).fetchone()
            if row is None or row[6] <= time.time():return 407,{}
            proof=(hashlib.sha256(header.encode()).digest(), row[0])
            with self.lock:
                cached=self.cache.get(proof)
                if self.bad_cache.get(proof,0)>time.time():return 407,{}
            if not cached or cached < time.time():
                if not hmac.compare_digest(password_hash(password,row[0].split(":")[0]),row[0]):
                    with self.lock:
                        if len(self.bad_cache)>10000:self.bad_cache.clear()
                        self.bad_cache[proof]=time.time()+30
                    return 407,{}
                with self.lock:
                    if len(self.cache)>10000:self.cache.clear()
                    self.cache[proof]=time.time()+120
            if not self.allowed_target(target,row[5]):return 403,{}
            allowed=json.loads(row[2])
            with self.lock:
                chosen = next((n for n in allowed if self.health.get(n, {}).get("up")), None)
            if not chosen:
                return 503, {}
            subject_hash = hashlib.sha256(row[1].encode("utf-8")).hexdigest()
            return 200, {"X-AGW-Backend": "chain_" + chosen, "X-AGW-Subject": subject_hash}
        except Exception:
            return 407, {}
