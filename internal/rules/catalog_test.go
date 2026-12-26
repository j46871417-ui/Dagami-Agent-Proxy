package rules

import (
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

func repoRoot(t *testing.T) string {
	t.Helper()
	return filepath.Clean(filepath.Join("..", ".."))
}

func TestLoadAndValidateRepoCatalog(t *testing.T) {
	cat, err := Load(filepath.Join(repoRoot(t), "rules", "catalog.json"))
	if err != nil {
		t.Fatalf("Load catalog.json failed: %v", err)
	}
	if cat.SchemaVersion != SchemaVersion {
		t.Fatalf("unexpected schema_version %d", cat.SchemaVersion)
	}
	if len(cat.Services) == 0 || len(cat.Apps) == 0 || len(cat.Browsers) == 0 {
		t.Fatalf("catalog sections must be non-empty: services=%d apps=%d browsers=%d",
			len(cat.Services), len(cat.Apps), len(cat.Browsers))
	}

	// Ensure non-AI preset services stay isolated from smart-dns, dpi, and probes.
	for _, svc := range cat.Services {
		if svc.Category != "non-ai-preset" {
			continue
		}
		if len(svc.Probes) > 0 {
			t.Fatalf("non-ai-preset service %q must not define probes", svc.ID)
		}
		if slices.Contains(svc.Presets, "development") {
			t.Fatalf("non-ai-preset service %q must not belong to development preset", svc.ID)
		}
		for _, d := range svc.Domains {
			for _, scope := range d.Scopes {
				if scope == "smart-dns" || scope == "smart-dns-only" || scope == "dpi" {
					t.Fatalf("non-ai-preset domain %q leaked into scope %q", d.Domain, scope)
				}
			}
		}
	}
}

func TestPACParityWithAssetsList(t *testing.T) {
	root := repoRoot(t)
	cat, err := Load(filepath.Join(root, "rules", "catalog.json"))
	if err != nil {
		t.Fatalf("Load catalog.json failed: %v", err)
	}
	raw, err := os.ReadFile(filepath.Join(root, "assets", "dagami-proxy-domains.txt"))
	if err != nil {
		t.Fatalf("read dagami-proxy-domains.txt: %v", err)
	}
	lines := strings.Split(strings.ReplaceAll(string(raw), "\r\n", "\n"), "\n")
	parity := cat.ValidatePACParity(lines)
	if !parity.Exact() {
		t.Fatalf("PAC parity mismatch: only_in_catalog=%v only_in_pac=%v", parity.OnlyInCatalog, parity.OnlyInPAC)
	}
}

func TestDeterministicExports(t *testing.T) {
	cat, err := Load(filepath.Join(repoRoot(t), "rules", "catalog.json"))
	if err != nil {
		t.Fatalf("Load catalog.json failed: %v", err)
	}
	pac1 := cat.ExportPACDomains()
	pac2 := cat.ExportPACDomains()
	if !slices.Equal(pac1, pac2) || !slices.IsSorted(pac1) {
		t.Fatal("ExportPACDomains is not deterministically sorted")
	}

	dev, err := cat.ExportNRPTPreset("development")
	if err != nil {
		t.Fatalf("ExportNRPTPreset(development): %v", err)
	}
	full, err := cat.ExportNRPTPreset("full")
	if err != nil {
		t.Fatalf("ExportNRPTPreset(full): %v", err)
	}
	if !slices.IsSorted(dev) || !slices.IsSorted(full) {
		t.Fatal("NRPT exports must be sorted")
	}
	if len(full) <= len(dev) {
		t.Fatalf("expected full NRPT preset (%d) to be larger than development (%d)", len(full), len(dev))
	}
	for _, excluded := range []string{"strava.com", "twitch.tv", "ttvnw.net", "xbox.com", "xboxlive.com"} {
		if slices.Contains(dev, excluded) {
			t.Fatalf("non-AI host %q must not appear in development NRPT preset", excluded)
		}
		if !slices.Contains(full, excluded) {
			t.Fatalf("non-AI host %q missing from full NRPT preset", excluded)
		}
	}

	dpi := cat.ExportDPIHostlist()
	if !slices.IsSorted(dpi) || len(dpi) == 0 {
		t.Fatalf("unexpected DPI hostlist: len=%d", len(dpi))
	}
	if !slices.Contains(dpi, "cloudcode-pa.googleapis.com") {
		t.Fatal("DPI hostlist missing cloudcode-pa.googleapis.com")
	}
	for _, nonAI := range []string{"strava.com", "twitch.tv", "xbox.com", "tinkercad.com"} {
		if slices.Contains(dpi, nonAI) {
			t.Fatalf("non-AI host %q leaked into DPI hostlist", nonAI)
		}
	}

	if _, err := cat.ExportNRPTPreset("unknown"); err == nil {
		t.Fatal("expected error for unknown NRPT preset")
	}
}

func TestValidationRejectsInvalidCatalogs(t *testing.T) {
	baseJSON := `{
		"schema_version": 1,
		"services": [{
			"id": "openai",
			"name": "OpenAI",
			"category": "ai-core",
			"presets": ["development", "full"],
			"domains": [{"domain": "api.openai.com", "match": "exact", "scopes": ["pac", "smart-dns"]}],
			"probes": [{"host": "api.openai.com", "path": "/v1/models", "method": "GET"}]
		}],
		"dns_diagnostics": {
			"canary_domain": "use-application-dns.net",
			"benchmark_targets": ["cloudcode-pa.googleapis.com"]
		},
		"apps": [{"id": "codex", "name": "Codex", "console": true, "proxy_engine": "env"}],
		"browsers": [{"id": "chrome", "name": "Chrome", "family": "chromium", "exe": "chrome.exe", "doh_diagnostic": true, "supports_proxy_launch": true}]
	}`
	if _, err := Parse([]byte(baseJSON)); err != nil {
		t.Fatalf("valid minimal catalog rejected: %v", err)
	}

	cases := map[string]string{
		"unknown field":      strings.Replace(baseJSON, `"schema_version": 1`, `"schema_version": 1, "extra": true`, 1),
		"wildcard smart-dns": strings.Replace(baseJSON, `"match": "exact"`, `"match": "suffix"`, 1),
		"uncovered probe":    strings.Replace(baseJSON, `"host": "api.openai.com"`, `"host": "uncovered.example.com"`, 1),
		"non-ai in dpi":      strings.Replace(baseJSON, `"category": "ai-core"`, `"category": "non-ai-preset"`, 1),
		"conflicting overlapping scope": strings.Replace(baseJSON,
			`{"domain": "api.openai.com", "match": "exact", "scopes": ["pac", "smart-dns"]}`,
			`{"domain": "api.openai.com", "match": "exact", "scopes": ["pac", "smart-dns"]}, {"domain": "api.openai.com", "match": "suffix", "scopes": ["pac"]}`, 1),
		"duplicate domain": strings.Replace(baseJSON,
			`{"domain": "api.openai.com", "match": "exact", "scopes": ["pac", "smart-dns"]}`,
			`{"domain": "api.openai.com", "match": "exact", "scopes": ["pac"]}, {"domain": "api.openai.com", "match": "exact", "scopes": ["dpi"]}`, 1),
		"bad schema version": strings.Replace(baseJSON, `"schema_version": 1`, `"schema_version": 99`, 1),
	}
	for name, payload := range cases {
		t.Run(name, func(t *testing.T) {
			if _, err := Parse([]byte(payload)); err == nil {
				t.Fatalf("expected validation error for %s, got nil", name)
			}
		})
	}
}
