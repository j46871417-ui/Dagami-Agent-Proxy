package desktop

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"strings"
	"time"

	"dagami.local/agentproxy/internal/managed"
	"dagami.local/agentproxy/internal/portable"
)

type button struct {
	label string
	click func(int, []string)
}

type field struct{ label, value string }

type view struct {
	title, detail, report     string
	items, itemIDs, itemPaths []string
	selected                  int
	fields                    []field
	nav, actions              []button
}

type window interface {
	show(view)
	post(func())
}

type desktop struct {
	window
	controller  *portable.Controller
	ctx         context.Context
	page        string
	status      string
	preview     bool
	recoveryDir string
}

func Run(c *portable.Controller, page string) error { return RunLaunch(c, page, "") }
func RunLaunch(c *portable.Controller, page, launch string) error {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	defer c.SetRemoteLaunchCallback(nil)
	return runWindow(func(w window) {
		d := &desktop{window: w, controller: c, ctx: ctx, page: page, preview: c.Snapshot().Preview}
		start := func() {
			c.SetRemoteLaunchCallback(func(err error) {
				w.post(func() {
					if activation, ok := w.(interface{ activate() }); ok {
						activation.activate()
					}
					if err != nil {
						d.report("Запуск через Dagami", portable.Redact(err.Error()))
					} else if d.page == "apps" {
						d.render()
					}
				})
			})
			d.render()
			if !d.preview {
				go func() {
					_ = portable.AutoUpdateInstalledExtensions("", 53200, false)
				}()
			}
			if launch != "" {
				d.run("Запуск приложения", func() (string, error) { return "", c.Launch(launch) })
			}
		}
		if d.preview || c.TermsAccepted() {
			start()
			return
		}
		var welcome func(string)
		welcome = func(detail string) {
			w.show(view{title: "Условия использования", detail: detail, report: portable.UsageNotice, actions: []button{action("Принять и продолжить", func() {
				if err := c.AcceptTerms(); err != nil {
					welcome("Не удалось сохранить выбор: " + portable.Redact(err.Error()))
					return
				}
				start()
			})}})
		}
		welcome("")

	})
}
func RunRecovery(dir string) error {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	return runWindow(func(w window) { d := &desktop{window: w, ctx: ctx, page: "recovery", recoveryDir: dir}; d.recovery() })
}

func action(label string, click func()) button {
	return button{label, func(int, []string) { click() }}
}

func (d *desktop) showPage(v view) {
	for _, entry := range []struct{ id, label string }{{"apps", "Приложения"}, {"connection", "Подключение"}, {"dns", "DNS и сброс"}, {"journal", "Журнал"}, {"recovery", "Восстановление"}} {
		if d.controller == nil && entry.id != "recovery" {
			continue
		}
		if entry.id != "dns" || !portable.RoutingOnly {
			v.nav = append(v.nav, action(entry.label, func() { d.page, d.status = entry.id, ""; d.render() }))
		}
	}
	if d.preview {
		v.detail = "Предпросмотр · " + v.detail
	}
	if d.status != "" {
		v.detail = d.status
	}
	d.show(v)
}

func (d *desktop) render() {
	if d.controller == nil || d.page == "recovery" {
		d.recovery()
		return
	}
	snapshot := d.controller.Snapshot()
	switch d.page {
	case "connection":
		d.profiles(snapshot)
	case "dns":
		if !snapshot.RoutingOnly {
			d.dns(snapshot.OS)
			return
		}
		d.page = "apps"
		d.apps(snapshot)
	case "support":
		d.support()
	case "journal":
		var lines []string
		for _, entry := range snapshot.Events {
			lines = append(lines, entry.Time+"  "+entry.Message)
		}
		d.showPage(view{title: "Журнал", detail: "События текущего запуска", report: strings.Join(lines, "\n"), actions: []button{action("Обновить", d.render)}})
	default:
		d.page = "apps"
		d.apps(snapshot)
	}
}

func (d *desktop) support() {
	open := func(label, url string) button {
		return action(label, func() {
			if err := openExternalURL(url); err != nil {
				d.report(label, "Откройте адрес в браузере: "+url)
			}
		})
	}
	d.showPage(view{
		title:  "Поддержать Dagami",
		detail: "Если Dagami вам помогает, поддержите разработку донатом, расскажите о проекте или поделитесь результатом проверки в чате.",
		actions: []button{
			open("CloudTips", "https://pay.cloudtips.ru/p/671fda86"),
			open("Канал Telegram", "https://t.me/dagamivibe"),
			open("Чат и техподдержка", "https://t.me/dagamvi/2140"),
			action("Назад", func() { d.page = "apps"; d.render() }),
		},
	})
}

func (d *desktop) run(label string, operation func() (string, error)) {
	if d.preview {
		d.status = "Операция доступна в обычном режиме"
		d.render()
		return
	}
	d.show(view{title: label, detail: "Выполняется…"})
	go func() {
		result, err := operation()
		if d.ctx.Err() != nil {
			return
		}
		d.post(func() {
			d.status = ""
			if err != nil {
				d.report(label, portable.Redact(err.Error()))
			} else if result != "" {
				d.report(label, result)
			} else {
				d.render()
			}
		})
	}()
}

func (d *desktop) report(title, text string) {
	d.showPage(view{title: title, report: text, actions: []button{action("Назад", d.render)}})
}

func (d *desktop) confirm(title, detail string, fn func()) {
	d.showPage(view{title: title, detail: detail, actions: []button{action("Подтвердить", fn), action("Отмена", d.render)}})
}

func (d *desktop) apps(snapshot portable.Snapshot) {
	v := view{title: "Приложения", detail: "Выберите программу и запустите её через активный профиль. Перед первым запуском закройте уже открытую IDE."}
	sessions := make(map[string]portable.SessionInfo, len(snapshot.Sessions))
	for _, session := range snapshot.Sessions {
		sessions[session.App] = session
	}
	for _, app := range snapshot.State.Apps {
		status := "Готово"
		if app.Path == "" {
			status = "Нужен путь"
		} else if session, ok := sessions[app.ID]; ok {
			status = fmt.Sprintf("Запущено · PID %d", session.PID)
			if session.Paid != nil {
				status += fmt.Sprintf(" · платный маршрут ↑ %d Б ↓ %d Б", session.Paid.Sent, session.Paid.Received)
			}
		} else if app.Console {
			status = "CLI"
		}
		v.items = append(v.items, app.Name+"  ·  "+status)
		v.itemIDs = append(v.itemIDs, app.ID)
		v.itemPaths = append(v.itemPaths, app.Path)
	}
	withApp := func(label string, fn func(portable.App)) button {
		return button{label, func(i int, _ []string) {
			if i >= 0 && i < len(snapshot.State.Apps) {
				fn(snapshot.State.Apps[i])
			}
		}}
	}
	v.actions = []button{
		withApp("Запустить через Dagami", func(app portable.App) {
			if app.Path == "" {
				d.appEditor(app)
			} else if app.Console && snapshot.OS == "darwin" {
				d.run("Открываем Terminal", func() (string, error) { return "", d.controller.LaunchTerminal(app.ID) })
			} else if app.Console {
				d.report("Запуск CLI", "Откройте терминал в папке Dagami и выполните:\n\n./DagamiAgentProxy run "+app.ID+" -- --help\n\nУберите --help для интерактивного запуска.")
			} else {
				d.run("Запуск приложения", func() (string, error) { return "", d.controller.Launch(app.ID) })
			}
		}),
		withApp("Остановить", func(app portable.App) {
			if session, ok := sessions[app.ID]; ok {
				d.confirm("Завершить «"+app.Name+"»?", "Сохраните работу в приложении перед остановкой.", func() {
					d.run("Завершение сессии", func() (string, error) { return "", d.controller.Stop(session.ID) })
				})
			} else {
				d.report(app.Name, "У приложения нет активной сессии Dagami.")
			}
		}),
		withApp("Изменить путь", d.appEditor),
		action("Добавить", func() { d.appEditor(portable.App{}) }),
		action("Платный ключ", d.privateDagamiPage),
		action("Обновить", d.render),
		action("Поддержать Dagami", func() {
			d.page = "support"
			d.render()
		}),
	}
	if snapshot.OS == "linux" || snapshot.OS == "darwin" {
		v.actions = append(v.actions,
			withApp("Создать ярлык", func(app portable.App) {
				d.run("Подготовка обычного запуска", func() (string, error) {
					path, err := d.controller.EnableLauncher(app.ID)
					if err != nil {
						return "", err
					}
					return "Создан отдельный запуск: " + path + "\nОригинал приложения не менялся. Используйте этот запуск для подключения через Dagami.", nil
				})
			}),
			withApp("Убрать ярлык", func(app portable.App) {
				d.confirm("Отменить управляемый запуск?", "Оригинал приложения и ваши аккаунты сохранятся.", func() {
					d.run("Отмена подготовки", func() (string, error) { return "", d.controller.RestoreLauncher(app.ID) })
				})
			}),
		)
		if d.controller.LauncherRepairNeeded(snapshot.State.Apps) {
			v.actions = append(v.actions, withApp("Проверить и восстановить", func(app portable.App) {
				d.run("Проверка запуска", func() (string, error) { return d.controller.EnableLauncher(app.ID) })
			}))
		}
	}
	if !snapshot.RoutingOnly {
		v.actions = append(v.actions, withApp("Диагностика приложения", func(app portable.App) {
			d.run("Диагностика backend", func() (string, error) { return reportValue(d.controller.InspectApp(app.ID)) })
		}))
	}
	d.showPage(v)
}

func (d *desktop) appEditor(app portable.App) {
	save := func(label string, console bool) button {
		return button{label, func(_ int, values []string) {
			d.run("Сохранение приложения", func() (string, error) {
				return "", d.controller.Register(app.ID, strings.TrimSpace(values[0]), strings.TrimSpace(values[1]), console)
			})
		}}
	}
	actions := []button{save("Сохранить приложение", false), save("Сохранить как CLI", true)}
	if app.Console {
		actions[0], actions[1] = actions[1], actions[0]
	}
	d.showPage(view{title: "Путь приложения", detail: "Укажите исполняемый файл или пакет .app на macOS.",
		fields: []field{{"Название", app.Name}, {"Путь", app.Path}}, actions: append(actions, action("Отмена", d.render))})
}

func (d *desktop) profiles(snapshot portable.Snapshot) {
	v := view{title: "Общий маршрут", detail: "Активный профиль применяется ко всем совместимым приложениям при запуске через Dagami."}
	for i, profile := range snapshot.State.Profiles {
		label := profile.Name
		if profile.ID == snapshot.State.Active {
			label += "  ·  Активен"
			v.selected = i
		}
		if profile.Managed && profile.Proxy == "" {
			label += "  ·  Нужна привязка"
		} else if profile.Proxy != "direct" {
			label += "  ·  " + profile.Proxy
		}
		v.items = append(v.items, label)
	}
	withProfile := func(label string, fn func(portable.Profile)) button {
		return button{label, func(i int, _ []string) {
			if i >= 0 && i < len(snapshot.State.Profiles) {
				fn(snapshot.State.Profiles[i])
			}
		}}
	}
	v.actions = []button{
		withProfile("Выбрать", func(p portable.Profile) {
			d.run("Выбор профиля", func() (string, error) { return "", d.controller.SelectProfile(p.ID) })
		}),
		action("Свой прокси", func() {
			d.showPage(view{title: "Свой прокси", detail: "Введите HTTP, HTTPS, SOCKS4/4a, SOCKS5 или socks5s:// для SOCKS5 поверх TLS. Реквизиты сохраняются в системном хранилище.", fields: []field{{label: "Название", value: "Свой прокси"}, {label: "Адрес прокси"}},
				actions: []button{{"Сохранить", func(_ int, values []string) {
					d.run("Сохранение профиля", func() (string, error) {
						return "", d.controller.SaveProfile(strings.TrimSpace(values[0]), strings.TrimSpace(values[1]))
					})
				}}, action("Отмена", d.render)}})
		}),
		withProfile("Удалить", func(p portable.Profile) {
			d.confirm("Удалить «"+p.Name+"»?", "Удаляется только выбранный профиль.", func() {
				d.run("Удаление профиля", func() (string, error) { return "", d.controller.DeleteProfile(p.ID) })
			})
		}),
		action("Проверить связь", d.probe),
		action("Dagami через бота", d.managedPair),
		action("Приватные прокси по ключу", func() {
			d.run("Приватные прокси", func() (string, error) {
				return "Реквизиты поставщиков остаются на сервере. Используется действующая привязка устройства.", d.controller.SelectPaidManaged()
			})
		}),
		action("private.dagami.best", d.privateDagamiPage),
		action("Расширение "+portable.BrowserExtensionVersion, d.extensionPage),
	}
	d.showPage(v)
}

func (d *desktop) privateDagamiPage() {
	saved, _ := d.controller.LoadPrivateDagami()
	detail := "Вставьте код доступа веб-кабинета private.dagami.best, персональный HTTPS-прокси (https://dgmp_…@private.dagami.best:443) или готовую DoH-ссылку. Прокси и DNS подтягиваются автоматически."
	prefill := ""
	if saved != nil {
		if saved.CabinetCode != "" {
			prefill = saved.CabinetCode
		} else if saved.ProxyURL != "" {
			prefill = saved.ProxyURL
		} else {
			prefill = saved.DohURL
		}
		detail = "Сохранено — DNS: " + portable.MaskPrivateValue(saved.DohURL)
		if saved.ProxyURL != "" {
			detail += " · Прокси: " + portable.MaskPrivateValue(saved.ProxyURL)
		}
		if saved.FallbackProxyURL != "" {
			detail += " · Резерв: " + portable.MaskPrivateValue(saved.FallbackProxyURL)
		}
	}
	d.showPage(view{
		title:  "private.dagami.best",
		detail: detail,
		fields: []field{{label: "Код кабинета, HTTPS-прокси или DoH-ссылка", value: prefill}},
		actions: []button{
			action("Открыть сайт", func() {
				if err := openExternalURL(portable.PrivateDagamiBaseURL); err != nil {
					d.report("private.dagami.best", portable.PrivateDagamiBaseURL)
				}
			}),
			{"Получить и подключить", func(_ int, values []string) {
				raw := strings.TrimSpace(values[0])
				d.run("private.dagami.best", func() (string, error) {
					res, err := d.controller.ConnectPrivateDagami(d.ctx, raw)
					if err != nil {
						return "", err
					}
					msg := res.Status
					if res.DohURL != "" {
						msg += "\nDNS: " + portable.MaskPrivateValue(res.DohURL)
					}
					if res.ProxyURL != "" {
						msg += "\nПрокси: " + portable.MaskPrivateValue(res.ProxyURL)
					}
					if res.FallbackProxyURL != "" {
						msg += "\nРезерв: " + portable.MaskPrivateValue(res.FallbackProxyURL)
					}
					return msg, nil
				})
			}},
			action("Очистить", func() {
				d.run("Очистка private.dagami.best", func() (string, error) {
					return "Сохранённые данные private.dagami.best удалены.", d.controller.ClearPrivateDagami()
				})
			}),
			action("Назад", d.render),
		},
	})
}

func (d *desktop) extensionPage() {
	browsers := portable.DetectExtensionBrowsers()
	var items, ids, paths []string
	for _, b := range browsers {
		items = append(items, b.Name+" — "+b.StatusLabel)
		ids = append(ids, b.ID)
		paths = append(paths, b.ExePath)
	}
	withBrowser := func(label string, fn func(portable.BrowserExtTarget) (string, error)) button {
		return button{label, func(i int, _ []string) {
			if i >= 0 && i < len(browsers) {
				b := browsers[i]
				d.run("Расширение "+portable.BrowserExtensionVersion, func() (string, error) { return fn(b) })
			}
		}}
	}
	detail := fmt.Sprintf("Dagami Proxy v%s · выберите конкретный браузер для установки, обновления или удаления.", portable.BrowserExtensionVersion)
	if len(browsers) == 0 {
		detail = "Установленные Chromium-браузеры не обнаружены. Файлы можно распаковать в " + portable.ExtensionUnpackedDir()
	}
	d.showPage(view{
		title:     "Расширение браузера " + portable.BrowserExtensionVersion,
		detail:    detail,
		items:     items,
		itemIDs:   ids,
		itemPaths: paths,
		actions: []button{
			withBrowser("Установить / обновить", func(b portable.BrowserExtTarget) (string, error) {
				return portable.InstallExtensionForBrowser(b, "", "", 53200)
			}),
			withBrowser("Удалить из выбранного", func(b portable.BrowserExtTarget) (string, error) {
				return portable.UninstallExtensionForBrowser(b)
			}),
			action("Обновить установленные", func() {
				d.run("Автообновление расширения", func() (string, error) {
					notes := portable.AutoUpdateInstalledExtensions("", 53200, true)
					if len(notes) == 0 {
						return "Все уже установленные браузеры актуальны (v" + portable.BrowserExtensionVersion + ").", nil
					}
					return strings.Join(notes, "\n"), nil
				})
			}),
			action("Назад", d.render),
		},
	})
}

func (d *desktop) managedPair() {
	d.showPage(view{title: "Прокси Dagami по ключу", detail: "Само приложение работает без ключа. Для прокси Dagami получите ключ через /key. Адрес шлюза определяется автоматически.",
		fields: []field{{label: "Ключ из Telegram"}}, actions: []button{
			action("Получить ключ", func() {
				if err := openExternalURL(managed.BotKeyURL); err != nil {
					d.report("Ключ Dagami", managed.BotKeyURL)
				}
			}),
			{"Подключить прокси", func(_ int, values []string) {
				d.run("Подключение Dagami", func() (string, error) {
					result, err := d.controller.UseAccessCode(d.ctx, strings.TrimSpace(values[0]))
					if err == nil && result.Active {
						return "Устройство привязано. Маршрут Dagami включён.", nil
					}
					return "", err
				})
			}},
			action("Привязка по ссылке", d.pairWithLink), action("Назад", d.render),
		}})
}

func (d *desktop) pairWithLink() {
	endpoint := d.controller.ManagedEndpoint()
	if endpoint == "" {
		endpoint = os.Getenv("DAGAMI_MANAGED_URL")
	}
	if endpoint == "" {
		endpoint = managed.Bootstrap
	}
	d.showManagedPair(endpoint, "Откройте Telegram, подтвердите устройство и вернитесь для проверки. Код действует 10 минут.", "")
}

func (d *desktop) showManagedPair(endpoint, detail, link string) {
	activate := func(start bool) func(int, []string) {
		return func(_ int, values []string) {
			address := strings.TrimSpace(values[0])
			if d.preview {
				d.showManagedPair(address, "Привязка доступна в обычном режиме.", "")
				return
			}
			if address == "" && !start {
				d.showManagedPair(address, "Укажите HTTPS-адрес шлюза Dagami для проверки привязки.", "")
				return
			}
			progress := "Проверяем привязку устройства…"
			if start {
				progress = "Открываем Telegram…"
				if address != "" {
					progress = "Запрашиваем код привязки у шлюза…"
				}
			}
			d.show(view{title: "Привязка Dagami", detail: progress})
			go func() {
				status, fallback := d.managedPairStatus(address, start)
				if d.ctx.Err() == nil {
					d.post(func() { d.showManagedPair(address, status, fallback) })
				}
			}()
		}
	}
	fields := []field{{label: "HTTPS-адрес шлюза Dagami", value: endpoint}}
	if link != "" {
		fields = append(fields, field{label: "Ссылка для копирования", value: link})
	}
	d.showPage(view{title: "Dagami через бота", detail: detail, fields: fields, actions: []button{
		{"Открыть Telegram", activate(true)}, {"Проверить привязку", activate(false)}, action("Назад", d.render),
	}})
}

func (d *desktop) managedPairStatus(address string, start bool) (string, string) {
	link := managed.BotChat
	detail := "Чат Telegram открыт. Для кода привязки укажите HTTPS-адрес шлюза Dagami."
	if address != "" {
		result, err := d.controller.ActivateManaged(d.ctx, address, start)
		if err != nil {
			return portable.Redact(err.Error()), ""
		}
		if result.Active {
			return "Привязка подтверждена. Профиль Dagami выбран для всех запусков через мост.", ""
		}
		if !start {
			return "Подтверждение ещё не получено. Подтвердите устройство в боте и повторите проверку.", ""
		}
		link = managed.BotURL + result.Code
		detail = "Подтвердите устройство с окончанием кода " + result.Code[len(result.Code)-6:] + " в Telegram и повторите проверку."
	}
	if d.ctx.Err() == nil {
		if err := openExternalURL(link); err != nil {
			return "Скопируйте ссылку и откройте её в браузере.", link
		}
	}
	return detail, ""
}

func (d *desktop) probe() {
	ids := []string{"antigravity", "gemini", "cursor", "codex", "claude"}
	d.showPage(view{title: "Проверка общего маршрута", detail: "Выберите сервис, чтобы проверить активный профиль или сравнить его с системным маршрутом.", items: []string{"Antigravity", "Gemini", "Cursor", "Codex", "Claude"},
		actions: []button{{"Проверить", func(i int, _ []string) {
			if i < 0 || i >= len(ids) {
				return
			}
			d.run("Проверка связи", func() (string, error) {
				results, err := d.controller.Probe(d.ctx, ids[i])
				var report strings.Builder
				for _, result := range results {
					if result.Error != "" {
						fmt.Fprintf(&report, "%s  ·  %s  ·  %d мс\n", result.Host, result.Error, result.MS)
					} else {
						fmt.Fprintf(&report, "%s  ·  HTTP %d  ·  %d мс\n", result.Host, result.Status, result.MS)
					}
				}
				return report.String(), err
			})
		}}, {"Сравнить", func(i int, _ []string) {
			if i < 0 || i >= len(ids) {
				return
			}
			d.run("Сравнение маршрутов", func() (string, error) {
				results, err := d.controller.CompareRoutes(d.ctx, ids[i], nil)
				var report strings.Builder
				for _, result := range results {
					report.WriteString(result.Report() + "\n")
				}
				return report.String(), err
			})
		}}, action("Назад", d.render)}})
}

func (d *desktop) dns(platform string) {
	v := view{title: "DNS и сброс", detail: "Ручная настройка DNS и восстановление из копии.", fields: []field{{label: "IP DNS-сервера"}}}
	if platform != "windows" {
		v.fields = append(v.fields, field{label: "Служба сети / интерфейс"})
	}
	change := func(operation, ip, iface string) {
		d.run("Системный DNS", func() (string, error) {
			ctx, cancel := context.WithTimeout(d.ctx, 75*time.Second)
			defer cancel()
			return reportValue(d.controller.DNSChange(ctx, operation, ip, iface))
		})
	}
	v.actions = []button{
		{"Применить", func(_ int, values []string) {
			iface := ""
			if len(values) > 1 {
				iface = strings.TrimSpace(values[1])
			}
			change("apply", strings.TrimSpace(values[0]), iface)
		}},
		action("Состояние", func() {
			d.run("Состояние DNS", func() (string, error) { return reportValue(d.controller.DNSStatus(d.ctx)) })
		}),
		action("Восстановить", func() {
			d.confirm("Восстановить DNS?", "Будет восстановлена последняя резервная копия Dagami.", func() { change("restore", "", "") })
		}),
	}
	if platform == "windows" {
		v.actions = append(v.actions, action("Сбросить DNS и NRPT", func() {
			d.confirm("Сбросить DNS и все правила NRPT?", "Будут затронуты правила других программ.", func() {
				d.confirm("Подтвердить полный сброс?", "Dagami сначала сохранит копию.", func() { change("reset", "", "") })
			})
		}))
	}
	d.showPage(v)
}

func reportValue(value any, err error) (string, error) {
	if err != nil {
		return "", err
	}
	if text, ok := value.(string); ok {
		return text, nil
	}
	data, err := json.MarshalIndent(value, "", "  ")
	return string(data), err
}

func (d *desktop) recovery() {
	d.showPage(view{title: "Восстановить обычный интернет", detail: "Ключ и сервер не нужны. Отменим собственные управляемые запуски и DNS. Открытые IDE не завершаются; перезапустите их для удаления унаследованного прокси. Пароли и профили сохраняются.", actions: []button{
		action("Восстановить интернет", func() {
			d.confirm("Выполнить восстановление?", "Изменения вне Dagami не перезаписываются. При конфликте журнал сохранится.", func() {
				d.run("Восстановление", func() (string, error) {
					if d.controller != nil {
						return recoveryText(d.controller.Recover(d.ctx)), nil
					}
					report, err := portable.StandaloneRecovery(d.ctx, d.recoveryDir)
					text := recoveryText(report)
					if err != nil {
						return text + "\n" + err.Error(), nil
					}
					return text, nil
				})
			})
		}), action("Назад", d.render)}})
}
func (f field) private() bool {
	label := strings.ToLower(f.label)
	return strings.Contains(label, "ключ") || strings.Contains(label, "http")
}

func recoveryText(report portable.RecoveryReport) string {
	lines := append([]string(nil), report.Completed...)
	if len(report.Errors) > 0 {
		lines = append(lines, "", "Требуется внимание", strings.Join(report.Errors, "\n"))
	}
	return strings.Join(lines, "\n") + "\n\nПерезапустите приложения, которые ранее получили настройки прокси."
}
