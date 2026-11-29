package portable

import (
	"context"
	"errors"
	"fmt"
	"net"
	"strconv"
	"strings"
	"time"

	"dagami.local/agentproxy/internal/managed"
)

// ClientRoute reuses the desktop transport without opening a listening socket.
type ClientRoute struct {
	bridge *Bridge
}

func NewClientRoute(address string, signer managed.ProofSigner, paid, http2 bool, dialer *net.Dialer) (*ClientRoute, error) {
	bridge := &Bridge{dialer: dialer}
	if signer == nil {
		if paid || http2 {
			return nil, errors.New("для шлюза Dagami нужна привязка устройства")
		}
		upstream, err := ParseProxy(address)
		if err != nil {
			return nil, err
		}
		bridge.upstream = upstream
		return &ClientRoute{bridge}, nil
	}
	endpoint, err := managed.Endpoint(address)
	if err != nil {
		return nil, err
	}
	sign := managed.SignUsing
	if paid {
		sign = managed.SignPaidUsing
	}
	bridge.upstream = endpoint
	bridge.proof = func(target string) (string, error) {
		return sign(signer, endpoint.Host, "CONNECT", target)
	}
	if http2 {
		bridge.h2 = newGatewayHTTP2Transport()
		bridge.h2.DialTLSContext = func(ctx context.Context, network, address string) (net.Conn, error) {
			return managed.DialGatewayUsing(ctx, network, address, "h2", dialer)
		}
	}
	return &ClientRoute{bridge}, nil
}

func (r *ClientRoute) Close() {
	if r.bridge.h2 != nil {
		r.bridge.h2.CloseIdleConnections()
	}
}

func (r *ClientRoute) DialContext(ctx context.Context, network, target string) (net.Conn, error) {
	if network != "tcp" && network != "tcp4" && network != "tcp6" {
		return nil, errors.New("поддерживается только TCP")
	}
	host, portText, err := net.SplitHostPort(target)
	if err != nil {
		return nil, err
	}
	port, err := strconv.Atoi(portText)
	if err != nil || port < 1 || port > 65535 || host == "" || strings.ContainsAny(host, " \t\r\n\x00/\\") {
		return nil, errors.New("некорректный адрес назначения")
	}
	return r.bridge.dial(ctx, host, port)
}

// CheckService verifies TLS and HTTP to the same service hosts as the desktop.
func (r *ClientRoute) CheckService(ctx context.Context, service string) error {
	return r.checkService(ctx, service, true)
}

// CheckServiceReachability confirms TLS and an HTTP response. A public
// proxy can carry a request even when the service responds with an error.
func (r *ClientRoute) CheckServiceReachability(ctx context.Context, service string) error {
	return r.checkService(ctx, service, false)
}

func (r *ClientRoute) checkService(ctx context.Context, service string, requireServiceStatus bool) error {
	hosts := probeHosts(service)
	if len(hosts) == 0 {
		return errors.New("выберите сервис для проверки")
	}
	for _, host := range hosts {
		timeout := 5 * time.Second
		if r.bridge.proof != nil {
			timeout = 7 * time.Second
		}
		attempt, cancel := context.WithTimeout(ctx, timeout)
		status, err := probeHost(attempt, r.bridge, host)
		cancel()
		var proxyStatus connectStatus
		switch {
		case errors.As(err, &proxyStatus):
			if proxyStatus == 407 && r.bridge.proof != nil {
				return errors.New("шлюз отклонил привязку устройства (HTTP 407). Добавьте действующий ключ Dagami заново")
			}
			return fmt.Errorf("прокси отклонил соединение с %s (HTTP %d)", host, proxyStatus)
		case err != nil:
			return fmt.Errorf("не удалось проверить HTTPS для %s", host)
		case requireServiceStatus && (status == 403 || status == 451 || status >= 500):
			return fmt.Errorf("сервис %s ответил HTTP %d", host, status)
		}
	}
	return nil
}
