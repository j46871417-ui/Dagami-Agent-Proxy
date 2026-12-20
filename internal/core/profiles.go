package core

import (
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"net/url"
	"regexp"
	"strings"
)

const (
	MaxProfileTransferCount = 64
	MaxQrPayloadBytes       = 1200
	QrUriPrefix             = "dagami://profile/v1?data="
)

var (
	hexColorRe = regexp.MustCompile(`^#[0-9a-fA-F]{6}$`)
	dnsHostRe  = regexp.MustCompile(`^[A-Za-z0-9.\-:]{1,253}$`)
)

// PublicProfile holds non-secret profile metadata safe for JSON export and
// PC <-> Android QR transfer. Credentials, tokens, and device IDs are forbidden.
type PublicProfile struct {
	Name     string `json:"Name"`
	ColorTag string `json:"ColorTag"`
	Favorite bool   `json:"Favorite"`
	Scheme   string `json:"Scheme"`
	Host     string `json:"Host"`
	Port     int    `json:"Port"`
	DnsHost  string `json:"DnsHost"`
}

// ProfileBundle matches C# ProfileTransfer JSON schema v1.
type ProfileBundle struct {
	SchemaVersion   int             `json:"SchemaVersion"`
	ExportedUtc     string          `json:"ExportedUtc"`
	SecretsIncluded bool            `json:"SecretsIncluded"`
	Profiles        []PublicProfile `json:"Profiles"`
}

// NormalizeColorTag allowlists hex colors and standard tag names.
func NormalizeColorTag(value string) string {
	s := strings.ToLower(strings.TrimSpace(value))
	if s == "" {
		return ""
	}
	if hexColorRe.MatchString(s) {
		return s
	}
	switch s {
	case "blue", "green", "orange", "red", "purple", "gray":
		return s
	default:
		return ""
	}
}

// NormalizeProxyScheme strictly allowlists supported proxy URL schemes.
func NormalizeProxyScheme(scheme string) (string, bool) {
	s := strings.ToLower(strings.TrimSpace(scheme))
	switch s {
	case "http", "https", "socks4", "socks4a", "socks5", "socks5s":
		return s, true
	default:
		return "", false
	}
}

// SanitizePublicProfile validates and strips credentials from a raw proxy URI.
func SanitizePublicProfile(name, rawURL, colorTag string, favorite bool, dnsHost string) (PublicProfile, error) {
	u, err := url.Parse(strings.TrimSpace(rawURL))
	if err != nil {
		return PublicProfile{}, NewError(ErrValidation, "invalid proxy URL", err)
	}
	scheme, ok := NormalizeProxyScheme(u.Scheme)
	if !ok {
		return PublicProfile{}, NewError(ErrValidation, fmt.Sprintf("unsupported proxy scheme %q", u.Scheme), nil)
	}
	host := u.Hostname()
	if host == "" || strings.Contains(host, "@") || strings.Contains(host, "://") {
		return PublicProfile{}, NewError(ErrValidation, "invalid proxy host", nil)
	}
	port := 0
	if p := u.Port(); p != "" {
		if _, err := fmt.Sscanf(p, "%d", &port); err != nil || port < 1 || port > 65535 {
			return PublicProfile{}, NewError(ErrValidation, "invalid proxy port", nil)
		}
	} else if scheme == "https" {
		port = 443
	} else {
		port = 80
	}
	cleanDNS := strings.TrimSpace(dnsHost)
	if cleanDNS != "" && !dnsHostRe.MatchString(cleanDNS) {
		cleanDNS = ""
	}
	return PublicProfile{
		Name:     strings.TrimSpace(name),
		ColorTag: NormalizeColorTag(colorTag),
		Favorite: favorite,
		Scheme:   scheme,
		Host:     host,
		Port:     port,
		DnsHost:  cleanDNS,
	}, nil
}

// BuildQrTransferURI encodes a single non-secret PublicProfile for QR transfer.
func BuildQrTransferURI(p PublicProfile) (string, error) {
	scheme, ok := NormalizeProxyScheme(p.Scheme)
	if !ok {
		return "", NewError(ErrValidation, "unsupported proxy scheme", nil)
	}
	if strings.TrimSpace(p.Host) == "" || strings.Contains(p.Host, "@") || strings.Contains(p.Host, "://") || p.Port < 1 || p.Port > 65535 {
		return "", NewError(ErrValidation, "invalid profile endpoint", nil)
	}
	p.Scheme = scheme
	p.ColorTag = NormalizeColorTag(p.ColorTag)
	raw, err := json.Marshal(p)
	if err != nil {
		return "", err
	}
	if len(raw) > MaxQrPayloadBytes {
		return "", NewError(ErrValidation, "QR profile payload exceeds size limit", nil)
	}
	return QrUriPrefix + base64.RawURLEncoding.EncodeToString(raw), nil
}

// ParseQrTransferURI decodes and strictly validates a dagami://profile/v1 URI.
func ParseQrTransferURI(uri string) (PublicProfile, error) {
	if !strings.HasPrefix(uri, QrUriPrefix) {
		return PublicProfile{}, NewError(ErrValidation, "invalid Dagami QR URI prefix", nil)
	}
	encoded := strings.TrimSpace(strings.TrimPrefix(uri, QrUriPrefix))
	raw, err := base64.RawURLEncoding.DecodeString(encoded)
	if err != nil || len(raw) == 0 || len(raw) > MaxQrPayloadBytes {
		return PublicProfile{}, NewError(ErrValidation, "invalid QR URI base64url payload", err)
	}
	var p PublicProfile
	dec := json.NewDecoder(strings.NewReader(string(raw)))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&p); err != nil {
		return PublicProfile{}, NewError(ErrValidation, "invalid QR profile JSON", err)
	}
	scheme, ok := NormalizeProxyScheme(p.Scheme)
	if !ok {
		return PublicProfile{}, NewError(ErrValidation, "unsupported proxy scheme in QR URI", nil)
	}
	if strings.TrimSpace(p.Host) == "" || strings.Contains(p.Host, "@") || strings.Contains(p.Host, "://") || p.Port < 1 || p.Port > 65535 {
		return PublicProfile{}, NewError(ErrValidation, "invalid profile endpoint in QR URI", nil)
	}
	p.Scheme = scheme
	p.ColorTag = NormalizeColorTag(p.ColorTag)
	if !dnsHostRe.MatchString(strings.TrimSpace(p.DnsHost)) {
		p.DnsHost = ""
	}
	return p, nil
}

// ValidateProfileBundle checks schema v1, count cap, and endpoint safety.
func ValidateProfileBundle(b ProfileBundle) error {
	if b.SchemaVersion != 1 {
		return errors.New("unsupported profile bundle schema version")
	}
	if len(b.Profiles) > MaxProfileTransferCount {
		return fmt.Errorf("profile bundle exceeds max %d profiles", MaxProfileTransferCount)
	}
	for _, p := range b.Profiles {
		if _, ok := NormalizeProxyScheme(p.Scheme); !ok {
			return fmt.Errorf("unsupported scheme %q in profile %q", p.Scheme, p.Name)
		}
		if strings.TrimSpace(p.Host) == "" || strings.Contains(p.Host, "@") || strings.Contains(p.Host, "://") || p.Port < 1 || p.Port > 65535 {
			return fmt.Errorf("invalid endpoint in profile %q", p.Name)
		}
	}
	return nil
}
