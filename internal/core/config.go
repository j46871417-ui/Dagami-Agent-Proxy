package core

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/url"
	"strings"
)

const (
	CurrentConfigVersion = 1
	DefaultListenPort    = 10809
	DefaultProbeTimeout  = 8000
	MaxProbeTimeout      = 60000
)

// Config holds platform-independent runtime preferences. Secrets such as access
// codes or proxy passwords are never stored in this struct.
type Config struct {
	Version        int       `json:"version"`
	RouteKind      RouteKind `json:"route_kind"`
	ProxyURL       string    `json:"proxy_url,omitempty"`
	DNSMode        DNSMode   `json:"dns_mode"`
	DNSUpstream    string    `json:"dns_upstream,omitempty"`
	ListenPort     int       `json:"listen_port"`
	ProbeTimeoutMS int       `json:"probe_timeout_ms"`
	HTTP2          bool      `json:"http2,omitempty"`
	Preset         string    `json:"preset"`
	StatsCapacity  int       `json:"stats_capacity"`
}

// DefaultConfig returns a valid baseline configuration.
func DefaultConfig() Config {
	return Config{
		Version:        CurrentConfigVersion,
		RouteKind:      RouteDirect,
		DNSMode:        DNSOff,
		ListenPort:     DefaultListenPort,
		ProbeTimeoutMS: DefaultProbeTimeout,
		Preset:         "development",
		StatsCapacity:  128,
	}
}

// Clone returns an independent copy of Config.
func (c Config) Clone() Config { return c }

// Validate checks structural and semantic invariants of Config.
func (c Config) Validate() error {
	if c.Version != CurrentConfigVersion {
		return NewError(ErrConfig, fmt.Sprintf("unsupported config version %d", c.Version), nil)
	}
	switch c.RouteKind {
	case RouteDirect, RouteCustom, RouteManaged, RoutePaid:
	default:
		return NewError(ErrValidation, fmt.Sprintf("invalid route_kind %q", c.RouteKind), nil)
	}
	if c.RouteKind == RouteCustom {
		if err := validateProxyURL(c.ProxyURL); err != nil {
			return err
		}
	}
	if c.RouteKind == RouteDirect && strings.TrimSpace(c.ProxyURL) != "" {
		return NewError(ErrValidation, "proxy_url must be empty when route_kind is direct", nil)
	}
	switch c.DNSMode {
	case DNSOff, DNSDoH, DNSDoT, DNSSystem:
	default:
		return NewError(ErrValidation, fmt.Sprintf("invalid dns_mode %q", c.DNSMode), nil)
	}
	if (c.DNSMode == DNSDoH || c.DNSMode == DNSDoT) && strings.TrimSpace(c.DNSUpstream) == "" {
		return NewError(ErrValidation, "dns_upstream is required for DoH/DoT mode", nil)
	}
	if c.ListenPort < 1 || c.ListenPort > 65535 {
		return NewError(ErrValidation, fmt.Sprintf("listen_port %d out of range [1..65535]", c.ListenPort), nil)
	}
	if c.ProbeTimeoutMS < 500 || c.ProbeTimeoutMS > MaxProbeTimeout {
		return NewError(ErrValidation, fmt.Sprintf("probe_timeout_ms %d out of range [500..%d]", c.ProbeTimeoutMS, MaxProbeTimeout), nil)
	}
	if c.Preset != "development" && c.Preset != "full" {
		return NewError(ErrValidation, fmt.Sprintf("invalid preset %q", c.Preset), nil)
	}
	if c.StatsCapacity < 1 || c.StatsCapacity > 4096 {
		return NewError(ErrValidation, fmt.Sprintf("stats_capacity %d out of range [1..4096]", c.StatsCapacity), nil)
	}
	return nil
}

func validateProxyURL(raw string) error {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return NewError(ErrValidation, "proxy_url is required for custom route", nil)
	}
	u, err := url.Parse(raw)
	if err != nil {
		return NewError(ErrValidation, "invalid proxy_url syntax", err)
	}
	switch strings.ToLower(u.Scheme) {
	case "http", "https", "socks4", "socks4a", "socks5", "socks5s":
	default:
		return NewError(ErrValidation, fmt.Sprintf("unsupported proxy scheme %q", u.Scheme), nil)
	}
	if u.Hostname() == "" {
		return NewError(ErrValidation, "proxy_url must include a host", nil)
	}
	if u.User != nil {
		return NewError(ErrValidation, "proxy_url in core config must not embed credentials", nil)
	}
	return nil
}

// ParseConfig strictly decodes JSON and validates the resulting Config.
func ParseConfig(data []byte) (Config, error) {
	var cfg Config
	dec := json.NewDecoder(bytes.NewReader(data))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&cfg); err != nil {
		return Config{}, NewError(ErrConfig, "failed to decode config", err)
	}
	if err := dec.Decode(&struct{}{}); err != io.EOF {
		return Config{}, NewError(ErrConfig, "trailing data in config JSON", errors.New("trailing tokens"))
	}
	if err := cfg.Validate(); err != nil {
		return Config{}, err
	}
	return cfg, nil
}

// MarshalConfig validates and encodes Config as deterministic indented JSON.
func MarshalConfig(cfg Config) ([]byte, error) {
	if err := cfg.Validate(); err != nil {
		return nil, err
	}
	return json.MarshalIndent(cfg, "", "  ")
}
