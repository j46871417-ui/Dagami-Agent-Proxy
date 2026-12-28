// dagami-pulsar-gateway terminates TLS for private.dagami.best (via RU ingress
// PROXY protocol or direct TLS), serves authenticated HTTP CONNECT tunnels for
// paid subscribers with per-account sticky exit pinning across the paid proxy
// pool, and forwards ordinary HTTP/DoH requests transparently to local Nginx.
package main

import (
	"bufio"
	"bytes"
	"context"
	"crypto/sha256"
	"crypto/tls"
	"encoding/base64"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"os/signal"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"

	"dagami.local/agentproxy/internal/managed"
	"dagami.local/agentproxy/internal/portable"
)

const (
	maxProxyHeaderBytes   = 536
	maxConnectHeaderBytes = 16384
	tunnelIdleLimit       = 2 * time.Hour
	exitCooldownDuration  = 25 * time.Second
	subscriberPinTTL      = 6 * time.Hour
	defaultMaxPerAccount  = 32
	defaultMaxClientsExit = 10
	defaultMaxConnsExit   = 64
)

var (
	proxyV2Sig   = []byte("\r\n\r\n\x00\r\nQUIT\n")
	tokenPattern = regexp.MustCompile(`^[A-Za-z0-9_-]{43}$`)
	hostPattern  = regexp.MustCompile(`^[a-z0-9.-]+$`)
)

type grantAccount struct {
	Expires      int64  `json:"expires"`
	Location     string `json:"location"`
	AssignedExit string `json:"assigned_exit"`
}

type grantDevice struct {
	Account  int    `json:"account"`
	ID       string `json:"id"`
	Location string `json:"location"`
}

type grantSnapshot struct {
	Version  int                     `json:"version"`
	Accounts map[string]grantAccount `json:"accounts"`
	Devices  map[string]grantDevice  `json:"devices"`
}

type proxyEntryRaw struct {
	Name      string `json:"name"`
	Proxy     string `json:"proxy"`
	ExpiresAt string `json:"expires_at,omitempty"`
}

type proxyPoolFile struct {
	MaxClientsPerExit int             `json:"max_clients_per_exit"`
	MaxConnsPerExit   int             `json:"max_conns_per_exit"`
	MaxConnsPerClient int             `json:"max_conns_per_client"`
	Proxies           []proxyEntryRaw `json:"proxies"`
}

type healthFile struct {
	Proxies map[string]struct {
		OK bool `json:"ok"`
	} `json:"proxies"`
}

type exitNode struct {
	Name      string
	URL       *url.URL
	ExpiresAt time.Time
}

type certReloader struct {
	certFile string
	keyFile  string
	mu       sync.Mutex
	certMod  time.Time
	keyMod   time.Time
	lastStat time.Time
	cached   *tls.Certificate
}

func newCertReloader(certFile, keyFile string) (*certReloader, error) {
	r := &certReloader{certFile: certFile, keyFile: keyFile}
	if _, err := r.get(time.Now()); err != nil {
		return nil, err
	}
	return r, nil
}

func (r *certReloader) get(now time.Time) (*tls.Certificate, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.cached != nil && now.Sub(r.lastStat) < 30*time.Second {
		return r.cached, nil
	}
	r.lastStat = now
	cs, err1 := os.Stat(r.certFile)
	ks, err2 := os.Stat(r.keyFile)
	if err1 != nil || err2 != nil {
		if r.cached != nil {
			return r.cached, nil
		}
		if err1 != nil {
			return nil, err1
		}
		return nil, err2
	}
	if r.cached != nil && cs.ModTime().Equal(r.certMod) && ks.ModTime().Equal(r.keyMod) {
		return r.cached, nil
	}
	pair, err := tls.LoadX509KeyPair(r.certFile, r.keyFile)
	if err != nil {
		if r.cached != nil {
			return r.cached, nil
		}
		return nil, err
	}
	r.cached = &pair
	r.certMod = cs.ModTime()
	r.keyMod = ks.ModTime()
	return r.cached, nil
}

type activeTunnel struct {
	account    int
	deviceHash string
	client     net.Conn
	upstream   net.Conn
}

type subscriberPin struct {
	exitName string
	lastSeen time.Time
}

type pulsarGateway struct {
	webProxyAddr  string
	webDirectAddr string
	grantsFile    string
	proxiesFile   string
	healthFile    string
	statsFile     string

	domainCert *certReloader
	ipCert     *certReloader

	mu                sync.Mutex
	grantsMod         time.Time
	grants            grantSnapshot
	proxiesMod        time.Time
	exits             []exitNode
	healthMod         time.Time
	health            map[string]bool
	cooldownUntil     map[string]time.Time
	subscriberPins    map[int]subscriberPin
	exitActiveConns   map[string]int
	accountConns      map[int]int
	maxClientsPerExit int
	maxConnsPerExit   int
	maxConnsAccount   int
	tunnels           map[*activeTunnel]struct{}
	closing           bool

	slots         chan struct{}
	uploadBytes   atomic.Uint64
	downloadBytes atomic.Uint64
	totalConnects atomic.Uint64
	authFailures  atomic.Uint64
}

func newPulsarGateway(webProxy, webDirect, grantsFile, proxiesFile, healthFile, statsFile string, domainCert, ipCert *certReloader) (*pulsarGateway, error) {
	g := &pulsarGateway{
		webProxyAddr:      webProxy,
		webDirectAddr:     webDirect,
		grantsFile:        grantsFile,
		proxiesFile:       proxiesFile,
		healthFile:        healthFile,
		statsFile:         statsFile,
		domainCert:        domainCert,
		ipCert:            ipCert,
		grants:            grantSnapshot{Accounts: map[string]grantAccount{}, Devices: map[string]grantDevice{}},
		health:            map[string]bool{},
		cooldownUntil:     map[string]time.Time{},
		subscriberPins:    map[int]subscriberPin{},
		exitActiveConns:   map[string]int{},
		accountConns:      map[int]int{},
		maxClientsPerExit: defaultMaxClientsExit,
		maxConnsPerExit:   defaultMaxConnsExit,
		maxConnsAccount:   defaultMaxPerAccount,
		tunnels:           map[*activeTunnel]struct{}{},
		slots:             make(chan struct{}, 1024),
	}
	if err := g.reloadProxies(time.Now()); err != nil {
		return nil, err
	}
	_ = g.reloadHealth()
	_ = g.reloadGrants(time.Now())
	return g, nil
}

func (g *pulsarGateway) tlsConfig() *tls.Config {
	return &tls.Config{
		MinVersion: tls.VersionTLS12,
		NextProtos: []string{"http/1.1"},
		GetCertificate: func(hello *tls.ClientHelloInfo) (*tls.Certificate, error) {
			now := time.Now()
			sni := strings.ToLower(strings.TrimSpace(hello.ServerName))
			if g.ipCert != nil && (sni == "" || net.ParseIP(sni) != nil) {
				if c, err := g.ipCert.get(now); err == nil && c != nil {
					return c, nil
				}
			}
			return g.domainCert.get(now)
		},
	}
}

func (g *pulsarGateway) reloadProxies(now time.Time) error {
	st, err := os.Stat(g.proxiesFile)
	if err != nil {
		return err
	}
	g.mu.Lock()
	unchanged := !g.proxiesMod.IsZero() && st.ModTime().Equal(g.proxiesMod)
	g.mu.Unlock()
	if unchanged {
		return nil
	}
	raw, err := os.ReadFile(g.proxiesFile)
	if err != nil {
		return err
	}
	var entries []proxyEntryRaw
	maxClients := defaultMaxClientsExit
	maxConns := defaultMaxConnsExit
	maxPerClient := defaultMaxPerAccount
	var wrapper proxyPoolFile
	if json.Unmarshal(raw, &wrapper) == nil && len(wrapper.Proxies) > 0 {
		entries = wrapper.Proxies
		if wrapper.MaxClientsPerExit >= 1 {
			maxClients = wrapper.MaxClientsPerExit
		}
		if wrapper.MaxConnsPerExit >= 1 {
			maxConns = wrapper.MaxConnsPerExit
		}
		if wrapper.MaxConnsPerClient >= 1 {
			maxPerClient = wrapper.MaxConnsPerClient
		}
	} else if err := json.Unmarshal(raw, &entries); err != nil {
		return err
	}
	parsed := make([]exitNode, 0, len(entries))
	validNames := map[string]bool{}
	for _, item := range entries {
		u, err := portable.ParseProxy(strings.TrimSpace(item.Proxy))
		if err != nil || u == nil {
			continue
		}
		name := strings.TrimSpace(item.Name)
		if name == "" {
			name = u.Host
		}
		var exp time.Time
		if s := strings.TrimSpace(item.ExpiresAt); s != "" {
			if ts, perr := time.Parse(time.RFC3339Nano, strings.Replace(s, "Z", "+00:00", 1)); perr == nil {
				exp = ts
			} else if ts2, perr2 := time.Parse(time.RFC3339, s); perr2 == nil {
				exp = ts2
			}
		}
		parsed = append(parsed, exitNode{Name: name, URL: u, ExpiresAt: exp})
		validNames[name] = true
	}
	if len(parsed) == 0 {
		return errors.New("no valid paid proxy exits in configuration")
	}
	g.mu.Lock()
	g.exits = parsed
	g.proxiesMod = st.ModTime()
	g.maxClientsPerExit = maxClients
	g.maxConnsPerExit = maxConns
	if maxPerClient >= 8 {
		g.maxConnsAccount = maxPerClient
	}
	for k := range g.cooldownUntil {
		if !validNames[k] {
			delete(g.cooldownUntil, k)
		}
	}
	for acc, pin := range g.subscriberPins {
		if !validNames[pin.exitName] || now.Sub(pin.lastSeen) > subscriberPinTTL {
			delete(g.subscriberPins, acc)
		}
	}
	g.mu.Unlock()
	return nil
}

func (g *pulsarGateway) reloadHealth() error {
	if g.healthFile == "" {
		return nil
	}
	st, err := os.Stat(g.healthFile)
	if err != nil {
		return err
	}
	g.mu.Lock()
	unchanged := !g.healthMod.IsZero() && st.ModTime().Equal(g.healthMod)
	g.mu.Unlock()
	if unchanged {
		return nil
	}
	raw, err := os.ReadFile(g.healthFile)
	if err != nil {
		return err
	}
	var hf healthFile
	if err := json.Unmarshal(raw, &hf); err != nil {
		return err
	}
	next := make(map[string]bool, len(hf.Proxies))
	for k, v := range hf.Proxies {
		next[k] = v.OK
	}
	g.mu.Lock()
	g.health = next
	g.healthMod = st.ModTime()
	g.mu.Unlock()
	return nil
}

func (g *pulsarGateway) reloadGrants(now time.Time) error {
	st, err := os.Stat(g.grantsFile)
	if err != nil {
		return err
	}
	g.mu.Lock()
	unchanged := !g.grantsMod.IsZero() && st.ModTime().Equal(g.grantsMod)
	g.mu.Unlock()
	if unchanged {
		return nil
	}
	raw, err := os.ReadFile(g.grantsFile)
	if err != nil {
		return err
	}
	var snap grantSnapshot
	if err := json.Unmarshal(raw, &snap); err != nil {
		return err
	}
	if snap.Accounts == nil {
		snap.Accounts = map[string]grantAccount{}
	}
	if snap.Devices == nil {
		snap.Devices = map[string]grantDevice{}
	}
	nowUnix := now.Unix()
	var evicted []*activeTunnel
	g.mu.Lock()
	g.grants = snap
	g.grantsMod = st.ModTime()
	for tun := range g.tunnels {
		dev, okDev := snap.Devices[tun.deviceHash]
		acc, okAcc := snap.Accounts[strconv.Itoa(tun.account)]
		if !okDev || !okAcc || dev.Account != tun.account || (acc.Expires != 0 && acc.Expires <= nowUnix) {
			evicted = append(evicted, tun)
		}
	}
	g.mu.Unlock()
	for _, tun := range evicted {
		tun.client.Close()
		tun.upstream.Close()
	}
	return nil
}

func (g *pulsarGateway) Refresh(now time.Time) {
	_ = g.reloadProxies(now)
	_ = g.reloadHealth()
	_ = g.reloadGrants(now)
}

func (g *pulsarGateway) authenticateBasic(header string, now time.Time) (accountID int, deviceHash string, assignedExit string, ok bool) {
	if !strings.HasPrefix(header, "Basic ") || len(header) > 512 {
		return 0, "", "", false
	}
	decoded, err := base64.StdEncoding.DecodeString(strings.TrimSpace(header[len("Basic "):]))
	if err != nil {
		return 0, "", "", false
	}
	creds := string(decoded)
	sep := strings.IndexByte(creds, ':')
	if sep <= 0 {
		return 0, "", "", false
	}
	user, token := creds[:sep], creds[sep+1:]
	if !tokenPattern.MatchString(token) {
		return 0, "", "", false
	}
	wantAccount := 0
	if strings.HasPrefix(user, "dgmp_") {
		id, err := strconv.Atoi(strings.TrimPrefix(user, "dgmp_"))
		if err != nil || id <= 0 {
			return 0, "", "", false
		}
		wantAccount = id
	} else if user != "dagami" {
		return 0, "", "", false
	}

	sum := sha256.Sum256([]byte(token))
	hashHex := hex.EncodeToString(sum[:])
	nowUnix := now.Unix()

	g.mu.Lock()
	defer g.mu.Unlock()
	dev, okDev := g.grants.Devices[hashHex]
	if !okDev || dev.Account <= 0 {
		return 0, "", "", false
	}
	if wantAccount != 0 && dev.Account != wantAccount {
		return 0, "", "", false
	}
	acc, okAcc := g.grants.Accounts[strconv.Itoa(dev.Account)]
	if !okAcc {
		return 0, "", "", false
	}
	if acc.Expires != 0 && acc.Expires <= nowUnix {
		return 0, "", "", false
	}
	return dev.Account, hashHex, acc.AssignedExit, true
}

func subscriberRendezvousScore(accountID int, exitName string) [32]byte {
	return sha256.Sum256([]byte("dagami-paid-sub:" + strconv.Itoa(accountID) + ":" + exitName))
}

func (g *pulsarGateway) orderedExitsForSubscriber(accountID int, assignedExit string, now time.Time) []exitNode {
	g.mu.Lock()
	defer g.mu.Unlock()

	for acc, pin := range g.subscriberPins {
		if now.Sub(pin.lastSeen) > subscriberPinTTL && g.accountConns[acc] <= 0 {
			delete(g.subscriberPins, acc)
		}
	}
	pinnedCounts := make(map[string]int, len(g.exits))
	for _, pin := range g.subscriberPins {
		pinnedCounts[pin.exitName]++
	}
	preferred := assignedExit
	if pin, ok := g.subscriberPins[accountID]; ok && preferred == "" {
		preferred = pin.exitName
	} else if ok && assignedExit != "" && pin.exitName != assignedExit {
		// If admin/cabinet assigned a specific exit, prefer assignedExit when healthy,
		// otherwise keep runtime failover pin.
		if h, known := g.health[assignedExit]; (!known || h) && !now.Before(g.cooldownUntil[assignedExit]) {
			preferred = assignedExit
		} else {
			preferred = pin.exitName
		}
	}

	type scored struct {
		node  exitNode
		tier  int
		conns int
		score [32]byte
	}
	candidates := make([]scored, 0, len(g.exits))
	for _, ex := range g.exits {
		if !ex.ExpiresAt.IsZero() && !now.Before(ex.ExpiresAt) {
			continue
		}
		cooling := now.Before(g.cooldownUntil[ex.Name])
		hVal, hKnown := g.health[ex.Name]
		conns := g.exitActiveConns[ex.Name]
		clients := pinnedCounts[ex.Name]
		isPref := preferred != "" && ex.Name == preferred
		atCap := (!isPref && clients >= g.maxClientsPerExit) || conns >= g.maxConnsPerExit

		tier := 5
		switch {
		case isPref && (!hKnown || hVal) && !cooling && conns < g.maxConnsPerExit:
			tier = 0
		case hKnown && hVal && !cooling && !atCap:
			tier = 1
		case !hKnown && !cooling && !atCap:
			tier = 2
		case (!hKnown || hVal) && !cooling:
			tier = 3
		case (!hKnown || hVal) && cooling:
			tier = 4
		default:
			tier = 5
		}
		candidates = append(candidates, scored{
			node:  ex,
			tier:  tier,
			conns: conns,
			score: subscriberRendezvousScore(accountID, ex.Name),
		})
	}
	sort.Slice(candidates, func(i, j int) bool {
		if candidates[i].tier != candidates[j].tier {
			return candidates[i].tier < candidates[j].tier
		}
		cmp := bytes.Compare(candidates[i].score[:], candidates[j].score[:])
		if cmp != 0 {
			return cmp > 0
		}
		return candidates[i].conns < candidates[j].conns
	})
	out := make([]exitNode, len(candidates))
	for i, c := range candidates {
		out[i] = c.node
	}
	return out
}

func validConnectTarget(rawTarget string) (string, int, bool) {
	host, portStr, err := net.SplitHostPort(rawTarget)
	if err != nil || host == "" || len(rawTarget) > 255 {
		return "", 0, false
	}
	port, err := strconv.Atoi(portStr)
	if err != nil {
		return "", 0, false
	}
	switch port {
	case 80, 443, 5228, 8080, 8443:
	default:
		return "", 0, false
	}
	clean := strings.ToLower(strings.TrimSuffix(host, "."))
	if ip := net.ParseIP(clean); ip != nil {
		if !managed.PublicDestination(ip) {
			return "", 0, false
		}
		return clean, port, true
	}
	if !strings.Contains(clean, ".") || len(clean) > 253 || !hostPattern.MatchString(clean) {
		return "", 0, false
	}
	if clean == "localhost" || strings.HasSuffix(clean, ".localhost") || strings.HasSuffix(clean, ".local") || strings.HasSuffix(clean, ".internal") {
		return "", 0, false
	}
	return clean, port, true
}

func parseOptionalProxyHeader(r *bufio.Reader) (string, error) {
	peek12, err := r.Peek(12)
	if err != nil && len(peek12) < 6 {
		return "", err
	}
	if bytes.HasPrefix(peek12, []byte("PROXY ")) {
		line, err := r.ReadString('\n')
		if err != nil || len(line) > 128 {
			return "", errors.New("invalid PROXY v1 header")
		}
		fields := strings.Fields(line)
		if len(fields) >= 6 && (fields[1] == "TCP4" || fields[1] == "TCP6") {
			if ip := net.ParseIP(fields[2]); ip != nil {
				return ip.String(), nil
			}
		}
		return "", nil
	}
	if len(peek12) == 12 && bytes.Equal(peek12, proxyV2Sig) {
		hdr := make([]byte, 16)
		if _, err := io.ReadFull(r, hdr); err != nil {
			return "", err
		}
		verCmd := hdr[12]
		famProto := hdr[13]
		addrLen := int(binary.BigEndian.Uint16(hdr[14:16]))
		if (verCmd&0xF0) != 0x20 || 16+addrLen > maxProxyHeaderBytes {
			return "", errors.New("invalid PROXY v2 header")
		}
		payload := make([]byte, addrLen)
		if _, err := io.ReadFull(r, payload); err != nil {
			return "", err
		}
		if (verCmd & 0x0F) == 0x01 {
			fam := (famProto & 0xF0) >> 4
			if fam == 0x1 && len(payload) >= 12 {
				return net.IP(payload[:4]).String(), nil
			}
			if fam == 0x2 && len(payload) >= 36 {
				return net.IP(payload[:16]).String(), nil
			}
		}
		return "", nil
	}
	return "", nil
}

type bufferedNetConn struct {
	net.Conn
	r *bufio.Reader
}

func (c *bufferedNetConn) Read(p []byte) (int, error) { return c.r.Read(p) }
func (c *bufferedNetConn) CloseWrite() error {
	if cw, ok := c.Conn.(interface{ CloseWrite() error }); ok {
		return cw.CloseWrite()
	}
	return nil
}

func (g *pulsarGateway) ServeConn(raw net.Conn, expectProxyHeader bool) {
	defer raw.Close()
	select {
	case g.slots <- struct{}{}:
		defer func() { <-g.slots }()
	default:
		return
	}

	_ = raw.SetDeadline(time.Now().Add(10 * time.Second))
	br := bufio.NewReaderSize(raw, 4096)
	clientIP := ""
	if expectProxyHeader {
		ip, err := parseOptionalProxyHeader(br)
		if err != nil {
			return
		}
		clientIP = ip
	} else if addr, ok := raw.RemoteAddr().(*net.TCPAddr); ok && !addr.IP.IsLoopback() {
		clientIP = addr.IP.String()
	}

	tlsConn := tls.Server(&bufferedNetConn{Conn: raw, r: br}, g.tlsConfig())
	if err := tlsConn.Handshake(); err != nil {
		return
	}
	defer tlsConn.Close()
	sni := tlsConn.ConnectionState().ServerName

	_ = tlsConn.SetReadDeadline(time.Now().Add(10 * time.Second))
	tlsReader := bufio.NewReaderSize(tlsConn, 8192)
	peek8, err := tlsReader.Peek(8)
	if err != nil && len(peek8) == 0 {
		return
	}
	if !bytes.EqualFold(peek8, []byte("CONNECT ")) {
		g.forwardToWebNginx(tlsConn, tlsReader, clientIP, sni, expectProxyHeader)
		return
	}
	g.handleConnect(tlsConn, tlsReader)
}

func (g *pulsarGateway) forwardToWebNginx(client *tls.Conn, clientReader *bufio.Reader, clientIP, sni string, useProxyProto bool) {
	targetAddr := g.webDirectAddr
	ip := net.ParseIP(clientIP)
	sendProxy := useProxyProto && g.webProxyAddr != "" && ip != nil
	if sendProxy {
		targetAddr = g.webProxyAddr
	}
	backendRaw, err := net.DialTimeout("tcp", targetAddr, 4*time.Second)
	if err != nil {
		return
	}
	defer backendRaw.Close()
	_ = backendRaw.SetDeadline(time.Now().Add(10 * time.Second))
	if sendProxy {
		proto := "TCP4"
		localLoop := "127.0.0.1"
		if ip.To4() == nil {
			proto = "TCP6"
			localLoop = "::1"
		}
		if _, err := fmt.Fprintf(backendRaw, "PROXY %s %s %s 54321 443\r\n", proto, ip.String(), localLoop); err != nil {
			return
		}
	}
	serverName := sni
	if serverName == "" && sendProxy {
		serverName = "private.dagami.best"
	}
	backendTLS := tls.Client(backendRaw, &tls.Config{
		ServerName:         serverName,
		InsecureSkipVerify: true, // Loopback-only Nginx listener on 127.0.0.1
		MinVersion:         tls.VersionTLS12,
	})
	if err := backendTLS.Handshake(); err != nil {
		return
	}
	defer backendTLS.Close()

	_ = client.SetDeadline(time.Time{})
	_ = backendTLS.SetDeadline(time.Time{})

	if n := clientReader.Buffered(); n > 0 {
		buf, _ := clientReader.Peek(n)
		if _, err := backendTLS.Write(buf); err != nil {
			return
		}
		_, _ = clientReader.Discard(n)
	}

	done := make(chan struct{})
	go func() {
		defer close(done)
		_, _ = io.Copy(backendTLS, clientReader)
		_ = backendTLS.CloseWrite()
	}()
	_, _ = io.Copy(client, backendTLS)
	_ = client.CloseWrite()
	drain := time.Now().Add(3 * time.Second)
	_ = client.SetReadDeadline(drain)
	_ = backendTLS.SetWriteDeadline(drain)
	<-done
}

func writeConnectError(w io.Writer, status int, extraHeader string) {
	text := http.StatusText(status)
	if text == "" {
		text = "Proxy Error"
	}
	_, _ = fmt.Fprintf(w, "HTTP/1.1 %d %s\r\n%sCache-Control: no-store\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", status, text, extraHeader)
}

func (g *pulsarGateway) handleConnect(client *tls.Conn, reader *bufio.Reader) {
	var header []byte
	for len(header) < maxConnectHeaderBytes {
		line, err := reader.ReadSlice('\n')
		if err != nil {
			writeConnectError(client, http.StatusRequestHeaderFieldsTooLarge, "")
			return
		}
		header = append(header, line...)
		if bytes.HasSuffix(header, []byte("\r\n\r\n")) {
			break
		}
	}
	if !bytes.HasSuffix(header, []byte("\r\n\r\n")) {
		writeConnectError(client, http.StatusRequestHeaderFieldsTooLarge, "")
		return
	}
	req, err := http.ReadRequest(bufio.NewReader(bytes.NewReader(header)))
	if err != nil || req.Method != http.MethodConnect {
		writeConnectError(client, http.StatusBadRequest, "")
		return
	}
	now := time.Now()
	g.Refresh(now)

	authValues := req.Header.Values("Proxy-Authorization")
	if len(authValues) != 1 {
		g.authFailures.Add(1)
		writeConnectError(client, http.StatusProxyAuthRequired, "Proxy-Authenticate: Basic realm=\"Dagami Paid Proxy\"\r\n")
		return
	}
	accountID, devHash, assignedExit, ok := g.authenticateBasic(authValues[0], now)
	if !ok {
		g.authFailures.Add(1)
		writeConnectError(client, http.StatusProxyAuthRequired, "Proxy-Authenticate: Basic realm=\"Dagami Paid Proxy\"\r\n")
		return
	}
	targetHost, targetPort, ok := validConnectTarget(req.Host)
	if !ok || req.RequestURI != req.Host {
		writeConnectError(client, http.StatusForbidden, "")
		return
	}

	g.mu.Lock()
	if g.closing || g.accountConns[accountID] >= g.maxConnsAccount {
		g.mu.Unlock()
		writeConnectError(client, http.StatusTooManyRequests, "")
		return
	}
	g.accountConns[accountID]++
	g.mu.Unlock()
	defer func() {
		g.mu.Lock()
		if g.accountConns[accountID] <= 1 {
			delete(g.accountConns, accountID)
		} else {
			g.accountConns[accountID]--
		}
		g.mu.Unlock()
	}()

	candidates := g.orderedExitsForSubscriber(accountID, assignedExit, now)
	if len(candidates) == 0 {
		writeConnectError(client, http.StatusServiceUnavailable, "")
		return
	}

	var upstream net.Conn
	var chosenExit string
	for _, ex := range candidates {
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		conn, dialErr := portable.DialUpstreamProxy(ctx, ex.URL, targetHost, targetPort)
		cancel()
		if dialErr == nil {
			upstream = conn
			chosenExit = ex.Name
			break
		}
		g.mu.Lock()
		g.cooldownUntil[ex.Name] = time.Now().Add(exitCooldownDuration)
		g.mu.Unlock()
	}
	if upstream == nil {
		writeConnectError(client, http.StatusBadGateway, "")
		return
	}
	defer upstream.Close()

	tun := &activeTunnel{account: accountID, deviceHash: devHash, client: client, upstream: upstream}
	g.mu.Lock()
	if g.closing {
		g.mu.Unlock()
		return
	}
	// Re-check device still active before committing tunnel
	dev, okDev := g.grants.Devices[devHash]
	acc, okAcc := g.grants.Accounts[strconv.Itoa(accountID)]
	if !okDev || !okAcc || dev.Account != accountID || (acc.Expires != 0 && acc.Expires <= time.Now().Unix()) {
		g.mu.Unlock()
		writeConnectError(client, http.StatusProxyAuthRequired, "Proxy-Authenticate: Basic realm=\"Dagami Paid Proxy\"\r\n")
		return
	}
	g.subscriberPins[accountID] = subscriberPin{exitName: chosenExit, lastSeen: time.Now()}
	g.exitActiveConns[chosenExit]++
	g.tunnels[tun] = struct{}{}
	g.mu.Unlock()
	g.totalConnects.Add(1)

	defer func() {
		g.mu.Lock()
		delete(g.tunnels, tun)
		if g.exitActiveConns[chosenExit] <= 1 {
			delete(g.exitActiveConns, chosenExit)
		} else {
			g.exitActiveConns[chosenExit]--
		}
		g.mu.Unlock()
	}()

	_ = client.SetWriteDeadline(time.Now().Add(10 * time.Second))
	if _, err := io.WriteString(client, "HTTP/1.1 200 Connection Established\r\n\r\n"); err != nil {
		return
	}
	if n := reader.Buffered(); n > 0 {
		buf, _ := reader.Peek(n)
		_ = upstream.SetWriteDeadline(time.Now().Add(10 * time.Second))
		if _, err := upstream.Write(buf); err != nil {
			return
		}
		g.uploadBytes.Add(uint64(len(buf)))
		_, _ = reader.Discard(n)
	}

	_ = client.SetDeadline(time.Now().Add(tunnelIdleLimit))
	_ = upstream.SetDeadline(time.Now().Add(tunnelIdleLimit))

	done := make(chan struct{})
	go func() {
		defer close(done)
		copyWithIdle(upstream, reader, client, &g.uploadBytes)
		_ = closeHalf(upstream)
	}()
	copyWithIdle(client, upstream, upstream, &g.downloadBytes)
	_ = closeHalf(client)
	drain := time.Now().Add(5 * time.Second)
	_ = client.SetReadDeadline(drain)
	_ = upstream.SetWriteDeadline(drain)
	<-done
}

func closeHalf(c net.Conn) error {
	if cw, ok := c.(interface{ CloseWrite() error }); ok {
		return cw.CloseWrite()
	}
	return c.Close()
}

func copyWithIdle(dst net.Conn, src io.Reader, srcConn net.Conn, counter *atomic.Uint64) {
	buf := make([]byte, 32768)
	var lastTouch time.Time
	for {
		nr, rerr := src.Read(buf)
		if nr > 0 {
			now := time.Now()
			if now.Sub(lastTouch) > time.Minute {
				lastTouch = now
				_ = dst.SetDeadline(now.Add(tunnelIdleLimit))
				_ = srcConn.SetDeadline(now.Add(tunnelIdleLimit))
			}
			nw, werr := dst.Write(buf[:nr])
			if nw > 0 {
				counter.Add(uint64(nw))
			}
			if werr != nil || nw != nr {
				return
			}
		}
		if rerr != nil {
			return
		}
	}
}

func (g *pulsarGateway) writeStats() {
	if g.statsFile == "" {
		return
	}
	now := time.Now()
	g.mu.Lock()
	pinnedByExit := map[string]int{}
	for _, pin := range g.subscriberPins {
		if now.Sub(pin.lastSeen) <= subscriberPinTTL {
			pinnedByExit[pin.exitName]++
		}
	}
	perExit := map[string]any{}
	healthyCount := 0
	for _, ex := range g.exits {
		expired := !ex.ExpiresAt.IsZero() && !now.Before(ex.ExpiresAt)
		hVal, hKnown := g.health[ex.Name]
		cooling := now.Before(g.cooldownUntil[ex.Name])
		if !expired && (!hKnown || hVal) && !cooling {
			healthyCount++
		}
		perExit[ex.Name] = map[string]any{
			"pinned_subscribers": pinnedByExit[ex.Name],
			"active_conns":       g.exitActiveConns[ex.Name],
			"healthy":            !hKnown || hVal,
			"cooling":            cooling,
			"expired":            expired,
		}
	}
	payload := map[string]any{
		"updated_at":         now.UTC().Format(time.RFC3339),
		"healthy_exits":      healthyCount,
		"total_exits":        len(g.exits),
		"pinned_subscribers": len(g.subscriberPins),
		"active_tunnels":     len(g.tunnels),
		"total_connects":     g.totalConnects.Load(),
		"auth_failures":      g.authFailures.Load(),
		"upload_bytes":       g.uploadBytes.Load(),
		"download_bytes":     g.downloadBytes.Load(),
		"per_exit":           perExit,
	}
	g.mu.Unlock()

	raw, err := json.MarshalIndent(payload, "", "  ")
	if err != nil {
		return
	}
	tmp, err := os.CreateTemp(filepath.Dir(g.statsFile), ".paid-gw-*")
	if err != nil {
		return
	}
	tmpName := tmp.Name()
	defer os.Remove(tmpName)
	_ = tmp.Chmod(0640)
	if _, err := tmp.Write(append(raw, '\n')); err == nil {
		if tmp.Sync() == nil && tmp.Close() == nil {
			_ = os.Rename(tmpName, g.statsFile)
			return
		}
	}
	_ = tmp.Close()
}

func (g *pulsarGateway) CloseAll() {
	g.mu.Lock()
	g.closing = true
	list := make([]*activeTunnel, 0, len(g.tunnels))
	for t := range g.tunnels {
		list = append(list, t)
	}
	g.mu.Unlock()
	for _, t := range list {
		t.client.Close()
		t.upstream.Close()
	}
}

func serveLoop(l net.Listener, gw *pulsarGateway, proxyProto bool, errCh chan<- error) {
	for {
		c, err := l.Accept()
		if err != nil {
			errCh <- err
			return
		}
		go gw.ServeConn(c, proxyProto)
	}
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func run() error {
	listenProxy := flag.String("listen-proxy", "127.0.0.1:18446", "TLS listener expecting optional PROXY protocol")
	listenDirect := flag.String("listen-direct", "127.0.0.1:18447", "raw TLS listener without PROXY protocol")
	webProxy := flag.String("web-proxy", "127.0.0.1:18445", "local Nginx SSL listener expecting PROXY protocol")
	webDirect := flag.String("web-direct", "127.0.0.1:18444", "local Nginx SSL listener without PROXY protocol")
	certDomain := flag.String("cert-domain", "", "TLS certificate chain for private.dagami.best")
	keyDomain := flag.String("key-domain", "", "TLS private key for private.dagami.best")
	certIP := flag.String("cert-ip", "", "optional TLS certificate chain for direct IP")
	keyIP := flag.String("key-ip", "", "optional TLS private key for direct IP")
	grants := flag.String("grants", "/var/lib/dagami-pilot/proxy-grants.json", "subscriber/device grants JSON")
	proxies := flag.String("proxies", "/etc/dagami-pilot/us-proxies.json", "paid upstream proxy pool JSON")
	health := flag.String("health", "/var/lib/dagami-pilot/us-proxy-health.json", "paid proxy health JSON")
	stats := flag.String("stats", "/var/lib/dagami-pilot/paid-gateway-stats.json", "output gateway stats JSON")
	flag.Parse()

	if *certDomain == "" || *keyDomain == "" {
		return errors.New("set -cert-domain and -key-domain")
	}
	domRel, err := newCertReloader(*certDomain, *keyDomain)
	if err != nil {
		return fmt.Errorf("domain TLS cert: %w", err)
	}
	var ipRel *certReloader
	if *certIP != "" && *keyIP != "" {
		if r, ierr := newCertReloader(*certIP, *keyIP); ierr == nil {
			ipRel = r
		}
	}
	gw, err := newPulsarGateway(*webProxy, *webDirect, *grants, *proxies, *health, *stats, domRel, ipRel)
	if err != nil {
		return err
	}

	lc := net.ListenConfig{KeepAlive: 30 * time.Second}
	var listeners []net.Listener
	errCh := make(chan error, 2)
	if *listenProxy != "" {
		lp, err := lc.Listen(context.Background(), "tcp", *listenProxy)
		if err != nil {
			return err
		}
		listeners = append(listeners, lp)
		go serveLoop(lp, gw, true, errCh)
	}
	if *listenDirect != "" {
		ld, err := lc.Listen(context.Background(), "tcp", *listenDirect)
		if err != nil {
			for _, l := range listeners {
				l.Close()
			}
			return err
		}
		listeners = append(listeners, ld)
		go serveLoop(ld, gw, false, errCh)
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	tick := time.NewTicker(10 * time.Second)
	defer tick.Stop()
	gw.writeStats()

	for {
		select {
		case <-ctx.Done():
			for _, l := range listeners {
				l.Close()
			}
			gw.CloseAll()
			gw.writeStats()
			return nil
		case err := <-errCh:
			for _, l := range listeners {
				l.Close()
			}
			gw.CloseAll()
			return err
		case now := <-tick.C:
			gw.Refresh(now)
			gw.writeStats()
		}
	}
}
