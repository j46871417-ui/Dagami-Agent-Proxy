// DagamiCli is the terminal frontend for the portable route engine.
package main

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/url"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"time"

	"dagami.local/agentproxy/internal/buildinfo"
	"dagami.local/agentproxy/internal/portable"
)

type commandError struct {
	code int
	text string
}

func (e commandError) Error() string { return e.text }
func usage(text string) error        { return commandError{2, text} }

type terminal struct {
	dir  string
	in   *bufio.Reader
	last *connectivityCheck
}
type connectivityCheck struct {
	profileID string
	result    string
}

func main() {
	if err := run(os.Args[1:]); err != nil {
		var child *exec.ExitError
		if errors.As(err, &child) && child.ExitCode() > 0 {
			os.Exit(child.ExitCode())
		}
		fmt.Fprintln(os.Stderr, portable.Redact(err.Error()))
		var command commandError
		if errors.As(err, &command) {
			os.Exit(command.code)
		}
		if errors.Is(err, context.Canceled) {
			os.Exit(130)
		}
		os.Exit(1)
	}
}

func run(args []string) error {
	var dir string
	if len(args) > 0 && args[0] == "--state-dir" {
		if len(args) < 2 || strings.TrimSpace(args[1]) == "" {
			return usage("--state-dir ПАПКА [КОМАНДА]")
		}
		dir, args = args[1], args[2:]
	}
	dir, err := portable.StateDirectory(dir)
	if err != nil {
		return err
	}
	t := terminal{dir: dir, in: bufio.NewReader(os.Stdin), last: &connectivityCheck{}}
	if len(args) == 0 {
		return t.menu()
	}
	return t.command(args)
}

func (t terminal) required() error {
	if !portable.TermsAccepted(t.dir) {
		return errors.New("прочитайте условия: terms; принятие: terms accept (пункт 8 в меню)")
	}
	return nil
}

func help() {
	fmt.Println("Dagami CLI", buildinfo.ReleaseTag)
	fmt.Println(`Запуск без параметров открывает меню.
  --state-dir ПАПКА [КОМАНДА]  отдельный каталог профилей
  status [--json] | check СЕРВИС
  compare СЕРВИС [ID ...]       системный маршрут и до трёх сохранённых профилей
  apps [--json] | app add ПУТЬ [ИМЯ] | run APP_ID [-- АРГУМЕНТЫ]
  profiles | proxy set [ИМЯ] | proxy select ID | proxy paid | activate
  private-best [status|connect|clear]   ключи и DoH с https://private.dagami.best/
  extension [status|install ID|uninstall ID|update]  расширение 0.5.7 по браузеру
  bridge                         локальный HTTP-мост до Ctrl+C
  dns status | dns apply ИНТЕРФЕЙС IP | dns restore
  recover --apply | terms [accept] | help | version`)
}

func (t terminal) command(args []string) error {
	command := args[0]
	switch command {
	case "help", "--help", "-h", "version", "--version", "terms":
		if command == "terms" && len(args) == 2 && args[1] == "accept" {
			fmt.Println(portable.UsageNotice)
			if err := portable.AcceptTerms(t.dir); err != nil {
				return err
			}
			fmt.Println("Условия приняты.")
			return nil
		}
		if len(args) != 1 {
			return usage(command)
		}
		switch command {
		case "terms":
			fmt.Println(portable.UsageNotice)
		case "version", "--version":
			fmt.Println(buildinfo.ReleaseTag)
		default:
			help()
		}
		return nil
	}
	changes := command == "proxy" || command == "activate" || command == "app" ||
		command == "recover" || command == "dns" && len(args) > 1 && args[1] != "status"
	if changes || command == "check" || command == "compare" || command == "bridge" || command == "run" {
		if err := t.required(); err != nil {
			return err
		}
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt)
	defer stop()
	if command == "recover" {
		if len(args) != 2 || args[1] != "--apply" {
			return usage("recover --apply")
		}
		fmt.Fprintln(os.Stderr, "[ВОССТАНОВЛЕНИЕ] Проверяем записанные Dagami изменения…")
		report, recoveryErr := portable.StandaloneRecovery(ctx, t.dir)
		if err := json.NewEncoder(os.Stdout).Encode(report); err != nil {
			return err
		}
		return recoveryErr
	}
	if changes {
		lock, err := portable.LockSettings(t.dir)
		if err != nil {
			return err
		}
		defer lock.Close()
	}
	c, err := portable.NewController(t.dir, false)
	if err != nil {
		return err
	}
	defer c.Close()
	switch command {
	case "status":
		if len(args) > 2 || len(args) == 2 && args[1] != "--json" {
			return usage("status [--json]")
		}
		if len(args) == 2 && experimentalCoreEnabled() {
			return t.runCoreCommand(c, []string{"status"})
		}
		return t.status(c, len(args) == 2)
	case "core":
		return t.runCoreCommand(c, args[1:])
	case "apps":
		if len(args) == 2 && args[1] == "--json" {
			return json.NewEncoder(os.Stdout).Encode(c.Snapshot().State.Apps)
		}
		if len(args) != 1 {
			return usage("apps [--json]")
		}
		for _, a := range c.Snapshot().State.Apps {
			state := "не найдено"
			if a.Path != "" {
				state = "путь настроен"
			}
			fmt.Printf("%s\t%s\t%s\n", a.ID, a.Name, state)
		}
		return nil
	case "app":
		if len(args) < 3 || len(args) > 4 || args[1] != "add" {
			return usage("app add ПУТЬ [ИМЯ]")
		}
		var name string
		if len(args) == 4 {
			name = args[3]
		}
		if err := c.Register("", name, args[2], true); err != nil {
			return err
		}
		fmt.Println("[ИТОГ] Приложение добавлено.")
		return nil
	case "profiles":
		if len(args) != 1 {
			return usage("profiles")
		}
		s := c.Snapshot()
		for _, p := range s.State.Profiles {
			mark := " "
			if p.ID == s.State.Active {
				mark = "*"
			}
			fmt.Printf("%s %s\t%s\n", mark, p.ID, p.Name)
		}
		return nil
	case "run":
		if len(args) < 2 {
			return usage("run APP_ID [-- АРГУМЕНТЫ]")
		}
		child := args[2:]
		if len(child) > 0 && child[0] == "--" {
			child = child[1:]
		}
		fmt.Fprintln(os.Stderr, "[ЗАПУСК] Приложение через текущий профиль Dagami…")
		err := c.RunAttached(args[1], child, os.Stdin, os.Stdout, os.Stderr)
		fmt.Fprintln(os.Stderr, "[СТОП] Запуск завершён.")
		return err
	}
	switch command {
	case "proxy":
		return t.proxy(c, args)
	case "activate":
		if len(args) != 1 {
			return usage("activate")
		}
		key, err := t.secret("Ключ прокси Dagami: ")
		if err != nil {
			return err
		}
		fmt.Fprintln(os.Stderr, "[ПРОВЕРКА] Привязка прокси Dagami…")
		status, err := c.UseAccessCode(ctx, key)
		if err != nil {
			return err
		}
		return json.NewEncoder(os.Stdout).Encode(status)
	case "bridge":
		if len(args) != 1 {
			return usage("bridge")
		}
		return t.bridge(ctx, c)
	case "check":
		if len(args) != 2 {
			return usage("check Gemini|Antigravity|Codex|Claude|Cursor")
		}
		return t.check(ctx, c, args[1])
	case "compare":
		if len(args) < 2 || len(args) > 2+portable.MaxComparisonProfiles {
			return usage("compare Gemini|Antigravity|Codex|Claude|Cursor [ID ...]")
		}
		results, err := c.CompareRoutes(ctx, strings.ToLower(args[1]), args[2:])
		if err != nil {
			return err
		}
		for _, result := range results {
			fmt.Print(result.Report(), "\n")
		}
		fmt.Println("Вход и работу модели проверьте в самом сервисе.")
		return nil
	case "dns":
		return t.dns(ctx, c, args)
	case "private-best":
		return t.privateBest(ctx, c, args)
	case "extension":
		return t.extension(args)
	default:
		return usage("неизвестная команда; список: help")
	}
}

func (t terminal) secret(prompt string) (string, error) {
	if runtime.GOOS != "windows" {
		if fi, err := os.Stdin.Stat(); err == nil && fi.Mode()&os.ModeCharDevice != 0 {
			stty := func(args ...string) (string, error) {
				cmd := exec.Command("stty", args...)
				cmd.Stdin = os.Stdin
				out, err := cmd.Output()
				return strings.TrimSpace(string(out)), err
			}
			old, err := stty("-g")
			if err != nil {
				return "", errors.New("скрытый ввод недоступен; передайте значение через stdin")
			}
			if _, err = stty("-echo"); err != nil {
				return "", err
			}
			defer func() { stty(old); fmt.Fprintln(os.Stderr) }()
		}
	}
	fmt.Fprint(os.Stderr, prompt)
	value, err := t.line()
	if err != nil && !errors.Is(err, io.EOF) {
		return "", err
	}
	if value == "" || len(value) > 4096 {
		return "", usage("нужно значение длиной до 4096 символов")
	}
	return value, nil
}

func (t terminal) privateBest(ctx context.Context, c *portable.Controller, args []string) error {
	sub := "status"
	if len(args) >= 2 {
		sub = args[1]
	}
	switch sub {
	case "status":
		cfg, err := c.LoadPrivateDagami()
		if err != nil {
			return err
		}
		if cfg == nil {
			fmt.Println("private.dagami.best не настроен.")
			return nil
		}
		fmt.Println("DNS:", portable.MaskPrivateValue(cfg.DohURL))
		if cfg.ProxyURL != "" {
			fmt.Println("Прокси:", portable.MaskPrivateValue(cfg.ProxyURL))
		}
		if cfg.FetchedAtUTC != "" {
			fmt.Println("Обновлено:", cfg.FetchedAtUTC)
		}
		return nil
	case "connect":
		code, err := t.secret("Код или DoH-ссылка private.dagami.best: ")
		if err != nil {
			return err
		}
		res, err := c.ConnectPrivateDagami(ctx, code)
		if err != nil {
			return err
		}
		fmt.Println(res.Status)
		if res.DohURL != "" {
			fmt.Println("DNS:", portable.MaskPrivateValue(res.DohURL))
		}
		if res.ProxyURL != "" {
			fmt.Println("Прокси:", portable.MaskPrivateValue(res.ProxyURL))
		}
		return nil
	case "clear":
		if err := c.ClearPrivateDagami(); err != nil {
			return err
		}
		fmt.Println("Данные private.dagami.best удалены.")
		return nil
	default:
		return usage("private-best status | connect | clear")
	}
}

func (t terminal) extension(args []string) error {
	sub := "status"
	if len(args) >= 2 {
		sub = args[1]
	}
	browsers := portable.DetectExtensionBrowsers()
	switch sub {
	case "status":
		if len(browsers) == 0 {
			fmt.Println("Chromium-браузеры не найдены. Папка распаковки:", portable.ExtensionUnpackedDir())
			return nil
		}
		for _, b := range browsers {
			fmt.Printf("%s\t%s\t%s\n", b.ID, b.Name, b.StatusLabel)
		}
		return nil
	case "install":
		if len(args) < 3 {
			return usage("extension install chrome|chromium|brave|edge|vivaldi|opera")
		}
		for _, b := range browsers {
			if strings.EqualFold(b.ID, args[2]) {
				msg, err := portable.InstallExtensionForBrowser(b, "", "", 53200)
				if err != nil {
					return err
				}
				fmt.Println(msg)
				return nil
			}
		}
		return fmt.Errorf("браузер %q не найден", args[2])
	case "uninstall":
		if len(args) < 3 {
			return usage("extension uninstall chrome|chromium|brave|edge|vivaldi")
		}
		for _, b := range browsers {
			if strings.EqualFold(b.ID, args[2]) {
				msg, err := portable.UninstallExtensionForBrowser(b)
				if err != nil {
					return err
				}
				fmt.Println(msg)
				return nil
			}
		}
		return fmt.Errorf("браузер %q не найден", args[2])
	case "update":
		notes := portable.AutoUpdateInstalledExtensions(t.dir, 53200, true)
		if len(notes) == 0 {
			fmt.Println("Все уже установленные браузеры актуальны (v" + portable.BrowserExtensionVersion + ").")
			return nil
		}
		for _, n := range notes {
			fmt.Println(n)
		}
		return nil
	default:
		return usage("extension status | install ID | uninstall ID | update")
	}
}

func (t terminal) proxy(c *portable.Controller, args []string) error {
	var err error
	switch {
	case len(args) >= 2 && len(args) <= 3 && args[1] == "set":
		name := "Свой прокси"
		if len(args) == 3 {
			name = args[2]
		}
		var address string
		address, err = t.secret("Адрес HTTP/HTTPS/SOCKS или direct: ")
		if err == nil {
			err = c.SaveProfile(name, address)
		}
	case len(args) == 3 && args[1] == "select":
		err = c.SelectProfile(args[2])
	case len(args) == 2 && args[1] == "paid":
		err = c.SelectPaidManaged()
	default:
		return usage("proxy set [ИМЯ] | proxy select ID | proxy paid")
	}
	if err != nil {
		return err
	}
	fmt.Println("[ИТОГ] Профиль сохранён для следующих запусков.")
	return t.status(c, false)
}

func active(s portable.State) (name, mode string) {
	for _, p := range s.Profiles {
		if p.ID != s.Active {
			continue
		}
		switch {
		case p.Managed && p.Proxy == "":
			return p.Name, "ключ прокси не привязан"
		case p.Paid:
			return p.Name, "приватные прокси Dagami"
		case p.Managed:
			return p.Name, "прокси Dagami"
		case p.Proxy == "direct" || p.Proxy == "":
			return p.Name, "системный маршрут / VPN"
		default:
			return p.Name, "свой прокси"
		}
	}
	return "—", "профиль не выбран"
}

func (t terminal) status(c *portable.Controller, jsonOutput bool) error {
	state := c.Snapshot().State
	name, mode := active(state)
	checked := "unchecked"
	if t.last != nil && t.last.result != "" && t.last.profileID == state.Active {
		checked = t.last.result
	}
	_, journal := os.Stat(filepath.Join(t.dir, "dns-backup.json"))
	dns := "системный DNS"
	if journal == nil {
		dns += " · есть журнал изменения Dagami"
	}
	ports, err := activeBridgePorts(t.dir)
	if err != nil {
		return err
	}
	if jsonOutput {
		return json.NewEncoder(os.Stdout).Encode(map[string]any{
			"profile": name, "route": mode, "dns": dns, "bridgePorts": ports,
			"systemProxy": "outside_dagami", "connectivity": checked,
		})
	}
	fmt.Printf("Профиль: %s · %s\nDNS: %s · текущее состояние: dns status\n", name, mode, dns)
	if len(ports) == 0 {
		fmt.Println("Отдельно запущенные мосты CLI: выключены")
	} else {
		var addresses []string
		for _, port := range ports {
			addresses = append(addresses, fmt.Sprintf("127.0.0.1:%d", port))
		}
		fmt.Println("Отдельно запущенные мосты CLI:", strings.Join(addresses, ", "))
	}
	fmt.Println("Системный прокси: вне управления Dagami")
	if checked == "unchecked" {
		fmt.Println("Интернет: не проверен; команда check проверяет выбранный маршрут.")
	} else {
		fmt.Println("Последняя проверка HTTPS для профиля:", checked)
	}
	return nil
}

// A bridge holds an exclusive lock until it stops. Old files left by a
// terminated process are unlocked and therefore never reported as active.
func activeBridgePorts(dir string) ([]int, error) {
	directory := filepath.Join(dir, "cli-bridges")
	ports := []int{}
	entries, err := os.ReadDir(directory)
	if errors.Is(err, os.ErrNotExist) {
		return ports, nil
	}
	if err != nil {
		return nil, err
	}
	for _, entry := range entries {
		port, err := strconv.Atoi(entry.Name())
		if err != nil || port < 1 || port > 65535 || !entry.Type().IsRegular() {
			continue
		}
		lock, err := lockPortFile(filepath.Join(directory, entry.Name()), false)
		switch {
		case err == nil:
			lock.Close()
		case portFileBusy(err):
			ports = append(ports, port)
		case errors.Is(err, os.ErrNotExist):
			continue
		default:
			return nil, err
		}
	}
	return ports, nil
}

func (t terminal) bridge(ctx context.Context, c *portable.Controller) error {
	fmt.Fprintln(os.Stderr, "[ЗАПУСК] Открываем локальный HTTP-мост…")
	b, err := c.OpenBridge()
	if err != nil {
		return err
	}
	defer b.Close()
	address, err := url.Parse(b.URL())
	if err != nil {
		return err
	}
	directory := filepath.Join(t.dir, "cli-bridges")
	if err = os.MkdirAll(directory, 0700); err != nil {
		return err
	}
	path := filepath.Join(directory, address.Port())
	lock, err := lockPortFile(path, true)
	if err != nil {
		return err
	}
	defer func() { lock.Close(); os.Remove(path) }()
	_, mode := active(c.Snapshot().State)
	fmt.Println(b.URL())
	fmt.Fprintln(os.Stderr, "[РАБОТАЕТ]", mode+" · DNS: системный · Ctrl+C для остановки")
	tick := time.NewTicker(2 * time.Second)
	defer tick.Stop()
	for {
		select {
		case <-ctx.Done():
			fmt.Fprintln(os.Stderr, "[СТОП] Локальный мост завершает работу.")
			return nil
		case <-tick.C:
			s := b.Stats()
			fmt.Fprintf(os.Stderr, "[МОСТ] активно: %d · подключений: %d · исходящих соединений: %d", s.Active, s.Accepted, s.Outbound)
			if s.Paid != nil {
				fmt.Fprintf(os.Stderr, " · платный маршрут ↑ %d Б ↓ %d Б", s.Paid.Sent, s.Paid.Received)
			}
			fmt.Fprintln(os.Stderr)
		}
	}
}

func (t terminal) check(ctx context.Context, c *portable.Controller, service string) error {
	fmt.Fprintln(os.Stderr, "[ПРОВЕРКА] TLS/HTTP через текущий профиль…")
	if t.last != nil {
		t.last.profileID = c.Snapshot().State.Active
		t.last.result = time.Now().Format("15:04:05") + " · " + service + " · проверка не прошла"
	}
	results, err := c.Probe(ctx, strings.ToLower(service))
	if err != nil {
		return err
	}
	if err = ctx.Err(); err != nil {
		return err
	}
	failed := false
	for _, result := range results {
		if result.Error != "" {
			fmt.Printf("[ОШИБКА] %s · %s (%d мс)\n", result.Host, result.Error, result.MS)
			failed = true
		} else {
			fmt.Printf("[ОТВЕТ] %s · HTTP %d (%d мс)\n", result.Host, result.Status, result.MS)
		}
	}
	if failed {
		return commandError{3, "часть точек не ответила через этот маршрут"}
	}
	if t.last != nil {
		t.last.result = time.Now().Format("15:04:05") + " · " + service + " · HTTPS ответил"
	}
	fmt.Println("[ИТОГ] Все точки ответили по HTTPS. Ответ модели и права аккаунта проверяются в приложении.")
	return nil
}

func (t terminal) dns(ctx context.Context, c *portable.Controller, args []string) error {
	var value any
	var err error
	switch {
	case len(args) == 2 && args[1] == "status":
		fmt.Fprintln(os.Stderr, "[DNS] Читаем настройки системы…")
		value, err = c.DNSStatus(ctx)
	case len(args) == 4 && args[1] == "apply":
		fmt.Fprintln(os.Stderr, "[DNS] Применяем и проверяем выбранный адрес…")
		value, err = c.DNSChange(ctx, "apply", args[3], args[2])
	case len(args) == 2 && args[1] == "restore":
		fmt.Fprintln(os.Stderr, "[DNS] Восстанавливаем записанные настройки…")
		value, err = c.DNSChange(ctx, "restore", "", "")
	default:
		return usage("dns status | dns apply ИНТЕРФЕЙС IP | dns restore")
	}
	if err != nil {
		return err
	}
	fmt.Println(value)
	return nil
}

func (t terminal) line() (string, error) {
	line, err := t.in.ReadString('\n')
	return strings.TrimSpace(line), err
}

type menuItem struct {
	title string
	act   func() error
}

// choose returns -1 for Back or closed stdin. It never runs a command for
// invalid input and can also be used for a one-shot choice within a menu.
func (t terminal) choose(title string, labels []string, back string) (int, error) {
	fmt.Println("\n" + title)
	for i, label := range labels {
		fmt.Printf("%d - %s\n", i+1, label)
	}
	fmt.Println("0 - " + back)
	for {
		fmt.Print("Выбор: ")
		line, err := t.line()
		if err != nil && line == "" {
			if errors.Is(err, io.EOF) {
				return -1, nil
			}
			return -1, err
		}
		n, err := strconv.Atoi(line)
		if err == nil && n >= 0 && n <= len(labels) {
			return n - 1, nil
		}
		fmt.Printf("Введите число от 0 до %d.\n", len(labels))
	}
}

func (t terminal) pick(title, back string, items []menuItem) error {
	labels := make([]string, len(items))
	for i, item := range items {
		labels[i] = item.title
	}
	for {
		i, err := t.choose(title, labels, back)
		if i < 0 || err != nil {
			return err
		}
		if err = items[i].act(); err != nil {
			fmt.Fprintln(os.Stderr, portable.Redact(err.Error()))
		}
	}
}

func (t terminal) selectSaved(profiles bool) error {
	c, err := portable.NewController(t.dir, false)
	if err != nil {
		return err
	}
	defer c.Close()
	state := c.Snapshot().State
	var names, ids []string
	title := "Запустить приложение"
	if profiles {
		title = "Выбрать профиль"
		for _, p := range state.Profiles {
			label := p.Name
			if p.ID == state.Active {
				label += " · выбран"
			}
			names = append(names, label)
			ids = append(ids, p.ID)
		}
	} else {
		for _, app := range state.Apps {
			if app.Path != "" {
				names = append(names, app.Name+" · "+app.Path)
				ids = append(ids, app.ID)
			}
		}
		if len(names) == 0 {
			fmt.Println("Нет приложений с настроенным путём. Выберите «Добавить приложение по пути».")
			return nil
		}
	}
	i, err := t.choose(title, names, "Назад")
	if i < 0 || err != nil {
		return err
	}
	if profiles {
		return t.command([]string{"proxy", "select", ids[i]})
	}
	return t.command([]string{"run", ids[i]})
}

func (t terminal) menu() error {
	cmd := func(args ...string) func() error { return func() error { return t.command(args) } }
	check := func() error {
		services := []string{"Gemini", "Antigravity", "Codex", "Claude", "Cursor"}
		i, err := t.choose("Проверить доступ к сервису", services, "Назад")
		if i < 0 || err != nil {
			return err
		}
		return t.command([]string{"check", services[i]})
	}
	confirmed := func(args ...string) func() error {
		return func() error {
			fmt.Print("Подтвердить действие? 1 — да, 0 — назад: ")
			value, err := t.line()
			if value == "1" {
				return t.command(args)
			}
			return err
		}
	}
	if !portable.TermsAccepted(t.dir) {
		fmt.Println(portable.UsageNotice, "Условия можно принять в пункте 8.")
	}
	if err := t.command([]string{"status"}); err != nil {
		fmt.Fprintln(os.Stderr, portable.Redact(err.Error()))
	}
	return t.pick("Dagami CLI · "+buildinfo.ReleaseTag, "Выход", []menuItem{
		{"Приложения", func() error {
			return t.pick("Приложения", "Назад", []menuItem{
				{"Список приложений", cmd("apps")},
				{"Запустить приложение", func() error { return t.selectSaved(false) }},
				{"Добавить приложение по пути", func() error {
					fmt.Print("Путь: ")
					path, err := t.line()
					if err != nil || path == "" {
						return err
					}
					return t.command([]string{"app", "add", path})
				}},
			})
		}},
		{"Подключение", func() error {
			return t.pick("Подключение", "Назад", []menuItem{
				{"Текущий профиль", cmd("status")},
				{"Запустить локальный HTTP-мост", cmd("bridge")},
				{"Свой прокси", cmd("proxy", "set")},
				{"Системный маршрут / VPN", cmd("proxy", "select", "direct")},
				{"Привязать ключ прокси Dagami", cmd("activate")},
				{"Приватные прокси Dagami", cmd("proxy", "paid")},
				{"Выбрать сохранённый профиль", func() error { return t.selectSaved(true) }},
			})
		}},
		{"DNS", func() error {
			return t.pick("DNS", "Назад", []menuItem{
				{"Прочитать настройки системы", cmd("dns", "status")},
				{"Задать IP DNS для интерфейса", func() error {
					fmt.Print("Имя интерфейса / службы: ")
					iface, err := t.line()
					if err != nil || iface == "" {
						return err
					}
					fmt.Print("IP DNS: ")
					ip, err := t.line()
					if err != nil || ip == "" {
						return err
					}
					return confirmed("dns", "apply", iface, ip)()
				}},
				{"Восстановить DNS", confirmed("dns", "restore")},
			})
		}},
		{"Состояние", cmd("status")},
		{"Проверить доступ к сервису", check},
		{"Показать системный DNS", cmd("dns", "status")},
		{"Восстановление", confirmed("recover", "--apply")},
		{"Условия использования", func() error {
			fmt.Println(portable.UsageNotice)
			return confirmed("terms", "accept")()
		}},
	})
}
