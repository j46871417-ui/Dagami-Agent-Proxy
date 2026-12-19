package core

import (
	"errors"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestConfigValidationAndRoundTrip(t *testing.T) {
	cfg := DefaultConfig()
	raw, err := MarshalConfig(cfg)
	if err != nil {
		t.Fatalf("MarshalConfig default: %v", err)
	}
	parsed, err := ParseConfig(raw)
	if err != nil {
		t.Fatalf("ParseConfig default: %v", err)
	}
	if parsed != cfg {
		t.Fatalf("round-trip mismatch: got %+v want %+v", parsed, cfg)
	}

	// Custom proxy with valid scheme passes.
	custom := DefaultConfig()
	custom.RouteKind = RouteCustom
	custom.ProxyURL = "socks5s://proxy.example:1080"
	if err := custom.Validate(); err != nil {
		t.Fatalf("valid custom config rejected: %v", err)
	}

	// Reject embedded credentials in proxy URL.
	badCreds := custom
	badCreds.ProxyURL = "http://user:pass@proxy.example:8080"
	if err := badCreds.Validate(); !IsKind(err, ErrValidation) {
		t.Fatalf("expected ErrValidation for embedded credentials, got %v", err)
	}

	// Reject direct mode with proxy_url set.
	badDirect := DefaultConfig()
	badDirect.ProxyURL = "http://127.0.0.1:8080"
	if err := badDirect.Validate(); !IsKind(err, ErrValidation) {
		t.Fatalf("expected ErrValidation for direct+proxy_url, got %v", err)
	}

	// Reject DoH without upstream.
	badDNS := DefaultConfig()
	badDNS.DNSMode = DNSDoH
	if err := badDNS.Validate(); !IsKind(err, ErrValidation) {
		t.Fatalf("expected ErrValidation for DoH without upstream, got %v", err)
	}

	// Reject unknown JSON fields strictly.
	if _, err := ParseConfig([]byte(`{"version":1,"unknown":true}`)); !IsKind(err, ErrConfig) {
		t.Fatalf("expected ErrConfig for unknown field, got %v", err)
	}
}

func TestTypedErrorsAndRedaction(t *testing.T) {
	base := errors.New("upstream failed for http://alice:secret123@proxy.local:8080 with Authorization: Dagami v1.abcdef")
	err := NewError(ErrProxy, "connect error", base)
	if !IsKind(err, ErrProxy) {
		t.Fatal("IsKind did not match ErrProxy")
	}
	if !errors.Is(err, base) {
		t.Fatal("Unwrap did not preserve cause")
	}

	emptyMsg := NewError(ErrAuth, "", base)
	msg := emptyMsg.Error()
	for _, leak := range []string{"alice", "secret123", "v1.abcdef"} {
		if strings.Contains(msg, leak) {
			t.Fatalf("secret %q leaked in redacted error %q", leak, msg)
		}
	}

	sample := "key=dagami_ABCDEFGHIJKLMNOP1234 email=dev@example.com token=xyz987 http://u:p@host:3128"
	redacted := Redact(sample)
	for _, leak := range []string{"dagami_ABCDEFGHIJKLMNOP1234", "dev@example.com", "xyz987", "u:p@"} {
		if strings.Contains(redacted, leak) {
			t.Fatalf("Redact leaked %q in %q", leak, redacted)
		}
	}
}

func TestDiagnosticReportRedactedSerialization(t *testing.T) {
	report := BuildDiagnosticReport(
		"0.8.6",
		"windows/amd64",
		DefaultConfig(),
		StatsSummary{Count: 2, Successes: 1, Failures: 1, SuccessRate: 0.5, P50MS: 120, P95MS: 300},
		map[string]string{
			"access_code": "dagami_SUPERSECRET123456",
			"note":        "proxy http://bob:pw@example.com:8080",
		},
		[]DiagnosticEntry{
			{Time: time.Unix(200, 0), Component: "probe", Level: "ERROR", Message: "Authorization: Bearer tok_999"},
			{Time: time.Unix(100, 0), Component: "init", Level: "INFO", Message: "started for user@example.org"},
		},
	)
	raw, err := report.MarshalRedactedJSON()
	if err != nil {
		t.Fatalf("MarshalRedactedJSON failed: %v", err)
	}
	text := string(raw)
	for _, leak := range []string{"dagami_SUPERSECRET123456", "bob:pw", "tok_999", "user@example.org"} {
		if strings.Contains(text, leak) {
			t.Fatalf("diagnostic JSON leaked %q:\n%s", leak, text)
		}
	}
	if strings.Index(text, `"init"`) > strings.Index(text, `"probe"`) {
		t.Fatalf("diagnostic entries were not sorted chronologically:\n%s", text)
	}
}

func TestStatsBufferRollingAndConcurrency(t *testing.T) {
	buf := NewStatsBuffer(3)
	if buf.Capacity() != 3 {
		t.Fatalf("unexpected capacity %d", buf.Capacity())
	}
	if s := buf.Summary(); s.Count != 0 {
		t.Fatalf("expected empty summary, got %+v", s)
	}

	buf.Add(Sample{Service: "a", LatencyMS: 10, OK: true})
	buf.Add(Sample{Service: "b", LatencyMS: 20, OK: true})
	buf.Add(Sample{Service: "c", LatencyMS: 30, OK: false})
	buf.Add(Sample{Service: "d", LatencyMS: 40, OK: true}) // evicts "a"

	snap := buf.Snapshot()
	if len(snap) != 3 {
		t.Fatalf("expected 3 retained samples, got %d", len(snap))
	}
	if snap[0].Service != "b" || snap[1].Service != "c" || snap[2].Service != "d" {
		t.Fatalf("unexpected ring order: %+v", snap)
	}
	sum := buf.Summary()
	if sum.Count != 3 || sum.Successes != 2 || sum.Failures != 1 {
		t.Fatalf("unexpected summary counts: %+v", sum)
	}
	if sum.MinMS != 20 || sum.MaxMS != 40 || sum.P50MS != 30 || sum.P95MS != 40 {
		t.Fatalf("unexpected latency summary: %+v", sum)
	}

	// Concurrent stress check (safe under -race too).
	var wg sync.WaitGroup
	for i := 0; i < 8; i++ {
		wg.Add(1)
		go func(id int) {
			defer wg.Done()
			for j := 0; j < 25; j++ {
				buf.Add(Sample{Service: "s", LatencyMS: int64(j + id), OK: j%2 == 0})
				_ = buf.Summary()
			}
		}(i)
	}
	wg.Wait()
	if len(buf.Snapshot()) != 3 {
		t.Fatal("ring buffer exceeded capacity under concurrency")
	}
}
