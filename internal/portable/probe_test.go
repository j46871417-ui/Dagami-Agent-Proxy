package portable

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

func TestReadProbeStatus(t *testing.T) {
	const earlyHints = "HTTP/1.1 103 Early Hints\r\n\r\n"
	tests := []struct {
		name     string
		response string
		status   int
	}{
		{"final status", "HTTP/1.1 403 Forbidden\r\n\r\n", 403},
		{"after early hints", earlyHints + "HTTP/1.1 204 No Content\r\n\r\n", 204},
		{"missing final status", earlyHints, 0},
		{"total response limit", strings.Repeat(earlyHints, 1600) + "HTTP/1.1 200 OK\r\n\r\n", 0},
	}
	for _, test := range tests {
		t.Run(test.name, func(t *testing.T) {
			status, err := readProbeStatus(strings.NewReader(test.response))
			if status != test.status || (err != nil) != (test.status == 0) {
				t.Fatalf("got status %d, error %v, want status %d", status, err, test.status)
			}
		})
	}
}

func TestProbeReportsFailedStage(t *testing.T) {
	for _, test := range []struct {
		name     string
		response string
		stage    string
	}{
		{"rejected CONNECT", "HTTP/1.1 403 Forbidden\r\n\r\n", "сбой подключения по маршруту"},
		{"closed tunnel", "HTTP/1.1 200 Connection Established\r\n\r\n", "сбой TLS с сервисом"},
	} {
		t.Run(test.name, func(t *testing.T) {
			server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
				conn, _, err := w.(http.Hijacker).Hijack()
				if err != nil {
					t.Error(err)
					return
				}
				defer conn.Close()
				fmt.Fprint(conn, test.response)
			}))
			defer server.Close()
			upstream, err := ParseProxy(server.URL)
			if err != nil {
				t.Fatal(err)
			}
			ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
			defer cancel()
			status, failure := probeHost(ctx, &Bridge{upstream: upstream}, "example.test")
			if status != 0 || failure == nil {
				t.Fatalf("got status %d and error %v, want failure at %q", status, failure, test.stage)
			}
			if failure.stage != test.stage {
				t.Fatalf("got stage %q, want %q", failure.stage, test.stage)
			}
		})
	}
}

func TestCanceledRouteClosesPendingCONNECT(t *testing.T) {
	requested := make(chan struct{}, 1)
	release := make(chan struct{})
	server := httptest.NewServer(http.HandlerFunc(func(_ http.ResponseWriter, _ *http.Request) {
		requested <- struct{}{}
		<-release
	}))
	defer server.Close()
	defer close(release)

	upstream, err := ParseProxy(server.URL)
	if err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	result := make(chan error, 1)
	go func() {
		conn, err := (&Bridge{upstream: upstream}).dial(ctx, "example.test", 443)
		if conn != nil {
			conn.Close()
		}
		result <- err
	}()

	select {
	case <-requested:
	case <-time.After(5 * time.Second):
		t.Fatal("proxy never received CONNECT")
	}
	cancel()
	select {
	case err := <-result:
		if !errors.Is(err, context.Canceled) {
			t.Fatalf("got %v, want context cancellation", err)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("cancellation did not interrupt CONNECT")
	}
}

func TestClientRoutePreservesProxyRejection(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusProxyAuthRequired)
	}))
	defer server.Close()

	route, err := NewClientRoute(server.URL, nil, false, false, nil)
	if err != nil {
		t.Fatal(err)
	}
	defer route.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	err = route.CheckService(ctx, "codex")
	if err == nil || !strings.Contains(err.Error(), "chatgpt.com (HTTP 407)") {
		t.Fatalf("got %v, want per-host proxy rejection", err)
	}
}
