package managed

import (
	"context"
	"crypto/tls"
	"errors"
	"net"
	"strings"
	"sync"
	"time"
)

type endpointState struct {
	failures int
	cooldown time.Time
}

var gatewayHealth = struct {
	mu        sync.Mutex
	states    map[string]endpointState
	preferred map[string]string
}{
	states:    make(map[string]endpointState),
	preferred: make(map[string]string),
}

func resetGatewayHealth() {
	gatewayHealth.mu.Lock()
	clear(gatewayHealth.states)
	clear(gatewayHealth.preferred)
	gatewayHealth.mu.Unlock()
}

func recordGatewaySuccess(authority, candidate string) {
	gatewayHealth.mu.Lock()
	delete(gatewayHealth.states, authority+"|"+candidate)
	gatewayHealth.preferred[authority] = candidate
	gatewayHealth.mu.Unlock()
}

func recordGatewayFailure(authority, candidate string) {
	gatewayHealth.mu.Lock()
	key := authority + "|" + candidate
	st := gatewayHealth.states[key]
	if st.failures < 3 {
		st.failures++
	}
	st.cooldown = time.Now().Add(time.Duration(15<<(st.failures-1)) * time.Second)
	gatewayHealth.states[key] = st
	if gatewayHealth.preferred[authority] == candidate {
		delete(gatewayHealth.preferred, authority)
	}
	gatewayHealth.mu.Unlock()
}

func orderedGatewayCandidates(authority string, candidates []string) []string {
	if len(candidates) <= 1 {
		return candidates
	}
	now := time.Now()
	healthy := make([]string, 0, len(candidates))
	cooling := make([]string, 0, len(candidates))
	gatewayHealth.mu.Lock()
	preferred := gatewayHealth.preferred[authority]
	for _, c := range candidates {
		if st, ok := gatewayHealth.states[authority+"|"+c]; ok && st.cooldown.After(now) {
			cooling = append(cooling, c)
		} else {
			healthy = append(healthy, c)
		}
	}
	gatewayHealth.mu.Unlock()
	if preferred != "" {
		for i, c := range healthy {
			if c == preferred && i > 0 {
				copy(healthy[1:i+1], healthy[0:i])
				healthy[0] = preferred
				break
			}
		}
	}
	return append(healthy, cooling...)
}

// GatewayCandidates applies to proxy data only. Control-plane addresses never
// become implicit proxy fallbacks. Custom gateways keep their own destination.
func GatewayCandidates(address string) []string {
	if address == bootstrapAuthority {
		return []string{address, "179.254.186.80:9443", "31.76.52.235:9443", "150.241.83.174:9443"}
	}
	if strings.EqualFold(address, "private.dagami.best:443") {
		return []string{address, "195.209.211.194:443", "48.102.164.96:443"}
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
	if dialer == nil {
		dialer = &net.Dialer{Timeout: 2500 * time.Millisecond, KeepAlive: 30 * time.Second}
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
	candidates := orderedGatewayCandidates(address, GatewayCandidates(address))
	if len(candidates) > 1 {
		return tryGatewayWithHeadStart(ctx, address, candidates, dial, secure)
	}
	conn, err := tryGateway(ctx, candidates, dial, secure)
	if err == nil {
		recordGatewaySuccess(address, candidates[0])
	} else {
		recordGatewayFailure(address, candidates[0])
	}
	return conn, err
}

// Only TLS handshakes race. The caller sends the signed request on one
// connection after certificate validation, and losing sockets are closed.
func tryGatewayWithHeadStart(ctx context.Context, authority string, candidates []string, dial func(context.Context, string) (net.Conn, error), secure func(context.Context, net.Conn) (net.Conn, error)) (net.Conn, error) {
	type result struct {
		address string
		conn    net.Conn
		err     error
	}
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	results := make(chan result, len(candidates))
	for i, candidate := range candidates {
		i, candidate := i, candidate
		go func() {
			if i > 0 {
				timer := time.NewTimer(time.Duration(i) * 250 * time.Millisecond)
				defer timer.Stop()
				select {
				case <-timer.C:
				case <-ctx.Done():
					return
				}
			}
			conn, err := tryGateway(ctx, []string{candidate}, dial, secure)
			if err == nil {
				recordGatewaySuccess(authority, candidate)
			} else if ctx.Err() == nil {
				recordGatewayFailure(authority, candidate)
			}
			select {
			case results <- result{candidate, conn, err}:
			case <-ctx.Done():
				if conn != nil {
					conn.Close()
				}
			}
		}()
	}
	var last error
	received := 0
	for received < len(candidates) {
		select {
		case outcome := <-results:
			received++
			if outcome.err == nil {
				cancel()
				// Close any other connection that completed concurrently in the buffer.
				for {
					select {
					case extra := <-results:
						if extra.conn != nil {
							extra.conn.Close()
						}
					default:
						return outcome.conn, nil
					}
				}
			}
			last = outcome.err
		case <-ctx.Done():
			return nil, ctx.Err()
		}
	}
	return nil, last
}
