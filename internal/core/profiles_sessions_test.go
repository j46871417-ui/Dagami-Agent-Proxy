package core

import (
	"context"
	"strings"
	"testing"
)

func TestPublicProfileSanitizationAndQrParity(t *testing.T) {
	p, err := SanitizePublicProfile("Work", "socks5://alice:topsecret@proxy.example.invalid:1080", "GREEN", true, "dns.example.invalid")
	if err != nil {
		t.Fatalf("SanitizePublicProfile failed: %v", err)
	}
	if p.ColorTag != "green" || p.Port != 1080 || !p.Favorite {
		t.Fatalf("unexpected sanitized profile: %+v", p)
	}
	uri, err := BuildQrTransferURI(p)
	if err != nil {
		t.Fatalf("BuildQrTransferURI failed: %v", err)
	}
	if strings.Contains(uri, "topsecret") || strings.Contains(uri, "alice") {
		t.Fatalf("QR URI leaked credentials: %s", uri)
	}
	parsed, err := ParseQrTransferURI(uri)
	if err != nil {
		t.Fatalf("ParseQrTransferURI failed: %v", err)
	}
	if parsed.Host != p.Host || parsed.Port != p.Port || parsed.Scheme != p.Scheme || parsed.ColorTag != "green" {
		t.Fatalf("QR round-trip mismatch: got %+v want %+v", parsed, p)
	}
	if _, err := SanitizePublicProfile("Managed", "dagami://device-secret", "", false, ""); err == nil {
		t.Fatal("expected unsupported dagami:// scheme rejection")
	}
	if _, err := ParseQrTransferURI("dagami://profile/v1?data=!!!"); err == nil {
		t.Fatal("expected malformed QR URI rejection")
	}
	if err := ValidateProfileBundle(ProfileBundle{SchemaVersion: 2}); err == nil {
		t.Fatal("expected schema version rejection")
	}
}

func TestSessionRegistryLifecycleAndCapacity(t *testing.T) {
	reg := NewSessionRegistry(2)
	ctx1, err := reg.Start(context.Background(), "s1", "codex", RouteCustom)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := reg.Start(context.Background(), "s1", "codex", RouteCustom); err == nil {
		t.Fatal("expected duplicate session rejection")
	}
	ctx2, err := reg.Start(context.Background(), "s2", "gemini", RouteDirect)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := reg.Start(context.Background(), "s3", "cursor", RouteDirect); err == nil {
		t.Fatal("expected capacity rejection")
	}
	reg.AddTraffic("s1", 120, 450)
	list := reg.List()
	if len(list) != 2 {
		t.Fatalf("expected 2 sessions, got %d", len(list))
	}
	reg.End("s1")
	if ctx1.Err() == nil {
		t.Fatal("expected ctx1 canceled on End")
	}
	if canceled := reg.CancelAll(); canceled != 1 {
		t.Fatalf("expected 1 session canceled by CancelAll, got %d", canceled)
	}
	if ctx2.Err() == nil {
		t.Fatal("expected ctx2 canceled on CancelAll")
	}
}
