"""Input sanitization and shared error type for the bug-report service."""
import re


class Failure(Exception):
    def __init__(self, status, message):
        self.status, self.message = status, message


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
