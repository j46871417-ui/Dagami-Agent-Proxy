package managed

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strings"
	"time"
)

const BotChat = "https://t.me/bright26bot"
const BotURL = BotChat + "?start=dagami_"
const BotKeyURL = BotChat + "?start=dagamikey"
const Bootstrap = "https://test-dns.dagami.ru:9443"
const bootstrapAuthority = "test-dns.dagami.ru:9443"
const Control = "https://dns.dagami.ru"
const controlMirror = "https://dagami.ru"
const controlAttemptTimeout = 5 * time.Second

var controlOrigins = []string{Control, controlMirror, Bootstrap}

func ValidAccessCode(code string) bool {
	raw, ok := strings.CutPrefix(code, AccessPrefix)
	if !ok || len(raw) != 43 {
		return false
	}
	value, err := encoding.DecodeString(raw)
	return err == nil && len(value) == 32 && encoding.EncodeToString(value) == raw
}

var activationClient = &http.Client{
	Timeout:       10 * time.Second,
	Transport:     &http.Transport{DisableKeepAlives: true, DialTLSContext: DialGatewayTLS},
	CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
}

func Discover(ctx context.Context) (*url.URL, error) {
	endpoint, _, err := discoverControl(ctx, activationClient, controlOrigins)
	return endpoint, err
}

func discoverControl(ctx context.Context, client *http.Client, origins []string) (*url.URL, int, error) {
	var last error
	var legacy bool
	for i, origin := range origins {
		attempt, cancel := context.WithTimeout(ctx, controlAttemptTimeout)
		endpoint, err := discoverAt(attempt, client, origin)
		cancel()
		if err == nil {
			return endpoint, i, nil
		}
		if ctx.Err() != nil {
			return nil, 0, ctx.Err()
		}
		var status activationHTTPError
		if i == 0 && errors.As(err, &status) && status.code == http.StatusNotFound {
			legacy = true
		}
		last = err
	}
	if legacy {
		endpoint, err := Endpoint(Bootstrap)
		return endpoint, 0, err
	}
	return nil, 0, fmt.Errorf("адрес шлюза Dagami недоступен: %w", last)
}

func discoverAt(ctx context.Context, client *http.Client, origin string) (*url.URL, error) {
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, origin+"/v1/config", nil)
	if err != nil {
		return nil, err
	}
	response, err := client.Do(request)
	if err != nil {
		return nil, err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		return nil, activationHTTPError{response.StatusCode, fmt.Sprintf("шлюз Dagami вернул HTTP %d", response.StatusCode)}
	}
	var config gatewayConfig
	if err = json.NewDecoder(io.LimitReader(response.Body, 1024)).Decode(&config); err != nil {
		return nil, err
	}
	return Endpoint(config.Endpoint)
}

func Redeem(ctx context.Context, endpoint *url.URL, key *ecdsa.PrivateKey, code string) (PairStatus, error) {
	if !ValidAccessCode(code) {
		return PairStatus{}, fmt.Errorf("вставьте полный ключ из команды /key")
	}
	body, err := json.Marshal(map[string]string{"code": code})
	if err != nil {
		return PairStatus{}, err
	}
	return sendActivation(ctx, activationClient, endpoint, key, http.MethodPost, "/v1/redeem", body)
}

func Activation(ctx context.Context, endpoint *url.URL, key *ecdsa.PrivateKey, start bool) (PairStatus, error) {
	return activation(ctx, activationClient, endpoint, key, start)
}

func activation(ctx context.Context, client *http.Client, endpoint *url.URL, key *ecdsa.PrivateKey, start bool) (PairStatus, error) {
	method, path := http.MethodGet, "/v1/status"
	if start {
		method, path = http.MethodPost, "/v1/pair"
	}
	result, err := sendActivation(ctx, client, endpoint, key, method, path, nil)
	if err == nil && start && !result.Active {
		code, decodeErr := encoding.DecodeString(result.Code)
		if decodeErr != nil || len(code) != 32 || encoding.EncodeToString(code) != result.Code {
			return PairStatus{}, fmt.Errorf("шлюз вернул неверный код привязки")
		}
	}
	return result, err
}

func sendActivation(ctx context.Context, client *http.Client, endpoint *url.URL, key *ecdsa.PrivateKey, method, path string, body []byte) (PairStatus, error) {
	return sendActivationUsing(ctx, client, endpoint, softwareSigner{key}, method, path, body)
}

func sendActivationUsing(ctx context.Context, client *http.Client, endpoint *url.URL, signer ProofSigner, method, path string, body []byte) (PairStatus, error) {
	if endpoint.Host != bootstrapAuthority {
		return sendActivationAt(ctx, client, endpoint, endpoint.String(), signer, method, path, body)
	}
	return sendActivationOver(ctx, client, endpoint, controlOrigins, signer, method, path, body)
}

func sendActivationOver(ctx context.Context, client *http.Client, endpoint *url.URL, origins []string, signer ProofSigner, method, path string, body []byte) (PairStatus, error) {
	var last error
	checkDelivery := false
	for _, origin := range origins {
		if checkDelivery {
			attempt, cancel := context.WithTimeout(ctx, controlAttemptTimeout)
			status, err := sendActivationAt(attempt, client, endpoint, origin, signer, http.MethodGet, "/v1/status", nil)
			cancel()
			if err != nil {
				if ctx.Err() != nil {
					return PairStatus{}, ctx.Err()
				}
				continue
			}
			if path == "/v1/pair" && status.Active {
				return status, nil
			}
			// Redeem always validates the supplied code, even on an active device.
		}
		attempt, cancel := context.WithTimeout(ctx, controlAttemptTimeout)
		result, err := sendActivationAt(attempt, client, endpoint, origin, signer, method, path, body)
		cancel()
		if err == nil {
			return result, nil
		}
		if ctx.Err() != nil {
			return PairStatus{}, ctx.Err()
		}
		var status activationHTTPError
		if errors.As(err, &status) {
			if status.code != http.StatusNotFound && status.code != http.StatusRequestTimeout && status.code < 500 {
				return PairStatus{}, err
			}
			checkDelivery = method == http.MethodPost && status.code != http.StatusNotFound
		} else {
			var transport *url.Error
			var response activationResponseError
			if !errors.As(err, &transport) && !errors.As(err, &response) {
				return PairStatus{}, err
			}
			checkDelivery = method == http.MethodPost
		}
		last = err
	}
	return PairStatus{}, last
}

type activationHTTPError struct {
	code    int
	message string
}

func (e activationHTTPError) Error() string { return e.message }

type activationResponseError struct{ error }

func sendActivationAt(ctx context.Context, client *http.Client, endpoint *url.URL, origin string, signer ProofSigner, method, path string, body []byte) (PairStatus, error) {
	proof, err := SignUsing(signer, endpoint.Host, method, path)
	if err != nil {
		return PairStatus{}, err
	}
	request, err := http.NewRequestWithContext(ctx, method, origin+path, bytes.NewReader(body))
	if err != nil {
		return PairStatus{}, err
	}
	request.Header.Set("Authorization", proof)
	if body != nil {
		request.Header.Set("Content-Type", "application/json")
	}
	response, err := client.Do(request)
	if err != nil {
		return PairStatus{}, err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		if path == "/v1/redeem" {
			switch response.StatusCode {
			case http.StatusGone:
				return PairStatus{}, activationHTTPError{response.StatusCode, "ключ не найден или отозван. Проверьте действующий ключ через /key"}
			case http.StatusUnauthorized:
				return PairStatus{}, activationHTTPError{response.StatusCode, "шлюз не принял подпись устройства. Проверьте автоматическую синхронизацию времени и попробуйте снова"}
			case http.StatusConflict:
				return PairStatus{}, activationHTTPError{response.StatusCode, "достигнут лимит устройств. Отзовите старые устройства в Telegram"}
			}
		}
		return PairStatus{}, activationHTTPError{response.StatusCode, fmt.Sprintf("шлюз Dagami вернул HTTP %d", response.StatusCode)}
	}
	var result struct {
		Active *bool  `json:"active"`
		Code   string `json:"code"`
	}
	if err = json.NewDecoder(io.LimitReader(response.Body, 1024)).Decode(&result); err != nil {
		return PairStatus{}, activationResponseError{err}
	}
	if result.Active == nil {
		return PairStatus{}, activationResponseError{errors.New("шлюз не вернул статус устройства")}
	}
	return PairStatus{Active: *result.Active, Code: result.Code}, nil
}

// RedeemUsing supports a non-exportable platform device key. The access code
// authorizes the proxy, not use of the application.
func RedeemUsing(ctx context.Context, endpoint *url.URL, signer ProofSigner, code string) (PairStatus, error) {
	if !ValidAccessCode(code) {
		return PairStatus{}, fmt.Errorf("invalid proxy access code")
	}
	body, err := json.Marshal(map[string]string{"code": code})
	if err != nil {
		return PairStatus{}, err
	}
	return sendActivationUsing(ctx, activationClient, endpoint, signer, http.MethodPost, "/v1/redeem", body)
}
