package portable

import (
	"bufio"
	"bytes"
	"context"
	"errors"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestSnapshotDeepCopyAppsAndArgs(t *testing.T) {
	c := &Controller{
		state: State{
			Version: 1,
			Apps: []App{
				{ID: "app1", Name: "One", Path: "one.exe", Args: []string{"--a", "--b"}},
			},
		},
		sessions: map[string]*session{},
	}
	snap := c.Snapshot()
	snap.State.Apps[0].Name = "MUTATED"
	snap.State.Apps[0].Args[0] = "--mutated"
	snap.State.Apps = append(snap.State.Apps, App{ID: "extra"})

	again := c.Snapshot()
	if len(again.State.Apps) != 1 {
		t.Fatalf("expected 1 app, got %d", len(again.State.Apps))
	}
	if again.State.Apps[0].Name != "One" {
		t.Fatalf("app name mutated: %q", again.State.Apps[0].Name)
	}
	if again.State.Apps[0].Args[0] != "--a" {
		t.Fatalf("app args mutated: %v", again.State.Apps[0].Args)
	}
}

func TestLaunchDoesNotBlockSnapshotAndSerializesSameApp(t *testing.T) {
	c, err := NewController(t.TempDir(), false)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	c.mu.Lock()
	c.state.Apps = []App{{
		ID:   "fixture-app",
		Name: "Fixture",
		Path: os.Args[0],
		Args: []string{"-test.run=^TestLifecycleChild$"},
	}}
	c.mu.Unlock()
	t.Setenv("DAGAMI_LIFECYCLE_FIXTURE", "1")

	var wg sync.WaitGroup
	errs := make(chan error, 2)
	for i := 0; i < 2; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			errs <- c.Launch("fixture-app")
		}()
	}

	snapDone := make(chan struct{})
	go func() {
		defer close(snapDone)
		_ = c.Snapshot()
	}()
	select {
	case <-snapDone:
	case <-time.After(time.Second):
		t.Fatal("Snapshot blocked by concurrent Launch")
	}

	wg.Wait()
	close(errs)
	var okCount, errCount int
	for e := range errs {
		if e == nil {
			okCount++
		} else {
			errCount++
		}
	}
	if okCount != 1 || errCount != 1 {
		t.Fatalf("expected exactly 1 success and 1 duplicate error, got ok=%d err=%d", okCount, errCount)
	}

	// Stop the spawned fixture child cleanly before exiting the test.
	snap := c.Snapshot()
	if len(snap.Sessions) != 1 {
		t.Fatalf("expected 1 active session, got %d", len(snap.Sessions))
	}
	if err := c.Stop(snap.Sessions[0].ID); err != nil {
		t.Fatal(err)
	}
	closeDone := make(chan struct{})
	go func() {
		defer close(closeDone)
		c.Close()
	}()
	select {
	case <-closeDone:
	case <-time.After(3 * time.Second):
		t.Fatal("Controller.Close hung")
	}
}

func TestBridgeCloseCancelsInFlightDial(t *testing.T) {
	baseGoroutines := runtime.NumGoroutine()
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()

	accepted := make(chan struct{}, 1)
	release := make(chan struct{})
	var releaseOnce sync.Once
	releaseSrv := func() { releaseOnce.Do(func() { close(release) }) }
	defer releaseSrv()
	var srvWG sync.WaitGroup
	srvWG.Add(1)
	go func() {
		defer srvWG.Done()
		conn, err := ln.Accept()
		if err != nil {
			return
		}
		defer conn.Close()
		select {
		case accepted <- struct{}{}:
		default:
		}
		// Never answer CONNECT; hold until test finishes.
		<-release
	}()

	b, err := StartBridge("http://" + ln.Addr().String())
	if err != nil {
		t.Fatal(err)
	}

	client, err := net.DialTimeout("tcp", strings.TrimPrefix(b.URL(), "http://"), time.Second)
	if err != nil {
		b.Close()
		t.Fatal(err)
	}
	defer client.Close()
	_, _ = io.WriteString(client, "CONNECT example.test:443 HTTP/1.1\r\nHost: example.test:443\r\n\r\n")

	select {
	case <-accepted:
	case <-time.After(2 * time.Second):
		b.Close()
		t.Fatal("upstream never accepted CONNECT")
	}

	start := time.Now()
	b.Close()
	if elapsed := time.Since(start); elapsed >= time.Second {
		t.Fatalf("Bridge.Close took %v, expected <1s to cancel in-flight dial", elapsed)
	}
	releaseSrv()
	srvWG.Wait()

	deadline := time.Now().Add(time.Second)
	for time.Now().Before(deadline) {
		if runtime.NumGoroutine() <= baseGoroutines+4 {
			return
		}
		time.Sleep(15 * time.Millisecond)
	}
	t.Fatalf("goroutine count did not settle: before=%d after=%d", baseGoroutines, runtime.NumGoroutine())
}

func TestBridgePlainHTTPUpgradeBidirectional(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()

	srvDone := make(chan error, 1)
	go func() {
		conn, err := ln.Accept()
		if err != nil {
			srvDone <- err
			return
		}
		defer conn.Close()
		conn.SetDeadline(time.Now().Add(5 * time.Second))
		r := bufio.NewReader(conn)
		req, err := http.ReadRequest(r)
		if err != nil {
			srvDone <- err
			return
		}
		if !strings.EqualFold(req.Header.Get("Upgrade"), "websocket") {
			srvDone <- errors.New("missing Upgrade header")
			return
		}
		_, _ = io.WriteString(conn, "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n\r\ninit:")
		buf := make([]byte, 5)
		if _, err := io.ReadFull(r, buf); err != nil {
			srvDone <- err
			return
		}
		_, err = conn.Write(buf)
		srvDone <- err
	}()

	b, err := StartBridge("direct")
	if err != nil {
		t.Fatal(err)
	}
	defer b.Close()

	c, err := net.DialTimeout("tcp", strings.TrimPrefix(b.URL(), "http://"), time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	c.SetDeadline(time.Now().Add(5 * time.Second))

	host := ln.Addr().String()
	_, err = io.WriteString(c, "GET http://"+host+"/ws HTTP/1.1\r\nHost: "+host+"\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n\r\nhello")
	if err != nil {
		t.Fatal(err)
	}
	br := bufio.NewReader(c)
	resp, err := http.ReadResponse(br, &http.Request{Method: "GET"})
	if err != nil || resp.StatusCode != http.StatusSwitchingProtocols {
		t.Fatalf("expected 101, got %v err=%v", resp, err)
	}
	got := make([]byte, 10)
	if _, err := io.ReadFull(br, got); err != nil {
		t.Fatal(err)
	}
	if string(got) != "init:hello" {
		t.Fatalf("got %q, want %q", got, "init:hello")
	}
	if err := <-srvDone; err != nil {
		t.Fatal(err)
	}
}

func TestBridgeHTTPConnectBufferedPreread(t *testing.T) {
	client, server := net.Pipe()
	defer client.Close()
	defer server.Close()
	client.SetDeadline(time.Now().Add(2 * time.Second))
	server.SetDeadline(time.Now().Add(2 * time.Second))

	go func() {
		br := bufio.NewReader(server)
		_, _ = http.ReadRequest(br)
		_, _ = io.WriteString(server, "HTTP/1.1 200 Connection Established\r\n\r\nPREREAD-BYTES")
	}()

	u, _ := url.Parse("http://proxy.test:8080")
	wrapped, err := httpConnect(client, u, "example.test", 443, nil)
	if err != nil {
		t.Fatal(err)
	}
	got := make([]byte, len("PREREAD-BYTES"))
	if _, err := io.ReadFull(wrapped, got); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("PREREAD-BYTES")) {
		t.Fatalf("got %q, want PREREAD-BYTES", got)
	}
}

func TestBridgeBusyFast503(t *testing.T) {
	b, err := StartBridge("direct")
	if err != nil {
		t.Fatal(err)
	}
	defer b.Close()

	for i := 0; i < cap(b.slots); i++ {
		b.slots <- struct{}{}
	}
	defer func() {
		for i := 0; i < cap(b.slots); i++ {
			<-b.slots
		}
	}()

	start := time.Now()
	c, err := net.DialTimeout("tcp", strings.TrimPrefix(b.URL(), "http://"), time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	c.SetDeadline(time.Now().Add(time.Second))
	resp, err := http.ReadResponse(bufio.NewReader(c), nil)
	if err != nil || resp.StatusCode != http.StatusServiceUnavailable {
		t.Fatalf("expected 503, got %v err=%v", resp, err)
	}
	if elapsed := time.Since(start); elapsed > 500*time.Millisecond {
		t.Fatalf("busy 503 took %v", elapsed)
	}
}

func TestHTTP2StreamIndependentReadWriteDeadlines(t *testing.T) {
	// Past read deadline does not block writes.
	inR, inW := io.Pipe()
	outR, outW := io.Pipe()
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	s1 := &http2Stream{body: inR, send: outW, cancel: cancel}
	defer s1.Close()
	defer inW.Close()
	defer outR.Close()

	if err := s1.SetReadDeadline(time.Now().Add(-time.Second)); err != nil {
		t.Fatal(err)
	}
	var buf [4]byte
	if _, err := s1.Read(buf[:]); !errors.Is(err, os.ErrDeadlineExceeded) {
		t.Fatalf("Read after past read deadline got %v, want ErrDeadlineExceeded", err)
	}
	go func() {
		got := make([]byte, 2)
		_, _ = io.ReadFull(outR, got)
	}()
	if n, err := s1.Write([]byte("ok")); err != nil || n != 2 {
		t.Fatalf("Write after read deadline failed: n=%d err=%v", n, err)
	}
	if ctx.Err() != nil {
		t.Fatal("read deadline canceled stream context")
	}

	// Past write deadline does not block reads.
	inR2, inW2 := io.Pipe()
	outR2, outW2 := io.Pipe()
	ctx2, cancel2 := context.WithCancel(context.Background())
	defer cancel2()
	s2 := &http2Stream{body: inR2, send: outW2, cancel: cancel2}
	defer s2.Close()
	defer inW2.Close()
	defer outR2.Close()

	if err := s2.SetWriteDeadline(time.Now().Add(-time.Second)); err != nil {
		t.Fatal(err)
	}
	if _, err := s2.Write([]byte("no")); !errors.Is(err, os.ErrDeadlineExceeded) {
		t.Fatalf("Write after past write deadline got %v, want ErrDeadlineExceeded", err)
	}
	go func() { _, _ = inW2.Write([]byte("hi")) }()
	got := make([]byte, 2)
	if _, err := io.ReadFull(s2, got); err != nil || string(got) != "hi" {
		t.Fatalf("Read after write deadline failed: got=%q err=%v", got, err)
	}
	if ctx2.Err() != nil {
		t.Fatal("write deadline canceled stream context")
	}
}

func TestNewControllerRejectsNonRegularStateFile(t *testing.T) {
	dir := t.TempDir()
	if err := os.Mkdir(filepath.Join(dir, "state.json"), 0700); err != nil {
		t.Fatal(err)
	}
	if _, err := NewController(dir, false); err == nil {
		t.Fatal("expected error when state.json is a directory")
	}
}
