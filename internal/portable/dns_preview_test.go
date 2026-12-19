//go:build !routing_only

package portable

import (
	"context"
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

func TestDNSBackupBackwardCompatAndRestore(t *testing.T) {
	ctx := context.Background()
	dir := t.TempDir()
	path := filepath.Join(dir, "dns-backup.json")
	legacy := `{"version":1,"os":"linux","interface":"eth0","before":["192.0.2.1","2001:db8::1"],"applied":"192.0.2.53"}`
	if err := os.WriteFile(path, []byte(legacy), 0600); err != nil {
		t.Fatal(err)
	}
	servers := []string{"192.0.2.53"}
	read := func(context.Context, string) ([]string, error) { return slices.Clone(servers), nil }
	write := func(_ context.Context, _ string, target []string) error {
		servers = slices.Clone(target)
		return nil
	}
	items, err := previewUnixDNS(ctx, dir, "linux", read)
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].ProposedAction != "restore" || items[0].Original != "192.0.2.1, 2001:db8::1" || items[0].Applied != "192.0.2.53" || items[0].Current != "192.0.2.53" {
		t.Fatalf("unexpected preview: %+v", items)
	}
	if _, err := changeUnixDNS(ctx, dir, "linux", "restore", "", "", read, write); err != nil {
		t.Fatal(err)
	}
	if !slices.Equal(servers, []string{"192.0.2.1", "2001:db8::1"}) {
		t.Fatalf("unexpected restored servers: %v", servers)
	}
}

func TestDNSBackupExtendedRoundtrip(t *testing.T) {
	ctx := context.Background()
	dir := t.TempDir()
	path := filepath.Join(dir, "dns-backup.json")
	original := dnsBackup{
		Version:        1,
		OS:             "linux",
		Interface:      "wlan0",
		Before:         []string{"192.0.2.10", "2001:db8::10"},
		Applied:        "192.0.2.53",
		AppliedServers: []string{"192.0.2.53", "2001:db8::53"},
		SearchDomains:  []string{"corp.local", "example.org"},
		Interfaces: []dnsInterfaceState{
			{
				Interface:     "wlan0",
				Before:        []string{"192.0.2.10", "2001:db8::10"},
				Applied:       []string{"192.0.2.53", "2001:db8::53"},
				SearchDomains: []string{"corp.local"},
			},
			{
				Interface: "eth0",
				Before:    []string{"fe80::1%eth0"},
				Applied:   []string{"192.0.2.53"},
			},
		},
		ResetMode: true,
	}
	raw, err := json.MarshalIndent(original, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, raw, 0600); err != nil {
		t.Fatal(err)
	}
	loaded, err := readDNSBackupFile(path, "linux")
	if err != nil {
		t.Fatal(err)
	}
	if !loaded.ResetMode || !slices.Equal(loaded.SearchDomains, original.SearchDomains) || !slices.Equal(loaded.AppliedServers, original.AppliedServers) || len(loaded.Interfaces) != 2 {
		t.Fatalf("extended fields lost: %+v", loaded)
	}
	read := func(_ context.Context, iface string) ([]string, error) {
		if iface == "wlan0" {
			return []string{"192.0.2.53", "2001:db8::53"}, nil
		}
		return []string{"198.51.100.99"}, nil
	}
	items, err := previewUnixDNS(ctx, dir, "linux", read)
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 2 {
		t.Fatalf("expected 2 preview items, got %+v", items)
	}
	if items[0].ProposedAction != "restore" || items[0].SkipReason != "" {
		t.Fatalf("expected restore for wlan0, got %+v", items[0])
	}
	if items[1].ProposedAction != "skip" || items[1].SkipReason == "" || items[1].Original != "fe80::1%eth0" {
		t.Fatalf("expected skip for manually edited eth0, got %+v", items[1])
	}
}

func TestParseResolvectlDNSWithIPv6Zone(t *testing.T) {
	got, err := parseResolvectlDNS("Link 2 (eth0): 192.0.2.1 2001:db8::53 fe80::1%eth0")
	if err != nil {
		t.Fatal(err)
	}
	want := []string{"192.0.2.1", "2001:db8::53", "fe80::1%eth0"}
	if !slices.Equal(got, want) {
		t.Fatalf("got %v, want %v", got, want)
	}
	empty, err := parseResolvectlDNS("Link 3 (lo):")
	if err != nil || len(empty) != 0 {
		t.Fatalf("expected empty list, got %v err=%v", empty, err)
	}
	if _, err := parseResolvectlDNS("no colon output"); err == nil {
		t.Fatal("expected error for output without colon")
	}
	if _, err := parseResolvectlDNS("Link 2 (eth0): not-an-ip"); err == nil {
		t.Fatal("expected error for invalid IP")
	}
}

func TestDNSPreviewNoopAndMissingAndCorrupt(t *testing.T) {
	ctx := context.Background()
	dir := t.TempDir()
	read := func(context.Context, string) ([]string, error) { return []string{"192.0.2.10"}, nil }

	items, err := previewUnixDNS(ctx, dir, "linux", read)
	if err != nil || len(items) != 0 {
		t.Fatalf("expected empty preview without backup, got %+v err=%v", items, err)
	}

	path := filepath.Join(dir, "dns-backup.json")
	data := `{"version":1,"os":"linux","interface":"eth0","before":["192.0.2.10"],"applied":"192.0.2.53"}`
	if err := os.WriteFile(path, []byte(data), 0600); err != nil {
		t.Fatal(err)
	}
	items, err = previewUnixDNS(ctx, dir, "linux", read)
	if err != nil || len(items) != 1 || items[0].ProposedAction != "noop" || items[0].SkipReason == "" {
		t.Fatalf("expected noop when current equals original, got %+v err=%v", items, err)
	}

	if err := os.WriteFile(path, []byte("{corrupt"), 0600); err != nil {
		t.Fatal(err)
	}
	items, err = previewUnixDNS(ctx, dir, "linux", read)
	if err == nil || len(items) != 1 || items[0].ProposedAction != "skip" {
		t.Fatalf("expected corrupt backup error and skip item, got %+v err=%v", items, err)
	}
}

func TestDNSJournalPreservesWriteErrorAndNonRegularStat(t *testing.T) {
	ctx := context.Background()
	dir := t.TempDir()
	servers := []string{"192.0.2.10"}
	read := func(context.Context, string) ([]string, error) { return slices.Clone(servers), nil }
	write := func(context.Context, string, []string) error { return errors.New("polkit denied") }
	_, err := changeUnixDNS(ctx, dir, "linux", "apply", "192.0.2.53", "eth0", read, write)
	if err == nil || !strings.Contains(err.Error(), "polkit denied") {
		t.Fatalf("expected original write error preserved, got %v", err)
	}

	// Non-regular entry at backup path must not be silently treated as missing.
	dir2 := t.TempDir()
	if err := os.Mkdir(filepath.Join(dir2, "dns-backup.json"), 0700); err != nil {
		t.Fatal(err)
	}
	if _, err := changeUnixDNS(ctx, dir2, "linux", "apply", "192.0.2.53", "eth0", read, write); err == nil {
		t.Fatal("expected error when backup path is a directory")
	}
}

func TestHasActiveWindowsDNSState(t *testing.T) {
	dir := t.TempDir()
	missing := filepath.Join(dir, "missing.json")
	if active, err := hasActiveWindowsDNSState(missing); err != nil || active {
		t.Fatalf("missing file: active=%v err=%v", active, err)
	}
	for _, tc := range []struct {
		name   string
		body   string
		active bool
		wantEr bool
	}{
		{"restored", `{"Status":"Restored"}`, false, false},
		{"released", `{"Status":"Released"}`, false, false},
		{"applied", `{"Status":"Applied"}`, true, false},
		{"rollback_failed", `{"Status":"RollbackFailed"}`, true, false},
		{"cleared", `{"Status":"Cleared"}`, true, false},
		{"prepared", `{"Status":"Prepared"}`, true, false},
		{"empty_status", `{"Status":""}`, false, true},
		{"corrupt", `{not-json`, false, true},
	} {
		p := filepath.Join(dir, tc.name+".json")
		if err := os.WriteFile(p, []byte(tc.body), 0600); err != nil {
			t.Fatal(err)
		}
		active, err := hasActiveWindowsDNSState(p)
		if (err != nil) != tc.wantEr || active != tc.active {
			t.Fatalf("%s: got active=%v err=%v (want active=%v err=%v)", tc.name, active, err, tc.active, tc.wantEr)
		}
	}
	folder := filepath.Join(dir, "dir.json")
	if err := os.Mkdir(folder, 0700); err != nil {
		t.Fatal(err)
	}
	if active, err := hasActiveWindowsDNSState(folder); err == nil || active {
		t.Fatalf("directory state: expected error, got active=%v err=%v", active, err)
	}
}
