package portable

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestPrivateDagamiHelpersAndParser(t *testing.T) {
	if !IsDirectPrivateDohURL("https://private.dagami.best/dns-query/secret123") {
		t.Fatal("expected direct DoH URL to be accepted")
	}
	if IsDirectPrivateDohURL("http://private.dagami.best/dns-query/secret123") {
		t.Fatal("http scheme must be rejected")
	}
	if !LooksLikePrivateCabinetCode("SUB-12345678-ABCD") {
		t.Fatal("expected cabinet code to be recognized")
	}
	if LooksLikePrivateCabinetCode("DAGAMI1-" + strings.Repeat("A", 43)) {
		t.Fatal("DAGAMI1 code must not be misclassified as private.dagami.best cabinet code")
	}
	if got := MaskPrivateValue("https://private.dagami.best/dns-query/very-secret-token"); strings.Contains(got, "very-secret-token") {
		t.Fatalf("MaskPrivateValue leaked secret token: %s", got)
	}
	if got := MaskPrivateValue("https://private.dagami.best/q/short99"); strings.Contains(got, "short99") {
		t.Fatalf("MaskPrivateValue leaked short path token: %s", got)
	}
	if got := MaskPrivateValue("https://private.dagami.best/dns-query?key=sec123"); strings.Contains(got, "sec123") {
		t.Fatalf("MaskPrivateValue leaked query token: %s", got)
	}
	if got := MaskPrivateValue("https://dns.dagami.ru/dns-query"); got != "https://dns.dagami.ru/dns-query" {
		t.Fatalf("MaskPrivateValue altered public /dns-query path: %s", got)
	}
	if got := ExtractPrivateCsrf(`<form method="post" action="/login"><input type="hidden" name="csrf" value="tok42"></form>`); got != "tok42" {
		t.Fatalf("unexpected csrf: %q", got)
	}
	parsed := ParsePrivateCabinetHTML(`<div class="device"><code>https://private.dagami.best/dns-query/tok99</code> socks5://proxy.example.net:1080</div>`)
	if parsed.DohURL != "https://private.dagami.best/dns-query/tok99" || parsed.ProxyURL != "socks5://proxy.example.net:1080" || parsed.DeviceCount != 1 {
		t.Fatalf("unexpected ParsePrivateCabinetHTML result: %+v", parsed)
	}
	paidTok := strings.Repeat("b", 43)
	paidURL := "https://dgmp_7:" + paidTok + "@private.dagami.best:443"
	if !IsDirectPaidProxyURL(paidURL) || IsDirectPrivateDohURL(paidURL) {
		t.Fatalf("expected paid proxy URL classification for %s", paidURL)
	}
	if masked := MaskPrivateValue(paidURL); strings.Contains(masked, paidTok) || !strings.Contains(masked, "dgmp_7:•••@") {
		t.Fatalf("MaskPrivateValue failed to mask paid proxy password: %s", masked)
	}
	paidHTML := ParsePrivateCabinetHTML(`<div class="device"><code>https://dgmp_7:` + paidTok + `@private.dagami.best:443</code> <code>https://dgmp_7:` + paidTok + `@48.102.164.96:443</code> <code>https://private.dagami.best/dns/` + paidTok + `</code></div>`)
	if paidHTML.ProxyURL != paidURL || paidHTML.FallbackProxyURL != "https://dgmp_7:"+paidTok+"@48.102.164.96:443" || paidHTML.DohURL != "https://private.dagami.best/dns/"+paidTok {
		t.Fatalf("unexpected ParsePrivateCabinetHTML paid result: %+v", paidHTML)
	}
}

func TestPrivateDagamiClientConnectJSON(t *testing.T) {
	paidTok := strings.Repeat("c", 43)
	mux := http.NewServeMux()
	mux.HandleFunc("/api/client/connect", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(map[string]any{
			"ok":                 true,
			"device_count":       2,
			"exit_slot":          "paid_170_83_232_34",
			"doh_url":            "https://private.dagami.best/dns/" + paidTok,
			"proxy_url":          "https://dgmp_9:" + paidTok + "@private.dagami.best:443",
			"fallback_proxy_url": "https://dgmp_9:" + paidTok + "@48.102.164.96:443",
		})
	})
	srv := httptest.NewServer(mux)
	defer srv.Close()

	res := FetchPrivateDagamiCabinet(context.Background(), srv.URL+"/", "PAID-CODE-999")
	if !res.OK || res.ExitSlot != "paid_170_83_232_34" || res.ProxyURL == "" || res.FallbackProxyURL == "" {
		t.Fatalf("unexpected JSON connect result: %+v", res)
	}
}

func TestPrivateDagamiCabinetLoginActivateAddDevice(t *testing.T) {
	mux := http.NewServeMux()
	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte(`<form method="post" action="/login"><input type="hidden" name="csrf" value="c1"></form>`))
	})
	mux.HandleFunc("/login", func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusUnauthorized)
		_, _ = w.Write([]byte(`<p class="error">not activated</p><form method="post" action="/activate"><input type="hidden" name="csrf" value="c2"></form>`))
	})
	mux.HandleFunc("/activate", func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte(`<form method="post" action="/devices/add"><input type="hidden" name="csrf" value="c3"><button>Добавить устройство</button></form>`))
	})
	mux.HandleFunc("/devices/add", func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte(`<div class="device"><code>https://private.dagami.best/dns-query/devtok</code> https://user:pass@proxy.example.org:8443</div>`))
	})
	srv := httptest.NewServer(mux)
	defer srv.Close()

	res := FetchPrivateDagamiCabinet(context.Background(), srv.URL+"/", "TEST-CODE-123")
	if !res.OK {
		t.Fatalf("expected OK result, got %+v", res)
	}
	if res.DohURL != "https://private.dagami.best/dns-query/devtok" {
		t.Fatalf("unexpected DohURL: %s", res.DohURL)
	}
	if res.ProxyURL != "https://user:pass@proxy.example.org:8443" {
		t.Fatalf("unexpected ProxyURL: %s", res.ProxyURL)
	}

	dir := t.TempDir()
	c, err := NewController(dir, false)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	if _, err := c.connectPrivateDagamiAt(context.Background(), srv.URL+"/", "TEST-CODE-123"); err != nil {
		t.Fatalf("connectPrivateDagamiAt failed: %v", err)
	}
	loaded, err := c.LoadPrivateDagami()
	if err != nil || loaded == nil || loaded.DohURL != res.DohURL || loaded.CabinetCode != "TEST-CODE-123" {
		t.Fatalf("unexpected loaded config: %+v err=%v", loaded, err)
	}
	if err := c.ClearPrivateDagami(); err != nil {
		t.Fatal(err)
	}
	if cleared, err := c.LoadPrivateDagami(); err != nil || cleared != nil {
		t.Fatalf("expected cleared config, got %+v err=%v", cleared, err)
	}
}

func TestExtensionExtractAndPerBrowserLifecycle(t *testing.T) {
	srcDir := t.TempDir()
	for _, name := range BrowserExtensionFiles {
		if err := os.WriteFile(filepath.Join(srcDir, name), []byte("ok-"+name), 0644); err != nil {
			t.Fatal(err)
		}
	}
	if err := os.WriteFile(filepath.Join(srcDir, "config.js"), []byte("globalThis.dagamiConfig = { port: 53200, pac: '127.0.0.1:53200' };"), 0644); err != nil {
		t.Fatal(err)
	}
	crxSrc := filepath.Join(t.TempDir(), BrowserExtensionCrxName)
	if err := os.WriteFile(crxSrc, []byte("Cr24mock"), 0644); err != nil {
		t.Fatal(err)
	}

	destDir := filepath.Join(t.TempDir(), "extension")
	crxDest := filepath.Join(t.TempDir(), BrowserExtensionCrxName)
	if err := ExtractExtensionFiles(srcDir, crxSrc, destDir, crxDest, 53219); err != nil {
		t.Fatalf("ExtractExtensionFiles failed: %v", err)
	}
	cfgBytes, err := os.ReadFile(filepath.Join(destDir, "config.js"))
	if err != nil || !strings.Contains(string(cfgBytes), "53219") {
		t.Fatalf("config.js missing custom port: %q err=%v", string(cfgBytes), err)
	}
	if _, err := os.Stat(crxDest); err != nil {
		t.Fatalf("expected crx at %s: %v", crxDest, err)
	}

	// Verify per-browser external extension JSON lifecycle
	extDir := filepath.Join(t.TempDir(), "External Extensions")
	if err := os.MkdirAll(extDir, 0755); err != nil {
		t.Fatal(err)
	}
	target := BrowserExtTarget{
		ID:             "chrome",
		Name:           "Google Chrome",
		ExtensionsPage: "chrome://extensions/",
		ExternalExtDir: extDir,
		SupportsAuto:   true,
	}
	raw, _ := json.Marshal(map[string]string{"external_crx": crxDest, "external_version": "0.5.6"})
	if err := os.WriteFile(filepath.Join(extDir, BrowserExtensionID+".json"), raw, 0644); err != nil {
		t.Fatal(err)
	}
	if v := readExternalExtVersion(extDir); v != "0.5.6" {
		t.Fatalf("expected 0.5.6, got %q", v)
	}
	target.InstalledVersion = "0.5.6"
	target.updateStatus()
	if !target.NeedsUpdate {
		t.Fatal("expected NeedsUpdate=true for 0.5.6 vs 0.5.7")
	}
	if _, err := UninstallExtensionForBrowser(target); err != nil {
		t.Fatal(err)
	}
	if v := readExternalExtVersion(extDir); v != "" {
		t.Fatalf("expected empty version after uninstall, got %q", v)
	}
}
