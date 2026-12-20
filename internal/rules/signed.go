package rules

import (
	"bytes"
	"crypto/ed25519"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"time"
)

const (
	SignedEnvelopeVersion = 1
	MaxCatalogBytes       = 4 * 1024 * 1024
)

// SignedEnvelope wraps a declarative catalog.json payload with an Ed25519
// signature and SHA-256 digest so rule updates can be verified offline using
// only the Go standard library without executing any code.
type SignedEnvelope struct {
	EnvelopeVersion int    `json:"envelope_version"`
	CatalogVersion  int    `json:"catalog_version"`
	IssuedAt        string `json:"issued_at"`
	SHA256          string `json:"sha256"`
	PayloadBase64   string `json:"payload_base64"`
	SignatureBase64 string `json:"signature_base64"`
}

// SignCatalog produces a signed envelope for raw catalog JSON bytes.
func SignCatalog(raw []byte, catalogVersion int, priv ed25519.PrivateKey) (*SignedEnvelope, error) {
	if len(raw) == 0 || len(raw) > MaxCatalogBytes {
		return nil, errors.New("catalog payload size out of range")
	}
	if catalogVersion < 1 {
		return nil, errors.New("catalog_version must be >= 1")
	}
	if len(priv) != ed25519.PrivateKeySize {
		return nil, errors.New("invalid ed25519 private key size")
	}
	if _, err := Parse(raw); err != nil {
		return nil, fmt.Errorf("cannot sign invalid catalog: %w", err)
	}
	sum := sha256.Sum256(raw)
	issued := time.Now().UTC().Format(time.RFC3339)
	env := &SignedEnvelope{
		EnvelopeVersion: SignedEnvelopeVersion,
		CatalogVersion:  catalogVersion,
		IssuedAt:        issued,
		SHA256:          hex.EncodeToString(sum[:]),
		PayloadBase64:   base64.StdEncoding.EncodeToString(raw),
	}
	sigInput := signingBytes(env.EnvelopeVersion, env.CatalogVersion, env.IssuedAt, env.SHA256)
	env.SignatureBase64 = base64.StdEncoding.EncodeToString(ed25519.Sign(priv, sigInput))
	return env, nil
}

// VerifyEnvelope checks signature, SHA-256 digest, version monotonicity, and
// strictly validates the decoded catalog JSON without executing any code.
func VerifyEnvelope(env *SignedEnvelope, pub ed25519.PublicKey, minCatalogVersion int) ([]byte, *Catalog, error) {
	if env == nil {
		return nil, nil, errors.New("nil signed envelope")
	}
	if env.EnvelopeVersion != SignedEnvelopeVersion {
		return nil, nil, fmt.Errorf("unsupported envelope version %d", env.EnvelopeVersion)
	}
	if len(pub) != ed25519.PublicKeySize {
		return nil, nil, errors.New("invalid ed25519 public key size")
	}
	if env.CatalogVersion < 1 || env.CatalogVersion < minCatalogVersion {
		return nil, nil, fmt.Errorf("catalog version %d is older than required %d", env.CatalogVersion, minCatalogVersion)
	}
	if _, err := time.Parse(time.RFC3339, env.IssuedAt); err != nil {
		return nil, nil, fmt.Errorf("invalid issued_at timestamp: %w", err)
	}
	sig, err := base64.StdEncoding.DecodeString(env.SignatureBase64)
	if err != nil || len(sig) != ed25519.SignatureSize {
		return nil, nil, errors.New("invalid ed25519 signature encoding")
	}
	sigInput := signingBytes(env.EnvelopeVersion, env.CatalogVersion, env.IssuedAt, env.SHA256)
	if !ed25519.Verify(pub, sigInput, sig) {
		return nil, nil, errors.New("catalog signature verification failed")
	}
	raw, err := base64.StdEncoding.DecodeString(env.PayloadBase64)
	if err != nil || len(raw) == 0 || len(raw) > MaxCatalogBytes {
		return nil, nil, errors.New("invalid catalog payload encoding or size")
	}
	sum := sha256.Sum256(raw)
	if hex.EncodeToString(sum[:]) != env.SHA256 {
		return nil, nil, errors.New("catalog sha256 digest mismatch")
	}
	cat, err := Parse(raw)
	if err != nil {
		return nil, nil, fmt.Errorf("verified catalog failed validation: %w", err)
	}
	return raw, cat, nil
}

// ParseSignedEnvelope strictly decodes a signed envelope JSON document.
func ParseSignedEnvelope(data []byte) (*SignedEnvelope, error) {
	var env SignedEnvelope
	dec := json.NewDecoder(bytes.NewReader(data))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&env); err != nil {
		return nil, fmt.Errorf("decode signed envelope: %w", err)
	}
	if err := dec.Decode(&struct{}{}); err != io.EOF {
		return nil, errors.New("decode signed envelope: trailing data")
	}
	return &env, nil
}

// InstallSignedCatalog verifies env, backs up the existing targetPath (if any)
// to targetPath+".bak", and atomically replaces targetPath.
func InstallSignedCatalog(targetPath string, env *SignedEnvelope, pub ed25519.PublicKey, minCatalogVersion int) (*Catalog, error) {
	raw, cat, err := VerifyEnvelope(env, pub, minCatalogVersion)
	if err != nil {
		return nil, err
	}
	if err := os.MkdirAll(filepath.Dir(targetPath), 0700); err != nil {
		return nil, fmt.Errorf("create catalog directory: %w", err)
	}
	if prev, err := os.ReadFile(targetPath); err == nil {
		if err := atomicWriteFile(targetPath+".bak", prev, 0600); err != nil {
			return nil, fmt.Errorf("write catalog backup: %w", err)
		}
	} else if !errors.Is(err, os.ErrNotExist) {
		return nil, fmt.Errorf("read existing catalog: %w", err)
	}
	if err := atomicWriteFile(targetPath, raw, 0600); err != nil {
		return nil, fmt.Errorf("write updated catalog: %w", err)
	}
	return cat, nil
}

// RollbackCatalog restores targetPath from targetPath+".bak" after validating
// that the backup still parses cleanly.
func RollbackCatalog(targetPath string) (*Catalog, error) {
	bakPath := targetPath + ".bak"
	prev, err := os.ReadFile(bakPath)
	if err != nil {
		return nil, fmt.Errorf("read catalog backup: %w", err)
	}
	cat, err := Parse(prev)
	if err != nil {
		return nil, fmt.Errorf("backup catalog invalid: %w", err)
	}
	if err := atomicWriteFile(targetPath, prev, 0600); err != nil {
		return nil, fmt.Errorf("restore catalog backup: %w", err)
	}
	return cat, nil
}

func signingBytes(envVersion, catalogVersion int, issuedAt, sha256Hex string) []byte {
	return []byte(fmt.Sprintf("dagami-catalog-v%d\n%d\n%s\n%s\n", envVersion, catalogVersion, issuedAt, sha256Hex))
}

func atomicWriteFile(path string, data []byte, mode os.FileMode) error {
	f, err := os.CreateTemp(filepath.Dir(path), ".catalog-*")
	if err != nil {
		return err
	}
	tmp := f.Name()
	defer os.Remove(tmp)
	if _, err := f.Write(data); err != nil {
		f.Close()
		return err
	}
	if err := f.Sync(); err != nil {
		f.Close()
		return err
	}
	if err := f.Close(); err != nil {
		return err
	}
	if err := os.Chmod(tmp, mode); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}
