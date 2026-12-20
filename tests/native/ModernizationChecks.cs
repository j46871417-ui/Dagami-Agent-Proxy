using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Web.Script.Serialization;
using DevProxyApp;

class ModernizationChecks
{
    static int checks;
    static void Assert(bool value, string why)
    {
        checks++;
        if (!value) throw new Exception("FAIL: " + why);
    }

    static void CheckMonitoringDeltasAndPersistence(string root)
    {
        var history = new LocalMonitoringHistory();
        var t0 = DateTime.UtcNow.AddMinutes(-5);

        // First call establishes baseline without recording a bogus cumulative spike.
        history.RecordBridgeDeltaAt(t0, true, 1000, 2000, 5, 5, 12);
        var snap0 = history.Snapshots(2)[0];
        Assert(snap0.SampleCount == 0 && snap0.BytesSent == 0 && snap0.BytesReceived == 0,
            "Baseline poll must not record cumulative bytes as delta");

        // Second call adds real deltas: +500 sent, +1500 recv, +2 conns, +2 tunnels.
        history.RecordBridgeDeltaAt(t0.AddSeconds(2), true, 1500, 3500, 7, 7, 20);
        // Third call with identical counters while healthy adds nothing (no double counting).
        history.RecordBridgeDeltaAt(t0.AddSeconds(4), true, 1500, 3500, 7, 7, 20);
        // Fourth call adds +100 sent, +200 recv, +1 conn, +1 tunnel.
        history.RecordBridgeDeltaAt(t0.AddSeconds(6), true, 1600, 3700, 8, 8, 40);

        var snaps = history.Snapshots(1);
        Assert(snaps.Count == 4, "Expected 4 monitoring windows");
        var s15 = snaps[0];
        Assert(s15.SampleCount == 2, "Expected 2 delta samples, got " + s15.SampleCount);
        Assert(s15.BytesSent == 600, "Sent delta mismatch: " + s15.BytesSent);
        Assert(s15.BytesReceived == 1700, "Received delta mismatch: " + s15.BytesReceived);
        Assert(s15.ErrorCount == 0 && Math.Abs(s15.SuccessRate - 1.0) < 0.001, "Expected 100% success rate");
        Assert(Math.Abs(s15.AverageLatencyMs - 30.0) < 0.01 && s15.MaxLatencyMs == 40 && s15.LastLatencyMs == 40,
            "Latency aggregation mismatch: avg=" + s15.AverageLatencyMs + " max=" + s15.MaxLatencyMs);

        // Counter reset (bridge restart) re-establishes baseline instead of underflowing or inflating.
        history.RecordBridgeDeltaAt(t0.AddSeconds(8), true, 10, 20, 1, 1, 10);
        history.RecordBridgeDeltaAt(t0.AddSeconds(10), true, 30, 50, 2, 2, 10);
        var s15AfterRestart = history.Snapshots(1)[0];
        Assert(s15AfterRestart.BytesSent == 620 && s15AfterRestart.BytesReceived == 1730,
            "Restart delta mismatch: sent=" + s15AfterRestart.BytesSent + " recv=" + s15AfterRestart.BytesReceived);

        // Old sample beyond 7d retention is pruned automatically.
        history.RecordAt(DateTime.UtcNow.AddDays(-8), false, 999, 999, 999);
        var s7d = history.Snapshots(0)[3];
        Assert(s7d.ErrorCount == 0 && s7d.BytesSent == 620, "Samples older than 7d must be pruned");

        // Time-series buckets.
        var series = history.Series("15m", 24);
        Assert(series.Count == 24, "Expected 24 time-series buckets");
        int bucketTotal = 0;
        foreach (var b in series) bucketTotal += b.SampleCount;
        Assert(bucketTotal == 3, "Expected 3 samples in 15m series, got " + bucketTotal);

        // Persistence round-trip + invalid/corrupt rejection.
        string file = Path.Combine(root, "monitoring.json");
        Assert(history.SaveToFile(file), "SaveToFile failed");
        var loaded = new LocalMonitoringHistory();
        Assert(loaded.LoadFromFile(file), "LoadFromFile failed");
        Assert(loaded.Snapshots(0)[0].BytesSent == 620 && loaded.Snapshots(0)[0].SampleCount == 3,
            "Persisted monitoring state mismatch");

        string badFile = Path.Combine(root, "monitoring-bad.json");
        File.WriteAllText(badFile, "{not-valid-json");
        Assert(!loaded.LoadFromFile(badFile), "Corrupt monitoring JSON must be rejected");

        loaded.Clear();
        Assert(loaded.Snapshots(0)[3].SampleCount == 0, "Clear must remove all samples");
    }

    static void CheckProfileTransferAndQr(string root)
    {
        var profiles = new List<ProxyProfileItem>
        {
            new ProxyProfileItem
            {
                Name = "Work",
                Url = "socks5://alice:supersecret@proxy.example.invalid:1080",
                ColorTag = "GREEN",
                Favorite = true,
                DnsHost = "dns.example.invalid"
            },
            new ProxyProfileItem
            {
                Name = "Managed",
                Url = "dagami://device-secret-key"
            },
            new ProxyProfileItem
            {
                Name = "BadColor",
                Url = "https://edge.example.invalid",
                ColorTag = "javascript:alert(1)",
                Favorite = false,
                DnsHost = "bad host with spaces"
            }
        };

        string exported = ProfileTransfer.ExportSanitizedJson(profiles);
        Assert(!exported.Contains("supersecret") && !exported.Contains("alice"),
            "Export leaked proxy credentials");
        Assert(!exported.Contains("device-secret-key"),
            "Export leaked managed device profile");
        Assert(exported.Contains("\"ColorTag\":\"green\"") && exported.Contains("\"Favorite\":true"),
            "Export dropped normalized metadata");
        Assert(!exported.Contains("javascript:"), "Export kept unsafe color tag");
        Assert(!exported.Contains("bad host with spaces"), "Export kept invalid DNS host");

        List<string> errors;
        var bundle = ProfileTransfer.ParseAndValidate(exported, out errors);
        Assert(bundle != null && errors.Count == 0 && bundle.Profiles.Count == 2,
            "Sanitized bundle failed validation");
        Assert(bundle.Profiles[0].Port == 1080 && bundle.Profiles[1].Port == 443,
            "Default/explicit port parsing mismatch");

        // Reject invalid host containing '@', invalid port, oversized bundle, bad schema.
        Assert(ProfileTransfer.ParseAndValidate("{\"SchemaVersion\":2,\"Profiles\":[]}", out errors) == null,
            "Unsupported schema must fail");
        Assert(ProfileTransfer.ParseAndValidate("{\"SchemaVersion\":1,\"Profiles\":[{\"Name\":\"X\",\"Host\":\"user@evil.invalid\",\"Port\":8080}]}", out errors) == null,
            "Host containing @ must fail");
        Assert(ProfileTransfer.ParseAndValidate("{\"SchemaVersion\":1,\"Profiles\":[{\"Name\":\"X\",\"Host\":\"ok.invalid\",\"Port\":70000}]}", out errors) == null,
            "Out-of-range port must fail");

        var tooMany = new ProfileBundle();
        for (int i = 0; i < 65; i++)
            tooMany.Profiles.Add(new ExportedProfile { Name = "P" + i, Host = "h.invalid", Port = 8080, Scheme = "http" });
        Assert(ProfileTransfer.ParseAndValidate(new JavaScriptSerializer().Serialize(tooMany), out errors) == null,
            "Bundle exceeding 64 profiles must fail");

        // QR transfer URI round-trip & managed rejection.
        string qrErr;
        string qrUri = ProfileTransfer.BuildQrTransferUri(profiles[0], out qrErr);
        Assert(string.IsNullOrEmpty(qrErr) && qrUri.StartsWith(ProfileTransfer.QrUriPrefix, StringComparison.Ordinal),
            "QR URI build failed: " + qrErr);
        Assert(!qrUri.Contains("supersecret"), "QR URI leaked password");
        var qrParsed = ProfileTransfer.ParseQrTransferUri(qrUri, out qrErr);
        Assert(qrParsed != null && qrParsed.Host == "proxy.example.invalid" && qrParsed.Port == 1080 && qrParsed.Favorite && qrParsed.ColorTag == "green",
            "QR round-trip mismatch: " + qrErr);

        string managedQr = ProfileTransfer.BuildQrTransferUri(profiles[1], out qrErr);
        Assert(string.IsNullOrEmpty(managedQr) && !string.IsNullOrEmpty(qrErr),
            "Managed profile must not produce QR transfer URI");
        Assert(ProfileTransfer.ParseQrTransferUri("dagami://profile/v1?data=!!!invalid!!!", out qrErr) == null,
            "Malformed QR URI must be rejected");

        // Separate metadata store round-trip.
        string metaPath = Path.Combine(root, "profile-meta.json");
        Assert(ProfileTransfer.SaveMetadata(profiles, metaPath), "SaveMetadata failed");
        var fresh = new List<ProxyProfileItem>
        {
            new ProxyProfileItem { Name = "Work", Url = "socks5://proxy.example.invalid:1080" }
        };
        ProfileTransfer.LoadMetadata(fresh, metaPath);
        Assert(fresh[0].Favorite && fresh[0].ColorTag == "green" && fresh[0].DnsHost == "dns.example.invalid",
            "Metadata store round-trip mismatch");
    }

    static void CheckDiagnosticsAndProbe()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            long ms;
            string err;
            Assert(DiagnosticRunner.ProbeLoopbackPort(port, 500, out ms, out err) && ms >= 0,
                "Loopback probe failed on active listener: " + err);

            string secretErr = "proxy=http://alice:topsecretpass@127.0.0.1:9999 token=abcd1234567890";
            var report = DiagnosticRunner.Run("Antigravity", port, true, secretErr);
            Assert(report != null && report.Steps.Count >= 8,
                "Expected at least 8 diagnostic stages, got " + (report == null ? 0 : report.Steps.Count));
            bool hasEnvStep = false;
            bool hasBridgeOk = false;
            foreach (var step in report.Steps)
            {
                if (step.Stage == "Конфликтующие настройки окружения") hasEnvStep = true;
                if (step.Stage == "Локальный мост" && step.Status == "ok") hasBridgeOk = true;
            }
            Assert(hasEnvStep, "Missing environment conflict diagnostic stage");
            Assert(hasBridgeOk, "Loopback bridge stage should be ok for live listener");

            string text = report.ToRedactedText();
            string json = report.ToRedactedJson();
            Assert(!text.Contains("topsecretpass") && !json.Contains("topsecretpass"),
                "Diagnostic export leaked password");
            Assert(!text.Contains("abcd1234567890") && !json.Contains("abcd1234567890"),
                "Diagnostic export leaked token");
        }
        finally
        {
            listener.Stop();
        }
    }

    static void CheckConfigManagerJsonEdgeCases(string root)
    {
        var cfg = new ConfigManager();
        var parse = typeof(ConfigManager).GetMethod("ParseJsonConfig",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert(parse != null, "Missing ConfigManager.ParseJsonConfig");

        // Reordered keys, escaped quotes in names/paths, unicode escape, legacy plaintext profile, no policy version.
        string json = "{"
            + "\"custom_targets\":[{\"exe\":\"C:\\\\Apps\\\\My \\\"App\\\".exe\",\"name\":\"My \\\"App\\\"\",\"id\":\"custom-1\"}],"
            + "\"profiles\":[{\"url\":\"http://legacy.invalid:8080\",\"name\":\"Legacy \\\"One\\\"\"}],"
            + "\"checked_ids\":[\"custom-1\"],"
            + "\"dns_obfuscation\":true,"
            + "\"block_antigravity_updates\":true,"
            + "\"dns_host\":\"dns\\u002eexample.invalid\","
            + "\"use_proxy\":true"
            + "}";
        parse.Invoke(cfg, new object[] { json });
        Assert(cfg.UseProxy, "Expected UseProxy=true");
        Assert(cfg.DnsHost == "dns.example.invalid", "Unicode escape in dns_host failed: " + cfg.DnsHost);
        Assert(!cfg.DnsObfuscation && !cfg.BlockAntigravityUpdates,
            "Legacy config without connection_policy_version=1 must disable DnsObfuscation and BlockAntigravityUpdates");
        Assert(cfg.Profiles.Count == 1 && cfg.Profiles[0].Name == "Legacy \"One\"" && cfg.Profiles[0].Url == "http://legacy.invalid:8080",
            "Legacy profile with escaped quotes failed");
        Assert(cfg.CustomTargets.Count == 1 && cfg.CustomTargets[0].DisplayName == "My \"App\"" && cfg.CustomTargets[0].ExePath == "C:\\Apps\\My \"App\".exe",
            "Custom target with reordered keys/escaped quotes failed");

        // With connection_policy_version=1 explicit flags are preserved.
        parse.Invoke(cfg, new object[] { "{\"connection_policy_version\":1,\"dns_obfuscation\":true,\"block_antigravity_updates\":true}" });
        Assert(cfg.DnsObfuscation && cfg.BlockAntigravityUpdates,
            "Explicit flags with connection_policy_version=1 must be preserved");
    }

    static void CheckUiModePreference(string root)
    {
        string path = Path.Combine(root, "ui-mode.txt");
        Assert(!UiModePreference.LoadStartInSimpleMode(path), "Missing ui-mode.txt must default to advanced");
        Assert(UiModePreference.SaveStartInSimpleMode(true, path), "SaveStartInSimpleMode(true) failed");
        Assert(UiModePreference.LoadStartInSimpleMode(path), "Expected simple mode persisted");
        Assert(UiModePreference.SaveStartInSimpleMode(false, path), "SaveStartInSimpleMode(false) failed");
        Assert(!UiModePreference.LoadStartInSimpleMode(path), "Expected advanced mode persisted");
        File.WriteAllText(path, "garbage");
        Assert(!UiModePreference.LoadStartInSimpleMode(path), "Invalid ui-mode.txt must fall back to advanced");
    }

    static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "Dagami-modernization-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            CheckMonitoringDeltasAndPersistence(root);
            CheckProfileTransferAndQr(root);
            CheckDiagnosticsAndProbe();
            CheckConfigManagerJsonEdgeCases(root);
            CheckUiModePreference(root);
            Console.WriteLine("PASS " + checks + " modernization checks (monitoring deltas/series/persistence, profile transfer/QR, diagnostics/redaction, ConfigManager JSON, UiModePreference)");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
