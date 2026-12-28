package managed

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

const tunnelIdleTimeout = 2 * time.Hour

type paidBrokerPolicy struct {
	grantsFile string
	upstream   string
	credential string
	mu         sync.Mutex
	modTime    time.Time
	grants     map[string]int64
}

func (p *paidBrokerPolicy) authorized(subject string, now time.Time) bool {
	if subject == "" {
		return false
	}
	p.mu.Lock()
	defer p.mu.Unlock()
	if st, err := os.Stat(p.grantsFile); err == nil && (p.modTime.IsZero() || !st.ModTime().Equal(p.modTime)) {
		if raw, rerr := os.ReadFile(p.grantsFile); rerr == nil && len(raw) <= 1<<20 {
			var parsed map[string]int64
			if json.Unmarshal(raw, &parsed) == nil && parsed != nil {
				p.grants = parsed
				p.modTime = st.ModTime()
			}
		}
	}
	return p.grants[subject] > now.Unix()
}

type Gateway struct {
	replica      *replicaPolicy
	paidBroker   *paidBrokerPolicy
	registry     *registry
	traffic      *trafficMeter
	audience     string
	endpoint     string
	dial         func(context.Context, string, string) (net.Conn, int)
	replay       replayGuard
	redeemReplay replayGuard
	slots        chan struct{}
	controlSlots chan struct{}
}

func (g *Gateway) ConfigurePaidBroker(grantsFile, pilotUpstream, pilotCredential string) error {
	host, port, err := net.SplitHostPort(pilotUpstream)
	portNum, portErr := strconv.Atoi(port)
	cred := strings.TrimSpace(pilotCredential)
	if grantsFile == "" || err != nil || !net.ParseIP(host).IsLoopback() || portErr != nil || portNum < 1 || portNum > 65535 {
		return errors.New("pilot-upstream должен слушать loopback")
	}
	if !strings.HasPrefix(cred, "Basic ") || len(cred) < 20 || strings.ContainsAny(cred, "\r\n") {
		return errors.New("неверный заголовок pilot-credential-file")
	}
	g.paidBroker = &paidBrokerPolicy{
		grantsFile: grantsFile,
		upstream:   pilotUpstream,
		credential: cred,
		grants:     map[string]int64{},
	}
	_ = g.paidBroker.authorized("_warmup_", time.Now())
	return nil
}

func OpenGateway(stateFile, endpoint, upstream, bridgeKey string) (*Gateway, error) {
	u, err := Endpoint(endpoint)
	if err != nil {
		return nil, err
	}
	host, port, err := net.SplitHostPort(upstream)
	key, keyErr := encoding.DecodeString(bridgeKey)
	portNumber, portErr := strconv.Atoi(port)
	if err != nil || !net.ParseIP(host).IsLoopback() || portErr != nil || portNumber < 1 || portNumber > 65535 || keyErr != nil || len(key) != 32 {
		return nil, errors.New("upstream должен слушать loopback и требовать отдельный 32-байтовый ключ")
	}
	r, err := openRegistry(stateFile)
	if err != nil {
		return nil, err
	}
	traffic, err := openTraffic(stateFile + ".traffic.json")
	if err != nil {
		return nil, err
	}
	g := &Gateway{registry: r, traffic: traffic, audience: u.Host, endpoint: u.String(), slots: make(chan struct{}, 1024), controlSlots: make(chan struct{}, 128)}
	g.dial = func(ctx context.Context, login, target string) (net.Conn, int) {
		return dialLegacyWithSubscriber(ctx, upstream, "Dagami-Local "+bridgeKey+"."+login, login, target)
	}
	return g, nil
}

func (g *Gateway) Public(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	if r.TLS == nil {
		w.WriteHeader(http.StatusUpgradeRequired)
		return
	}
	pool := g.controlSlots
	if r.Method == http.MethodConnect {
		pool = g.slots
	}
	if pool != nil {
		select {
		case pool <- struct{}{}:
			defer func() { <-pool }()
		default:
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
	}
	target, header := r.URL.Path, "Authorization"
	if r.Method == http.MethodConnect {
		target, header = r.RequestURI, "Proxy-Authorization"
		if r.ProtoMajor == 2 {
			if r.URL.Path != "" || r.Header.Get(":protocol") != "" {
				w.WriteHeader(http.StatusBadRequest)
				return
			}
			target = r.Host
		}
		host, port, err := net.SplitHostPort(target)
		if err != nil || host == "" || target != r.Host || len(target) > 255 || strings.ContainsAny(host, " /\\@?#\r\n") || (port != "80" && port != "443" && port != "5228") {
			w.WriteHeader(http.StatusBadRequest)
			return
		}
	} else {
		if r.URL.RawQuery != "" || r.Host != g.audience {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		switch {
		case r.Method == http.MethodGet && target == "/v1/config":
			writeJSON(w, gatewayConfig{Endpoint: g.endpoint})
			return
		case r.Method == http.MethodGet && target == "/v1/status":
		case r.Method == http.MethodPost && (target == "/v1/pair" || target == "/v1/redeem"):
			if g.replica != nil {
				w.WriteHeader(http.StatusServiceUnavailable)
				return
			}
		default:
			w.WriteHeader(http.StatusNotFound)
			return
		}
	}
	now := time.Now()
	device := ""
	if values := r.Header.Values(header); len(values) == 1 {
		proof, audience := values[0], g.audience
		if strings.HasPrefix(proof, "Dagami-Paid ") {
			if r.Method != http.MethodConnect {
				w.WriteHeader(http.StatusUnauthorized)
				return
			}
			proof = "Dagami " + strings.TrimPrefix(proof, "Dagami-Paid ")
			audience += "#paid"
			r = r.WithContext(WithPaidPool(r.Context()))
		}
		if r.Method == http.MethodPost && target == "/v1/redeem" {
			// Initial activation can tolerate more clock drift without relaxing CONNECT.
			device = g.redeemReplay.verifyWithin(proof, audience, r.Method, target, now.Unix(), redeemProofWindow)
		} else {
			device = g.replay.verify(proof, audience, r.Method, target, now.Unix())
		}
	}
	if device == "" {
		if r.Method == http.MethodConnect {
			w.WriteHeader(http.StatusProxyAuthRequired)
		} else {
			w.WriteHeader(http.StatusUnauthorized)
		}
		return
	}
	b, active := g.registry.get(device)
	switch r.Method {
	case http.MethodConnect:
		if !active {
			w.WriteHeader(http.StatusProxyAuthRequired)
			return
		}
		g.tunnel(w, r, device, b, target)
	case http.MethodGet:
		writeJSON(w, PairStatus{Active: active})
	case http.MethodPost:
		if target == "/v1/redeem" {
			var input struct {
				Code string `json:"code"`
			}
			if !readJSON(w, r, &input) || !ValidAccessCode(input.Code) {
				w.WriteHeader(http.StatusBadRequest)
				return
			}
			switch g.registry.redeemAccess(input.Code, device) {
			case nil:
				writeJSON(w, PairStatus{Active: true})
			case errPair:
				w.WriteHeader(http.StatusGone)
			case errLimit:
				w.WriteHeader(http.StatusConflict)
			default:
				w.WriteHeader(http.StatusServiceUnavailable)
			}
			return
		}
		code, err := g.registry.pair(device, now)
		if err != nil {
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
		writeJSON(w, PairStatus{Active: code == "", Code: code})
	}
}

type gatewayConfig struct {
	Endpoint string `json:"endpoint"`
}

type PairStatus struct {
	Active bool   `json:"active"`
	Code   string `json:"code,omitempty"`
}

func writeJSON(w http.ResponseWriter, value any) {
	w.Header().Set("Content-Type", "application/json")
	json.NewEncoder(w).Encode(value)
}

func readJSON(w http.ResponseWriter, r *http.Request, input any) bool {
	dec := json.NewDecoder(http.MaxBytesReader(w, r.Body, 1024))
	dec.DisallowUnknownFields()
	var extra any
	return dec.Decode(input) == nil && dec.Decode(&extra) == io.EOF
}

// Private must be served only on a permission-restricted Unix socket.
func (g *Gateway) Private(w http.ResponseWriter, r *http.Request) {
	if r.Method == http.MethodGet && r.URL.Path == "/private/stats" {
		w.Header().Set("Cache-Control", "no-store")
		writeJSON(w, struct {
			keyStats
			trafficSnapshot
		}{g.registry.stats(), g.traffic.snapshot()})
		return
	}
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	var input struct {
		Code    string `json:"code"`
		Subject string `json:"subject"`
		Login   string `json:"login"`
	}
	if !readJSON(w, r, &input) {
		w.WriteHeader(http.StatusBadRequest)
		return
	}
	if r.URL.Path == "/private/issue-access" || r.URL.Path == "/private/rotate-access" {
		code, err := g.registry.issueAccess(binding{input.Subject, input.Login}, r.URL.Path == "/private/rotate-access")
		if err != nil {
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
		w.Header().Set("Cache-Control", "no-store")
		writeJSON(w, PairStatus{Code: code})
		return
	}
	if r.URL.Path == "/private/revoke" && subjectPattern.MatchString(input.Subject) {
		if g.registry.revoke(input.Subject) != nil {
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
		w.WriteHeader(http.StatusNoContent)
		return
	}
	if r.URL.Path != "/private/pending" && r.URL.Path != "/private/approve" {
		w.WriteHeader(http.StatusNotFound)
		return
	}
	code, err := encoding.DecodeString(input.Code)
	if err != nil || len(code) != 32 || !g.registry.pendingExists(input.Code, time.Now()) {
		w.WriteHeader(http.StatusGone)
		return
	}
	if r.URL.Path == "/private/approve" {
		err = g.registry.approve(input.Code, binding{input.Subject, input.Login}, time.Now())
		if err != nil {
			status := http.StatusServiceUnavailable
			if errors.Is(err, errPair) {
				status = http.StatusGone
			} else if errors.Is(err, errLimit) {
				status = http.StatusConflict
			}
			w.WriteHeader(status)
			return
		}
	}
	w.WriteHeader(http.StatusNoContent)
}

func (g *Gateway) dialForBinding(ctx context.Context, b binding, target string) (net.Conn, int) {
	if g.paidBroker != nil && PaidPool(ctx) {
		if !g.paidBroker.authorized(b.Subject, time.Now()) {
			return nil, http.StatusForbidden
		}
		sub := b.Subject
		if sub == "" {
			sub = b.Login
		}
		dialOnce := func() (net.Conn, int) {
			return dialLegacyWithSubscriber(ctx, g.paidBroker.upstream, g.paidBroker.credential, sub, target)
		}
		conn, status := dialOnce()
		if conn != nil || status != http.StatusBadGateway || ctx.Err() != nil {
			return conn, status
		}
		if deadline, ok := ctx.Deadline(); ok && time.Until(deadline) < 2*time.Second {
			return nil, status
		}
		return dialOnce()
	}
	return g.dialWithRetry(ctx, b.Login, target)
}

func (g *Gateway) dialWithRetry(ctx context.Context, login, target string) (net.Conn, int) {
	conn, status := g.dial(ctx, login, target)
	if conn != nil || status != http.StatusBadGateway || ctx.Err() != nil {
		return conn, status
	}
	if deadline, ok := ctx.Deadline(); ok && time.Until(deadline) < 2*time.Second {
		return nil, status
	}
	return g.dial(ctx, login, target)
}

func (g *Gateway) tunnel(w http.ResponseWriter, r *http.Request, device string, b binding, target string) {
	if r.ProtoMajor == 2 {
		g.tunnelHTTP2(w, r, device, b, target)
		return
	}
	hijacker, ok := w.(http.Hijacker)
	if !ok {
		w.WriteHeader(http.StatusServiceUnavailable)
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 8*time.Second)
	defer cancel()
	upstream, status := g.dialForBinding(ctx, b, target)
	if upstream == nil {
		w.WriteHeader(status)
		return
	}
	defer upstream.Close()
	client, rw, err := hijacker.Hijack()
	if err != nil {
		return
	}
	defer client.Close()
	if !g.registry.track(device, b, client, upstream) {
		rw.WriteString("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n")
		rw.Flush()
		return
	}
	defer g.registry.untrack(device, client)
	clientIdle := newIdleDeadline(tunnelIdleTimeout, client.SetDeadline)
	upstreamIdle := newIdleDeadline(tunnelIdleTimeout, upstream.SetDeadline)
	defer clientIdle.stop()
	defer upstreamIdle.stop()
	touch := func() {
		clientIdle.touch()
		upstreamIdle.touch()
	}
	if _, err = rw.WriteString("HTTP/1.1 200 Connection Established\r\n\r\n"); err != nil || rw.Flush() != nil {
		return
	}
	finished := make(chan struct{})
	go func() {
		defer close(finished)
		relay(upstream, &activityReader{rw.Reader, touch}, client, &g.traffic.upload)
	}()
	relay(client, &activityReader{upstream, touch}, upstream, &g.traffic.download)
	clientIdle.stop()
	upstreamIdle.stop()
	drain := time.Now().Add(5 * time.Second)
	client.SetReadDeadline(drain)
	upstream.SetWriteDeadline(drain)
	<-finished
}

type flushWriter struct {
	writer  http.ResponseWriter
	control *http.ResponseController
}

func (w flushWriter) Write(data []byte) (int, error) {
	if err := w.control.SetWriteDeadline(time.Now().Add(15 * time.Second)); err != nil {
		return 0, err
	}
	n, err := w.writer.Write(data)
	if err == nil {
		err = w.control.Flush()
	}
	if err == nil {
		// The write timeout bounds flow-control stalls, not idle streams.
		err = w.control.SetWriteDeadline(time.Time{})
	}
	return n, err
}

func (g *Gateway) tunnelHTTP2(w http.ResponseWriter, r *http.Request, device string, b binding, target string) {
	control := http.NewResponseController(w)
	clientIdle := newIdleDeadline(tunnelIdleTimeout, control.SetReadDeadline)
	if clientIdle.err != nil || control.SetWriteDeadline(time.Time{}) != nil {
		clientIdle.stop()
		w.WriteHeader(http.StatusServiceUnavailable)
		return
	}
	defer clientIdle.stop()
	ctx, cancel := context.WithTimeout(r.Context(), 8*time.Second)
	upstream, status := g.dialForBinding(ctx, b, target)
	cancel()
	if upstream == nil {
		w.WriteHeader(status)
		return
	}
	defer upstream.Close()
	stop := context.AfterFunc(r.Context(), func() { upstream.Close() })
	defer stop()
	if !g.registry.track(device, b, r.Body, upstream) {
		w.WriteHeader(http.StatusForbidden)
		return
	}
	defer g.registry.untrack(device, r.Body)
	upstreamIdle := newIdleDeadline(tunnelIdleTimeout, upstream.SetDeadline)
	defer upstreamIdle.stop()
	touch := func() {
		clientIdle.touch()
		upstreamIdle.touch()
	}
	if control.SetWriteDeadline(time.Now().Add(15*time.Second)) != nil {
		return
	}
	w.WriteHeader(http.StatusOK)
	if control.Flush() != nil || control.SetWriteDeadline(time.Time{}) != nil {
		return
	}
	finished := make(chan struct{})
	go func() {
		defer close(finished)
		relay(upstream, &activityReader{r.Body, touch}, upstream, &g.traffic.upload)
	}()
	io.Copy(meteredWriter{flushWriter{w, control}, &g.traffic.download}, &activityReader{upstream, touch})
	clientIdle.stop()
	upstreamIdle.stop()
	upstream.Close()
	r.Body.Close()
	<-finished
}

type idleDeadline struct {
	timeout  time.Duration
	interval time.Duration
	last     atomic.Int64
	mu       sync.Mutex
	stopped  bool
	set      func(time.Time) error
	err      error
}

func newIdleDeadline(timeout time.Duration, set func(time.Time) error) *idleDeadline {
	interval := timeout / 4
	if interval > time.Minute {
		interval = time.Minute
	}
	d := &idleDeadline{timeout: timeout, interval: interval, set: set}
	now := time.Now()
	d.last.Store(now.UnixNano())
	d.err = set(now.Add(timeout))
	return d
}

func (d *idleDeadline) touch() {
	now := time.Now().UnixNano()
	last := d.last.Load()
	if now-last < int64(d.interval) {
		return
	}
	if !d.last.CompareAndSwap(last, now) {
		return
	}
	d.mu.Lock()
	if !d.stopped {
		_ = d.set(time.Unix(0, now).Add(d.timeout))
	}
	d.mu.Unlock()
}

func (d *idleDeadline) stop() {
	d.mu.Lock()
	d.stopped = true
	d.mu.Unlock()
}

type activityReader struct {
	io.Reader
	touch func()
}

func (r *activityReader) Read(p []byte) (int, error) {
	n, err := r.Reader.Read(p)
	if n > 0 {
		r.touch()
	}
	return n, err
}

func (g *Gateway) FlushTraffic() error {
	return g.traffic.flush()
}

func (g *Gateway) CloseTunnels() {
	g.registry.closeTunnels()
}

func relay(dst net.Conn, src io.Reader, source net.Conn, count *atomic.Uint64) {
	if _, err := io.Copy(meteredWriter{dst, count}, src); err != nil {
		dst.Close()
		source.Close()
		return
	}
	if half, ok := dst.(interface{ CloseWrite() error }); ok {
		half.CloseWrite()
	} else {
		dst.Close()
	}
}

type bufferedConn struct {
	net.Conn
	reader io.Reader
}

func (c *bufferedConn) Read(data []byte) (int, error) { return c.reader.Read(data) }
func (c *bufferedConn) CloseWrite() error {
	if half, ok := c.Conn.(interface{ CloseWrite() error }); ok {
		return half.CloseWrite()
	}
	return nil
}

func dialLegacy(ctx context.Context, address, auth, target string) (net.Conn, int) {
	return dialLegacyWithSubscriber(ctx, address, auth, "", target)
}

func dialLegacyWithSubscriber(ctx context.Context, address, auth, subscriber, target string) (net.Conn, int) {
	conn, err := (&net.Dialer{KeepAlive: 30 * time.Second}).DialContext(ctx, "tcp", address)
	if err != nil {
		return nil, http.StatusBadGateway
	}
	stopCancel := context.AfterFunc(ctx, func() { conn.Close() })
	defer stopCancel()
	if deadline, ok := ctx.Deadline(); ok {
		conn.SetDeadline(deadline)
	}
	pool := ""
	if PaidPool(ctx) {
		pool = "X-Dagami-Pool: paid\r\n"
		if subscriber != "" && !strings.ContainsAny(subscriber, " \t\r\n") {
			pool += "X-Dagami-Subscriber: " + subscriber + "\r\n"
		}
	}
	if _, err = fmt.Fprintf(conn, "CONNECT %s HTTP/1.1\r\nHost: %s\r\nProxy-Authorization: %s\r\n%s\r\n", target, target, auth, pool); err != nil {
		conn.Close()
		return nil, http.StatusBadGateway
	}
	// Do not let a malformed local proxy response allocate an unbounded header.
	limited := &io.LimitedReader{R: conn, N: 16 << 10}
	reader := bufio.NewReader(limited)
	response, err := http.ReadResponse(reader, &http.Request{Method: http.MethodConnect})
	if !stopCancel() {
		if response != nil && response.Body != nil {
			response.Body.Close()
		}
		conn.Close()
		return nil, http.StatusBadGateway
	}
	if err != nil || response.StatusCode != http.StatusOK {
		if response != nil && response.Body != nil {
			response.Body.Close()
		}
		conn.Close()
		if err == nil && (response.StatusCode == 403 || response.StatusCode == 407 || response.StatusCode == 503) {
			return nil, response.StatusCode
		}
		return nil, http.StatusBadGateway
	}
	var buffered []byte
	if reader.Buffered() > 0 {
		data, _ := reader.Peek(reader.Buffered())
		buffered = append(buffered, data...)
	}
	if response.Body != nil {
		response.Body.Close()
	}
	if len(buffered) == 0 {
		return conn, http.StatusOK
	}
	return &bufferedConn{conn, io.MultiReader(bytes.NewReader(buffered), conn)}, http.StatusOK
}
