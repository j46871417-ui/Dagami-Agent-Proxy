package mobile

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"dagami.local/agentproxy/internal/managed"
)

type fixtureKeystore struct{ key *ecdsa.PrivateKey }

func (f fixtureKeystore) PublicPoint() []byte {
	return elliptic.Marshal(elliptic.P256(), f.key.X, f.key.Y)
}
func (f fixtureKeystore) SignDER(message []byte) ([]byte, error) {
	hash := sha256.Sum256(message)
	return ecdsa.SignASN1(rand.Reader, f.key, hash[:])
}

type emptyDERSigner struct{}

func (emptyDERSigner) PublicPoint() []byte        { return []byte{0x04} }
func (emptyDERSigner) SignDER([]byte) ([]byte, error) { return nil, nil }

func TestAndroidSignerUsesGatewayFormat(t *testing.T) {
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	signer := signerAdapter{fixtureKeystore{key}}
	proof, err := managed.SignUsing(signer, "gateway.example:9443", "CONNECT", "api.openai.com:443")
	if err != nil || !strings.HasPrefix(proof, "Dagami v1.") {
		t.Fatalf("Android signer incompatible with shared proof: %v", err)
	}
	if _, err := RedeemAccess("DAGAMI-OLD-LICENSE", nil); err == nil {
		t.Fatal("legacy app licence accepted")
	}
}

func TestSignerAdapterNilAndEmptyDER(t *testing.T) {
	nilAdapter := signerAdapter{}
	if nilAdapter.PublicKey() != nil {
		t.Fatal("expected nil public key for nil DeviceSigner")
	}
	if _, err := nilAdapter.SignMessage([]byte("payload")); err == nil {
		t.Fatal("expected error when DeviceSigner is nil")
	}
	if _, err := (signerAdapter{emptyDERSigner{}}).SignMessage([]byte("payload")); err == nil {
		t.Fatal("expected error for empty DER signature")
	}
	if _, err := CheckDagami("https://gateway.example:9443", nil); err == nil {
		t.Fatal("expected error for nil signer in CheckDagami")
	}
	if _, err := CheckDagamiHTTP2("https://gateway.example:9443", nil); err == nil {
		t.Fatal("expected error for nil signer in CheckDagamiHTTP2")
	}
}

func TestCheckCustomInvalidURLErrorMentionsSocks5s(t *testing.T) {
	for _, bad := range []string{"", "   ", "direct"} {
		_, err := CheckCustom(bad)
		if err == nil {
			t.Fatalf("expected error for invalid custom proxy %q", bad)
		}
		if !strings.Contains(err.Error(), "socks5s://") {
			t.Fatalf("error %q for %q does not mention socks5s://", err.Error(), bad)
		}
	}
}

func TestCheckDirectExecutesCleanly(t *testing.T) {
	// Cancel quickly so offline/firewalled environments do not stall unit tests.
	go func() {
		time.Sleep(80 * time.Millisecond)
		CancelActive()
	}()
	status, err := CheckDirect()
	if err == nil && (status < 100 || status >= 600) {
		t.Fatalf("unexpected HTTP status from CheckDirect: %d", status)
	}
	if err != nil && strings.TrimSpace(err.Error()) == "" {
		t.Fatal("CheckDirect returned empty error message")
	}
	if got := activeOperationCount(); got != 0 {
		t.Fatalf("expected 0 active operations after CheckDirect, got %d", got)
	}
}

func TestCancelActiveStopsInFlightCheck(t *testing.T) {
	started := make(chan struct{}, 1)
	release := make(chan struct{})
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		select {
		case started <- struct{}{}:
		default:
		}
		<-release
	}))
	defer func() {
		close(release)
		server.Close()
	}()

	done := make(chan error, 1)
	start := time.Now()
	go func() {
		_, err := CheckCustom(server.URL)
		done <- err
	}()

	select {
	case <-started:
	case <-time.After(3 * time.Second):
		t.Fatal("proxy request did not reach test server")
	}

	CancelActive()

	select {
	case err := <-done:
		if err == nil {
			t.Fatal("expected cancellation error, got nil")
		}
		if elapsed := time.Since(start); elapsed > 5*time.Second {
			t.Fatalf("CheckCustom did not cancel promptly: took %v", elapsed)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("CheckCustom hung after CancelActive")
	}

	if got := activeOperationCount(); got != 0 {
		t.Fatalf("expected 0 active operations after cancel, got %d", got)
	}
}

func TestRedeemTimeoutBudget(t *testing.T) {
	if redeemTimeout < 25*time.Second {
		t.Fatalf("redeemTimeout %v is shorter than managed discovery+activation budget (25s)", redeemTimeout)
	}
}

func TestAndroidCustomCheckUsesSelectedProxy(t *testing.T) {
	requests := make(chan string, 2)
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		requests <- r.Method + " " + r.Host
		w.WriteHeader(http.StatusProxyAuthRequired)
	}))
	defer server.Close()
	if _, err := CheckCustom(server.URL); err == nil {
		t.Fatal("proxy rejection counted as a working route")
	}
	select {
	case request := <-requests:
		if request != "CONNECT api.openai.com:443" {
			t.Fatalf("unexpected proxy request %q", request)
		}
	default:
		t.Fatal("probe bypassed selected proxy")
	}
}
