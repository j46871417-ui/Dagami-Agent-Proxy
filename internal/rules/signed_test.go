package rules

import (
	"crypto/ed25519"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

func TestSignedCatalogInstallVerifyAndRollback(t *testing.T) {
	pub, priv, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatalf("GenerateKey failed: %v", err)
	}
	otherPub, _, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatalf("GenerateKey(other) failed: %v", err)
	}

	raw, err := os.ReadFile(filepath.Join(repoRoot(t), "rules", "catalog.json"))
	if err != nil {
		t.Fatalf("ReadFile catalog.json failed: %v", err)
	}

	env, err := SignCatalog(raw, 2, priv)
	if err != nil {
		t.Fatalf("SignCatalog failed: %v", err)
	}
	encoded, err := json.Marshal(env)
	if err != nil {
		t.Fatalf("Marshal envelope failed: %v", err)
	}
	decoded, err := ParseSignedEnvelope(encoded)
	if err != nil {
		t.Fatalf("ParseSignedEnvelope failed: %v", err)
	}

	// Wrong public key must be rejected.
	if _, _, err := VerifyEnvelope(decoded, otherPub, 1); err == nil {
		t.Fatal("expected verification failure with wrong public key")
	}

	// Downgrade below current version must be rejected.
	if _, _, err := VerifyEnvelope(decoded, pub, 3); err == nil {
		t.Fatal("expected version downgrade rejection")
	}

	// Tampered payload must fail SHA-256 verification.
	tampered := *decoded
	tamperedRaw := append([]byte{}, raw...)
	tamperedRaw = append(tamperedRaw, ' ')
	tampered.PayloadBase64 = base64.StdEncoding.EncodeToString(tamperedRaw)
	if _, _, err := VerifyEnvelope(&tampered, pub, 1); err == nil {
		t.Fatal("expected digest mismatch on tampered payload")
	}

	// Install over existing v1 catalog, then rollback.
	dir := t.TempDir()
	target := filepath.Join(dir, "catalog.json")
	if err := os.WriteFile(target, raw, 0600); err != nil {
		t.Fatalf("seed target failed: %v", err)
	}
	cat, err := InstallSignedCatalog(target, decoded, pub, 2)
	if err != nil {
		t.Fatalf("InstallSignedCatalog failed: %v", err)
	}
	if cat == nil || len(cat.Services) == 0 {
		t.Fatal("installed catalog is empty")
	}
	if _, err := os.Stat(target + ".bak"); err != nil {
		t.Fatalf("expected backup file: %v", err)
	}

	rolled, err := RollbackCatalog(target)
	if err != nil {
		t.Fatalf("RollbackCatalog failed: %v", err)
	}
	if len(rolled.Services) != len(cat.Services) {
		t.Fatalf("rollback service count mismatch: got %d want %d", len(rolled.Services), len(cat.Services))
	}
}
