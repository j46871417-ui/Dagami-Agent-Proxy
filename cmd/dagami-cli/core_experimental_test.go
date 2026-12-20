package main

import (
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"

	"dagami.local/agentproxy/internal/core"
	"dagami.local/agentproxy/internal/portable"
)

func TestBuildCoreDiagnosticReportRedactsAndValidates(t *testing.T) {
	var snap portable.Snapshot
	snap.State.Active = "managed"
	snap.State.Profiles = []portable.Profile{{ID: "p1", Name: "alice:secret@proxy.invalid"}}
	snap.State.Apps = []portable.App{{ID: "codex-gui", Name: "Codex"}}

	report := buildCoreDiagnosticReport(snap, core.StatsSummary{Count: 3, Successes: 3, SuccessRate: 1.0})
	raw, err := report.MarshalRedactedJSON()
	if err != nil {
		t.Fatalf("MarshalRedactedJSON failed: %v", err)
	}
	text := string(raw)
	if strings.Contains(text, "secret") {
		t.Fatalf("report leaked secret: %s", text)
	}
	var parsed core.DiagnosticReport
	if err := json.Unmarshal(raw, &parsed); err != nil {
		t.Fatalf("unmarshal report failed: %v", err)
	}
	if parsed.RouteKind != core.RouteManaged {
		t.Fatalf("expected RouteManaged, got %q", parsed.RouteKind)
	}
	if parsed.Metadata["experimental_core"] != "true" {
		t.Fatalf("expected experimental_core=true, got %q", parsed.Metadata["experimental_core"])
	}
}

func TestRunCoreRulesCommand(t *testing.T) {
	dir := t.TempDir()
	c, err := portable.NewController(dir, false)
	if err != nil {
		t.Fatalf("NewController failed: %v", err)
	}
	defer c.Close()

	term := terminal{dir: dir}
	catalogPath := filepath.Join("..", "..", "rules", "catalog.json")
	if err := term.runCoreCommand(c, []string{"rules", catalogPath}); err != nil {
		t.Fatalf("core rules failed: %v", err)
	}
	if err := term.runCoreCommand(c, []string{"status"}); err != nil {
		t.Fatalf("core status failed: %v", err)
	}
	qrURI, err := core.BuildQrTransferURI(core.PublicProfile{
		Name: "AndroidTest", Scheme: "socks5", Host: "proxy.example.invalid", Port: 1080, ColorTag: "blue", Favorite: true,
	})
	if err != nil {
		t.Fatalf("BuildQrTransferURI failed: %v", err)
	}
	if err := term.runCoreCommand(c, []string{"qr", qrURI}); err != nil {
		t.Fatalf("core qr failed: %v", err)
	}
	if err := term.runCoreCommand(c, []string{"qr", "dagami://profile/v1?data=!!!"}); err == nil {
		t.Fatal("expected core qr to reject invalid URI")
	}
}
