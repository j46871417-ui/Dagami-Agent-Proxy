package managed

import (
	"bytes"
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"runtime"
	"sync"
	"testing"
	"time"
)

func TestGatewayControlUnaffectedWhenTunnelSlotsFull(t *testing.T) {
	state := filepath.Join(t.TempDir(), "devices.json")
	var gw *Gateway
	server := httptest.NewUnstartedServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		gw.Public(w, r)
	}))
	endpoint, err := Endpoint("https://" + server.Listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	gw, err = OpenGateway(state, endpoint.String(), "127.0.0.1:1", encoding.EncodeToString(make([]byte, 32)))
	if err != nil {
		t.Fatal(err)
	}
	server.StartTLS()
	defer server.Close()
	defer gw.CloseTunnels()

	// Exhaust all tunnel slots.
	for i := 0; i < cap(gw.slots); i++ {
		gw.slots <- struct{}{}
	}
	defer func() {
		for i := 0; i < cap(gw.slots); i++ {
			<-gw.slots
		}
	}()

	resp, err := server.Client().Get(endpoint.String() + "/v1/config")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("expected /v1/config 200 when tunnel slots full, got %d", resp.StatusCode)
	}
	var cfg gatewayConfig
	if err := json.NewDecoder(resp.Body).Decode(&cfg); err != nil || cfg.Endpoint != endpoint.String() {
		t.Fatalf("unexpected config: %+v err=%v", cfg, err)
	}
}

func TestBufferedConnCloseWriteNonTCP(t *testing.T) {
	a, b := net.Pipe()
	defer a.Close()
	defer b.Close()
	bc := &bufferedConn{Conn: a, reader: bytes.NewReader(nil)}
	if err := bc.CloseWrite(); err != nil {
		t.Fatalf("CloseWrite on non-TCPConn failed: %v", err)
	}
}

func TestTrafficMeterConcurrentFlush(t *testing.T) {
	file := filepath.Join(t.TempDir(), "traffic.json")
	m, err := openTraffic(file)
	if err != nil {
		t.Fatal(err)
	}
	var wg sync.WaitGroup
	for i := 0; i < 8; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for j := 0; j < 20; j++ {
				m.upload.Add(10)
				m.download.Add(20)
				_ = m.snapshot()
				if err := m.flush(); err != nil {
					t.Errorf("flush failed: %v", err)
				}
			}
		}()
	}
	wg.Wait()
	if err := m.flush(); err != nil {
		t.Fatal(err)
	}
	reloaded, err := openTraffic(file)
	if err != nil {
		t.Fatal(err)
	}
	snap := reloaded.snapshot()
	if snap.UploadBytes != 8*20*10 || snap.DownloadBytes != 8*20*20 {
		t.Fatalf("unexpected totals: %+v", snap)
	}
}

func TestGatewayGoroutineSanity(t *testing.T) {
	base := runtime.NumGoroutine()
	state := filepath.Join(t.TempDir(), "devices.json")
	gw, err := OpenGateway(state, "https://gateway.test", "127.0.0.1:1", encoding.EncodeToString(make([]byte, 32)))
	if err != nil {
		t.Fatal(err)
	}
	gw.CloseTunnels()
	if err := gw.FlushTraffic(); err != nil {
		t.Fatal(err)
	}
	deadline := time.Now().Add(time.Second)
	for time.Now().Before(deadline) {
		if runtime.NumGoroutine() <= base+2 {
			return
		}
		time.Sleep(15 * time.Millisecond)
	}
	t.Fatalf("goroutine count grew: before=%d after=%d", base, runtime.NumGoroutine())
}
