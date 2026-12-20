# Архитектура — Dagami Agent Proxy

## Текущее состояние (`refactor/modernization` поверх `release/0.8.6`)

- **Windows GUI/CLI (`src/`, 67 `.cs`-файлов):** компилируется через .NET Framework 4.x `csc.exe` (`cmd/dagami-build/main.go`). Точка входа GUI — `DevProxyApp.Program`, CLI — `DevProxyApp.ConsoleProgram` (`/define:DAGAMI_CLI`).
  - Встроенные ресурсы: `src/SystemDns.ps1`, `assets/dagami-proxy-domains.txt`, иконки, `browser-extension/*`.
  - Бывший монолит `src/DevProxyApp.cs` и все остальные C#-файлы разнесены по **13 целевым подкаталогам** (в корне `src/` осталось **0** `.cs`-файлов, только `app.manifest`, `SystemDns.ps1` и `dns_script_windows.go`).
- **Кроссплатформенный Go-клиент (`cmd/dagami`, `cmd/dagami-cli`, `internal/portable`, `internal/desktop`, `internal/managed`):** Go 1.23, `CGO_ENABLED=0`, нативные окна (AppKit/GTK/Win32 через `purego`).
- **Мобильный клиент (`mobile/`, `android/`):** Go mobile bindings (`mobile/mobile.go`) + Android Java (`MainActivity`, `KeystoreSigner`).
- **Расширение браузера (`browser-extension/`):** MV3 Service Worker, `route.js`, `popup.js`; `config.js` генерируется Windows-клиентом (`SelectiveProxyRules.cs`).
- **Серверные компоненты:**
  - `bug_reports/service/` — модульная архитектура (`server.py` фасад, `sanitize.py`, `auth.py`, `ratelimit.py`, `images.py`, `storage.py`, `http_api.py`), HTTP + SQLite + Pillow.
  - `deployment/managed/` — адаптеры бота и контроллера.
  - `deployment/reserve/` — управление резервным пулом и маршрутами (`pool_admin.py`).
  - `deployment/dns-catalogue/` — обновление каталога DoH/DoT.

## Структура Windows-клиента (`src/`, 67 `.cs`-файлов)

```text
src/
  Applications/    11 файлов (AppProxyPolicy, Application*, JetBrains, Antigravity*, NativeShortcuts/LaunchBroker/Sessions)
  Cli/              4 файла (CliRegionGate, NativeCli, NativeCliApps, WindowsCli)
  Configuration/    3 файла (AppModels, ConfigManager, ProfileTransfer)
  Core/             4 файла (Program, JobObjectManager, Logger, BugReports)
  Diagnostics/      3 файла (DiagnosticRunner, LocalMonitoringSummary, ProxyDiagnostics)
  Dns/             10 файлов (DnsManager, AnswerSanity, BrowserDiagnostics, DnsAgent/Benchmark/Catalogue/Providers/Transport, LocalPort53, SystemDnsManager)
  Networking/       9 файлов (DpiDesync, DpiPacketSplitter, GatewayTransport, HttpWire, LoopbackPeer, RouteHealth, RouteStatistics, SelectiveProxyRules, WinDivertPacketTest)
  Platform/         5 файлов (Brand, NativeStartup, ProxyEnvironment, WindowsMenu, WindowsNetworkProfile)
  Proxy/            6 файлов (LocalProxyBridge, ProxyEngine, AiRoutePlan, AiServiceCoverage, AutomaticAiRoute, AutomaticSystemRoute)
  Recovery/         1 файл (RecoveryTool)
  Security/         2 файла (ManagedAccess, ProxyAccess)
  Ui/               6 файлов (MainForm.Core, ModernizationDialogs, AntigravityUi, FluentUi, NativeUi, SimpleUi)
  Updates/          3 файла (NativeUpdates, UpdateInstaller, UpdateUi)
```

## Целевое ядро Go (`internal/core/` — экспериментальный слой)

Инвариант: **не удалять** C#-реализацию до подтверждения полного функционального паритета.

Сравнение вариантов интеграции Go-ядра с Windows UI:

| Вариант | Размер | Память | Старт | Изоляция | Отладка | Вывод |
|---|---|---|---|---|---|---|
| Локальный процесс + loopback IPC | +4–6 МБ | +15–25 МБ | 50–100 мс | Высокая (отдельный процесс, JobObject) | Простая (логи/stdout) | Рекомендуется для поэтапной миграции |
| `cgo` shared DLL (P/Invoke) | +4–5 МБ | Общая | Быстрый | Низкая (краш DLL валит UI) | Сложная (ABI/маршалинг) | Не рекомендуется на старте |
| Go mobile bindings (Android) | Уже используется | Низкий оверхед | Быстрый | В процессе | Средняя | Сохранить для Android |

## Единый реестр правил (`rules/catalog.json`)

Единый декларативный источник с явным разделением семантик (`scopes`):
- `pac` — транспортный PAC (exact и suffix)
- `route-group` — распределение по группам прокси внутри моста
- `smart-dns` / `smart-dns-only` — точные имена для Smart DNS (запрет wildcard)
- `nrpt` — правила Windows NRPT с пресетами `development` и `full`
- `dpi` — hostlist для DPI-desync
- `probes` — HTTP/HEAD проверки доступности
- `apps` / `browsers` — правила обнаружения и диагностики приложений

## Модель жизненного цикла сетевых соединений

1. Подключение (`dialTimeout`, с отменой через `CancellationToken` / `context.Context`).
2. Рукопожатие TLS и чтение заголовков (`headerTimeout` / `tlsTimeout`).
3. Ожидание первого ответа (`firstByteTimeout`).
4. Активная передача и ожидание (раздельный idle-timeout, поддержка SSE/WebSocket без жёсткого абсолютного лимита 2 ч).
5. Корректное завершение (half-close + ограниченный `drainTimeout`).
6. Принудительная отмена при закрытии приложения / переключении сети.
