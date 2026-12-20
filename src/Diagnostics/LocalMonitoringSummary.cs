using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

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
        public double AverageLatencyMs { get; set; }
        public long MaxLatencyMs { get; set; }
        public long LastLatencyMs { get; set; }
        public string LastSuccessUtc { get; set; }
    }

    public sealed class MonitoringTimeBucket
    {
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public int SampleCount { get; set; }
        public int ErrorCount { get; set; }
        public double SuccessRate { get; set; }
        public long BytesTotal { get; set; }
        public double AverageLatencyMs { get; set; }
    }

    // Bounded local-only monitoring ring buffer (no request contents, URLs, or secrets).
    public sealed class LocalMonitoringHistory
    {
        private sealed class Sample
        {
            public DateTime Utc { get; set; }
            public bool Ok { get; set; }
            public long LatencyMs { get; set; }
            public long Sent { get; set; }
            public long Received { get; set; }
        }

        private sealed class PersistedState
        {
            public int SchemaVersion { get; set; }
            public string LastSuccessUtc { get; set; }
            public List<PersistedSample> Samples { get; set; }
        }

        private sealed class PersistedSample
        {
            public long UtcTicks { get; set; }
            public bool Ok { get; set; }
            public long LatencyMs { get; set; }
            public long Sent { get; set; }
            public long Received { get; set; }
        }

        public const int MaxSamples = 2048;
        public const int MaxFileBytes = 512 * 1024;
        public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

        public static string DefaultStoragePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DagamiAgentProxy",
                    "local-monitoring.json");
            }
        }

        private readonly object _lock = new object();
        private readonly Queue<Sample> _samples = new Queue<Sample>();
        private DateTime _lastSuccessUtc = DateTime.MinValue;
        private bool _hasBaseline;
        private long _lastTotalSent;
        private long _lastTotalReceived;
        private long _lastTotalConnections;
        private long _lastEstablishedTunnels;

        public void Record(bool ok, long latencyMs, long bytesSent, long bytesReceived)
        {
            RecordAt(DateTime.UtcNow, ok, latencyMs, bytesSent, bytesReceived);
        }

        public void RecordAt(DateTime utc, bool ok, long latencyMs, long bytesSent, long bytesReceived)
        {
            if (utc.Kind != DateTimeKind.Utc) utc = utc.ToUniversalTime();
            lock (_lock)
            {
                if (ok && utc > _lastSuccessUtc) _lastSuccessUtc = utc;
                _samples.Enqueue(new Sample
                {
                    Utc = utc,
                    Ok = ok,
                    LatencyMs = Math.Max(0, latencyMs),
                    Sent = Math.Max(0, bytesSent),
                    Received = Math.Max(0, bytesReceived)
                });
                PruneLocked(utc > DateTime.UtcNow ? utc : DateTime.UtcNow);
            }
        }

        // Records a delta from cumulative LocalProxyBridge counters so repeated polls never inflate totals.
        public void RecordBridgeDelta(
            bool bridgeActive,
            long cumulativeSent,
            long cumulativeReceived,
            long cumulativeConnections,
            long cumulativeTunnels,
            long latencyMs)
        {
            RecordBridgeDeltaAt(
                DateTime.UtcNow,
                bridgeActive,
                cumulativeSent,
                cumulativeReceived,
                cumulativeConnections,
                cumulativeTunnels,
                latencyMs);
        }

        public void RecordBridgeDeltaAt(
            DateTime utc,
            bool bridgeActive,
            long cumulativeSent,
            long cumulativeReceived,
            long cumulativeConnections,
            long cumulativeTunnels,
            long latencyMs)
        {
            if (utc.Kind != DateTimeKind.Utc) utc = utc.ToUniversalTime();
            lock (_lock)
            {
                cumulativeSent = Math.Max(0, cumulativeSent);
                cumulativeReceived = Math.Max(0, cumulativeReceived);
                cumulativeConnections = Math.Max(0, cumulativeConnections);
                cumulativeTunnels = Math.Max(0, cumulativeTunnels);

                if (!_hasBaseline ||
                    cumulativeSent < _lastTotalSent ||
                    cumulativeReceived < _lastTotalReceived ||
                    cumulativeConnections < _lastTotalConnections ||
                    cumulativeTunnels < _lastEstablishedTunnels)
                {
                    // First poll or bridge restarted with reset counters: establish baseline without bogus spike.
                    _hasBaseline = true;
                    _lastTotalSent = cumulativeSent;
                    _lastTotalReceived = cumulativeReceived;
                    _lastTotalConnections = cumulativeConnections;
                    _lastEstablishedTunnels = cumulativeTunnels;
                    return;
                }

                long dSent = cumulativeSent - _lastTotalSent;
                long dRecv = cumulativeReceived - _lastTotalReceived;
                long dConn = cumulativeConnections - _lastTotalConnections;
                long dTunnels = cumulativeTunnels - _lastEstablishedTunnels;

                _lastTotalSent = cumulativeSent;
                _lastTotalReceived = cumulativeReceived;
                _lastTotalConnections = cumulativeConnections;
                _lastEstablishedTunnels = cumulativeTunnels;

                // Only record a traffic/connection sample when something happened or the bridge is unhealthy.
                if (dSent == 0 && dRecv == 0 && dConn == 0 && dTunnels == 0 && bridgeActive)
                    return;

                bool ok = bridgeActive && (dConn == 0 || dTunnels > 0 || dSent > 0 || dRecv > 0);
                if (ok && utc > _lastSuccessUtc) _lastSuccessUtc = utc;
                _samples.Enqueue(new Sample
                {
                    Utc = utc,
                    Ok = ok,
                    LatencyMs = Math.Max(0, latencyMs),
                    Sent = dSent,
                    Received = dRecv
                });
                PruneLocked(utc > DateTime.UtcNow ? utc : DateTime.UtcNow);
            }
        }

        public void ResetBaseline()
        {
            lock (_lock)
            {
                _hasBaseline = false;
                _lastTotalSent = 0;
                _lastTotalReceived = 0;
                _lastTotalConnections = 0;
                _lastEstablishedTunnels = 0;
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
                PruneLocked(now);
                foreach (var w in windows)
                {
                    var cutoff = now - w.Value;
                    int total = 0, ok = 0, latCount = 0;
                    long sent = 0, recv = 0, latSum = 0, maxLat = 0, lastLat = 0;
                    foreach (var s in _samples)
                    {
                        if (s.Utc < cutoff) continue;
                        total++;
                        if (s.Ok) ok++;
                        sent += s.Sent;
                        recv += s.Received;
                        if (s.LatencyMs > 0)
                        {
                            latCount++;
                            latSum += s.LatencyMs;
                            if (s.LatencyMs > maxLat) maxLat = s.LatencyMs;
                            lastLat = s.LatencyMs;
                        }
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
                        AverageLatencyMs = latCount == 0 ? 0.0 : (double)latSum / latCount,
                        MaxLatencyMs = maxLat,
                        LastLatencyMs = lastLat,
                        LastSuccessUtc = _lastSuccessUtc == DateTime.MinValue ? "" : _lastSuccessUtc.ToString("o")
                    });
                }
            }
            return result;
        }

        public List<MonitoringTimeBucket> Series(string windowLabel, int bucketCount)
        {
            if (bucketCount < 4) bucketCount = 4;
            if (bucketCount > 60) bucketCount = 60;
            TimeSpan span = WindowSpan(windowLabel);
            long bucketTicks = Math.Max(1, span.Ticks / bucketCount);
            var buckets = new List<MonitoringTimeBucket>(bucketCount);
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                PruneLocked(now);
                var start = now - span;
                for (int i = 0; i < bucketCount; i++)
                {
                    var bs = start.AddTicks(bucketTicks * i);
                    var be = i == bucketCount - 1 ? now : start.AddTicks(bucketTicks * (i + 1));
                    buckets.Add(new MonitoringTimeBucket { StartUtc = bs, EndUtc = be });
                }

                var latSums = new long[bucketCount];
                var latCounts = new int[bucketCount];
                foreach (var s in _samples)
                {
                    if (s.Utc < start || s.Utc > now) continue;
                    int idx = (int)((s.Utc - start).Ticks / bucketTicks);
                    if (idx < 0) idx = 0;
                    if (idx >= bucketCount) idx = bucketCount - 1;
                    var b = buckets[idx];
                    b.SampleCount++;
                    if (!s.Ok) b.ErrorCount++;
                    b.BytesTotal += s.Sent + s.Received;
                    if (s.LatencyMs > 0)
                    {
                        latSums[idx] += s.LatencyMs;
                        latCounts[idx]++;
                    }
                }

                for (int i = 0; i < bucketCount; i++)
                {
                    var b = buckets[i];
                    b.SuccessRate = b.SampleCount == 0 ? 0.0 : (double)(b.SampleCount - b.ErrorCount) / b.SampleCount;
                    b.AverageLatencyMs = latCounts[i] == 0 ? 0.0 : (double)latSums[i] / latCounts[i];
                }
            }
            return buckets;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _samples.Clear();
                _lastSuccessUtc = DateTime.MinValue;
            }
        }

        public bool SaveToFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            PersistedState state;
            lock (_lock)
            {
                PruneLocked(DateTime.UtcNow);
                state = new PersistedState
                {
                    SchemaVersion = 1,
                    LastSuccessUtc = _lastSuccessUtc == DateTime.MinValue ? "" : _lastSuccessUtc.ToString("o"),
                    Samples = new List<PersistedSample>(_samples.Count)
                };
                foreach (var s in _samples)
                {
                    state.Samples.Add(new PersistedSample
                    {
                        UtcTicks = s.Utc.Ticks,
                        Ok = s.Ok,
                        LatencyMs = s.LatencyMs,
                        Sent = s.Sent,
                        Received = s.Received
                    });
                }
            }
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer { MaxJsonLength = MaxFileBytes }.Serialize(state));
                if (bytes.Length > MaxFileBytes) return false;
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                finally
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public bool LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            try
            {
                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaxFileBytes) return false;
                string json = File.ReadAllText(path, Encoding.UTF8);
                var state = new JavaScriptSerializer { MaxJsonLength = MaxFileBytes }.Deserialize<PersistedState>(json);
                if (state == null || state.SchemaVersion != 1 || state.Samples == null) return false;

                lock (_lock)
                {
                    _samples.Clear();
                    DateTime parsedLast;
                    if (!string.IsNullOrEmpty(state.LastSuccessUtc) &&
                        DateTime.TryParse(state.LastSuccessUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out parsedLast))
                    {
                        _lastSuccessUtc = parsedLast;
                    }
                    else
                    {
                        _lastSuccessUtc = DateTime.MinValue;
                    }

                    foreach (var s in state.Samples)
                    {
                        if (s == null || s.UtcTicks < DateTime.MinValue.Ticks || s.UtcTicks > DateTime.MaxValue.Ticks)
                            continue;
                        _samples.Enqueue(new Sample
                        {
                            Utc = new DateTime(s.UtcTicks, DateTimeKind.Utc),
                            Ok = s.Ok,
                            LatencyMs = Math.Max(0, s.LatencyMs),
                            Sent = Math.Max(0, s.Sent),
                            Received = Math.Max(0, s.Received)
                        });
                    }
                    PruneLocked(DateTime.UtcNow);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private void PruneLocked(DateTime now)
        {
            var cutoff = now - RetentionPeriod;
            while (_samples.Count > 0 && (_samples.Count > MaxSamples || _samples.Peek().Utc < cutoff))
            {
                _samples.Dequeue();
            }
        }

        private static TimeSpan WindowSpan(string label)
        {
            switch (label)
            {
                case "1h": return TimeSpan.FromHours(1);
                case "24h": return TimeSpan.FromHours(24);
                case "7d": return TimeSpan.FromDays(7);
                default: return TimeSpan.FromMinutes(15);
            }
        }
    }
}
