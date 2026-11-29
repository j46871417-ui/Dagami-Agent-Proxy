//go:build windows && !routing_only

// Package resources shares the Windows DNS helper with the native client.
package resources

import _ "embed"

//go:embed SystemDns.ps1
var SystemDNS string
