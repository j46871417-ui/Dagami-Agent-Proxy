package core

import "time"

// RouteKind identifies how outbound traffic is routed for an AI client.
type RouteKind string

const (
	RouteDirect  RouteKind = "direct"
	RouteCustom  RouteKind = "custom"
	RouteManaged RouteKind = "managed"
	RoutePaid    RouteKind = "paid"
)

// DNSMode describes how scoped hostnames are resolved.
type DNSMode string

const (
	DNSOff    DNSMode = "off"
	DNSDoH    DNSMode = "doh"
	DNSDoT    DNSMode = "dot"
	DNSSystem DNSMode = "system"
)

// ProxyEndpoint is a normalized, secret-free description of an upstream endpoint.
type ProxyEndpoint struct {
	Scheme string `json:"scheme"`
	Host   string `json:"host"`
	Port   int    `json:"port"`
}

// ServiceStatus summarizes a single service reachability snapshot.
type ServiceStatus struct {
	Service   string    `json:"service"`
	Reachable bool      `json:"reachable"`
	Status    int       `json:"status,omitempty"`
	LatencyMS int64     `json:"latency_ms"`
	ErrorKind ErrorKind `json:"error_kind,omitempty"`
	Error     string    `json:"error,omitempty"`
	CheckedAt time.Time `json:"checked_at"`
}

// ProbeSnapshot groups a set of service probe results taken together.
type ProbeSnapshot struct {
	RouteKind RouteKind       `json:"route_kind"`
	DNSMode   DNSMode         `json:"dns_mode"`
	TakenAt   time.Time       `json:"taken_at"`
	Results   []ServiceStatus `json:"results"`
}

// AppDescriptor describes a supported AI application in a platform-neutral way.
type AppDescriptor struct {
	ID          string `json:"id"`
	Name        string `json:"name"`
	Console     bool   `json:"console"`
	ProxyEngine string `json:"proxy_engine"`
	Installed   bool   `json:"installed"`
}

// BrowserDescriptor describes detected browser DoH capabilities.
type BrowserDescriptor struct {
	ID            string `json:"id"`
	Name          string `json:"name"`
	Family        string `json:"family"`
	DohStatus     string `json:"doh_status"`
	SupportsProxy bool   `json:"supports_proxy"`
}
