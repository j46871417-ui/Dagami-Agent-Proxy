"""Password hashing and constant-time comparisons for the bug-report service."""
import hashlib
import hmac
import secrets


def password_hash(password, salt=None):
    salt = salt or secrets.token_hex(16)
    return salt + '$' + hashlib.pbkdf2_hmac('sha256', password.encode(), bytes.fromhex(salt), 600_000).hex()


def verify_secret(left, right):
    return hmac.compare_digest(str(left).encode('utf-8'), str(right).encode('utf-8'))
