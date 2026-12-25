package portable

import (
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
)

const (
	BrowserExtensionVersion = "0.5.7"
	BrowserExtensionID      = "agoglmjdgbckdpofafbagelkhjockhjp"
	BrowserExtensionCrxName = "Dagami-Proxy-0.5.7.crx"
)

var BrowserExtensionFiles = []string{
	"manifest.json",
	"background.js",
	"route.js",
	"popup.html",
	"popup.css",
	"popup.js",
	"popup-sites.js",
	"unlock-hook.js",
	"unlock-manager.js",
	"unlock-sites.js",
	"unlock-status.js",
	"icon-16.png",
	"icon-32.png",
	"icon-48.png",
	"icon-128.png",
	"LICENSE",
}

type BrowserExtTarget struct {
	ID                 string `json:"id"`
	Name               string `json:"name"`
	ExePath            string `json:"exePath,omitempty"`
	ExtensionsPage     string `json:"extensionsPage"`
	ExternalExtDir     string `json:"externalExtDir,omitempty"`
	SupportsAuto       bool   `json:"supportsAuto"`
	InstalledVersion   string `json:"installedVersion,omitempty"`
	NeedsUpdate        bool   `json:"needsUpdate"`
	StatusLabel        string `json:"statusLabel"`
}

func (b *BrowserExtTarget) updateStatus() {
	b.NeedsUpdate = b.SupportsAuto && b.InstalledVersion != "" && b.InstalledVersion != BrowserExtensionVersion
	switch {
	case !b.SupportsAuto:
		b.StatusLabel = "ручная установка (" + b.ExtensionsPage + ")"
	case b.InstalledVersion == "":
		b.StatusLabel = "не установлено"
	case b.NeedsUpdate:
		b.StatusLabel = "v" + b.InstalledVersion + " → доступно v" + BrowserExtensionVersion
	default:
		b.StatusLabel = "установлено v" + b.InstalledVersion
	}
}

func ExtensionInstallRoot() string {
	home, _ := os.UserHomeDir()
	switch runtime.GOOS {
	case "darwin":
		return filepath.Join(home, "Library", "Application Support", "DagamiProxy")
	case "windows":
		if local := os.Getenv("LOCALAPPDATA"); local != "" {
			return filepath.Join(local, "DagamiProxy")
		}
		return filepath.Join(home, "AppData", "Local", "DagamiProxy")
	default:
		if xdg := os.Getenv("XDG_DATA_HOME"); xdg != "" {
			return filepath.Join(xdg, "DagamiProxy")
		}
		return filepath.Join(home, ".local", "share", "DagamiProxy")
	}
}

func ExtensionUnpackedDir() string {
	return filepath.Join(ExtensionInstallRoot(), "extension")
}

func ExtensionCrxPath() string {
	return filepath.Join(ExtensionInstallRoot(), BrowserExtensionCrxName)
}

func extensionAutoUpdateFile(stateDir string) string {
	return filepath.Join(stateDir, "extension-autoupdate.txt")
}

func ExtensionAutoUpdateEnabled(stateDir string) bool {
	raw, err := os.ReadFile(extensionAutoUpdateFile(stateDir))
	if err != nil {
		return true
	}
	v := strings.TrimSpace(string(raw))
	return v != "0" && !strings.EqualFold(v, "false")
}

func SetExtensionAutoUpdateEnabled(stateDir string, enabled bool) error {
	if err := os.MkdirAll(stateDir, 0700); err != nil {
		return err
	}
	val := "0"
	if enabled {
		val = "1"
	}
	return os.WriteFile(extensionAutoUpdateFile(stateDir), []byte(val), 0600)
}

func FindBundledExtensionSource() (sourceDir, crxPath string) {
	var bases []string
	if exe, err := os.Executable(); err == nil {
		exeDir := filepath.Dir(exe)
		bases = append(bases,
			exeDir,
			filepath.Join(exeDir, "..", "Resources"),
			filepath.Join(exeDir, ".."),
		)
	}
	if wd, err := os.Getwd(); err == nil {
		bases = append(bases, wd)
	}
	for _, b := range bases {
		candDir := filepath.Join(b, "browser-extension")
		if fi, err := os.Stat(filepath.Join(candDir, "manifest.json")); err == nil && !fi.IsDir() {
			sourceDir = candDir
			for _, cp := range []string{
				filepath.Join(b, "assets", "browser-extension", BrowserExtensionCrxName),
				filepath.Join(b, BrowserExtensionCrxName),
			} {
				if cfi, cerr := os.Stat(cp); cerr == nil && !cfi.IsDir() {
					crxPath = cp
					break
				}
			}
			return sourceDir, crxPath
		}
	}
	return "", ""
}

func DetectExtensionBrowsers() []BrowserExtTarget {
	return detectExtensionBrowsersFor(runtime.GOOS, func() string {
		h, _ := os.UserHomeDir()
		return h
	}())
}

func detectExtensionBrowsersFor(goos, home string) []BrowserExtTarget {
	type spec struct {
		id, name, page string
		bins           []string
		apps           []string
		extDir         string
		auto           bool
	}
	var specs []spec
	switch goos {
	case "darwin":
		support := filepath.Join(home, "Library", "Application Support")
		specs = []spec{
			{"chrome", "Google Chrome", "chrome://extensions/", nil, []string{"/Applications/Google Chrome.app"}, filepath.Join(support, "Google", "Chrome", "External Extensions"), true},
			{"brave", "Brave", "brave://extensions/", nil, []string{"/Applications/Brave Browser.app"}, filepath.Join(support, "BraveSoftware", "Brave-Browser", "External Extensions"), true},
			{"edge", "Microsoft Edge", "edge://extensions/", nil, []string{"/Applications/Microsoft Edge.app"}, filepath.Join(support, "Microsoft Edge", "External Extensions"), true},
			{"chromium", "Chromium", "chrome://extensions/", nil, []string{"/Applications/Chromium.app"}, filepath.Join(support, "Chromium", "External Extensions"), true},
			{"vivaldi", "Vivaldi", "vivaldi://extensions/", nil, []string{"/Applications/Vivaldi.app"}, filepath.Join(support, "Vivaldi", "External Extensions"), true},
			{"opera", "Opera", "opera://extensions/", nil, []string{"/Applications/Opera.app", "/Applications/Opera GX.app"}, "", false},
		}
	case "linux":
		cfg := os.Getenv("XDG_CONFIG_HOME")
		if cfg == "" {
			cfg = filepath.Join(home, ".config")
		}
		specs = []spec{
			{"chrome", "Google Chrome", "chrome://extensions/", []string{"google-chrome", "google-chrome-stable"}, nil, filepath.Join(cfg, "google-chrome", "External Extensions"), true},
			{"chromium", "Chromium", "chrome://extensions/", []string{"chromium", "chromium-browser"}, nil, filepath.Join(cfg, "chromium", "External Extensions"), true},
			{"brave", "Brave", "brave://extensions/", []string{"brave-browser", "brave"}, nil, filepath.Join(cfg, "BraveSoftware", "Brave-Browser", "External Extensions"), true},
			{"edge", "Microsoft Edge", "edge://extensions/", []string{"microsoft-edge", "microsoft-edge-stable"}, nil, filepath.Join(cfg, "microsoft-edge", "External Extensions"), true},
			{"vivaldi", "Vivaldi", "vivaldi://extensions/", []string{"vivaldi", "vivaldi-stable"}, nil, filepath.Join(cfg, "vivaldi", "External Extensions"), true},
			{"opera", "Opera", "opera://extensions/", []string{"opera"}, nil, "", false},
		}
	default:
		return nil
	}

	var out []BrowserExtTarget
	for _, s := range specs {
		var found string
		for _, bin := range s.bins {
			if p, err := exec.LookPath(bin); err == nil {
				found = p
				break
			}
		}
		if found == "" {
			for _, app := range s.apps {
				if fi, err := os.Stat(app); err == nil && fi.IsDir() {
					found = app
					break
				}
			}
		}
		if found == "" {
			continue
		}
		t := BrowserExtTarget{
			ID:             s.id,
			Name:           s.name,
			ExePath:        found,
			ExtensionsPage: s.page,
			ExternalExtDir: s.extDir,
			SupportsAuto:   s.auto,
		}
		if s.auto && s.extDir != "" {
			t.InstalledVersion = readExternalExtVersion(s.extDir)
		}
		t.updateStatus()
		out = append(out, t)
	}
	return out
}

func readExternalExtVersion(extDir string) string {
	data, err := os.ReadFile(filepath.Join(extDir, BrowserExtensionID+".json"))
	if err != nil {
		return ""
	}
	var parsed struct {
		ExternalVersion string `json:"external_version"`
	}
	if json.Unmarshal(data, &parsed) != nil {
		return ""
	}
	return strings.TrimSpace(parsed.ExternalVersion)
}

func ExtractExtensionFiles(sourceDir, crxSource, destDir, crxDest string, port int) error {
	if sourceDir == "" {
		sourceDir, crxSource = FindBundledExtensionSource()
	}
	if sourceDir == "" {
		return errors.New("не найдены файлы расширения browser-extension (0.5.7)")
	}
	if port < 1 || port > 65535 {
		port = 53200
	}
	if err := os.MkdirAll(destDir, 0755); err != nil {
		return err
	}
	for _, name := range BrowserExtensionFiles {
		src := filepath.Join(sourceDir, name)
		dst := filepath.Join(destDir, name)
		if err := copyExtFile(src, dst); err != nil {
			return fmt.Errorf("файл расширения %s: %w", name, err)
		}
	}
	// Generate config.js with the requested local bridge port.
	cfgPath := filepath.Join(sourceDir, "config.js")
	if raw, err := os.ReadFile(cfgPath); err == nil {
		updated := strings.ReplaceAll(string(raw), "127.0.0.1:53200", fmt.Sprintf("127.0.0.1:%d", port))
		updated = strings.ReplaceAll(updated, "port: 53200", fmt.Sprintf("port: %d", port))
		if err := os.WriteFile(filepath.Join(destDir, "config.js"), []byte(updated), 0644); err != nil {
			return err
		}
	}
	if crxSource != "" && crxDest != "" {
		if err := os.MkdirAll(filepath.Dir(crxDest), 0755); err != nil {
			return err
		}
		if err := copyExtFile(crxSource, crxDest); err != nil {
			return err
		}
		_ = os.WriteFile(filepath.Join(filepath.Dir(crxDest), "version.txt"), []byte(BrowserExtensionVersion+"\n"), 0644)
	}
	return nil
}

func copyExtFile(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	tmp := dst + ".tmp"
	out, err := os.OpenFile(tmp, os.O_WRONLY|os.O_CREATE|os.O_TRUNC, 0644)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		_ = out.Close()
		_ = os.Remove(tmp)
		return err
	}
	if err := out.Close(); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return os.Rename(tmp, dst)
}

func InstallExtensionForBrowser(target BrowserExtTarget, sourceDir, crxSource string, port int) (string, error) {
	destDir := ExtensionUnpackedDir()
	crxDest := ExtensionCrxPath()
	if err := ExtractExtensionFiles(sourceDir, crxSource, destDir, crxDest, port); err != nil {
		return "", err
	}
	if !target.SupportsAuto || target.ExternalExtDir == "" {
		return fmt.Sprintf("%s: файлы расширения v%s распакованы в %s. Откройте %s, включите режим разработчика и выберите эту папку.",
			target.Name, BrowserExtensionVersion, destDir, target.ExtensionsPage), nil
	}
	if err := os.MkdirAll(target.ExternalExtDir, 0755); err != nil {
		return "", err
	}
	manifest := map[string]string{
		"external_crx":     crxDest,
		"external_version": BrowserExtensionVersion,
	}
	raw, _ := json.MarshalIndent(manifest, "", "  ")
	outPath := filepath.Join(target.ExternalExtDir, BrowserExtensionID+".json")
	if err := os.WriteFile(outPath, append(raw, '\n'), 0644); err != nil {
		return "", err
	}
	return fmt.Sprintf("%s: расширение v%s зарегистрировано (%s). Перезапустите %s.", target.Name, BrowserExtensionVersion, outPath, target.Name), nil
}

func UninstallExtensionForBrowser(target BrowserExtTarget) (string, error) {
	if !target.SupportsAuto || target.ExternalExtDir == "" {
		return fmt.Sprintf("%s: удалите расширение вручную на %s.", target.Name, target.ExtensionsPage), nil
	}
	p := filepath.Join(target.ExternalExtDir, BrowserExtensionID+".json")
	err := os.Remove(p)
	if os.IsNotExist(err) {
		return fmt.Sprintf("%s: расширение не было зарегистрировано.", target.Name), nil
	}
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("%s: запись расширения удалена. Перезапустите %s.", target.Name, target.Name), nil
}

// AutoUpdateInstalledExtensions updates ONLY browsers where Dagami Proxy is already registered.
func AutoUpdateInstalledExtensions(stateDir string, port int, force bool) []string {
	if !force && !ExtensionAutoUpdateEnabled(stateDir) {
		return nil
	}
	targets := DetectExtensionBrowsers()
	var notes []string
	for _, t := range targets {
		if !t.SupportsAuto || t.InstalledVersion == "" {
			continue
		}
		if !t.NeedsUpdate {
			if _, err := os.Stat(ExtensionCrxPath()); err == nil {
				continue
			}
		}
		msg, err := InstallExtensionForBrowser(t, "", "", port)
		if err != nil {
			notes = append(notes, t.Name+": ошибка обновления ("+err.Error()+")")
		} else {
			notes = append(notes, msg)
		}
	}
	return notes
}
