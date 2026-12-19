// Package mobile is the gomobile binding for the Android prototype.
package mobile

import (
	"context"
	"errors"
	"strings"
	"sync"
	"time"

	"dagami.local/agentproxy/internal/managed"
	"dagami.local/agentproxy/internal/portable"
)

const (
	// Align with internal/managed/client.go: 3*5s discovery + 10s activation + 5s margin.
	redeemTimeout = 30 * time.Second
	checkTimeout  = 15 * time.Second
)

// Operation is a cancellable handle returned by session helpers if callers want
// fine-grained cancellation alongside CancelActive.
type Operation struct {
	cancel context.CancelFunc
}

// Cancel interrupts the operation context. Safe to call multiple times.
func (o *Operation) Cancel() {
	if o != nil && o.cancel != nil {
		o.cancel()
	}
}

var (
	activeMu     sync.Mutex
	activeSeq    uint64
	activeCancel = make(map[uint64]context.CancelFunc)
)

func beginOperation(timeout time.Duration) (context.Context, func()) {
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	activeMu.Lock()
	activeSeq++
	id := activeSeq
	activeCancel[id] = cancel
	activeMu.Unlock()
	done := func() {
		cancel()
		activeMu.Lock()
		delete(activeCancel, id)
		activeMu.Unlock()
	}
	return ctx, done
}

// CancelActive cancels all in-flight mobile operations (for example on Android onDestroy).
func CancelActive() {
	activeMu.Lock()
	cancels := make([]context.CancelFunc, 0, len(activeCancel))
	for id, fn := range activeCancel {
		cancels = append(cancels, fn)
		delete(activeCancel, id)
	}
	activeMu.Unlock()
	for _, fn := range cancels {
		fn()
	}
}

// ActiveOperations returns the number of currently tracked in-flight operations.
func activeOperationCount() int {
	activeMu.Lock()
	defer activeMu.Unlock()
	return len(activeCancel)
}

// DeviceSigner keeps the private key in Android Keystore. SignDER signs the
// message using SHA256withECDSA. PublicPoint returns uncompressed SEC1 P-256.
type DeviceSigner interface {
	PublicPoint() []byte
	SignDER(message []byte) ([]byte, error)
}

type signerAdapter struct{ DeviceSigner }

func (s signerAdapter) PublicKey() []byte {
	if s.DeviceSigner == nil {
		return nil
	}
	return s.PublicPoint()
}

func (s signerAdapter) SignMessage(message []byte) ([]byte, error) {
	if s.DeviceSigner == nil {
		return nil, errors.New("Ключ устройства недоступен")
	}
	der, err := s.SignDER(message)
	if err != nil {
		return nil, err
	}
	if len(der) == 0 {
		return nil, errors.New("Ключ устройства вернул пустую подпись")
	}
	return managed.SignatureFromDER(der)
}

// RedeemAccess binds a proxy key and returns the data-plane endpoint. It does
// not store the access code. The UI stores the endpoint only after success.
func RedeemAccess(code string, signer DeviceSigner) (string, error) {
	code = strings.TrimSpace(code)
	if !managed.ValidAccessCode(code) {
		return "", errors.New("Вставьте ключ прокси из команды /key")
	}
	if signer == nil {
		return "", errors.New("Ключ устройства недоступен")
	}
	ctx, done := beginOperation(redeemTimeout)
	defer done()
	endpoint, err := managed.Discover(ctx)
	if err != nil {
		return "", errors.New("Не удалось получить адрес шлюза Dagami: " + portable.Redact(err.Error()))
	}
	result, err := managed.RedeemUsing(ctx, endpoint, signerAdapter{signer}, code)
	if err != nil {
		return "", errors.New(portable.Redact(err.Error()))
	}
	if !result.Active {
		return "", errors.New("Шлюз не подтвердил доступ к прокси")
	}
	return endpoint.String(), nil
}

func CheckDagami(endpoint string, signer DeviceSigner) (int, error) {
	return checkDagami(endpoint, signer, false)
}

func CheckDagamiHTTP2(endpoint string, signer DeviceSigner) (int, error) {
	return checkDagami(endpoint, signer, true)
}

func checkDagami(endpoint string, signer DeviceSigner, http2 bool) (int, error) {
	if signer == nil || strings.TrimSpace(endpoint) == "" {
		return 0, errors.New("Сначала добавьте ключ прокси Dagami")
	}
	return check(endpoint, signerAdapter{signer}, http2)
}

func CheckCustom(address string) (int, error) {
	address = strings.TrimSpace(address)
	if address == "" || address == "direct" {
		return 0, errors.New("Введите адрес HTTP, HTTPS, SOCKS4/4a, SOCKS5 или socks5s://-прокси")
	}
	return check(address, nil, false)
}

func CheckDirect() (int, error) { return check("direct", nil, false) }

func check(address string, signer managed.ProofSigner, http2 bool) (int, error) {
	ctx, done := beginOperation(checkTimeout)
	defer done()
	status, err := portable.ProbeOpenAITransport(ctx, address, signer, http2)
	if err != nil {
		return 0, errors.New(portable.Redact(err.Error()))
	}
	return status, nil
}
