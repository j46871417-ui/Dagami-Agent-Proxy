package portable

import (
	"bufio"
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"net/http"
	"sync"
	"time"

	"dagami.local/agentproxy/internal/managed"
)

func probeHosts(service string) []string {
	switch service {
	case "", "antigravity":
		return []string{"accounts.google.com", "oauth2.googleapis.com", "cloudcode-pa.googleapis.com"}
	case "gemini":
		return []string{"gemini.google.com", "accounts.google.com"}
	case "cursor":
		return []string{"cursor.com", "api2.cursor.sh"}
	case "codex":
		return []string{"chatgpt.com", "api.openai.com"}
	case "claude":
		return []string{"claude.ai", "api.anthropic.com"}
	default:
		return nil
	}
}

type ProbeResult struct {
	Host   string
	Status int
	MS     int64
	Error  string
}

func (c *Controller) Probe(parent context.Context, service string) ([]ProbeResult, error) {
	if c.preview {
		return nil, errors.New("проверка маршрута отключена в превью")
	}
	hosts := probeHosts(service)
	if len(hosts) == 0 {
		return nil, errors.New("выберите сервис для проверки")
	}
	bridge, e := c.activeRoute()
	if e != nil {
		return nil, e
	}
	results := probeRoute(parent, bridge, hosts)
	c.mu.Lock()
	c.eventLocked("Проверен TLS/HTTP маршрута. Ответ модели и права аккаунта не проверялись.")
	c.mu.Unlock()
	return results, nil
}

func probeRoute(parent context.Context, bridge *Bridge, hosts []string) []ProbeResult {
	if bridge.h2 != nil {
		defer bridge.h2.CloseIdleConnections()
	}
	results := make([]ProbeResult, len(hosts))
	var wg sync.WaitGroup
	for i, host := range hosts {
		wg.Add(1)
		go func(i int, host string) {
			defer wg.Done()
			ctx, cancel := context.WithTimeout(parent, 8*time.Second)
			defer cancel()
			start := time.Now()
			status, failure := probeHost(ctx, bridge, host)
			r := ProbeResult{Host: host, MS: time.Since(start).Milliseconds()}
			if failure != nil {
				r.Error = failure.stage
			} else {
				r.Status = status
			}
			results[i] = r
		}(i, host)
	}
	wg.Wait()
	return results
}

type probeError struct {
	stage string
	cause error
}

func (e *probeError) Error() string { return e.cause.Error() }
func (e *probeError) Unwrap() error { return e.cause }

func probeHost(ctx context.Context, bridge *Bridge, host string) (int, *probeError) {
	conn, err := bridge.dial(ctx, host, 443)
	if err != nil {
		return 0, &probeError{"сбой подключения по маршруту", err}
	}
	defer conn.Close()
	if deadline, ok := ctx.Deadline(); ok {
		conn.SetDeadline(deadline)
	}
	stop := context.AfterFunc(ctx, func() { conn.Close() })
	defer stop()

	tlsConn := tls.Client(conn, &tls.Config{ServerName: host, MinVersion: tls.VersionTLS12})
	if err = tlsConn.HandshakeContext(ctx); err != nil {
		return 0, &probeError{"сбой TLS с сервисом", err}
	}
	if _, err = fmt.Fprintf(tlsConn, "HEAD / HTTP/1.1\r\nHost: %s\r\nConnection: close\r\n\r\n", host); err != nil {
		return 0, &probeError{"сбой HTTP с сервисом", err}
	}
	status, err := readProbeStatus(tlsConn)
	if err != nil {
		return 0, &probeError{"сбой HTTP с сервисом", err}
	}
	return status, nil
}

func readProbeStatus(conn io.Reader) (int, error) {
	reader := bufio.NewReader(io.LimitReader(conn, 32<<10))
	request := &http.Request{Method: http.MethodHead}
	for {
		response, err := http.ReadResponse(reader, request)
		if err != nil {
			return 0, err
		}
		response.Body.Close()
		// 101 ends HTTP/1.1; other 1xx responses precede the final status.
		if response.StatusCode == http.StatusSwitchingProtocols || response.StatusCode >= 200 {
			return response.StatusCode, nil
		}
	}
}

// ProbeOpenAITransport sends one unauthenticated HEAD request, with the same
// TLS and CONNECT handling used by the desktop. An HTTP status proves only
// that the target answered over this route.
func ProbeOpenAITransport(ctx context.Context, address string, signer managed.ProofSigner, http2 bool) (int, error) {
	route, err := NewClientRoute(address, signer, false, signer != nil && http2, nil)
	if err != nil {
		return 0, err
	}
	defer route.Close()
	status, failure := probeHost(ctx, route.bridge, "api.openai.com")
	if failure != nil {
		return 0, failure
	}
	return status, nil
}
