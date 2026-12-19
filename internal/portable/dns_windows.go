//go:build windows && !routing_only

package portable

import (
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"unicode/utf16"
	"unsafe"

	"dagami.local/agentproxy/src"
)

var (
	modKernel32DNS            = syscall.NewLazyDLL("kernel32.dll")
	procOpenMutexW            = modKernel32DNS.NewProc("OpenMutexW")
	procWaitForSingleObject   = modKernel32DNS.NewProc("WaitForSingleObject")
	procReleaseMutex          = modKernel32DNS.NewProc("ReleaseMutex")
	modAdvapi32DNS            = syscall.NewLazyDLL("advapi32.dll")
	procOpenProcessTokenDNS   = modAdvapi32DNS.NewProc("OpenProcessToken")
	procGetTokenInformation   = modAdvapi32DNS.NewProc("GetTokenInformation")
)

const (
	dnsMutexSynchronize = 0x00100000
	dnsWaitObject0      = 0x00000000
	dnsWaitAbandoned    = 0x00000080
	dnsWaitTimeout      = 0x00000102
	dnsTokenQuery       = 0x0008
	dnsTokenElevation   = 20
	dnsUacCancelledCode = 1223
)

func windowsDNSStoreRoot() (string, error) {
	base := strings.TrimSpace(os.Getenv("ProgramData"))
	if base == "" {
		base = strings.TrimSpace(os.Getenv("ALLUSERSPROFILE"))
	}
	if base == "" {
		return "", errors.New("не определена переменная ProgramData")
	}
	return filepath.Join(base, "DevProxy-SystemDns"), nil
}

func windowsDNSStatePath() (string, error) {
	root, err := windowsDNSStoreRoot()
	if err != nil {
		return "", err
	}
	return filepath.Join(root, "state.json"), nil
}

func hasRecordedDNS(string) (bool, error) {
	path, err := windowsDNSStatePath()
	if err != nil {
		return false, err
	}
	return hasActiveWindowsDNSState(path)
}

func resolvePSPath() (string, error) {
	root := strings.TrimSpace(os.Getenv("SystemRoot"))
	if root == "" {
		return "", errors.New("не определена переменная SystemRoot")
	}
	path := filepath.Join(root, "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
	if _, err := os.Stat(path); err != nil {
		return "", fmt.Errorf("не найден powershell.exe (%s): %w", path, err)
	}
	return path, nil
}

func psQuote(s string) string { return "'" + strings.ReplaceAll(s, "'", "''") + "'" }
func encodedPS(s string) string {
	words := utf16.Encode([]rune(s))
	b := make([]byte, len(words)*2)
	for i, w := range words {
		binary.LittleEndian.PutUint16(b[i*2:], w)
	}
	return base64.StdEncoding.EncodeToString(b)
}

func isProcessElevated() bool {
	var token syscall.Token
	handle, err := syscall.GetCurrentProcess()
	if err != nil {
		return false
	}
	r1, _, _ := procOpenProcessTokenDNS.Call(uintptr(handle), dnsTokenQuery, uintptr(unsafe.Pointer(&token)))
	if r1 == 0 {
		return false
	}
	defer token.Close()
	var elevation uint32
	var retLen uint32
	r1, _, _ = procGetTokenInformation.Call(uintptr(token), dnsTokenElevation, uintptr(unsafe.Pointer(&elevation)), unsafe.Sizeof(elevation), uintptr(unsafe.Pointer(&retLen)))
	return r1 != 0 && elevation != 0
}

func checkDNSHelperMutexIdle() error {
	name, err := syscall.UTF16PtrFromString(`Global\Dagami.EncryptedDns.Helper`)
	if err != nil {
		return nil
	}
	h, _, _ := procOpenMutexW.Call(dnsMutexSynchronize, 0, uintptr(unsafe.Pointer(name)))
	if h == 0 {
		return nil
	}
	defer syscall.CloseHandle(syscall.Handle(h))
	state, _, _ := procWaitForSingleObject.Call(h, 0)
	if state == dnsWaitTimeout {
		return errors.New("другая операция системного DNS ещё выполняется")
	}
	if state == dnsWaitObject0 || state == dnsWaitAbandoned {
		procReleaseMutex.Call(h)
	}
	return nil
}

func writeVerifiedScript(path string, content []byte) (string, error) {
	sum := sha256.Sum256(content)
	expected := hex.EncodeToString(sum[:])
	if err := atomicWrite(path, content, 0600); err != nil {
		return "", err
	}
	readBack, err := os.ReadFile(path)
	if err != nil {
		return "", err
	}
	actualSum := sha256.Sum256(readBack)
	if hex.EncodeToString(actualSum[:]) != expected {
		return "", errors.New("проверка целостности встроенного скрипта DNS не прошла")
	}
	return expected, nil
}

func readDNSJobReport(jobID string) (ok bool, msg string, found bool) {
	root, err := windowsDNSStoreRoot()
	if err != nil {
		return false, "", false
	}
	reportPath := filepath.Join(root, "jobs", jobID+".json")
	data, err := os.ReadFile(reportPath)
	if err != nil || len(data) > 65536 {
		return false, "", false
	}
	// Strip UTF-8 BOM if written by older C#/.NET writers.
	if len(data) >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF {
		data = data[3:]
	}
	var report struct {
		Success bool   `json:"Success"`
		Message string `json:"Message"`
	}
	if json.Unmarshal(data, &report) != nil {
		return false, "", false
	}
	return report.Success, strings.TrimSpace(report.Message), true
}

func decodePSOutput(data []byte) string {
	if len(data) > 65536 {
		data = data[:65536]
	}
	if len(data) >= 2 && data[0] == 255 && data[1] == 254 {
		words := make([]uint16, (len(data)-2)/2)
		for i := range words {
			words[i] = binary.LittleEndian.Uint16(data[2+i*2:])
		}
		return strings.TrimSpace(string(utf16.Decode(words)))
	}
	return strings.TrimSpace(string(data))
}

func dnsStatus(ctx context.Context) (any, error) {
	ps, err := resolvePSPath()
	if err != nil {
		return nil, err
	}
	cmd := exec.CommandContext(ctx, ps, "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", "Get-DnsClientServerAddress -ErrorAction Stop | Select-Object InterfaceAlias,AddressFamily,ServerAddresses | ConvertTo-Json -Depth 4 -Compress")
	prepareProcess(cmd)
	b, e := cmd.Output()
	if e != nil {
		return nil, errors.New("не удалось прочитать DNS Windows")
	}
	if len(b) > 131072 {
		return nil, errors.New("слишком большой отчёт DNS")
	}
	return string(b), nil
}

func previewDNSRecovery(ctx context.Context, _ string) ([]RecoveryPreviewItem, error) {
	active, err := hasRecordedDNS("")
	if err != nil {
		return []RecoveryPreviewItem{{
			Item:           "state.json",
			ProposedAction: "skip",
			SkipReason:     err.Error(),
		}}, err
	}
	if !active {
		return []RecoveryPreviewItem{}, nil
	}
	ps, err := resolvePSPath()
	if err != nil {
		return nil, err
	}
	job, err := os.MkdirTemp("", "dagami-dns-preview-*")
	if err != nil {
		return nil, err
	}
	defer os.RemoveAll(job)
	script := filepath.Join(job, "dns.ps1")
	if _, err = writeVerifiedScript(script, []byte(resources.SystemDNS)); err != nil {
		return nil, err
	}
	cmd := exec.CommandContext(ctx, ps, "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass", "-File", script, "-Operation", "Preview")
	prepareProcess(cmd)
	b, err := cmd.Output()
	if err != nil {
		return nil, errors.New("не удалось построить предварительный просмотр восстановления DNS")
	}
	raw := strings.TrimSpace(decodePSOutput(b))
	if raw == "" || raw == "[]" {
		return []RecoveryPreviewItem{}, nil
	}
	if strings.HasPrefix(raw, "{") {
		var single RecoveryPreviewItem
		if err = json.Unmarshal([]byte(raw), &single); err != nil {
			return nil, fmt.Errorf("некорректный ответ предварительного просмотра DNS: %w", err)
		}
		return []RecoveryPreviewItem{single}, nil
	}
	var items []RecoveryPreviewItem
	if err = json.Unmarshal([]byte(raw), &items); err != nil {
		return nil, fmt.Errorf("некорректный ответ предварительного просмотра DNS: %w", err)
	}
	return items, nil
}

func dnsChange(ctx context.Context, _ string, operation, server, _ string) (string, error) {
	op := map[string]string{"apply": "Apply", "restore": "Restore", "reset": "ResetAll"}[operation]
	if op == "" {
		return "", errors.New("неверная операция DNS")
	}
	ps, err := resolvePSPath()
	if err != nil {
		return "", err
	}
	if err = checkDNSHelperMutexIdle(); err != nil {
		return "", err
	}
	jobID := ID()
	request := map[string]any{
		"JobId":              jobID,
		"Operation":          op,
		"Server":             server,
		"Preset":             "Development",
		"ChangeAdapters":     false,
		"UseNrpt":            true,
		"ReplaceExisting":    false,
		"KeepExternalChanges": true,
		"ReplaceActiveSetup": false,
		"ConfirmResetAll":    operation == "reset",
		"Adapters":           []any{},
		"EncryptedStub":      false,
	}
	raw, err := json.Marshal(request)
	if err != nil {
		return "", err
	}
	payload := base64.StdEncoding.EncodeToString(raw)
	job, err := os.MkdirTemp("", "dagami-dns-*")
	if err != nil {
		return "", err
	}
	defer os.RemoveAll(job)
	script := filepath.Join(job, "dns.ps1")
	result := filepath.Join(job, "result.txt")
	expectedHash, err := writeVerifiedScript(script, []byte(resources.SystemDNS))
	if err != nil {
		return "", err
	}
	// Verify script SHA-256 right before execution inside the elevated context.
	inner := "$ErrorActionPreference='Stop'; " +
		"$h=(Get-FileHash -LiteralPath " + psQuote(script) + " -Algorithm SHA256).Hash.ToLowerInvariant(); " +
		"if($h -ne " + psQuote(expectedHash) + "){throw 'DNS script integrity mismatch'}; " +
		"& " + psQuote(ps) + " -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File " + psQuote(script) + " -Operation " + op + " -RequestBase64 " + psQuote(payload) + " *> " + psQuote(result) + "; exit $LASTEXITCODE"
	var cmd *exec.Cmd
	if isProcessElevated() {
		cmd = exec.CommandContext(ctx, ps, "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", encodedPS(inner))
	} else {
		outer := "try { $p=Start-Process -FilePath " + psQuote(ps) + " -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList @('-NoProfile','-NonInteractive','-WindowStyle','Hidden','-EncodedCommand'," + psQuote(encodedPS(inner)) + "); exit $p.ExitCode } catch [System.ComponentModel.Win32Exception] { if($_.Exception.NativeErrorCode -eq 1223){ exit 1223 }; throw }"
		cmd = exec.CommandContext(ctx, ps, "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", encodedPS(outer))
	}
	prepareProcess(cmd)
	runErr := cmd.Run()
	code := 0
	if runErr != nil {
		code = -1
		if cmd.ProcessState != nil {
			code = cmd.ProcessState.ExitCode()
		}
	}
	if code == dnsUacCancelledCode {
		return "", errors.New("операция отменена в окне UAC; изменения DNS не выполнялись")
	}
	if ok, msg, found := readDNSJobReport(jobID); found {
		if runErr == nil && ok {
			return msg, nil
		}
		if msg != "" {
			return "", errors.New(msg)
		}
	}
	data, _ := os.ReadFile(result)
	text := decodePSOutput(data)
	if runErr != nil {
		if text != "" {
			return "", fmt.Errorf("DNS не подтверждён (код %d): %s", code, text)
		}
		return "", errors.New("DNS не подтверждён или отменён UAC; код: " + strconv.Itoa(code))
	}
	return text, nil
}
