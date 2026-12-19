package core

import (
	"encoding/json"
	"regexp"
	"sort"
	"strings"
	"time"
)

var (
	reAccessCode = regexp.MustCompile(`(?i)\b(dagami_[a-z0-9_-]{8,}|dag_[a-z0-9_-]{8,})\b`)
	reBearer     = regexp.MustCompile(`(?i)(authorization\s*[:=]\s*)(bearer|dagami)\s+[^\s,;]+`)
	reURLAuth    = regexp.MustCompile(`([a-z][a-z0-9+.-]*://)([^/@\s]+@)`)
	reKVSecret   = regexp.MustCompile(`(?i)\b(token|secret|password|passwd|api[_-]?key|access[_-]?code)\s*[:=]\s*[^\s&;,]+`)
	reEmail      = regexp.MustCompile(`[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}`)
)

// Redact removes access codes, URL credentials, bearer/proof headers, secret
// key/value pairs, and email addresses from diagnostic text.
func Redact(text string) string {
	if text == "" {
		return ""
	}
	out := reURLAuth.ReplaceAllString(text, "${1}[REDACTED]@")
	out = reBearer.ReplaceAllString(out, "${1}${2} [REDACTED]")
	out = reAccessCode.ReplaceAllString(out, "[REDACTED_KEY]")
	out = reKVSecret.ReplaceAllString(out, "${1}=[REDACTED]")
	out = reEmail.ReplaceAllString(out, "[REDACTED_EMAIL]")
	return out
}

// DiagnosticEntry represents a single timestamped diagnostic event.
type DiagnosticEntry struct {
	Time      time.Time `json:"time"`
	Component string    `json:"component"`
	Level     string    `json:"level"`
	Message   string    `json:"message"`
	ErrorKind ErrorKind `json:"error_kind,omitempty"`
}

// DiagnosticReport is a safe-to-export, redacted diagnostic bundle.
type DiagnosticReport struct {
	GeneratedAt time.Time         `json:"generated_at"`
	Version     string            `json:"version"`
	Platform    string            `json:"platform"`
	RouteKind   RouteKind         `json:"route_kind"`
	DNSMode     DNSMode           `json:"dns_mode"`
	Stats       StatsSummary      `json:"stats"`
	Metadata    map[string]string `json:"metadata,omitempty"`
	Entries     []DiagnosticEntry `json:"entries"`
}

// BuildDiagnosticReport constructs a redacted snapshot from raw runtime state.
func BuildDiagnosticReport(version, platform string, cfg Config, stats StatsSummary, metadata map[string]string, entries []DiagnosticEntry) DiagnosticReport {
	cleanMeta := make(map[string]string, len(metadata))
	for k, v := range metadata {
		lk := strings.ToLower(strings.TrimSpace(k))
		if strings.Contains(lk, "secret") || strings.Contains(lk, "token") || strings.Contains(lk, "password") || strings.Contains(lk, "code") {
			cleanMeta[k] = "[REDACTED]"
			continue
		}
		cleanMeta[k] = Redact(v)
	}
	cleanEntries := make([]DiagnosticEntry, len(entries))
	for i, e := range entries {
		cleanEntries[i] = DiagnosticEntry{
			Time:      e.Time.UTC(),
			Component: Redact(e.Component),
			Level:     strings.ToLower(strings.TrimSpace(e.Level)),
			Message:   Redact(e.Message),
			ErrorKind: e.ErrorKind,
		}
	}
	sort.SliceStable(cleanEntries, func(i, j int) bool {
		return cleanEntries[i].Time.Before(cleanEntries[j].Time)
	})
	return DiagnosticReport{
		GeneratedAt: time.Now().UTC(),
		Version:     version,
		Platform:    platform,
		RouteKind:   cfg.RouteKind,
		DNSMode:     cfg.DNSMode,
		Stats:       stats,
		Metadata:    cleanMeta,
		Entries:     cleanEntries,
	}
}

// MarshalRedactedJSON serializes the report while ensuring all fields are redacted.
func (r DiagnosticReport) MarshalRedactedJSON() ([]byte, error) {
	safe := BuildDiagnosticReport(
		r.Version,
		r.Platform,
		Config{RouteKind: r.RouteKind, DNSMode: r.DNSMode},
		r.Stats,
		r.Metadata,
		r.Entries,
	)
	safe.GeneratedAt = r.GeneratedAt.UTC()
	return json.MarshalIndent(safe, "", "  ")
}
