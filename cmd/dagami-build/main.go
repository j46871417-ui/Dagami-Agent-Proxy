// dagami-build is the Python-free desktop build, test and packaging entry point.
package main

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/sha256"
	"debug/pe"
	binaryencoding "encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"io/fs"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"runtime"
	"sort"
	"strings"
	"time"

	"dagami.local/agentproxy/internal/buildinfo"
)

const nativeExe = "DagamiAgentProxy.exe"
const consoleExe = "DagamiCli.exe"

var nativeSources = strings.Fields(`Core/Program.cs Core/JobObjectManager.cs Core/Logger.cs Core/BugReports.cs Configuration/AppModels.cs Configuration/ConfigManager.cs Configuration/ProfileTransfer.cs Diagnostics/DiagnosticRunner.cs Diagnostics/LocalMonitoringSummary.cs Diagnostics/ProxyDiagnostics.cs Proxy/LocalProxyBridge.cs Proxy/ProxyEngine.cs Proxy/AiRoutePlan.cs Proxy/AiServiceCoverage.cs Proxy/AutomaticAiRoute.cs Proxy/AutomaticSystemRoute.cs Dns/DnsManager.cs Dns/AnswerSanity.cs Dns/BrowserDiagnostics.cs Dns/DnsAgent.cs Dns/DnsBenchmark.cs Dns/DnsCatalogue.cs Dns/DnsProviders.cs Dns/DnsTransport.cs Dns/LocalPort53.cs Dns/SystemDnsManager.cs Networking/DpiDesync.cs Networking/DpiPacketSplitter.cs Networking/GatewayTransport.cs Networking/HttpWire.cs Networking/LoopbackPeer.cs Networking/RouteHealth.cs Networking/RouteStatistics.cs Networking/SelectiveProxyRules.cs Networking/WinDivertPacketTest.cs Applications/AppProxyPolicy.cs Applications/ApplicationDiscovery.cs Applications/ApplicationRuntime.cs Applications/ApplicationSupport.cs Applications/JetBrainsProxySettings.cs Applications/AntigravityIntegration.cs Applications/AntigravityLogin.cs Applications/AntigravityModelFeedback.cs Applications/NativeShortcuts.cs Applications/NativeLaunchBroker.cs Applications/NativeSessions.cs Cli/CliRegionGate.cs Cli/NativeCli.cs Cli/NativeCliApps.cs Cli/WindowsCli.cs Platform/Brand.cs Platform/BrowserExtensionManager.cs Platform/NativeStartup.cs Platform/ProxyEnvironment.cs Platform/WindowsMenu.cs Platform/WindowsNetworkProfile.cs Recovery/RecoveryTool.cs Security/ManagedAccess.cs Security/PrivateDagamiAccess.cs Security/ProxyAccess.cs Updates/NativeUpdates.cs Updates/UpdateInstaller.cs Updates/UpdateUi.cs Ui/MainForm.Core.cs Ui/ModernizationDialogs.cs Ui/AntigravityUi.cs Ui/FluentUi.cs Ui/NativeUi.cs Ui/SimpleUi.cs`)
var references = strings.Fields("System.dll System.Core.dll System.Drawing.dll System.Windows.Forms.dll System.Security.dll System.Web.Extensions.dll System.IO.Compression.dll System.Xml.dll System.ServiceProcess.dll")
var targets = []string{"windows/amd64", "darwin/amd64", "darwin/arm64", "linux/amd64", "linux/arm64"}
var secretPatterns = map[string]*regexp.Regexp{
	"GitHub token":       regexp.MustCompile(`\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{40,})`),
	"Telegram bot token": regexp.MustCompile(`\b[0-9]{6,12}:[A-Za-z0-9_-]{30,}\b`),
	"private key":        regexp.MustCompile(`-----BEGIN (?:RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----`),
	"OpenAI key":         regexp.MustCompile(`\bsk-(?:proj-|svcacct-)?[A-Za-z0-9]{32,}`),
	"AWS access ID":      regexp.MustCompile(`\bAKIA[A-Z0-9]{16}\b`),
	"Google API key":     regexp.MustCompile(`\bAIza[0-9A-Za-z_-]{35}\b`),
}

func main() {
	if e := run(); e != nil {
		fmt.Fprintln(os.Stderr, e)
		os.Exit(1)
	}
}
func run() error {
	if len(os.Args) == 2 && os.Args[1] == "audit" {
		return auditIndex()
	}
	if len(os.Args) == 4 && os.Args[1] == "check-cli" {
		return checkRoutingCLI(os.Args[2], os.Args[3])
	}
	target := flag.String("target", runtime.GOOS+"/"+runtime.GOARCH, "target GOOS/GOARCH or all")
	out := flag.String("out", "dist-portable/native-next", "output directory")
	check := flag.Bool("test", false, "run Go fixtures before packaging")
	native := flag.Bool("windows-native", false, "also export the standalone WinForms EXE")
	nativeChecks := flag.Bool("native-checks", false, "run selected WinForms preview/fixture checks")
	cliChecks := flag.Bool("cli-checks", false, "exercise native CLI binaries through a loopback origin and proxy")
	release := flag.Bool("release", false, "package native GUI and separate CLI builds for the selected platforms")
	source := flag.Bool("source", false, "also package desktop source and build instructions")
	routing := flag.Bool("routing-only", false, "build only app routing and connectivity checks, without DNS changes or binary inspection")
	signTool := flag.String("sign-tool", "", "path to Windows SDK SignTool.exe")
	thumbprint := flag.String("sign-thumbprint", "", "thumbprint of a code signing certificate in the current user's store")
	timestamp := flag.String("timestamp-url", "", "HTTPS RFC 3161 timestamp URL for Windows signing")
	flag.Parse()
	if *routing && (*native || *nativeChecks || *release || *cliChecks) {
		return errors.New("routing-only cannot be combined with WinForms builds or checks")
	}
	var sign func(string) error
	if *signTool != "" || *thumbprint != "" || *timestamp != "" {
		u, err := url.Parse(*timestamp)
		if runtime.GOOS != "windows" || *signTool == "" || !regexp.MustCompile(`^[[:xdigit:]]{40}$`).MatchString(*thumbprint) || err != nil || u.Scheme != "https" || u.Hostname() == "" || u.User != nil {
			return errors.New("Windows signing requires SignTool, a 40-digit certificate thumbprint and an HTTPS timestamp URL")
		}
		if *target != "windows/amd64" && *target != "all" && !*native && !*nativeChecks {
			return errors.New("signing requires a Windows target")
		}
		sign = func(exe string) error {
			if err := execRun(*signTool, nil, "sign", "/sha1", *thumbprint, "/fd", "SHA256", "/tr", *timestamp, "/td", "SHA256", exe); err != nil {
				return fmt.Errorf("Authenticode signing: %w", err)
			}
			if err := execRun(*signTool, nil, "verify", "/pa", "/tw", exe); err != nil {
				return fmt.Errorf("Authenticode verification: %w", err)
			}
			return nil
		}
	}
	if _, e := os.Stat("go.mod"); e != nil {
		return errors.New("run from the repository root")
	}
	dir, e := filepath.Abs(*out)
	if e != nil {
		return e
	}
	if e = os.MkdirAll(dir, 0755); e != nil {
		return e
	}
	tmp, e := os.MkdirTemp("", "dagami-build-")
	if e != nil {
		return e
	}
	defer os.RemoveAll(tmp)
	if *check {
		args := []string{"test"}
		if *routing {
			args = append(args, "-tags", "routing_only")
		}
		if e = execRun("go", nil, append(args, "./...")...); e != nil {
			return e
		}
	}
	all := []string{*target}
	if *target == "all" {
		all = targets
	}
	manifest := map[string]string{}
	var windowsBinary string
	var child string
	if *cliChecks {
		child = filepath.Join(tmp, "dagami-route-fixture")
		if runtime.GOOS == "windows" {
			child += ".exe"
		}
		if e = buildGo(child, runtime.GOOS, runtime.GOARCH, "./cmd/dagami-build/testdata/route_child.go"); e != nil {
			return e
		}
	}
	if !*routing && (runtime.GOOS == "windows" && (*target == "all" || *target == "windows/amd64") || *native || *nativeChecks) {
		windowsDir := filepath.Join(tmp, "winforms")
		if *native || *nativeChecks {
			windowsDir = dir
		}
		windowsBinary, e = buildWindows(windowsDir, sign)
		if e != nil {
			return e
		}
		if *native || *nativeChecks {
			if e = addHash(manifest, windowsBinary); e != nil {
				return e
			}
			if e = addHash(manifest, filepath.Join(windowsDir, consoleExe)); e != nil {
				return e
			}
		}
		consoleArchive := filepath.Join(dir, "Dagami-Agent-Proxy-"+buildinfo.ReleaseTag+"-windows-cli.zip")
		if e = packageConsole(filepath.Join(windowsDir, consoleExe), consoleArchive); e != nil {
			return e
		}
		if e = addHash(manifest, consoleArchive); e != nil {
			return e
		}
		if *cliChecks {
			if e = checkRoutingCLI(filepath.Join(windowsDir, consoleExe), child); e != nil {
				return e
			}
		}
	}
	for _, t := range all {
		valid := false
		for _, known := range targets {
			if t == known {
				valid = true
			}
		}
		if !valid {
			return fmt.Errorf("unsupported target %q", t)
		}
		parts := strings.Split(t, "/")
		if *release && parts[0] != "windows" {
			bundle, cli, err := buildTerminal(tmp, dir, parts[0], parts[1])
			if err != nil {
				return err
			}
			if e = addHash(manifest, bundle); e != nil {
				return e
			}
			if *cliChecks && t == runtime.GOOS+"/"+runtime.GOARCH {
				if e = checkRoutingCLI(cli, child); e != nil {
					return e
				}
			}
		}
		if *release && parts[0] == "windows" && windowsBinary == "" {
			return errors.New("Windows release requires the native Windows compiler")
		}
		bundle, e := buildPortable(tmp, dir, parts[0], parts[1], *routing, windowsBinary, sign, *release)
		if e != nil {
			return e
		}
		if e = addHash(manifest, bundle); e != nil {
			return e
		}
	}
	// The portable terminal frontend is also runnable as a Windows test binary.
	// Its shipping Windows counterpart is the native C# executable.
	if *cliChecks && runtime.GOOS == "windows" {
		portable := filepath.Join(tmp, "dagami-portable-fixture.exe")
		if e = buildGo(portable, runtime.GOOS, runtime.GOARCH, "./cmd/dagami-cli"); e != nil {
			return e
		}
		if e = checkRoutingCLI(portable, child); e != nil {
			return e
		}
	}
	if *nativeChecks {
		if e = checkConsole(filepath.Join(filepath.Dir(windowsBinary), consoleExe)); e != nil {
			return e
		}
		checks := filepath.Join(tmp, "windows-checks")
		if e = checkWindows(windowsBinary, checks); e != nil {
			return e
		}
		previews := filepath.Join(dir, "previews")
		if e = os.MkdirAll(previews, 0755); e != nil {
			return e
		}
		for _, image := range []string{"local-apps.png", "local-page-2.png", "dark-apps.png", "dark-connection.png"} {
			if e = copyFile(filepath.Join(checks, image), filepath.Join(previews, image), 0644); e != nil {
				return e
			}
		}
	}
	if *source {
		zipPath := filepath.Join(dir, "dagami-desktop-source.zip")
		if e = sourceZip(zipPath); e != nil {
			return e
		}
		if e = addHash(manifest, zipPath); e != nil {
			return e
		}
	}
	data, _ := json.MarshalIndent(manifest, "", "  ")
	if e = os.WriteFile(filepath.Join(dir, "SHA256SUMS.json"), append(data, '\n'), 0644); e != nil {
		return e
	}
	names := make([]string, 0, len(manifest))
	for name := range manifest {
		names = append(names, name)
	}
	sort.Strings(names)
	var sums strings.Builder
	for _, name := range names {
		fmt.Fprintf(&sums, "%s  %s\n", manifest[name], name)
	}
	return os.WriteFile(filepath.Join(dir, "SHA256SUMS.txt"), []byte(sums.String()), 0644)
}
func buildGo(path, osName, arch, target string) error {
	return execRun("go", []string{"GOOS=" + osName, "GOARCH=" + arch, "CGO_ENABLED=0"},
		"build", "-trimpath", "-buildvcs=false", "-mod=readonly", "-ldflags", "-s -w -buildid=", "-o", path, target)
}

func buildTerminal(tmp, out, osName, arch string) (string, string, error) {
	label := osName + "-" + arch
	exe := filepath.Join(tmp, label, "DagamiCli")
	if err := os.MkdirAll(filepath.Dir(exe), 0755); err != nil {
		return "", "", err
	}
	if err := buildGo(exe, osName, arch, "./cmd/dagami-cli"); err != nil {
		return "", "", err
	}
	archive := filepath.Join(out, "Dagami-Agent-Proxy-"+buildinfo.ReleaseTag+"-"+label+"-cli.zip")
	err := writeZIP(archive, func(z *zip.Writer) error {
		if e := zipFile(z, exe, "DagamiCli", 0755); e != nil {
			return e
		}
		for _, name := range []string{"docs/TERMINAL_CLI.md", "LICENSE", "THIRD_PARTY_NOTICES.md"} {
			if e := zipFile(z, name, filepath.Base(name), 0644); e != nil {
				return e
			}
		}
		return nil
	})
	return archive, exe, err
}
func execRun(name string, env []string, args ...string) error {
	cmd := exec.Command(name, args...)
	cmd.Env = append(os.Environ(), env...)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	return cmd.Run()
}
func buildPortable(tmp, out, osName, arch string, routing bool, winForms string, sign func(string) error, release bool) (string, error) {
	label := osName + "-" + arch
	build := filepath.Join(tmp, label)
	if e := os.MkdirAll(build, 0755); e != nil {
		return "", e
	}
	binary := "DagamiAgentProxy"
	if osName == "windows" {
		binary = nativeExe
	}
	path := filepath.Join(build, binary)
	args := []string{"build", "-trimpath", "-buildvcs=false", "-mod=readonly", "-ldflags", "-s -w -buildid="}
	variant := "Portable"
	if routing {
		args = append(args, "-tags", "routing_only")
		variant = "Routing"
	}
	if osName == "windows" && winForms != "" {
		path, variant = winForms, "Desktop"
	} else {
		if e := execRun("go", []string{"GOOS=" + osName, "GOARCH=" + arch, "CGO_ENABLED=0"}, append(args, "-o", path, "./cmd/dagami")...); e != nil {
			return "", e
		}
		if osName == "windows" && sign != nil {
			if e := sign(path); e != nil {
				return "", e
			}
		}
	}
	archive := filepath.Join(out, "Dagami-"+variant+"-"+label+".zip")
	if release && osName != "windows" {
		archive = filepath.Join(out, "Dagami-Agent-Proxy-"+buildinfo.ReleaseTag+"-"+label+"-gui.zip")
	}
	if variant == "Desktop" {
		archive = filepath.Join(out, "Dagami-Agent-Proxy-"+buildinfo.ReleaseTag+"-windows.zip")
	}
	e := writeZIP(archive, func(z *zip.Writer) error {
		if osName == "darwin" {
			if e := zipMacApp(z, path, "Dagami Agent Proxy", binary, "ru.dagami.portable"); e != nil {
				return e
			}
			if e := zipMacApp(z, path, "Dagami Recovery", "DagamiRecovery", "ru.dagami.portable.recovery"); e != nil {
				return e
			}
		} else {
			if e := zipFile(z, path, binary, 0755); e != nil {
				return e
			}
			if osName == "linux" {
				if e := zipFile(z, path, "DagamiRecovery", 0755); e != nil {
					return e
				}
			}
		}
		if variant == "Desktop" {
			hashes := map[string]string{}
			for _, name := range []string{"DagamiRecovery.exe", "DagamiUninstall.exe", consoleExe} {
				alias := filepath.Join(filepath.Dir(path), name)
				if e := zipFile(z, alias, name, 0755); e != nil {
					return e
				}
				if e := addHash(hashes, alias); e != nil {
					return e
				}
			}
			// Older Windows updaters require the native console under its former name.
			const legacyConsole = "dagami-proxy.exe"
			if e := zipFile(z, filepath.Join(filepath.Dir(path), consoleExe), legacyConsole, 0755); e != nil {
				return e
			}
			hashes[legacyConsole] = hashes[consoleExe]
			if e := addHash(hashes, path); e != nil {
				return e
			}
			data, err := json.MarshalIndent(hashes, "", "  ")
			if err != nil {
				return err
			}
			if e := zipText(z, "SHA256-native.json", string(data)+"\n"); e != nil {
				return e
			}
			if e := zipFile(z, "docs/WINDOWS_CLI.md", "docs/WINDOWS_CLI.md", 0644); e != nil {
				return e
			}
		}
		for _, name := range []string{"README.zh-CN.md", "docs/PILOT.zh-CN.md", "docs/QUICK_START.md", "docs/USER_GUIDE.md", "docs/TERMINAL_CLI.md", "docs/RECOVERY.md", "docs/LINUX_MACOS.md", "APPLICATIONS.md", "SYSTEM_DNS.md", "STARTUP.md", "BUG_REPORTS.md", "bug_reports/README.md", "NATIVE_NEXT.md", "APP_ROUTING.md", "MANAGED_ACCESS.md", "RELEASE_NOTES.md", "LICENSE", "THIRD_PARTY_NOTICES.md"} {
			if e := zipFile(z, name, name, 0644); e != nil {
				return e
			}
		}
		if osName != "windows" {
			prefix := ""
			if osName == "darwin" {
				prefix = "Dagami Agent Proxy.app/Contents/Resources/"
			}
			for _, file := range append(append([]string(nil), browserExtensionFiles...), "config.js") {
				if e := zipFile(z, "browser-extension/"+file, prefix+"browser-extension/"+file, 0644); e != nil {
					return e
				}
			}
			if e := zipFile(z, "assets/browser-extension/Dagami-Proxy-0.5.7.crx", prefix+"assets/browser-extension/Dagami-Proxy-0.5.7.crx", 0644); e != nil {
				return e
			}
		}
		if osName == "windows" {
			return nil
		}
		dep, e := exec.Command("go", "list", "-m", "-f", "{{.Dir}}", "github.com/ebitengine/purego").Output()
		if e != nil {
			return e
		}
		return zipFile(z, filepath.Join(strings.TrimSpace(string(dep)), "LICENSE"), "LICENSE-purego.txt", 0644)
	})
	if e != nil {
		return "", e
	}
	fmt.Println(archive)
	return archive, nil
}
func zipMacApp(z *zip.Writer, path, name, binary, identifier string) error {
	base := name + ".app/Contents/"
	if e := zipFile(z, path, base+"MacOS/"+binary, 0755); e != nil {
		return e
	}
	// Package the original project icon as a PNG-backed macOS ICNS resource.
	png, err := os.ReadFile("assets/icon-64.png")
	if err != nil {
		return err
	}
	icon := make([]byte, 16+len(png))
	copy(icon, "icns")
	binaryencoding.BigEndian.PutUint32(icon[4:8], uint32(len(icon)))
	copy(icon[8:12], "icp6")
	binaryencoding.BigEndian.PutUint32(icon[12:16], uint32(8+len(png)))
	copy(icon[16:], png)
	if err = zipText(z, base+"Resources/Dagami.icns", string(icon)); err != nil {
		return err
	}
	// Recovery has its own bundle identifier so Finder can open it while the main window is running.
	plist := fmt.Sprintf(`<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>%s</string>
<key>CFBundleExecutable</key><string>%s</string>
<key>CFBundleName</key><string>%s</string>
<key>CFBundleDisplayName</key><string>%s</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleIconFile</key><string>Dagami.icns</string>
<key>NSAppleEventsUsageDescription</key><string>Dagami открывает выбранное консольное приложение в Terminal.</string>
<key>CFBundleShortVersionString</key><string>%s</string>
<key>CFBundleVersion</key><string>%s</string>
<key>LSMinimumSystemVersion</key><string>13.0</string>
</dict></plist>
`, identifier, binary, name, name, buildinfo.NumericVersion, buildinfo.NumericVersion)
	return zipText(z, base+"Info.plist", plist)
}

func compiler() string {
	return filepath.Join(os.Getenv("WINDIR"), "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe")
}

var browserExtensionFiles = []string{
	"manifest.json", "background.js", "route.js",
	"popup.html", "popup.css", "popup.js", "popup-sites.js",
	"unlock-hook.js", "unlock-manager.js", "unlock-sites.js", "unlock-status.js",
	"icon-16.png", "icon-32.png", "icon-48.png", "icon-128.png",
	"LICENSE",
}

func buildWindows(dir string, sign func(string) error) (string, error) {
	if runtime.GOOS != "windows" {
		return "", errors.New("WinForms compilation requires Windows")
	}
	if e := os.MkdirAll(dir, 0755); e != nil {
		return "", e
	}
	out := filepath.Join(dir, nativeExe)
	temp, e := os.MkdirTemp(dir, ".compile-")
	if e != nil {
		return "", e
	}
	defer os.RemoveAll(temp)
	uiOnly := map[string]bool{
		"Ui/MainForm.Core.cs": true, "Ui/ModernizationDialogs.cs": true, "Ui/NativeUi.cs": true, "Ui/FluentUi.cs": true, "Ui/SimpleUi.cs": true,
		"Ui/AntigravityUi.cs": true, "Applications/AntigravityModelFeedback.cs": true, "Updates/UpdateUi.cs": true, "Networking/WinDivertPacketTest.cs": true,
	}
	for _, binary := range []struct{ name, target, entry string }{
		{nativeExe, "winexe", "DevProxyApp.Program"},
		{consoleExe, "exe", "DevProxyApp.ConsoleProgram"},
	} {
		ready := filepath.Join(temp, binary.name)
		cli := binary.target == "exe"
		args := []string{"/nologo", "/platform:anycpu", "/optimize+", "/target:" + binary.target, "/main:" + binary.entry, "/out:" + ready}
		if cli {
			args = append(args, "/define:DAGAMI_CLI")
		}
		for _, r := range references {
			if !cli || (r != "System.Drawing.dll" && r != "System.Windows.Forms.dll") {
				args = append(args, "/reference:"+r)
			}
		}
		for _, file := range nativeSources {
			if !cli || !uiOnly[file] {
				args = append(args, filepath.Join("src", file))
			}
		}
		args = append(args, "/win32manifest:src/app.manifest", "/resource:src/SystemDns.ps1,DevProxy.SystemDns.ps1",
			"/resource:assets/dagami-proxy-domains.txt,DevProxy.SelectiveDomains")
		if !cli {
			args = append(args, "/win32icon:assets/dagami-agent-proxy.ico", "/resource:assets/dagami-agent-proxy.ico,Dagami.AgentProxy.ico",
				"/resource:assets/icon-64.png,Dagami.AgentProxy.png")
			for _, file := range browserExtensionFiles {
				args = append(args, "/resource:browser-extension/"+file+",DevProxy.BrowserExtension."+file)
			}
			args = append(args, "/resource:assets/browser-extension/Dagami-Proxy-0.5.7.crx,DevProxy.BrowserExtension.Crx")
		}
		if e = execRun(compiler(), nil, args...); e != nil {
			return "", e
		}
		if sign != nil {
			if e = sign(ready); e != nil {
				return "", e
			}
		}
		if e = copyFile(ready, filepath.Join(dir, binary.name), 0755); e != nil {
			return "", e
		}
	}
	for _, name := range []string{"DagamiRecovery.exe", "DagamiUninstall.exe"} {
		if e = copyFile(out, filepath.Join(dir, name), 0755); e != nil {
			return "", e
		}
	}
	fmt.Println(out)
	return out, nil
}

func packageConsole(exe, archive string) error {
	return writeZIP(archive, func(z *zip.Writer) error {
		if err := zipFile(z, exe, consoleExe, 0755); err != nil {
			return err
		}
		for _, name := range []string{"docs/WINDOWS_CLI.md", "LICENSE", "THIRD_PARTY_NOTICES.md"} {
			if err := zipFile(z, name, filepath.Base(name), 0644); err != nil {
				return err
			}
		}
		return nil
	})
}

func checkConsole(exe string) error {
	binary, err := pe.Open(exe)
	if err != nil {
		return err
	}
	var subsystem uint16
	switch header := binary.OptionalHeader.(type) {
	case *pe.OptionalHeader32:
		subsystem = header.Subsystem
	case *pe.OptionalHeader64:
		subsystem = header.Subsystem
	}
	binary.Close()
	if subsystem != 3 {
		return errors.New("Windows CLI must be a console-subsystem executable")
	}
	for _, test := range []struct {
		args  []string
		input string
		code  int
		text  string
	}{
		{nil, "", 0, "0 - Выход"},
		{nil, "9\n0\n0\n", 0, "Проверка HTTPS"},
		{nil, "99\n2\n0\n3\n0\n0\n", 0, "3 - Обновить каталог и выбрать DNS"},
		{nil, "4\n1\n0\n3\n0\n0\n", 0, "3 - Обновить каталог и выбрать DNS"},
		{[]string{"--version"}, "", 0, buildinfo.ReleaseTag},
		{[]string{"terms"}, "", 0, "As Is"},
		{[]string{"unknown-command"}, "", 2, "DagamiCli.exe"},
		{[]string{"apps", "--json"}, "", 0, `"app":"codex-gui"`},
		{[]string{"auto", "Codex", "--unknown"}, "", 2, "--public"},
		{[]string{"dns", "catalog"}, "", 0, `"providers":`},
		{[]string{"recover", "--dry-run"}, "", 0, "Прокси Windows"},
	} {
		ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
		cmd := exec.CommandContext(ctx, exe, test.args...)
		var stdout, stderr bytes.Buffer
		cmd.Stdout, cmd.Stderr = &stdout, &stderr
		cmd.Stdin = strings.NewReader(test.input)
		err := cmd.Run()
		cancel()
		code := 0
		if err != nil {
			var exit *exec.ExitError
			if !errors.As(err, &exit) {
				return err
			}
			code = exit.ExitCode()
		}
		output, other := &stdout, &stderr
		if test.code != 0 {
			output, other = &stderr, &stdout
		}
		if code != test.code || !strings.Contains(output.String(), test.text) || other.Len() != 0 {
			return fmt.Errorf("console fixture %v returned %d: stdout=%q stderr=%q", test.args, code, stdout.String(), stderr.String())
		}
	}
	fmt.Println("PASS standalone Windows console commands and exit codes")
	return nil
}
func checkWindows(exe, dir string) error {
	if e := os.MkdirAll(dir, 0755); e != nil {
		return e
	}
	lib := filepath.Join(dir, nativeExe)
	if e := copyFile(exe, lib, 0755); e != nil {
		return e
	}
	for _, name := range []string{"SecurityReviewChecks", "LocalUiChecks", "ConnectionRecoveryChecks", "SystemDnsUiChecks", "AntigravityPatchChecks", "ManagedAccessChecks", "ModernizationChecks"} {
		out := filepath.Join(dir, name+".exe")
		args := []string{"/nologo", "/target:exe", "/out:" + out, "/reference:" + lib}
		for _, r := range references {
			args = append(args, "/reference:"+r)
		}
		args = append(args, filepath.Join("tests", "native", name+".cs"))
		if e := execRun(compiler(), nil, args...); e != nil {
			return e
		}
		cmd := exec.Command(out)
		cmd.Dir = dir
		cmd.Env = append(os.Environ(), "TEMP="+dir, "TMP="+dir)
		data, e := cmd.CombinedOutput()
		fmt.Print(string(data))
		if e != nil {
			return e
		}
		if !strings.Contains(string(data), "PASS") {
			return fmt.Errorf("%s did not report PASS", name)
		}
	}
	return execRun("go", []string{"DAGAMI_NATIVE_MANAGED_CHECKS=" + filepath.Join(dir, "ManagedAccessChecks.exe")}, "test", "./internal/managed", "-run", "^TestWindowsProofInteroperability$", "-count=1")
}
func copyFile(from, to string, mode fs.FileMode) error {
	data, e := os.ReadFile(from)
	if e != nil {
		return e
	}
	return os.WriteFile(to, data, mode)
}
func addHash(m map[string]string, file string) error {
	f, e := os.Open(file)
	if e != nil {
		return e
	}
	defer f.Close()
	h := sha256.New()
	if _, e = io.Copy(h, f); e != nil {
		return e
	}
	m[filepath.Base(file)] = hex.EncodeToString(h.Sum(nil))
	return nil
}
func writeZIP(path string, write func(*zip.Writer) error) error {
	// Publish the archive only after the central directory and file are closed.
	f, err := os.CreateTemp(filepath.Dir(path), ".dagami-archive-*")
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	zipWriter := zip.NewWriter(f)
	err = write(zipWriter)
	closeZIP := zipWriter.Close()
	closeFile := f.Close()
	if err = errors.Join(err, closeZIP, closeFile); err != nil {
		return err
	}
	if err = os.Chmod(f.Name(), 0644); err != nil {
		return err
	}
	return os.Rename(f.Name(), path)
}
func zipFile(z *zip.Writer, path, name string, mode fs.FileMode) error {
	fi, e := os.Lstat(path)
	if e != nil {
		return e
	}
	if !fi.Mode().IsRegular() {
		return fmt.Errorf("archive refuses a link or device: %s", path)
	}
	f, e := os.Open(path)
	if e != nil {
		return e
	}
	defer f.Close()
	h := &zip.FileHeader{Name: filepath.ToSlash(name), Method: zip.Deflate}
	h.SetMode(mode)
	w, e := z.CreateHeader(h)
	if e != nil {
		return e
	}
	_, e = io.Copy(w, f)
	return e
}
func zipText(z *zip.Writer, name, text string) error {
	w, e := z.Create(name)
	if e != nil {
		return e
	}
	_, e = io.WriteString(w, text)
	return e
}
func sourceZip(path string) error {
	names := []string{"go.mod", "go.sum", "LICENSE", "README.md", "NATIVE_NEXT.md", "APPLICATIONS.md", "APP_ROUTING.md", "MANAGED_ACCESS.md", "RELEASE_NOTES.md", "STARTUP.md", "SYSTEM_DNS.md", "BUG_REPORTS.md", "SOURCE_POLICY.md", "SECURITY_FIXES.md", "THIRD_PARTY_NOTICES.md", "CHANGELOG.md", "src/dns_script_windows.go", "src/SystemDns.ps1", "src/app.manifest", "assets/dagami-agent-proxy.ico", "assets/icon-64.png", "assets/dagami-logo.jpg", "assets/dagami-proxy-domains.txt", "docs/RECOVERY.md", "docs/ANDROID_PORT.md", "docs/LINUX_MACOS.md", "tools/run_native_checks.py", "tools/Test-WinDivertTls.ps1", "tests/browser_extension.mjs", "tests/native/README.md", "tests/native/SystemDnsChecks.ps1"}
	names = append(names, ".github/workflows/portable.yml", "README.zh-CN.md", "docs/PILOT.zh-CN.md", "docs/QUICK_START.md", "docs/USER_GUIDE.md", "docs/WINDOWS_CLI.md", "docs/TERMINAL_CLI.md", "docs/FORKING.md", "AGENTS.md", "bug_reports/README.md")
	names = append(names, "deployment/dns-catalogue/README.md", "deployment/dns-catalogue/providers.json",
		"deployment/dns-catalogue/refresh.py", "deployment/dns-catalogue/dagami-dns-catalogue.service",
		"deployment/dns-catalogue/dagami-dns-catalogue.timer", "deployment/dns-catalogue/test_refresh.py")
	for _, file := range browserExtensionFiles {
		names = append(names, "browser-extension/"+file)
	}
	for _, s := range nativeSources {
		names = append(names, "src/"+s)
	}
	fixtures, e := filepath.Glob("tests/native/*.cs")
	if e != nil {
		return e
	}
	names = append(names, fixtures...)
	for _, dir := range []string{"cmd/dagami", "cmd/dagami-cli", "cmd/dagami-build", "internal"} {
		e := filepath.WalkDir(dir, func(p string, d fs.DirEntry, e error) error {
			if e != nil {
				return e
			}
			if d.Type()&os.ModeSymlink != 0 {
				return fmt.Errorf("source link refused: %s", p)
			}
			switch filepath.Ext(p) {
			case ".go", ".html", ".js", ".css":
				if !d.IsDir() {
					names = append(names, p)
				}
			}
			return nil
		})
		if e != nil {
			return e
		}
	}
	return writeZIP(path, func(z *zip.Writer) error {
		for _, name := range names {
			if filepath.Ext(name) != ".png" && filepath.Ext(name) != ".ico" {
				data, e := os.ReadFile(name)
				if e != nil {
					return e
				}
				for label, re := range secretPatterns {
					if re.Match(data) {
						return fmt.Errorf("possible %s in %s; value withheld", label, name)
					}
				}
			}
			if e := zipFile(z, name, name, 0644); e != nil {
				return e
			}
		}
		return nil
	})
}
