package portable

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"html"
	"io"
	"net/http"
	"net/http/cookiejar"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"

	"dagami.local/agentproxy/internal/buildinfo"
	"dagami.local/agentproxy/internal/managed"
)

const (
	PrivateDagamiBaseURL     = "https://private.dagami.best/"
	PrivateDagamiProfileName = "Private Dagami (private.dagami.best)"
	privateDagamiFileName    = "private-dagami.json"
	privateDagamiSecretKey   = "private-dagami-v1"
)

type PrivateDagamiConfig struct {
	DohURL       string `json:"dohUrl,omitempty"`
	ProxyURL     string `json:"proxyUrl,omitempty"`
	CabinetCode  string `json:"cabinetCode,omitempty"`
	FetchedAtUTC string `json:"fetchedAtUtc,omitempty"`
	LastStatus   string `json:"lastStatus,omitempty"`
	DeviceCount  int    `json:"deviceCount,omitempty"`
}

type privateDagamiStored struct {
	Protected    string `json:"protected"`
	FetchedAtUTC string `json:"fetchedAtUtc,omitempty"`
	LastStatus   string `json:"lastStatus,omitempty"`
	DeviceCount  int    `json:"deviceCount,omitempty"`
}

type PrivateDagamiResult struct {
	OK            bool   `json:"ok"`
	DohURL        string `json:"dohUrl,omitempty"`
	ProxyURL      string `json:"proxyUrl,omitempty"`
	Status        string `json:"status"`
	DeviceCount   int    `json:"deviceCount,omitempty"`
	UsedDirectURL bool   `json:"usedDirectUrl,omitempty"`
}

var (
	privCsrfRx    = regexp.MustCompile(`(?i)name\s*=\s*["']csrf["'][^>]*value\s*=\s*["']([^"']+)["']`)
	privCsrfAltRx = regexp.MustCompile(`(?i)value\s*=\s*["']([^"']+)["'][^>]*name\s*=\s*["']csrf["']`)
	privDohRx     = regexp.MustCompile(`(?i)https://[^\s"'<>]*(?:private\.dagami\.best|dagami\.best)[^\s"'<>]*(?:dns-query|doh|/q|/dns)[^\s"'<>]*`)
	privAnyDohRx  = regexp.MustCompile(`(?i)https://[^\s"'<>]+/dns-query[^\s"'<>]*`)
	privProxyRx   = regexp.MustCompile(`(?i)(?:https?|socks5s?|socks5|socks4a?)://[^\s"'<>]+`)
	privErrRx     = regexp.MustCompile(`(?is)<(?:p|div|span)[^>]*class\s*=\s*["'][^"']*error[^"']*["'][^>]*>(.*?)</(?:p|div|span)>`)
	privNoticeRx  = regexp.MustCompile(`(?is)<(?:p|div|span)[^>]*class\s*=\s*["'][^"']*notice[^"']*["'][^>]*>(.*?)</(?:p|div|span)>`)
	privFormRx    = regexp.MustCompile(`(?is)<form\b([^>]*)>(.*?)</form>`)
	privActionRx  = regexp.MustCompile(`(?i)action\s*=\s*["']([^"']*)["']`)
	privDeviceRx  = regexp.MustCompile(`(?i)class\s*=\s*["'][^"']*\bdevice\b[^"']*["']`)
	privTagRx     = regexp.MustCompile(`<[^>]+>`)
	privSpaceRx   = regexp.MustCompile(`\s+`)
)

func IsDirectPrivateDohURL(raw string) bool {
	s := strings.TrimSpace(raw)
	u, err := url.Parse(s)
	if err != nil || !strings.EqualFold(u.Scheme, "https") || u.Host == "" {
		return false
	}
	host := strings.ToLower(u.Hostname())
	if host == "private.dagami.best" || strings.HasSuffix(host, ".dagami.best") || host == "dagami.best" {
		return true
	}
	return strings.Contains(strings.ToLower(u.Path), "/dns-query") && strings.Contains(host, "dagami")
}

func LooksLikePrivateCabinetCode(raw string) bool {
	s := strings.TrimSpace(raw)
	if len(s) < 6 || len(s) > 256 {
		return false
	}
	if strings.Contains(s, "://") || strings.ContainsAny(s, " \t\r\n") {
		return false
	}
	return !managed.ValidAccessCode(s)
}

func IsPrivateBestInput(raw string) bool {
	return IsDirectPrivateDohURL(raw) || LooksLikePrivateCabinetCode(raw)
}

func MaskPrivateValue(raw string) string {
	s := strings.TrimSpace(raw)
	if s == "" {
		return ""
	}
	if u, err := url.Parse(s); err == nil && u.Scheme != "" && u.Host != "" {
		if len(u.Path) > 14 {
			return u.Scheme + "://" + u.Host + "/…"
		}
		return u.Scheme + "://" + u.Host + u.Path
	}
	if len(s) <= 8 {
		return "••••"
	}
	return s[:4] + "…" + s[len(s)-2:]
}

func ExtractPrivateCsrf(body string) string {
	if body == "" {
		return ""
	}
	m := privCsrfRx.FindStringSubmatch(body)
	if m == nil {
		m = privCsrfAltRx.FindStringSubmatch(body)
	}
	if m == nil {
		return ""
	}
	return strings.TrimSpace(html.UnescapeString(m[1]))
}

func ParsePrivateCabinetHTML(body string) PrivateDagamiResult {
	var res PrivateDagamiResult
	if body == "" {
		return res
	}
	decoded := html.UnescapeString(body)
	dohMatch := privDohRx.FindString(decoded)
	if dohMatch == "" {
		dohMatch = privAnyDohRx.FindString(decoded)
	}
	if dohMatch != "" {
		cand := trimURLPunctuation(dohMatch)
		if u, err := url.Parse(cand); err == nil && strings.EqualFold(u.Scheme, "https") && u.Host != "" {
			res.DohURL = cand
		}
	}
	for _, raw := range privProxyRx.FindAllString(decoded, -1) {
		cand := trimURLPunctuation(raw)
		u, err := url.Parse(cand)
		if err != nil || u.Host == "" {
			continue
		}
		host := strings.ToLower(u.Hostname())
		if host == "private.dagami.best" || host == "dagami.best" ||
			strings.HasSuffix(host, ".apple.com") || strings.HasSuffix(host, "google.com") ||
			strings.HasSuffix(host, "mozilla.org") || strings.HasSuffix(host, "brave.com") ||
			strings.HasSuffix(host, "microsoft.com") || strings.HasSuffix(host, "github.com") || host == "t.me" {
			continue
		}
		if res.DohURL != "" && strings.EqualFold(cand, res.DohURL) {
			continue
		}
		if strings.Contains(strings.ToLower(cand), "/dns-query") {
			continue
		}
		port := u.Port()
		if strings.HasPrefix(strings.ToLower(u.Scheme), "socks") || (port != "" && port != "80" && port != "443") || u.User != nil {
			res.ProxyURL = cand
			break
		}
	}
	devs := len(privDeviceRx.FindAllString(decoded, -1))
	if devs > 0 {
		res.DeviceCount = devs
	} else if res.DohURL != "" {
		res.DeviceCount = 1
	}
	return res
}

func trimURLPunctuation(s string) string {
	return strings.TrimRight(strings.TrimSpace(s), ".,;)]}`")
}

func extractFirstPlain(rx *regexp.Regexp, body string) string {
	m := rx.FindStringSubmatch(body)
	if m == nil {
		return ""
	}
	plain := privTagRx.ReplaceAllString(html.UnescapeString(m[1]), " ")
	plain = strings.TrimSpace(privSpaceRx.ReplaceAllString(plain, " "))
	return plain
}

func findAddDeviceForm(body string) (action, csrf string, ok bool) {
	for _, fm := range privFormRx.FindAllStringSubmatch(body, -1) {
		attrs, inner := fm[1], fm[2]
		am := privActionRx.FindStringSubmatch(attrs)
		if am == nil {
			continue
		}
		act := am[1]
		lowAct := strings.ToLower(act)
		if !strings.Contains(lowAct, "device") && !strings.Contains(lowAct, "add") &&
			!strings.Contains(strings.ToLower(inner), "добавить устройство") {
			continue
		}
		if strings.Contains(lowAct, "delete") || strings.Contains(lowAct, "revoke") || strings.Contains(lowAct, "remove") {
			continue
		}
		tok := ExtractPrivateCsrf(inner)
		if tok != "" {
			return act, tok, true
		}
	}
	return "", "", false
}

func FetchPrivateDagamiCabinet(ctx context.Context, baseRaw, code string) PrivateDagamiResult {
	code = strings.TrimSpace(code)
	if code == "" {
		return PrivateDagamiResult{Status: "Пустой код доступа private.dagami.best."}
	}
	if strings.TrimSpace(baseRaw) == "" {
		baseRaw = PrivateDagamiBaseURL
	}
	baseURI, err := url.Parse(baseRaw)
	if err != nil || baseURI.Host == "" {
		return PrivateDagamiResult{Status: "Неверный адрес private.dagami.best."}
	}
	jar, _ := cookiejar.New(nil)
	client := &http.Client{Jar: jar, Timeout: 12 * time.Second}

	doGet := func(target *url.URL) (string, error) {
		req, err := http.NewRequestWithContext(ctx, http.MethodGet, target.String(), nil)
		if err != nil {
			return "", err
		}
		req.Header.Set("User-Agent", "DagamiAgentProxy/"+buildinfo.Version)
		resp, err := client.Do(req)
		if err != nil {
			return "", err
		}
		defer resp.Body.Close()
		b, _ := io.ReadAll(io.LimitReader(resp.Body, 262144))
		return string(b), nil
	}
	doPost := func(target *url.URL, vals url.Values) (string, error) {
		req, err := http.NewRequestWithContext(ctx, http.MethodPost, target.String(), strings.NewReader(vals.Encode()))
		if err != nil {
			return "", err
		}
		req.Header.Set("Content-Type", "application/x-www-form-urlencoded")
		req.Header.Set("Referer", baseURI.String())
		req.Header.Set("User-Agent", "DagamiAgentProxy/"+buildinfo.Version)
		resp, err := client.Do(req)
		if err != nil {
			return "", err
		}
		defer resp.Body.Close()
		b, _ := io.ReadAll(io.LimitReader(resp.Body, 262144))
		// Allow 400/401/403/422 HTML error pages through for error extraction & /activate fallback.
		if resp.StatusCode >= 400 && resp.StatusCode != 400 && resp.StatusCode != 401 && resp.StatusCode != 403 && resp.StatusCode != 422 {
			return string(b), fmt.Errorf("HTTP %d", resp.StatusCode)
		}
		return string(b), nil
	}

	landing, err := doGet(baseURI)
	if err != nil {
		return PrivateDagamiResult{Status: "Не удалось связаться с private.dagami.best: " + Redact(err.Error())}
	}
	csrf := ExtractPrivateCsrf(landing)
	if csrf == "" {
		return PrivateDagamiResult{Status: "Не удалось получить форму входа на private.dagami.best."}
	}

	loginURL, _ := baseURI.Parse("login")
	body, err := doPost(loginURL, url.Values{"csrf": {csrf}, "code": {code}})
	if err != nil {
		return PrivateDagamiResult{Status: "private.dagami.best вернул ошибку: " + Redact(err.Error())}
	}
	parsed := ParsePrivateCabinetHTML(body)

	if parsed.DohURL == "" && parsed.ProxyURL == "" {
		loginErr := extractFirstPlain(privErrRx, body)
		actCsrf := ExtractPrivateCsrf(body)
		if actCsrf == "" {
			if reloaded, rerr := doGet(baseURI); rerr == nil {
				actCsrf = ExtractPrivateCsrf(reloaded)
			}
		}
		low := strings.ToLower(body)
		stillOnForm := strings.Contains(low, `action="/login"`) || strings.Contains(low, `action='/login'`) ||
			strings.Contains(low, `action="/activate"`) || strings.Contains(low, `action='/activate'`)
		if stillOnForm && actCsrf != "" {
			actURL, _ := baseURI.Parse("activate")
			actBody, aerr := doPost(actURL, url.Values{"csrf": {actCsrf}, "code": {code}})
			if aerr == nil {
				actParsed := ParsePrivateCabinetHTML(actBody)
				if actParsed.DohURL != "" || actParsed.ProxyURL != "" {
					body, parsed = actBody, actParsed
				} else if actErr := extractFirstPlain(privErrRx, actBody); actErr != "" {
					return PrivateDagamiResult{Status: "private.dagami.best: " + actErr}
				} else {
					body, parsed = actBody, actParsed
				}
			}
		} else if loginErr != "" {
			return PrivateDagamiResult{Status: "private.dagami.best: " + loginErr}
		}
	}

	if parsed.DohURL == "" && parsed.ProxyURL == "" {
		if act, dcsrf, ok := findAddDeviceForm(body); ok {
			devURL, perr := baseURI.Parse(act)
			if perr == nil && strings.EqualFold(devURL.Host, baseURI.Host) {
				if devBody, derr := doPost(devURL, url.Values{"csrf": {dcsrf}, "name": {"Dagami Agent Proxy"}}); derr == nil {
					if dp := ParsePrivateCabinetHTML(devBody); dp.DohURL != "" || dp.ProxyURL != "" {
						parsed = dp
					}
				}
			}
		}
	}

	if parsed.DohURL == "" && parsed.ProxyURL == "" {
		if errText := extractFirstPlain(privErrRx, body); errText != "" {
			return PrivateDagamiResult{Status: "private.dagami.best: " + errText}
		}
		if notice := extractFirstPlain(privNoticeRx, body); notice != "" {
			return PrivateDagamiResult{Status: "Кабинет открыт (" + notice + "), но адрес DoH/прокси не найден. Скопируйте персональную DoH-ссылку из кабинета."}
		}
		return PrivateDagamiResult{Status: "Не удалось извлечь DoH или прокси с private.dagami.best. Создайте устройство в кабинете и вставьте персональную DoH-ссылку."}
	}

	summary := "Подключено к private.dagami.best"
	switch {
	case parsed.DohURL != "" && parsed.ProxyURL != "":
		summary += " (DNS и прокси получены автоматически)."
	case parsed.DohURL != "":
		summary += " (DoH-адрес получен автоматически)."
	default:
		summary += " (адрес прокси получен автоматически)."
	}
	parsed.OK = true
	parsed.Status = summary
	return parsed
}

func privateDagamiPath(dir string) string {
	return filepath.Join(dir, privateDagamiFileName)
}

func SavePrivateDagamiConfig(dir string, cfg PrivateDagamiConfig) error {
	if err := os.MkdirAll(dir, 0700); err != nil {
		return err
	}
	payload, err := json.Marshal(cfg)
	if err != nil {
		return err
	}
	prot, err := protectSecret(privateDagamiSecretKey, string(payload))
	if err != nil {
		return err
	}
	raw, err := json.MarshalIndent(privateDagamiStored{
		Protected:    prot,
		FetchedAtUTC: cfg.FetchedAtUTC,
		LastStatus:   cfg.LastStatus,
		DeviceCount:  cfg.DeviceCount,
	}, "", "  ")
	if err != nil {
		return err
	}
	tmp := privateDagamiPath(dir) + ".tmp"
	if err := os.WriteFile(tmp, raw, 0600); err != nil {
		return err
	}
	return os.Rename(tmp, privateDagamiPath(dir))
}

func LoadPrivateDagamiConfig(dir string) (*PrivateDagamiConfig, error) {
	raw, err := os.ReadFile(privateDagamiPath(dir))
	if err != nil {
		if os.IsNotExist(err) {
			return nil, nil
		}
		return nil, err
	}
	var st privateDagamiStored
	if err := json.Unmarshal(raw, &st); err != nil || st.Protected == "" {
		return nil, errors.New("повреждён файл private-dagami.json")
	}
	clear, err := unprotectSecret(privateDagamiSecretKey, st.Protected)
	if err != nil {
		return nil, err
	}
	var cfg PrivateDagamiConfig
	if err := json.Unmarshal([]byte(clear), &cfg); err != nil {
		return nil, err
	}
	return &cfg, nil
}

func ClearPrivateDagamiConfig(dir string) error {
	err := os.Remove(privateDagamiPath(dir))
	if os.IsNotExist(err) {
		return nil
	}
	return err
}

func (c *Controller) LoadPrivateDagami() (*PrivateDagamiConfig, error) {
	c.mu.Lock()
	dir := c.dir
	c.mu.Unlock()
	return LoadPrivateDagamiConfig(dir)
}

func (c *Controller) ClearPrivateDagami() error {
	c.mu.Lock()
	dir := c.dir
	c.mu.Unlock()
	return ClearPrivateDagamiConfig(dir)
}

func (c *Controller) ConnectPrivateDagami(ctx context.Context, rawInput string) (PrivateDagamiResult, error) {
	return c.connectPrivateDagamiAt(ctx, PrivateDagamiBaseURL, rawInput)
}

func (c *Controller) connectPrivateDagamiAt(ctx context.Context, baseURL, rawInput string) (PrivateDagamiResult, error) {
	c.mu.Lock()
	preview := c.preview
	dir := c.dir
	c.mu.Unlock()
	if preview {
		return PrivateDagamiResult{}, errors.New("подключение private.dagami.best отключено в превью")
	}
	input := strings.TrimSpace(rawInput)
	if input == "" {
		return PrivateDagamiResult{Status: "Введите код или DoH-ссылку с https://private.dagami.best/."}, errors.New("пустой ввод")
	}

	var res PrivateDagamiResult
	var cabinetCode string
	if IsDirectPrivateDohURL(input) {
		res = PrivateDagamiResult{
			OK:            true,
			DohURL:        input,
			DeviceCount:   1,
			UsedDirectURL: true,
			Status:        "Персональный DoH с private.dagami.best сохранён.",
		}
	} else {
		res = FetchPrivateDagamiCabinet(ctx, baseURL, input)
		if !res.OK {
			return res, errors.New(res.Status)
		}
		cabinetCode = input
	}

	cfg := PrivateDagamiConfig{
		DohURL:       res.DohURL,
		ProxyURL:     res.ProxyURL,
		CabinetCode:  cabinetCode,
		FetchedAtUTC: time.Now().UTC().Format(time.RFC3339),
		LastStatus:   res.Status,
		DeviceCount:  res.DeviceCount,
	}
	if err := SavePrivateDagamiConfig(dir, cfg); err != nil {
		return res, err
	}
	if res.ProxyURL != "" {
		if err := c.SaveProfile(PrivateDagamiProfileName, res.ProxyURL); err != nil {
			return res, err
		}
	}
	c.mu.Lock()
	c.eventLocked(res.Status + " DNS: " + MaskPrivateValue(res.DohURL))
	c.mu.Unlock()
	return res, nil
}
