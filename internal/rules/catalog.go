// Package rules loads, validates, and exports the declarative Dagami rules
// catalog (rules/catalog.json) while preserving semantically distinct scopes.
package rules

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/url"
	"os"
	"regexp"
	"sort"
	"strings"
)

const SchemaVersion = 1

var (
	validCategories = map[string]bool{
		"ai-core":       true,
		"ai-aux":        true,
		"non-ai-preset": true,
	}
	validPresets = map[string]bool{
		"development": true,
		"full":        true,
	}
	validMatches = map[string]bool{
		"exact":  true,
		"suffix": true,
	}
	validScopes = map[string]bool{
		"pac":            true,
		"route-group":    true,
		"smart-dns":      true,
		"smart-dns-only": true,
		"nrpt":           true,
		"dpi":            true,
	}
	idPattern     = regexp.MustCompile(`^[a-z0-9][a-z0-9_-]{0,63}$`)
	domainPattern = regexp.MustCompile(`^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$`)
)

// Catalog is the root declarative rules registry document.
type Catalog struct {
	SchemaVersion  int            `json:"schema_version"`
	Services       []Service      `json:"services"`
	DNSDiagnostics DNSDiagnostics `json:"dns_diagnostics"`
	Apps           []AppSpec      `json:"apps"`
	Browsers       []BrowserSpec  `json:"browsers"`
}

// Service groups domains and optional probes for a logical service or preset.
type Service struct {
	ID         string       `json:"id"`
	Name       string       `json:"name"`
	RouteGroup string       `json:"route_group,omitempty"`
	Category   string       `json:"category"`
	Presets    []string     `json:"presets"`
	Domains    []DomainRule `json:"domains"`
	Probes     []ProbeSpec  `json:"probes,omitempty"`
}

// DomainRule declares an exact or suffix domain match with explicit scopes.
type DomainRule struct {
	Domain string   `json:"domain"`
	Match  string   `json:"match"`
	Scopes []string `json:"scopes"`
}

// ProbeSpec defines an active HTTP/TLS reachability check for a service.
type ProbeSpec struct {
	Host           string `json:"host"`
	Path           string `json:"path"`
	Method         string `json:"method"`
	ExpectedStatus []int  `json:"expected_status,omitempty"`
	Supplemental   bool   `json:"supplemental,omitempty"`
	Source         string `json:"source,omitempty"`
}

// DNSDiagnostics holds non-service DNS verification constants.
type DNSDiagnostics struct {
	CanaryDomain     string   `json:"canary_domain"`
	CanaryNote       string   `json:"canary_note,omitempty"`
	BenchmarkTargets []string `json:"benchmark_targets"`
}

// AppSpec describes a discovered client application.
type AppSpec struct {
	ID          string `json:"id"`
	Name        string `json:"name"`
	Command     string `json:"command,omitempty"`
	Folder      string `json:"folder,omitempty"`
	WindowsExe  string `json:"windows_exe,omitempty"`
	Console     bool   `json:"console"`
	ProxyEngine string `json:"proxy_engine"`
}

// BrowserSpec describes DoH inspection and proxy launch capabilities.
type BrowserSpec struct {
	ID                  string   `json:"id"`
	Name                string   `json:"name"`
	Family              string   `json:"family"`
	Exe                 string   `json:"exe"`
	PolicyKey           string   `json:"policy_key,omitempty"`
	SettingsURL         string   `json:"settings_url,omitempty"`
	LocalStateRelPaths  []string `json:"local_state_rel_paths,omitempty"`
	Roaming             bool     `json:"roaming,omitempty"`
	FirefoxRoot         string   `json:"firefox_root,omitempty"`
	DohDiagnostic       bool     `json:"doh_diagnostic"`
	SupportsProxyLaunch bool     `json:"supports_proxy_launch"`
	Full                bool     `json:"full,omitempty"`
}

// ParityReport captures the exact difference between catalog PAC rules and
// assets/dagami-proxy-domains.txt.
type ParityReport struct {
	OnlyInCatalog []string
	OnlyInPAC     []string
}

// Exact returns true when both sets match identically.
func (r ParityReport) Exact() bool {
	return len(r.OnlyInCatalog) == 0 && len(r.OnlyInPAC) == 0
}

// Load reads, strictly decodes, and validates a catalog JSON file.
func Load(path string) (*Catalog, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("read catalog: %w", err)
	}
	return Parse(data)
}

// Parse strictly decodes JSON (rejecting unknown fields and trailing data) and
// runs semantic validation.
func Parse(data []byte) (*Catalog, error) {
	var cat Catalog
	dec := json.NewDecoder(bytes.NewReader(data))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&cat); err != nil {
		return nil, fmt.Errorf("decode catalog: %w", err)
	}
	if err := dec.Decode(&struct{}{}); err != io.EOF {
		return nil, errors.New("decode catalog: trailing data after JSON document")
	}
	if err := cat.Validate(); err != nil {
		return nil, err
	}
	return &cat, nil
}

// Validate checks schema version, identifiers, duplicate/conflict rules,
// scope invariants, and probe coverage.
func (c *Catalog) Validate() error {
	if c == nil {
		return errors.New("catalog is nil")
	}
	if c.SchemaVersion != SchemaVersion {
		return fmt.Errorf("unsupported schema_version %d (want %d)", c.SchemaVersion, SchemaVersion)
	}
	if len(c.Services) == 0 {
		return errors.New("catalog must declare at least one service")
	}

	serviceIDs := make(map[string]bool, len(c.Services))
	// Track exact/suffix domain entries globally to prevent duplicate or conflicting declarations.
	type ruleOwner struct {
		serviceID string
		match     string
		scopes    map[string]bool
	}
	seenDomains := make(map[string]ruleOwner)
	var pacOrRouteRules []DomainRule

	for _, svc := range c.Services {
		if !idPattern.MatchString(svc.ID) {
			return fmt.Errorf("invalid service id %q", svc.ID)
		}
		if serviceIDs[svc.ID] {
			return fmt.Errorf("duplicate service id %q", svc.ID)
		}
		serviceIDs[svc.ID] = true

		if strings.TrimSpace(svc.Name) == "" {
			return fmt.Errorf("service %q: empty name", svc.ID)
		}
		if !validCategories[svc.Category] {
			return fmt.Errorf("service %q: invalid category %q", svc.ID, svc.Category)
		}
		if len(svc.Presets) == 0 {
			return fmt.Errorf("service %q: presets must not be empty", svc.ID)
		}
		presetSeen := make(map[string]bool, len(svc.Presets))
		for _, p := range svc.Presets {
			if !validPresets[p] {
				return fmt.Errorf("service %q: invalid preset %q", svc.ID, p)
			}
			if presetSeen[p] {
				return fmt.Errorf("service %q: duplicate preset %q", svc.ID, p)
			}
			presetSeen[p] = true
		}
		if svc.Category == "non-ai-preset" && presetSeen["development"] {
			return fmt.Errorf("service %q: non-ai-preset must not be included in development preset", svc.ID)
		}
		if svc.Category == "non-ai-preset" && len(svc.Probes) > 0 {
			return fmt.Errorf("service %q: non-ai-preset must not define AI probes", svc.ID)
		}
		if len(svc.Domains) == 0 {
			return fmt.Errorf("service %q: domains must not be empty", svc.ID)
		}

		for _, d := range svc.Domains {
			if err := validateDomainRule(svc, d); err != nil {
				return err
			}
			key := d.Match + ":" + d.Domain
			if prev, exists := seenDomains[key]; exists {
				return fmt.Errorf("duplicate domain rule %q (%s) in services %q and %q", d.Domain, d.Match, prev.serviceID, svc.ID)
			}
			scopeSet := make(map[string]bool, len(d.Scopes))
			for _, s := range d.Scopes {
				scopeSet[s] = true
			}
			// Conflict check: exact and suffix entries for the same domain may coexist
			// only when they serve disjoint scopes (e.g. suffix for pac/route-group,
			// exact for smart-dns/dpi/nrpt). Overlapping scopes are rejected as ambiguous.
			oppositeMatch := "suffix"
			if d.Match == "suffix" {
				oppositeMatch = "exact"
			}
			if prev, exists := seenDomains[oppositeMatch+":"+d.Domain]; exists {
				for _, s := range d.Scopes {
					if prev.scopes[s] {
						return fmt.Errorf("conflicting scope %q for %q between services %q (%s) and %q (%s)",
							s, d.Domain, prev.serviceID, prev.match, svc.ID, d.Match)
					}
				}
			}
			seenDomains[key] = ruleOwner{serviceID: svc.ID, match: d.Match, scopes: scopeSet}
			if scopeSet["pac"] || scopeSet["route-group"] {
				pacOrRouteRules = append(pacOrRouteRules, d)
			}
		}
	}

	// Verify every probe host is covered by at least one pac or route-group rule.
	for _, svc := range c.Services {
		for _, probe := range svc.Probes {
			host := strings.ToLower(strings.TrimSpace(probe.Host))
			if !domainPattern.MatchString(host) {
				return fmt.Errorf("service %q: invalid probe host %q", svc.ID, probe.Host)
			}
			if probe.Path == "" || !strings.HasPrefix(probe.Path, "/") {
				return fmt.Errorf("service %q: probe %q must have absolute path", svc.ID, probe.Host)
			}
			if probe.Method != "GET" && probe.Method != "HEAD" && probe.Method != "POST" {
				return fmt.Errorf("service %q: probe %q has invalid method %q", svc.ID, probe.Host, probe.Method)
			}
			if !hostCovered(host, pacOrRouteRules) {
				return fmt.Errorf("service %q: probe host %q is not covered by any pac or route-group rule", svc.ID, host)
			}
		}
	}

	// Validate dns_diagnostics.
	canary := strings.ToLower(strings.TrimSpace(c.DNSDiagnostics.CanaryDomain))
	if canary == "" || !domainPattern.MatchString(canary) {
		return fmt.Errorf("invalid dns_diagnostics.canary_domain %q", c.DNSDiagnostics.CanaryDomain)
	}
	if len(c.DNSDiagnostics.BenchmarkTargets) == 0 {
		return errors.New("dns_diagnostics.benchmark_targets must not be empty")
	}
	benchSeen := make(map[string]bool, len(c.DNSDiagnostics.BenchmarkTargets))
	for _, target := range c.DNSDiagnostics.BenchmarkTargets {
		norm := strings.ToLower(strings.TrimSpace(target))
		if !domainPattern.MatchString(norm) {
			return fmt.Errorf("invalid dns_diagnostics.benchmark_targets entry %q", target)
		}
		if benchSeen[norm] {
			return fmt.Errorf("duplicate dns_diagnostics.benchmark_targets entry %q", target)
		}
		benchSeen[norm] = true
	}

	// Validate apps.
	appIDs := make(map[string]bool, len(c.Apps))
	for _, app := range c.Apps {
		if !idPattern.MatchString(app.ID) {
			return fmt.Errorf("invalid app id %q", app.ID)
		}
		if appIDs[app.ID] {
			return fmt.Errorf("duplicate app id %q", app.ID)
		}
		appIDs[app.ID] = true
		if strings.TrimSpace(app.Name) == "" {
			return fmt.Errorf("app %q: empty name", app.ID)
		}
		if strings.TrimSpace(app.ProxyEngine) == "" {
			return fmt.Errorf("app %q: empty proxy_engine", app.ID)
		}
	}

	// Validate browsers.
	browserIDs := make(map[string]bool, len(c.Browsers))
	for _, b := range c.Browsers {
		if !idPattern.MatchString(b.ID) {
			return fmt.Errorf("invalid browser id %q", b.ID)
		}
		if browserIDs[b.ID] {
			return fmt.Errorf("duplicate browser id %q", b.ID)
		}
		browserIDs[b.ID] = true
		if strings.TrimSpace(b.Name) == "" {
			return fmt.Errorf("browser %q: empty name", b.ID)
		}
		if b.Family != "chromium" && b.Family != "firefox" && b.Family != "other" {
			return fmt.Errorf("browser %q: invalid family %q", b.ID, b.Family)
		}
		if strings.TrimSpace(b.Exe) == "" {
			return fmt.Errorf("browser %q: empty exe", b.ID)
		}
		if b.SettingsURL != "" {
			u, err := url.Parse(b.SettingsURL)
			if err != nil || u.Scheme == "" {
				return fmt.Errorf("browser %q: invalid settings_url %q", b.ID, b.SettingsURL)
			}
		}
	}

	return nil
}

func validateDomainRule(svc Service, d DomainRule) error {
	if !validMatches[d.Match] {
		return fmt.Errorf("service %q: domain %q has invalid match %q", svc.ID, d.Domain, d.Match)
	}
	if strings.ContainsAny(d.Domain, "* \t\r\n") || strings.HasPrefix(d.Domain, ".") {
		return fmt.Errorf("service %q: domain %q must be normalized without leading dot or wildcard", svc.ID, d.Domain)
	}
	if d.Domain != strings.ToLower(d.Domain) || !domainPattern.MatchString(d.Domain) {
		return fmt.Errorf("service %q: invalid lowercase DNS domain %q", svc.ID, d.Domain)
	}
	if len(d.Scopes) == 0 {
		return fmt.Errorf("service %q: domain %q must declare at least one scope", svc.ID, d.Domain)
	}
	scopeSeen := make(map[string]bool, len(d.Scopes))
	for _, s := range d.Scopes {
		if !validScopes[s] {
			return fmt.Errorf("service %q: domain %q has invalid scope %q", svc.ID, d.Domain, s)
		}
		if scopeSeen[s] {
			return fmt.Errorf("service %q: domain %q has duplicate scope %q", svc.ID, d.Domain, s)
		}
		scopeSeen[s] = true

		if (s == "smart-dns" || s == "smart-dns-only") && d.Match == "suffix" {
			return fmt.Errorf("service %q: domain %q forbids wildcard/suffix match in scope %q", svc.ID, d.Domain, s)
		}
		if svc.Category == "non-ai-preset" && (s == "smart-dns" || s == "smart-dns-only" || s == "dpi") {
			return fmt.Errorf("service %q: non-ai-preset domain %q must not belong to scope %q", svc.ID, d.Domain, s)
		}
	}
	if scopeSeen["smart-dns"] && scopeSeen["smart-dns-only"] {
		return fmt.Errorf("service %q: domain %q cannot be both smart-dns and smart-dns-only", svc.ID, d.Domain)
	}
	return nil
}

func hostCovered(host string, rules []DomainRule) bool {
	for _, r := range rules {
		if r.Match == "exact" && host == r.Domain {
			return true
		}
		if r.Match == "suffix" && (host == r.Domain || strings.HasSuffix(host, "."+r.Domain)) {
			return true
		}
	}
	return false
}

// ExportPACDomains returns deterministically sorted PAC rule entries using a
// leading "." for suffix rules, matching assets/dagami-proxy-domains.txt syntax.
func (c *Catalog) ExportPACDomains() []string {
	set := make(map[string]bool)
	for _, svc := range c.Services {
		for _, d := range svc.Domains {
			if !contains(d.Scopes, "pac") {
				continue
			}
			entry := d.Domain
			if d.Match == "suffix" {
				entry = "." + entry
			}
			set[entry] = true
		}
	}
	return sortedKeys(set)
}

// ExportNRPTPreset returns deterministically sorted NRPT domain entries for the
// given preset ("development" or "full").
func (c *Catalog) ExportNRPTPreset(preset string) ([]string, error) {
	if !validPresets[preset] {
		return nil, fmt.Errorf("unknown NRPT preset %q", preset)
	}
	set := make(map[string]bool)
	for _, svc := range c.Services {
		if !contains(svc.Presets, preset) {
			continue
		}
		for _, d := range svc.Domains {
			if !contains(d.Scopes, "nrpt") {
				continue
			}
			entry := d.Domain
			if d.Match == "suffix" {
				entry = "." + entry
			}
			set[entry] = true
		}
	}
	return sortedKeys(set), nil
}

// ExportDPIHostlist returns deterministically sorted exact domains scoped to dpi.
func (c *Catalog) ExportDPIHostlist() []string {
	set := make(map[string]bool)
	for _, svc := range c.Services {
		for _, d := range svc.Domains {
			if !contains(d.Scopes, "dpi") || d.Match != "exact" {
				continue
			}
			set[d.Domain] = true
		}
	}
	return sortedKeys(set)
}

// ValidatePACParity compares catalog PAC entries against raw lines from
// assets/dagami-proxy-domains.txt and returns the exact delta.
func (c *Catalog) ValidatePACParity(pacLines []string) ParityReport {
	catSet := make(map[string]bool)
	for _, entry := range c.ExportPACDomains() {
		catSet[entry] = true
	}
	pacSet := make(map[string]bool)
	for _, raw := range pacLines {
		line := strings.ToLower(strings.TrimSpace(raw))
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		pacSet[line] = true
	}
	var report ParityReport
	for entry := range catSet {
		if !pacSet[entry] {
			report.OnlyInCatalog = append(report.OnlyInCatalog, entry)
		}
	}
	for entry := range pacSet {
		if !catSet[entry] {
			report.OnlyInPAC = append(report.OnlyInPAC, entry)
		}
	}
	sort.Strings(report.OnlyInCatalog)
	sort.Strings(report.OnlyInPAC)
	return report
}

func contains(values []string, target string) bool {
	for _, v := range values {
		if v == target {
			return true
		}
	}
	return false
}

func sortedKeys(set map[string]bool) []string {
	out := make([]string, 0, len(set))
	for k := range set {
		out = append(out, k)
	}
	sort.Strings(out)
	return out
}
