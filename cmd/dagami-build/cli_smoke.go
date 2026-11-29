package main

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync/atomic"
	"time"

	"dagami.local/agentproxy/internal/buildinfo"
)

// Run the actual packaged entry point against an isolated profile and loopback
// origin. A positive status line alone cannot pass this check.
func checkRoutingCLI(exe, child string) error {
	dir, err := os.MkdirTemp("", "dagami-cli-fixture-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(dir)
	base := []string{"--state-dir", dir}
	command := func(input string, args ...string) ([]byte, error) {
		ctx, cancel := context.WithTimeout(context.Background(), 18*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, exe, append(append([]string{}, base...), args...)...)
		cmd.Stdin = strings.NewReader(input)
		var stderr bytes.Buffer
		cmd.Stderr = &stderr
		out, err := cmd.Output()
		if err != nil {
			return out, fmt.Errorf("%s: %w: %s", args[0], err, stderr.String())
		}
		return out, nil
	}
	version, err := command("", "--version")
	if err != nil || strings.TrimSpace(string(version)) != buildinfo.ReleaseTag {
		return fmt.Errorf("packaged CLI version %q, want %s (%v)", version, buildinfo.ReleaseTag, err)
	}
	if _, err = command("", "terms", "accept"); err != nil {
		return err
	}
	verifyStatus := func(expect string) error {
		out, err := command("", "status", "--json")
		if err != nil {
			return err
		}
		var status map[string]any
		if err = json.Unmarshal(out, &status); err != nil || status["route"] != expect || status["connectivity"] == nil || status["bridgePorts"] == nil {
			return fmt.Errorf("unexpected status %s (%v)", out, err)
		}
		return nil
	}
	if err = verifyStatus("системный маршрут / VPN"); err != nil {
		return err
	}

	if filepath.Base(exe) == "DagamiCli.exe" {
		adapters, err := command("", "dns", "status")
		if err != nil || !strings.Contains(string(adapters), "DNS активных сетевых адаптеров:") {
			return fmt.Errorf("missing live adapter DNS: %v", err)
		}
		for _, step := range []struct {
			args    []string
			enabled bool
		}{
			{[]string{"dns", "set", "127.0.0.1"}, true}, {[]string{"dns", "off"}, false},
		} {
			if _, err = command("", step.args...); err != nil {
				return err
			}
			data, err := command("", "status", "--json")
			var state struct {
				AppDNS *bool `json:"appDns"`
			}
			if err != nil || json.Unmarshal(data, &state) != nil || state.AppDNS == nil || *state.AppDNS != step.enabled {
				return fmt.Errorf("DNS profile flag: %s (%v)", data, err)
			}
		}
	}
	const marker = "dagami-loopback-origin"
	origin := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		fmt.Fprint(w, marker)
	}))
	defer origin.Close()
	target := strings.TrimPrefix(origin.URL, "http://")
	const proxiedTarget = "origin.fixture.invalid:443"
	var upstreamHits atomic.Int32
	upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodConnect || r.Host != proxiedTarget {
			http.Error(w, "fixture denied", http.StatusForbidden)
			return
		}
		conn, err := net.DialTimeout("tcp", target, 3*time.Second)
		if err != nil {
			http.Error(w, "fixture origin", http.StatusBadGateway)
			return
		}
		defer conn.Close()
		peer, rw, err := w.(http.Hijacker).Hijack()
		if err != nil {
			return
		}
		defer peer.Close()
		peer.SetDeadline(time.Now().Add(8 * time.Second))
		conn.SetDeadline(time.Now().Add(8 * time.Second))
		upstreamHits.Add(1)
		fmt.Fprint(rw, "HTTP/1.1 200 Connection Established\r\n\r\n")
		rw.Flush()
		done := make(chan struct{})
		go func() {
			io.Copy(conn, rw)
			conn.Close()
			close(done)
		}()
		io.Copy(peer, conn)
		peer.Close()
		<-done
	}))
	defer upstream.Close()

	if err = verifyCLIBridge(exe, base, target, marker, false); err != nil {
		return fmt.Errorf("direct bridge: %w", err)
	}
	if upstreamHits.Load() != 0 {
		return fmt.Errorf("direct bridge contacted the fixture proxy")
	}
	if _, err = command(upstream.URL+"\n", "proxy", "set"); err != nil {
		return err
	}
	if err = verifyStatus("свой прокси"); err != nil {
		return err
	}
	if err = verifyCLIBridge(exe, base, proxiedTarget, marker, true); err != nil {
		return fmt.Errorf("proxy bridge: %w", err)
	}
	if out, e := command("", "status", "--json"); e != nil {
		return e
	} else {
		var state struct{ BridgePorts []int }
		if json.Unmarshal(out, &state) != nil || state.BridgePorts == nil || len(state.BridgePorts) != 0 {
			return fmt.Errorf("stopped bridge still marked active: %s", out)
		}
	}
	if upstreamHits.Load() != 1 {
		return fmt.Errorf("expected an upstream CONNECT, got %d", upstreamHits.Load())
	}

	if _, err = command("", "app", "add", child, "Dagami fixture"); err != nil {
		return err
	}
	apps, err := command("", "apps", "--json")
	if err != nil {
		return err
	}
	var entries []struct{ ID, App, Name string }
	if err = json.Unmarshal(apps, &entries); err != nil {
		return err
	}
	var id string
	for _, entry := range entries {
		if entry.Name == "Dagami fixture" {
			id = entry.ID + entry.App
		}
	}
	if id == "" {
		return fmt.Errorf("registered fixture absent from apps")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 18*time.Second)
	defer cancel()
	run := exec.CommandContext(ctx, exe, append(append([]string{}, base...), "run", id, "--", proxiedTarget, "argument with spaces")...)
	run.Stdin = strings.NewReader("fixture-stdin\n")
	var stderr bytes.Buffer
	run.Stderr = &stderr
	output, err := run.Output()
	failure, ok := err.(*exec.ExitError)
	if !ok || failure.ExitCode() != 37 || !strings.Contains(string(output), marker+"|fixture-stdin|argument with spaces") ||
		!strings.Contains(stderr.String(), "fixture-stderr") || upstreamHits.Load() != 2 {
		return fmt.Errorf("run failed: %v stdout=%q stderr=%q upstream=%d", err, output, stderr.String(), upstreamHits.Load())
	}
	if filepath.Base(exe) != "DagamiCli.exe" {
		// Exercise the menu as shipped, including selection without copying an ID.
		menu, err := command("1\n2\n0\n0\n5\n0\n2\n7\n2\n0\n0\n")
		if err != nil || !strings.Contains(string(menu), "Dagami fixture") || !strings.Contains(string(menu), "1 - Gemini") || !strings.Contains(string(menu), "0 - Выход") {
			return fmt.Errorf("numbered menu: %v, %s", err, menu)
		}
		if err = verifyStatus("системный маршрут / VPN"); err != nil {
			return err
		}
		// Damaged state must not prevent journal recovery or be replaced by defaults.
		path := filepath.Join(dir, "state.json")
		if err = os.WriteFile(path, []byte("{broken"), 0600); err != nil {
			return err
		}
		out, err := command("", "recover", "--apply")
		var report struct{ Completed, Errors []string }
		content, readErr := os.ReadFile(path)
		if err == nil || json.Unmarshal(out, &report) != nil || len(report.Completed) == 0 || len(report.Errors) == 0 || readErr != nil || string(content) != "{broken" {
			return fmt.Errorf("damaged profile recovery: %s, %v", out, err)
		}
	}
	fmt.Println("PASS", filepath.Base(exe), "direct and proxied traffic, refused CONNECT, live counters, child arguments/stdin/stdout/stderr/exit")
	return nil
}

func verifyCLIBridge(exe string, base []string, target, marker string, proxied bool) error {
	ctx, cancel := context.WithTimeout(context.Background(), 14*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, exe, append(append([]string{}, base...), "bridge")...)
	out, err := cmd.StdoutPipe()
	if err != nil {
		return err
	}
	logs, err := cmd.StderrPipe()
	if err != nil {
		return err
	}
	if err = cmd.Start(); err != nil {
		return err
	}
	var waited bool
	defer func() {
		if !waited {
			cmd.Process.Kill()
			cmd.Wait()
		}
	}()
	address := make(chan string, 1)
	go func() {
		lines := bufio.NewScanner(out)
		if lines.Scan() {
			address <- lines.Text()
		}
		close(address)
		io.Copy(io.Discard, out)
	}()
	activity := make(chan struct{}, 1)
	allLogs := make(chan string, 1)
	go func() {
		var all strings.Builder
		lines := bufio.NewScanner(logs)
		for lines.Scan() {
			line := lines.Text()
			all.WriteString(line + "\n")
			if strings.HasPrefix(line, "[МОСТ]") &&
				(strings.Contains(line, "CONNECT-туннелей: 1") || strings.Contains(line, "исходящих соединений: 1")) {
				select {
				case activity <- struct{}{}:
				default:
				}
			}
		}
		allLogs <- all.String()
	}()
	var local string
	select {
	case local = <-address:
	case <-ctx.Done():
		return ctx.Err()
	}
	u, err := url.Parse(local)
	if err != nil || u.Hostname() != "127.0.0.1" || u.Scheme != "http" {
		return fmt.Errorf("invalid loopback bridge address: %q", local)
	}
	status := exec.CommandContext(ctx, exe, append(append([]string{}, base...), "status", "--json")...)
	data, err := status.Output()
	var state struct{ BridgePorts []int }
	port, _ := strconv.Atoi(u.Port())
	if err != nil || json.Unmarshal(data, &state) != nil || len(state.BridgePorts) != 1 || state.BridgePorts[0] != port {
		return fmt.Errorf("second process could not identify live bridge at %s: %s (%v)", local, data, err)
	}
	check := func(authority string, expectSuccess bool) error {
		conn, err := net.DialTimeout("tcp", u.Host, 3*time.Second)
		if err != nil {
			return err
		}
		defer conn.Close()
		conn.SetDeadline(time.Now().Add(4 * time.Second))
		fmt.Fprintf(conn, "CONNECT %s HTTP/1.1\r\nHost: %s\r\n\r\n", authority, authority)
		rd := bufio.NewReader(conn)
		response, err := http.ReadResponse(rd, &http.Request{Method: "CONNECT"})
		if err != nil {
			return err
		}
		if !expectSuccess {
			if response.StatusCode < 400 {
				return fmt.Errorf("failed route reported success (%d)", response.StatusCode)
			}
			return nil
		}
		if response.StatusCode != 200 {
			return fmt.Errorf("CONNECT returned %d", response.StatusCode)
		}
		fmt.Fprintf(conn, "GET / HTTP/1.1\r\nHost: %s\r\nConnection: close\r\n\r\n", authority)
		response, err = http.ReadResponse(rd, &http.Request{Method: "GET"})
		if err != nil {
			return err
		}
		defer response.Body.Close()
		body, err := io.ReadAll(response.Body)
		if err != nil || !strings.Contains(string(body), marker) {
			return fmt.Errorf("origin marker missing: %s (%v)", body, err)
		}
		return nil
	}
	if err := check(target, true); err != nil {
		return err
	}
	if proxied {
		// The mock upstream rejects any different CONNECT without external traffic.
		if err := check("refused.fixture.invalid:443", false); err != nil {
			return err
		}
	}
	select {
	case <-activity:
	case logs := <-allLogs:
		return fmt.Errorf("bridge stopped before reporting verified traffic: %s", logs)
	case <-ctx.Done():
		return ctx.Err()
	}
	if runtime.GOOS != "windows" {
		if err = cmd.Process.Signal(os.Interrupt); err != nil {
			return err
		}
		select {
		case log := <-allLogs:
			err = cmd.Wait()
			waited = true
			if err != nil || !strings.Contains(log, "[СТОП]") {
				return fmt.Errorf("incomplete shutdown: %v, %s", err, log)
			}
		case <-ctx.Done():
			return ctx.Err()
		}
	}
	return nil
}
