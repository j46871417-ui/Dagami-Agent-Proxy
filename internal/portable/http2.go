package portable

import (
	"context"
	"errors"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"strings"
	"sync"
	"time"

	"dagami.local/agentproxy/internal/managed"
)

func useManagedHTTP2() bool {
	return strings.EqualFold(strings.TrimSpace(os.Getenv("DAGAMI_MANAGED_TRANSPORT")), "h2")
}

func newGatewayHTTP2Transport() *http.Transport {
	return &http.Transport{
		ForceAttemptHTTP2: true,
		DialTLSContext:    managed.DialGatewayH2,
		IdleConnTimeout:   30 * time.Second,
		MaxIdleConns:      4,
	}
}

func dialHTTP2(ctx context.Context, transport http.RoundTripper, endpoint *url.URL, target, proof string) (net.Conn, error) {
	// Only establishment inherits the caller's dial timeout. The lifetime of a
	// successful tunnel is owned by the returned stream.
	streamCtx, cancel := context.WithCancel(context.WithoutCancel(ctx))
	stop := context.AfterFunc(ctx, cancel)
	defer stop()
	upload, send := io.Pipe()
	req := &http.Request{
		Method: http.MethodConnect, URL: endpoint, Host: target, Body: upload,
		ContentLength: -1, Header: http.Header{"Proxy-Authorization": {proof}},
	}
	resp, err := transport.RoundTrip(req.WithContext(streamCtx))
	if err == nil && !stop() && ctx.Err() != nil {
		err = ctx.Err()
	}
	if err != nil || resp.ProtoMajor != 2 || resp.StatusCode != http.StatusOK {
		cancel()
		send.Close()
		if resp != nil {
			resp.Body.Close()
		}
		if err != nil {
			return nil, err
		}
		if resp.ProtoMajor != 2 {
			return nil, errors.New("gateway did not negotiate HTTP/2")
		}
		return nil, connectStatus(resp.StatusCode)
	}
	return &http2Stream{body: resp.Body, send: send, cancel: cancel, remote: proxyAddress(endpoint.Host)}, nil
}

type proxyAddress string

func (a proxyAddress) Network() string { return "h2" }
func (a proxyAddress) String() string  { return string(a) }

type http2Stream struct {
	body          io.ReadCloser
	send          *io.PipeWriter
	cancel        context.CancelFunc
	remote        proxyAddress
	once          sync.Once
	mu            sync.Mutex
	readTimer     *time.Timer
	writeTimer    *time.Timer
	readGen       uint64
	writeGen      uint64
	readTimedOut  bool
	writeTimedOut bool
	closed        bool
}

func (s *http2Stream) Read(b []byte) (int, error) {
	s.mu.Lock()
	timedOut := s.readTimedOut
	s.mu.Unlock()
	if timedOut {
		return 0, os.ErrDeadlineExceeded
	}
	n, err := s.body.Read(b)
	if err != nil {
		s.mu.Lock()
		timedOut = s.readTimedOut && !s.closed
		s.mu.Unlock()
		if timedOut {
			return n, os.ErrDeadlineExceeded
		}
	}
	return n, err
}
func (s *http2Stream) Write(b []byte) (int, error) {
	s.mu.Lock()
	timedOut := s.writeTimedOut
	s.mu.Unlock()
	if timedOut {
		return 0, os.ErrDeadlineExceeded
	}
	n, err := s.send.Write(b)
	if err != nil {
		s.mu.Lock()
		timedOut = s.writeTimedOut && !s.closed
		s.mu.Unlock()
		if timedOut {
			return n, os.ErrDeadlineExceeded
		}
	}
	return n, err
}
func (s *http2Stream) CloseWrite() error    { return s.send.Close() }
func (s *http2Stream) LocalAddr() net.Addr  { return proxyAddress("") }
func (s *http2Stream) RemoteAddr() net.Addr { return s.remote }
func (s *http2Stream) Close() error {
	s.once.Do(func() {
		s.mu.Lock()
		s.closed = true
		if s.readTimer != nil {
			s.readTimer.Stop()
			s.readTimer = nil
		}
		if s.writeTimer != nil {
			s.writeTimer.Stop()
			s.writeTimer = nil
		}
		s.mu.Unlock()
		s.cancel()
		s.send.Close()
		s.body.Close()
	})
	return nil
}
func (s *http2Stream) SetDeadline(deadline time.Time) error {
	if err := s.SetReadDeadline(deadline); err != nil {
		return err
	}
	return s.SetWriteDeadline(deadline)
}
func (s *http2Stream) SetReadDeadline(deadline time.Time) error {
	s.mu.Lock()
	if s.closed {
		s.mu.Unlock()
		return net.ErrClosed
	}
	s.readGen++
	gen := s.readGen
	if s.readTimer != nil {
		s.readTimer.Stop()
		s.readTimer = nil
	}
	if deadline.IsZero() {
		s.readTimedOut = false
		s.mu.Unlock()
		return nil
	}
	d := time.Until(deadline)
	if d <= 0 {
		s.readTimedOut = true
		s.mu.Unlock()
		s.body.Close()
		return nil
	}
	s.readTimedOut = false
	s.readTimer = time.AfterFunc(d, func() {
		s.mu.Lock()
		if s.closed || s.readGen != gen {
			s.mu.Unlock()
			return
		}
		s.readTimedOut = true
		s.readTimer = nil
		s.mu.Unlock()
		s.body.Close()
	})
	s.mu.Unlock()
	return nil
}
func (s *http2Stream) SetWriteDeadline(deadline time.Time) error {
	s.mu.Lock()
	if s.closed {
		s.mu.Unlock()
		return net.ErrClosed
	}
	s.writeGen++
	gen := s.writeGen
	if s.writeTimer != nil {
		s.writeTimer.Stop()
		s.writeTimer = nil
	}
	if deadline.IsZero() {
		s.writeTimedOut = false
		s.mu.Unlock()
		return nil
	}
	d := time.Until(deadline)
	if d <= 0 {
		s.writeTimedOut = true
		s.mu.Unlock()
		s.send.CloseWithError(os.ErrDeadlineExceeded)
		return nil
	}
	s.writeTimedOut = false
	s.writeTimer = time.AfterFunc(d, func() {
		s.mu.Lock()
		if s.closed || s.writeGen != gen {
			s.mu.Unlock()
			return
		}
		s.writeTimedOut = true
		s.writeTimer = nil
		s.mu.Unlock()
		s.send.CloseWithError(os.ErrDeadlineExceeded)
	})
	s.mu.Unlock()
	return nil
}
