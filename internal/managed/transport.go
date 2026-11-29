package managed

import (
	"context"
	"crypto/tls"
	"errors"
	"net"
	"time"
)

// GatewayCandidates applies to proxy data only. Control-plane addresses never
// become implicit proxy fallbacks. Custom gateways keep their own destination.
func GatewayCandidates(address string) []string {
	if address == bootstrapAuthority {
		return []string{address, "179.254.186.80:9443", "31.76.52.235:9443", "150.241.83.174:9443"}
	}
	return []string{address}
}

// tryGateway retries TCP and TLS together, before any HTTP/proxy payload exists.
// Every attempt has a bounded budget under the caller's overall context.
func tryGateway(ctx context.Context, candidates []string, dial func(context.Context, string) (net.Conn, error), secure func(context.Context, net.Conn) (net.Conn, error)) (net.Conn, error) {
	var last error
	for _, address := range candidates {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		attempt, cancel := context.WithTimeout(ctx, 4*time.Second)
		conn, err := dial(attempt, address)
		if err == nil {
			var secured net.Conn
			secured, err = secure(attempt, conn)
			if err == nil {
				cancel()
				return secured, nil
			}
			conn.Close()
		}
		cancel()
		last = err
	}
	return nil, errors.Join(errors.New("gateway unavailable on permitted routes"), last)
}

func DialGatewayTLS(ctx context.Context, network, address string) (net.Conn, error) {
	return DialGatewayUsing(ctx, network, address, "", nil)
}

func DialGatewayH2(ctx context.Context, network, address string) (net.Conn, error) {
	return DialGatewayUsing(ctx, network, address, "h2", nil)
}

// DialGatewayUsing keeps the gateway's existing TLS validation and retries
// while allowing a platform to protect its outbound sockets before connecting.
func DialGatewayUsing(ctx context.Context, network, address, protocol string, dialer *net.Dialer) (net.Conn, error) {
	host, _, err := net.SplitHostPort(address)
	if err != nil {
		return nil, err
	}
	useParallel := dialer != nil
	if dialer == nil {
		dialer = &net.Dialer{Timeout: 2 * time.Second, KeepAlive: 30 * time.Second}
	}
	dial := func(ctx context.Context, target string) (net.Conn, error) {
		return dialer.DialContext(ctx, network, target)
	}
	secure := func(ctx context.Context, conn net.Conn) (net.Conn, error) {
		// Always validate the requested hostname, including when dialing an IP.
		config := &tls.Config{ServerName: host, MinVersion: tls.VersionTLS12}
		if protocol != "" {
			config.NextProtos = []string{protocol}
		}
		secured := tls.Client(conn, config)
		if err := secured.HandshakeContext(ctx); err != nil {
			return nil, err
		}
		if protocol != "" && secured.ConnectionState().NegotiatedProtocol != protocol {
			return nil, errors.New("gateway did not negotiate " + protocol)
		}
		return secured, nil
	}
	candidates := GatewayCandidates(address)
	if useParallel && len(candidates) > 1 {
		return tryGatewayWithHeadStart(ctx, candidates, dial, secure)
	}
	return tryGateway(ctx, candidates, dial, secure)
}

// Only TLS handshakes race. The caller sends the signed request on one
// connection after certificate validation, and losing sockets are closed.
func tryGatewayWithHeadStart(ctx context.Context, candidates []string, dial func(context.Context, string) (net.Conn, error), secure func(context.Context, net.Conn) (net.Conn, error)) (net.Conn, error) {
	type result struct {
		conn net.Conn
		err  error
	}
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	results := make(chan result)
	for i, address := range candidates {
		go func() {
			if i > 0 {
				timer := time.NewTimer(time.Duration(i) * 300 * time.Millisecond)
				defer timer.Stop()
				select {
				case <-timer.C:
				case <-ctx.Done():
					return
				}
			}
			conn, err := tryGateway(ctx, []string{address}, dial, secure)
			select {
			case results <- result{conn, err}:
			case <-ctx.Done():
				if conn != nil {
					conn.Close()
				}
			}
		}()
	}
	var last error
	for range candidates {
		select {
		case outcome := <-results:
			if outcome.err == nil {
				return outcome.conn, nil
			}
			last = outcome.err
		case <-ctx.Done():
			return nil, ctx.Err()
		}
	}
	return nil, last
}
