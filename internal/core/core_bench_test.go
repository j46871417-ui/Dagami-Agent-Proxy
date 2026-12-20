package core

import (
	"testing"
	"time"
)

func BenchmarkParseConfig(b *testing.B) {
	cfg := DefaultConfig()
	cfg.RouteKind = RouteCustom
	cfg.ProxyURL = "socks5://127.0.0.1:10808"
	cfg.DNSMode = DNSDoH
	cfg.DNSUpstream = "https://dns.example.invalid/dns-query"
	raw, err := MarshalConfig(cfg)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := ParseConfig(raw); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkStatsBufferAdd(b *testing.B) {
	buf := NewStatsBuffer(256)
	sample := Sample{
		Timestamp: time.Now().UTC(),
		Service:   "antigravity",
		RouteKind: RouteDirect,
		LatencyMS: 24,
		OK:        true,
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		buf.Add(sample)
	}
}

func BenchmarkStatsBufferSummary(b *testing.B) {
	buf := NewStatsBuffer(256)
	now := time.Now().UTC()
	for i := 0; i < 256; i++ {
		buf.Add(Sample{
			Timestamp: now.Add(time.Duration(i) * time.Millisecond),
			Service:   "codex",
			RouteKind: RouteCustom,
			LatencyMS: int64((i * 17) % 500),
			OK:        i%10 != 0,
		})
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		_ = buf.Summary()
	}
}
