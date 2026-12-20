package main

import (
	"encoding/json"
	"fmt"
	"os"
	"runtime"
	"strings"
	"time"

	"dagami.local/agentproxy/internal/buildinfo"
	"dagami.local/agentproxy/internal/core"
	"dagami.local/agentproxy/internal/portable"
	"dagami.local/agentproxy/internal/rules"
)

func experimentalCoreEnabled() bool {
	v := strings.TrimSpace(os.Getenv("DAGAMI_EXPERIMENTAL_CORE"))
	return v == "1" || strings.EqualFold(v, "true")
}

func buildCoreDiagnosticReport(snap portable.Snapshot, stats core.StatsSummary) core.DiagnosticReport {
	cfg := core.DefaultConfig()
	switch strings.ToLower(strings.TrimSpace(snap.State.Active)) {
	case "":
		cfg.RouteKind = core.RouteDirect
	case "managed":
		cfg.RouteKind = core.RouteManaged
	case "paid":
		cfg.RouteKind = core.RoutePaid
	default:
		cfg.RouteKind = core.RouteCustom
	}
	entries := []core.DiagnosticEntry{
		{
			Time:      time.Now().UTC(),
			Component: "core",
			Level:     "info",
			Message:   fmt.Sprintf("experimental core snapshot (profiles=%d, apps=%d)", len(snap.State.Profiles), len(snap.State.Apps)),
		},
	}
	meta := map[string]string{
		"experimental_core": "true",
		"go_version":        runtime.Version(),
		"profiles_count":    fmt.Sprintf("%d", len(snap.State.Profiles)),
		"apps_count":        fmt.Sprintf("%d", len(snap.State.Apps)),
	}
	return core.BuildDiagnosticReport(
		buildinfo.ReleaseTag,
		runtime.GOOS+"/"+runtime.GOARCH,
		cfg,
		stats,
		meta,
		entries,
	)
}

func (t terminal) runCoreCommand(c *portable.Controller, args []string) error {
	if len(args) == 0 || args[0] == "status" {
		if len(args) > 1 {
			return usage("core status")
		}
		report := buildCoreDiagnosticReport(c.Snapshot(), core.StatsSummary{})
		raw, err := report.MarshalRedactedJSON()
		if err != nil {
			return err
		}
		fmt.Println(string(raw))
		return nil
	}
	if args[0] == "rules" {
		path := "rules/catalog.json"
		if len(args) == 2 {
			path = args[1]
		} else if len(args) > 2 {
			return usage("core rules [PATH]")
		}
		cat, err := rules.Load(path)
		if err != nil {
			return err
		}
		pac := cat.ExportPACDomains()
		dpi := cat.ExportDPIHostlist()
		fmt.Printf("OK schema=%d services=%d pac=%d dpi=%d apps=%d browsers=%d experimental=%v\n",
			cat.SchemaVersion, len(cat.Services), len(pac), len(dpi), len(cat.Apps), len(cat.Browsers), experimentalCoreEnabled())
		return nil
	}
	if args[0] == "qr" {
		if len(args) != 2 {
			return usage("core qr DAGAMI_PROFILE_URI")
		}
		profile, err := core.ParseQrTransferURI(args[1])
		if err != nil {
			return err
		}
		raw, err := json.MarshalIndent(profile, "", "  ")
		if err != nil {
			return err
		}
		fmt.Println(string(raw))
		return nil
	}
	return usage("core status | core rules [PATH] | core qr URI")
}
