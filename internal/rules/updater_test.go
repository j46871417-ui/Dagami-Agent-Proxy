package rules

import (
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestValidateUpdateURLPolicy(t *testing.T) {
	allowed := []string{
		"https://dns.dagami.ru/rules/catalog.envelope.json",
		"http://127.0.0.1:8080/catalog.json",
		"http://localhost:9000/catalog.json",
		"http://[::1]:9000/catalog.json",
	}
	for _, u := range allowed {
		if _, err := ValidateUpdateURL(u); err != nil {
			t.Fatalf("expected URL %q allowed, got %v", u, err)
		}
	}
	rejected := []string{
		"http://example.invalid/catalog.json",
		"https://user:pass@dns.dagami.ru/catalog.json",
		"file:///etc/passwd",
		"ftp://dns.dagami.ru/catalog.json",
	}
	for _, u := range rejected {
		if _, err := ValidateUpdateURL(u); err == nil {
			t.Fatalf("expected URL %q rejected", u)
		}
	}
}

func TestFetchAndInstallSignedCatalogLoopback(t *testing.T) {
	pub, priv, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	wrongPub, _, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	raw, err := os.ReadFile(filepath.Join(repoRoot(t), "rules", "catalog.json"))
	if err != nil {
		t.Fatal(err)
	}
	env, err := SignCatalog(raw, 5, priv)
	if err != nil {
		t.Fatal(err)
	}
	payload, err := json.Marshal(env)
	if err != nil {
		t.Fatal(err)
	}

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/ok":
			w.Header().Set("Content-Type", "application/json")
			_, _ = w.Write(payload)
		case "/huge":
			w.WriteHeader(http.StatusOK)
			_, _ = w.Write([]byte(strings.Repeat(" ", MaxEnvelopeBytes+32)))
		default:
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	dir := t.TempDir()
	target := filepath.Join(dir, "catalog.json")

	// Reject wrong public key.
	if _, _, err := FetchAndInstallSignedCatalog(context.Background(), srv.Client(), srv.URL+"/ok", target, wrongPub, 1); err == nil {
		t.Fatal("expected signature failure with wrong key")
	}
	// Reject oversized body.
	if _, _, err := FetchAndInstallSignedCatalog(context.Background(), srv.Client(), srv.URL+"/huge", target, pub, 1); err == nil {
		t.Fatal("expected oversized response rejection")
	}
	// Reject downgrade.
	if _, _, err := FetchAndInstallSignedCatalog(context.Background(), srv.Client(), srv.URL+"/ok", target, pub, 6); err == nil {
		t.Fatal("expected downgrade rejection")
	}
	// Reject non-200.
	if _, _, err := FetchAndInstallSignedCatalog(context.Background(), srv.Client(), srv.URL+"/missing", target, pub, 1); err == nil {
		t.Fatal("expected HTTP 404 failure")
	}
	// Install valid envelope cleanly.
	cat, gotEnv, err := FetchAndInstallSignedCatalog(context.Background(), srv.Client(), srv.URL+"/ok", target, pub, 5)
	if err != nil {
		t.Fatalf("FetchAndInstallSignedCatalog failed: %v", err)
	}
	if gotEnv.CatalogVersion != 5 || len(cat.Services) == 0 {
		t.Fatalf("unexpected installed catalog version=%d services=%d", gotEnv.CatalogVersion, len(cat.Services))
	}
	if _, err := os.Stat(target); err != nil {
		t.Fatalf("expected installed target file: %v", err)
	}
}
