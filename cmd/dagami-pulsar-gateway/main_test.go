package main

import (
	"bufio"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"encoding/pem"
	"fmt"
	"io"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func writeSelfSignedCert(t *testing.T, dir, host string) (string, string) {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	tmpl := &x509.Certificate{
		SerialNumber: big.NewInt(1),
		Subject:      pkix.Name{CommonName: host},
		NotBefore:    time.Now().Add(-time.Hour),
		NotAfter:     time.Now().Add(24 * time.Hour),
		KeyUsage:     x509.KeyUsageDigitalSignature | x509.KeyUsageKeyEncipherment,
		ExtKeyUsage:  []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth},
	}
	if ip := net.ParseIP(host); ip != nil {
		tmpl.IPAddresses = []net.IP{ip}
	} else {
		tmpl.DNSNames = []string{host}
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, tmpl, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	certPath := filepath.Join(dir, host+".crt")
	keyPath := filepath.Join(dir, host+".key")
	certPEM := pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der})
	keyDER, _ := x509.MarshalECPrivateKey(key)
	keyPEM := pem.EncodeToMemory(&pem.Block{Type: "EC PRIVATE KEY", Bytes: keyDER})
	if err := os.WriteFile(certPath, certPEM, 0600); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(keyPath, keyPEM, 0600); err != nil {
		t.Fatal(err)
	}
	return certPath, keyPath
}

func startMockUpstreamProxy(t *testing.T, tag string, hitCount *atomic.Int32) *httptest.Server {
	t.Helper()
	return httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodConnect {
			w.WriteHeader(http.StatusMethodNotAllowed)
			return
		}
		if hitCount != nil {
			hitCount.Add(1)
		}
		c, brw, err := w.(http.Hijacker).Hijack()
		if err != nil {
			return
		}
		defer c.Close()
		_, _ = brw.WriteString("HTTP/1.1 200 Connection Established\r\n\r\n")
		_ = brw.Flush()
		buf := make([]byte, 64)
		n, err := brw.Read(buf)
		if err == nil && n > 0 {
			_, _ = c.Write([]byte(tag + ":" + string(buf[:n])))
		}
	}))
}

func TestPulsarGatewayStickyExitsFailoverWebPassthroughAndRevocation(t *testing.T) {
	dir := t.TempDir()
	certFile, keyFile := writeSelfSignedCert(t, dir, "private.dagami.best")
	rel, err := newCertReloader(certFile, keyFile)
	if err != nil {
		t.Fatal(err)
	}

	var hits1, hits2 atomic.Int32
	up1 := startMockUpstreamProxy(t, "exit1", &hits1)
	defer up1.Close()
	up2 := startMockUpstreamProxy(t, "exit2", &hits2)
	defer up2.Close()

	// Mock local Nginx TLS server for web/DoH requests
	webTLS := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("X-Web-Passthrough", "ok")
		_, _ = io.WriteString(w, "cabinet:"+r.URL.Path)
	}))
	defer webTLS.Close()
	webDirectAddr := webTLS.Listener.Addr().String()

	proxiesPath := filepath.Join(dir, "us-proxies.json")
	healthPath := filepath.Join(dir, "health.json")
	grantsPath := filepath.Join(dir, "grants.json")
	statsPath := filepath.Join(dir, "stats.json")

	writeJSONFile := func(p string, v any) {
		t.Helper()
		raw, err := json.Marshal(v)
		if err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, raw, 0600); err != nil {
			t.Fatal(err)
		}
	}

	writeJSONFile(proxiesPath, proxyPoolFile{
		MaxClientsPerExit: 5,
		MaxConnsPerExit:   20,
		MaxConnsPerClient: 10,
		Proxies: []proxyEntryRaw{
			{Name: "paid_us_1", Proxy: up1.URL},
			{Name: "paid_us_2", Proxy: up2.URL},
		},
	})
	writeJSONFile(healthPath, map[string]any{
		"proxies": map[string]any{
			"paid_us_1": map[string]any{"ok": true},
			"paid_us_2": map[string]any{"ok": true},
		},
	})

	tok1 := "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" // 43 chars
	tok2 := "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB" // 43 chars
	sum1 := sha256.Sum256([]byte(tok1))
	sum2 := sha256.Sum256([]byte(tok2))
	h1 := hex.EncodeToString(sum1[:])
	h2 := hex.EncodeToString(sum2[:])

	writeJSONFile(grantsPath, grantSnapshot{
		Version: 1,
		Accounts: map[string]grantAccount{
			"10": {Expires: time.Now().Add(time.Hour).Unix(), Location: "auto", AssignedExit: "paid_us_1"},
			"20": {Expires: time.Now().Add(time.Hour).Unix(), Location: "us", AssignedExit: "paid_us_2"},
		},
		Devices: map[string]grantDevice{
			h1: {Account: 10, ID: "dev1", Location: "auto"},
			h2: {Account: 20, ID: "dev2", Location: "us"},
		},
	})

	gw, err := newPulsarGateway("", webDirectAddr, grantsPath, proxiesPath, healthPath, statsPath, rel, nil)
	if err != nil {
		t.Fatal(err)
	}
	defer gw.CloseAll()

	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	go func() {
		for {
			c, err := ln.Accept()
			if err != nil {
				return
			}
			go gw.ServeConn(c, true)
		}
	}()

	dialTLS := func(withProxyHeader bool) *tls.Conn {
		t.Helper()
		raw, err := net.DialTimeout("tcp", ln.Addr().String(), 2*time.Second)
		if err != nil {
			t.Fatal(err)
		}
		if withProxyHeader {
			_, _ = io.WriteString(raw, "PROXY TCP4 93.184.216.34 195.209.211.194 55111 443\r\n")
		}
		tc := tls.Client(raw, &tls.Config{ServerName: "private.dagami.best", InsecureSkipVerify: true})
		if err := tc.Handshake(); err != nil {
			raw.Close()
			t.Fatal(err)
		}
		return tc
	}

	// 1. Ordinary GET must pass transparently to Nginx web backend.
	{
		tc := dialTLS(true)
		_, _ = io.WriteString(tc, "GET /setup HTTP/1.1\r\nHost: private.dagami.best\r\nConnection: close\r\n\r\n")
		resp, err := http.ReadResponse(bufio.NewReader(tc), nil)
		if err != nil {
			tc.Close()
			t.Fatal(err)
		}
		body, _ := io.ReadAll(resp.Body)
		resp.Body.Close()
		tc.Close()
		if resp.StatusCode != 200 || string(body) != "cabinet:/setup" {
			t.Fatalf("unexpected web passthrough: %d %q", resp.StatusCode, string(body))
		}
	}

	doConnect := func(creds, target string, wantStatus int) string {
		t.Helper()
		tc := dialTLS(true)
		defer tc.Close()
		_ = tc.SetDeadline(time.Now().Add(4 * time.Second))
		auth := ""
		if creds != "" {
			auth = "Proxy-Authorization: Basic " + base64.StdEncoding.EncodeToString([]byte(creds)) + "\r\n"
		}
		_, _ = fmt.Fprintf(tc, "CONNECT %s HTTP/1.1\r\nHost: %s\r\n%s\r\n", target, target, auth)
		br := bufio.NewReader(tc)
		resp, err := http.ReadResponse(br, &http.Request{Method: http.MethodConnect})
		if err != nil {
			t.Fatal(err)
		}
		if resp.StatusCode != wantStatus {
			t.Fatalf("CONNECT %s status=%d want=%d", target, resp.StatusCode, wantStatus)
		}
		if wantStatus != 200 {
			return ""
		}
		_, _ = io.WriteString(tc, "ping")
		out := make([]byte, 32)
		n, err := br.Read(out)
		if err != nil {
			t.Fatal(err)
		}
		return string(out[:n])
	}

	// 2. Unauthenticated, wrong account, and SSRF checks.
	doConnect("", "api.openai.com:443", 407)
	doConnect("dgmp_99:"+tok1, "api.openai.com:443", 407)
	doConnect("dgmp_10:"+tok1, "127.0.0.1:443", 403)
	doConnect("dgmp_10:"+tok1, "api.openai.com:25", 403)

	// 3. Subscriber 10 pinned to paid_us_1; Subscriber 20 pinned to paid_us_2.
	if got := doConnect("dgmp_10:"+tok1, "cloudcode-pa.googleapis.com:443", 200); got != "exit1:ping" {
		t.Fatalf("sub 10 got %q, want exit1:ping", got)
	}
	if got := doConnect("dgmp_20:"+tok2, "api.openai.com:443", 200); got != "exit2:ping" {
		t.Fatalf("sub 20 got %q, want exit2:ping", got)
	}

	// 4. Failover: close up1 and verify Subscriber 10 seamlessly fails over to exit2.
	up1.Close()
	if got := doConnect("dgmp_10:"+tok1, "oauth2.googleapis.com:443", 200); got != "exit2:ping" {
		t.Fatalf("sub 10 failover got %q, want exit2:ping", got)
	}

	// 5. Revoke Subscriber 20 and ensure subsequent CONNECT returns 407.
	time.Sleep(15 * time.Millisecond)
	writeJSONFile(grantsPath, grantSnapshot{
		Version: 1,
		Accounts: map[string]grantAccount{
			"10": {Expires: time.Now().Add(time.Hour).Unix(), Location: "auto", AssignedExit: "paid_us_1"},
		},
		Devices: map[string]grantDevice{
			h1: {Account: 10, ID: "dev1", Location: "auto"},
		},
	})
	_ = os.Chtimes(grantsPath, time.Now().Add(2*time.Second), time.Now().Add(2*time.Second))
	doConnect("dgmp_20:"+tok2, "api.openai.com:443", 407)

	gw.writeStats()
	rawStats, err := os.ReadFile(statsPath)
	if err != nil || strings.Contains(string(rawStats), tok1) {
		t.Fatalf("stats missing or leaked token: %v", err)
	}
}
