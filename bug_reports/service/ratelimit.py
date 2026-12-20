"""Thread-safe mixed-TTL rate limiter with protected global keys."""
import time
from collections import OrderedDict

from sanitize import Failure


def check_rate(lock, rate_buckets, global_rates, key, limit, period):
    now = time.monotonic()
    is_global = isinstance(key, tuple) and len(key) >= 2 and key[1] == ''
    with lock:
        if is_global:
            if len(global_rates) > 1000:
                expired = [k for k, v in global_rates.items() if v[1] <= now]
                for k in expired:
                    global_rates.pop(k, None)
            count, expiry = global_rates.get(key, (0, now + period))
            if expiry <= now:
                count, expiry = 0, now + period
            global_rates[key] = (count + 1, expiry)
        else:
            bucket = rate_buckets.setdefault(period, OrderedDict())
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
