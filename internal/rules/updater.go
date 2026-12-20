package rules

import (
	"context"
	"crypto/ed25519"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"strings"
	"time"
)

const (
	MaxEnvelopeBytes     = 6 * 1024 * 1024
	DefaultUpdateTimeout = 15 * time.Second
)

// ValidateUpdateURL enforces HTTPS for remote rule catalog sources while
// allowing plain HTTP on loopback addresses for local test harnesses.
func ValidateUpdateURL(raw string) (*url.URL, error) {
	u, err := url.Parse(strings.TrimSpace(raw))
	if err != nil {
		return nil, fmt.Errorf("invalid catalog update URL: %w", err)
	}
	if u.User != nil {
		return nil, errors.New("catalog update URL must not embed credentials")
	}
	host := u.Hostname()
	if host == "" {
		return nil, errors.New("catalog update URL missing host")
	}
	switch strings.ToLower(u.Scheme) {
	case "https":
		return u, nil
	case "http":
		if isLoopbackHost(host) {
			return u, nil
		}
		return nil, errors.New("catalog updates require HTTPS (HTTP allowed only on loopback)")
	default:
		return nil, fmt.Errorf("unsupported catalog update scheme %q", u.Scheme)
	}
}

func isLoopbackHost(host string) bool {
	if strings.EqualFold(host, "localhost") {
		return true
	}
	ip := net.ParseIP(host)
	return ip != nil && ip.IsLoopback()
}

// FetchAndInstallSignedCatalog downloads a signed catalog envelope from
// sourceURL, verifies Ed25519 authenticity, SHA-256 integrity, and version
// monotonicity, and atomically installs it into targetPath with a .bak copy.
func FetchAndInstallSignedCatalog(
	ctx context.Context,
	client *http.Client,
	sourceURL string,
	targetPath string,
	pub ed25519.PublicKey,
	minCatalogVersion int,
) (*Catalog, *SignedEnvelope, error) {
	u, err := ValidateUpdateURL(sourceURL)
	if err != nil {
		return nil, nil, err
	}
	if client == nil {
		client = &http.Client{
			Timeout: DefaultUpdateTimeout,
			CheckRedirect: func(req *http.Request, via []*http.Request) error {
				if len(via) >= 3 {
					return errors.New("too many redirects while fetching catalog")
				}
				_, err := ValidateUpdateURL(req.URL.String())
				return err
			},
		}
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, u.String(), nil)
	if err != nil {
		return nil, nil, fmt.Errorf("build catalog request: %w", err)
	}
	req.Header.Set("Accept", "application/json")

	resp, err := client.Do(req)
	if err != nil {
		return nil, nil, fmt.Errorf("fetch catalog envelope: %w", err)
	}
	defer resp.Body.Close()

	if resp.StatusCode != http.StatusOK {
		return nil, nil, fmt.Errorf("catalog server returned HTTP %d", resp.StatusCode)
	}
	body, err := io.ReadAll(io.LimitReader(resp.Body, MaxEnvelopeBytes+1))
	if err != nil {
		return nil, nil, fmt.Errorf("read catalog envelope: %w", err)
	}
	if len(body) > MaxEnvelopeBytes {
		return nil, nil, errors.New("catalog envelope exceeds maximum allowed size")
	}

	env, err := ParseSignedEnvelope(body)
	if err != nil {
		return nil, nil, err
	}
	cat, err := InstallSignedCatalog(targetPath, env, pub, minCatalogVersion)
	if err != nil {
		return nil, nil, err
	}
	return cat, env, nil
}
