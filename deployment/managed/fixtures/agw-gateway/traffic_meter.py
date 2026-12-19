"""Minimal anonymized traffic_meter stub for controller fixture tests."""


class TrafficMeter:
    def __init__(self, *args, **kwargs):
        self.bytes_in = 0
        self.bytes_out = 0

    def record(self, subject, upload=0, download=0):
        self.bytes_in += int(download)
        self.bytes_out += int(upload)

    def usage(self, subject):
        return {"upload_bytes": self.bytes_out, "download_bytes": self.bytes_in, "throttled": False}
