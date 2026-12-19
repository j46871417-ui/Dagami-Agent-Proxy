//go:build !windows && !routing_only

package portable

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

func resolveDNSBin(preferred, name string) string {
	if _, err := os.Stat(preferred); err == nil {
		return preferred
	}
	if found, err := exec.LookPath(name); err == nil {
		return found
	}
	return preferred
}

func safeCommandOutput(b []byte) string {
	if len(b) > 512 {
		b = b[:512]
	}
	var out strings.Builder
	for _, r := range strings.TrimSpace(string(b)) {
		if r == '\n' || r == '\r' || r == '\t' {
			out.WriteByte(' ')
		} else if r >= 32 && r != 127 {
			out.WriteRune(r)
		}
		if out.Len() >= 240 {
			break
		}
	}
	return strings.TrimSpace(out.String())
}

func dnsCommand(parent context.Context, command string, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(parent, 60*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, command, args...)
	cmd.Env = append(os.Environ(), "LC_ALL=C", "LANG=C")
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	e := cmd.Run()
	out := stdout.Bytes()
	if len(out) > 32768 {
		out = out[:32768]
	}
	if e != nil {
		code := -1
		if cmd.ProcessState != nil {
			code = cmd.ProcessState.ExitCode()
		}
		detail := safeCommandOutput(stderr.Bytes())
		if detail == "" {
			detail = safeCommandOutput(out)
		}
		if detail != "" {
			return "", fmt.Errorf("команда DNS завершилась с кодом %d: %s", code, detail)
		}
		return "", fmt.Errorf("команда DNS не завершилась успешно (код %d); проверьте права и состояние сети", code)
	}
	return strings.TrimSpace(string(out)), nil
}

func dnsStatus(ctx context.Context) (any, error) {
	if runtime.GOOS == "darwin" {
		return dnsCommand(ctx, resolveDNSBin("/usr/sbin/scutil", "scutil"), "--dns")
	}
	if text, err := dnsCommand(ctx, resolveDNSBin("/usr/bin/resolvectl", "resolvectl"), "status"); err == nil {
		return text, nil
	}
	data, err := os.ReadFile("/etc/resolv.conf")
	if err != nil {
		return nil, errors.New("не удалось прочитать DNS через resolvectl или /etc/resolv.conf")
	}
	if len(data) > 32768 {
		return nil, errors.New("слишком большой файл /etc/resolv.conf")
	}
	return "/etc/resolv.conf:\n" + string(data), nil
}

func currentDNS(ctx context.Context, iface string) ([]string, error) {
	if runtime.GOOS == "darwin" {
		text, e := dnsCommand(ctx, resolveDNSBin("/usr/sbin/networksetup", "networksetup"), "-getdnsservers", iface)
		if e != nil {
			return nil, e
		}
		if strings.HasPrefix(text, "There aren't any DNS Servers set on ") {
			return []string{}, nil
		}
		result := []string{}
		for _, v := range strings.Fields(text) {
			addr, err := parseDNSAddr(v)
			if err != nil {
				return nil, errors.New("не удалось однозначно прочитать прежний DNS; запись отменена")
			}
			result = append(result, addr)
		}
		return result, nil
	}
	text, e := dnsCommand(ctx, resolveDNSBin("/usr/bin/resolvectl", "resolvectl"), "dns", iface)
	if e != nil {
		return nil, e
	}
	return parseResolvectlDNS(text)
}

func applyDNS(ctx context.Context, iface string, servers []string) error {
	if runtime.GOOS == "darwin" {
		networksetup := resolveDNSBin("/usr/sbin/networksetup", "networksetup")
		args := append([]string{"-setdnsservers", iface}, servers...)
		if len(servers) == 0 {
			args = append(args, "Empty")
		}
		if os.Geteuid() == 0 {
			_, e := dnsCommand(ctx, networksetup, args...)
			return e
		}
		fullArgs := append([]string{networksetup}, args...)
		quote := func(v string) string { return "'" + strings.ReplaceAll(v, "'", "'\\''") + "'" }
		for i := range fullArgs {
			fullArgs[i] = quote(fullArgs[i])
		}
		script := "do shell script " + `"` + strings.NewReplacer(`\`, `\\`, `"`, `\"`).Replace(strings.Join(fullArgs, " ")) + `"` + " with administrator privileges"
		_, e := dnsCommand(ctx, resolveDNSBin("/usr/bin/osascript", "osascript"), "-e", script)
		return e
	}
	resolvectl := resolveDNSBin("/usr/bin/resolvectl", "resolvectl")
	var args []string
	if len(servers) == 0 {
		args = []string{"revert", iface}
	} else {
		args = append([]string{"dns", iface}, servers...)
	}
	if os.Geteuid() == 0 {
		_, e := dnsCommand(ctx, resolvectl, args...)
		return e
	}
	pkexecArgs := append([]string{resolvectl}, args...)
	_, e := dnsCommand(ctx, resolveDNSBin("/usr/bin/pkexec", "pkexec"), pkexecArgs...)
	return e
}

func hasRecordedDNS(dir string) (bool, error) {
	_, err := os.Lstat(filepath.Join(dir, "dns-backup.json"))
	if err != nil {
		if os.IsNotExist(err) {
			return false, nil
		}
		return false, fmt.Errorf("не удалось проверить журнал DNS: %w", err)
	}
	return true, nil
}

func previewDNSRecovery(ctx context.Context, dir string) ([]RecoveryPreviewItem, error) {
	return previewUnixDNS(ctx, dir, runtime.GOOS, currentDNS)
}

func dnsChange(ctx context.Context, dir, operation, server, iface string) (string, error) {
	return changeUnixDNS(ctx, dir, runtime.GOOS, operation, server, iface, currentDNS, applyDNS)
}
