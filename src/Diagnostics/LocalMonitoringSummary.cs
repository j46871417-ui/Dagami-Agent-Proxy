using System;
using System.Collections.Generic;

namespace DevProxyApp
{
    public sealed class MonitoringWindowSnapshot
    {
        public string WindowLabel { get; set; }
        public int ActiveSessions { get; set; }
        public long BytesSent { get; set; }
        public long BytesReceived { get; set; }
        public int SampleCount { get; set; }
        public int ErrorCount { get; set; }
        public double SuccessRate { get; set; }
        public string LastSuccessUtc { get; set; }
    }

    // Bounded local-only monitoring ring buffer (no request contents, URLs, or secrets).
    public sealed class LocalMonitoringHistory
    {
        private sealed class Sample
        {
            public DateTime Utc;
            public bool Ok;
            public long LatencyMs;
            public long Sent;
            public long Received;
        }

        public const int MaxSamples = 2048;
        private readonly object _lock = new object();
        private readonly Queue<Sample> _samples = new Queue<Sample>();
        private DateTime _lastSuccessUtc = DateTime.MinValue;

        public void Record(bool ok, long latencyMs, long bytesSent, long bytesReceived)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                if (ok) _lastSuccessUtc = now;
                _samples.Enqueue(new Sample
                {
                    Utc = now,
                    Ok = ok,
                    LatencyMs = Math.Max(0, latencyMs),
                    Sent = Math.Max(0, bytesSent),
                    Received = Math.Max(0, bytesReceived)
                });
                while (_samples.Count > MaxSamples) _samples.Dequeue();
            }
        }

        public List<MonitoringWindowSnapshot> Snapshots(int activeSessions)
        {
            var windows = new[]
            {
                new KeyValuePair<string, TimeSpan>("15m", TimeSpan.FromMinutes(15)),
                new KeyValuePair<string, TimeSpan>("1h", TimeSpan.FromHours(1)),
                new KeyValuePair<string, TimeSpan>("24h", TimeSpan.FromHours(24)),
                new KeyValuePair<string, TimeSpan>("7d", TimeSpan.FromDays(7))
            };
            var result = new List<MonitoringWindowSnapshot>(windows.Length);
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                foreach (var w in windows)
                {
                    var cutoff = now - w.Value;
                    int total = 0, ok = 0;
                    long sent = 0, recv = 0;
                    foreach (var s in _samples)
                    {
                        if (s.Utc < cutoff) continue;
                        total++;
                        if (s.Ok) ok++;
                        sent += s.Sent;
                        recv += s.Received;
                    }
                    result.Add(new MonitoringWindowSnapshot
                    {
                        WindowLabel = w.Key,
                        ActiveSessions = activeSessions,
                        BytesSent = sent,
                        BytesReceived = recv,
                        SampleCount = total,
                        ErrorCount = total - ok,
                        SuccessRate = total == 0 ? 0.0 : (double)ok / total,
                        LastSuccessUtc = _lastSuccessUtc == DateTime.MinValue ? "" : _lastSuccessUtc.ToString("o")
                    });
                }
            }
            return result;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _samples.Clear();
                _lastSuccessUtc = DateTime.MinValue;
            }
        }
    }
}
