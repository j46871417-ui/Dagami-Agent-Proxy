# Отчёт первичного аудита — Dagami Agent Proxy

- Базовая ветка: `release/0.8.6` (`v0.8.6-beta`)
- Исходный commit SHA: `d05662d89becc283fadddd666e931cbf8ce165c8`
- Рабочая ветка: `refactor/modernization`
- `main` (`a6ef5d3`, 2026-11-24) отстаёт от `release/0.8.6` (2026-12-10) и не использовался.

## 1. Базовые результаты тестов (до изменений)

| Проверка | Результат | Примечание |
|---|---|---|
| `go run ./cmd/dagami-build audit` | PASS | 255 отслеживаемых файлов |
| `go vet ./...` | PASS | Ошибок нет |
| `go test ./...` | PASS | 6 пакетов |
| Windows GUI/CLI build + `sourceZip` | PASS | `DagamiAgentProxy.exe`, `DagamiCli.exe`, `dagami-desktop-source.zip` |
| `checkConsole` | PASS | Коды возврата и меню |
| `SecurityReviewChecks` | PASS | 168 проверок |
| `LocalUiChecks` | PASS | 1242 проверки |
| `ConnectionRecoveryChecks` | PASS | 104 проверки |
| `SystemDnsUiChecks` | PASS | 64 проверки |
| `AntigravityPatchChecks` | PASS | 67 проверок |
| `ManagedAccessChecks` + `TestWindowsProofInteroperability` | PASS | P-256 подписи, таймаут, закрытие |
| `node tests/browser_extension.mjs` | PASS | 2 сценария |
| `deployment/dns-catalogue` | PASS | 4/4 |
| `deployment/reserve` | PASS | 5/5 |
| `deployment/managed/test_adapters.py` | ERROR -> FIXED | Зависел от внешнего `bot-us-migration` |
| `bug_reports/service/test_server.py` | NOT RUN (missing `Pillow`) | Не установлен модуль `PIL` |

## 2. Подтверждённые проблемы по подсистемам

### 2.1. P0 — Критические

| ID | Файл и метод | Причина | Последствия | Исправление | Проверка | Статус |
|---|---|---|---|---|---|---|
| GO-01 | `internal/portable/platform_windows.go:23-25` (`protectSecret`) | `&raw[0]` без проверки `len(raw) == 0` | Паника `index out of range` при пустом секрете | Проверять `len(raw) == 0` до DPAPI | Go unit test | Исправлено |
| GO-02 | `internal/managed/gateway.go:395` (`bufferedConn.CloseWrite`) | Unchecked type assertion `c.Conn.(*net.TCPConn)` | Паника на любом non-TCPConn | Проверять `interface{ CloseWrite() error }` | Go unit test | Исправлено |
| GO-03 | `internal/portable/proxy.go:286-294`, `internal/managed/gateway.go:295-304` | `close(done)`/`close(finished)` без `defer` | Вечный блок и утечка слотов (128/1024) при панике | `defer close(...)` в начале горутин | Go test | Исправлено |
| GO-04 | `internal/portable/state.go:227-245` (`Controller.Snapshot`) | `Apps` и `App.Args` возвращаются по общим ссылкам | Data race / мутация внутреннего состояния | Глубокое копирование `Apps` и `Args` | Go test | Исправлено |
| GO-05 | `internal/managed/traffic.go:18-23,43-58` (`trafficMeter.flush`) | `saved` читается/пишется без mutex | Data race при конкурентном `FlushTraffic` | Защитить `saved` мьютексом | Go test | Исправлено |
| DNS-01 | `internal/portable/dns.go:42-50`, `dns_windows.go:45-62`, `recovery.go:43-47,110-114` | `restoreRecordedDNS` ищет только `dns-backup.json`, а `SystemDns.ps1` пишет в `%ProgramData%\DevProxy-SystemDns\state.json` | Восстановление DNS из Go на Windows не работает | Платформенный `hasRecordedDNS`/`restoreRecordedDNS` | Go unit test (adapter) | Исправлено |
| DNS-02 | `internal/portable/dns_windows.go:53-67` (`dnsChange`) | Временный `dns.ps1` пишется в пользовательскую папку и запускается с `-Verb RunAs` без ACL/integrity/удаления/mutex | Риск подмены при повышении прав, мусор на диске | Удалять скрипт в `defer`, проверять целостность/owner, учитывать mutex `Global\Dagami.EncryptedDns.Helper` | Go unit test | Исправлено |
| PY-01 | `bug_reports/service/server.py:159-203` (`Reports.submit`) | Повторная проверка `id` вне `BEGIN IMMEDIATE` до квоты; `digest != old[1]` без `compare_digest`; `'duplicate': False` | Ложные `503` на последнем слоте квоты, неконсистентный ответ | Проверка `id` внутри `BEGIN IMMEDIATE` до квоты; `hmac.compare_digest` (bytes); `'duplicate': True` | Unittest (mock/sqlite) | Исправлено |
| PY-02 | `deployment/reserve/pool_admin.py:141-202` (`save`, `change`, `preference`, `publish`) | БД и `settings.json` коммитятся до сборки/валидации `routes.json`, вне единого `lock` | Рассинхрон БД, `settings.json` и `routes.json` | Валидировать и атомарно писать `routes.json` до коммита под `self.lock` | Unittest `test_pool_admin.py` | Исправлено |

### 2.2. P1 — Высокий приоритет

| ID | Файл и метод | Причина | Последствия | Исправление | Статус |
|---|---|---|---|---|---|
| CS-01 | `src/DevProxyApp.cs:2180` (`PipeAsync`) | `async void` вне UI-обработчика | Риск краша процесса при исключении в `finally` | Перевести на `async Task` | Исправлено |
| CS-02 | `src/NativeUi.cs:535` (`CheckSelectedAppRoute`), `src/DnsBenchmark.cs:1149,1164` (`OnBenchPageOpened`, `RefreshBenchCatalogue`) | `async void` без `try/catch` | Неперехваченное исключение в UI-потоке | Добавить `try/catch` и безопасный лог | Исправлено |
| CS-03 | `src/DevProxyApp.cs:1199` (`LocalProxyBridge.ListenLoop`) | `catch { break; }` без фильтра/лога | Транзиентная ошибка навсегда убивает accept-цикл | Логировать и продолжать при транзиентных сбоях | Исправлено |
| CS-04 | `src/DevProxyApp.cs:1854,2068` (`ConnectDirect`, `ConnectLoopback`) | `TrackConnection` только после `EndConnect` | `Dispose` не прерывает висящие connect (до 8 с) | Регистрировать сокет до `BeginConnect` | Исправлено |
| CS-05 | `src/DevProxyApp.cs:2156-2196` (`Relay`, `PipeAsync`) | `Timeout.Infinite`, чистый EOF клиента не запускает drain, `_retiredRoutes >= 4` | Зависшие слоты (128), блокировка переключения маршрута | Sliding idle timeout / drain / keepalive | Исправлено |
| CS-06 | `src/DevProxyApp.cs:2320` (`ConfigManager.instance`) | Ленивый синглтон без `lock` | Двойная инициализация при гонке | Добавить lock double-check | Исправлено |
| CS-07 | `src/DnsAgent.cs:143` (`LocalDnsAgent.Dispose`) | `foreach` вызывает `tcp.ForEach(s => s.Stop())`, `slots` не диспозится | O(N^2) вызовов `Stop()`, утечка `SemaphoreSlim` | Исправить цикл, диспозить `slots` | Исправлено |
| GO-06 | `internal/portable/state.go:394-479,543-552`, `managed.go:31-59,160-201`, `launchers.go:304-330` | Удержание `Controller.mu` во время keychain (120–240 с), запуска процессов, SHA-256 64 МБ и `fsync` | Зависание `Snapshot()` и UI при долгих операциях | Вынести внешние вызовы за пределы `c.mu` + кэшировать digest `j.Runner` | Исправлено |
| GO-07 | `internal/portable/proxy.go:151-167,253-264` (`Bridge.Close`, `serve`) | `b.dial` не привязан к отмене моста | `Close()` ждёт до 8–12 с | `ctx`/`cancel` в `Bridge` | Исправлено |
| GO-08 | `internal/portable/state.go:468-477`, `instance_unix.go:123-137,193-207` | Нет `WaitGroup` для waiter/accept/worker горутин | Незавершённые горутины после `Close()` | Добавить `sync.WaitGroup` | Исправлено |
| GO-09 | `internal/portable/proxy.go:200,270-279` (`Bridge.serve`) | Plain HTTP держит 15 с deadline на всё тело и не проксирует `101 Upgrade` двусторонне | Обрывы upload, не работает `ws://` | Сбрасывать deadline после заголовков/dial, duplex relay на `101` | Исправлено |
| GO-10 | `internal/managed/gateway.go:289-291,329,349,397-430` | Абсолютный 2h лимит рвёт SSE/WS; `dialLegacy` без `context.AfterFunc`; общий пул `slots` | Разрыв длинных стримов, отказ control-plane при нагрузке | Sliding idle timeout, `AfterFunc`, раздельные слоты control/tunnel | Исправлено |
| GO-11 | `internal/portable/http2.go:99-116` (`http2Stream`) | Один таймер на read и write закрывает весь стрим | Принудительный обрыв при half-close | Раздельные read/write таймеры | Исправлено |
| DNS-03 | `src/SystemDns.ps1:371,384-390,601-612` (`Undo-State`, `Invoke-Apply`) | Нет `PendingFamilyExpected` до `Set-DnsClientServerAddress` | При краше между записью и `Save-State` ручные изменения перезапишутся | Писать ожидаемое состояние до изменения адаптера | Исправлено |
| DNS-04 | `src/SystemDns.ps1`, `SystemDnsManager.cs`, `RecoveryTool.cs`, `internal/portable/dns*.go` | Нет dry-run preview (`original/applied/current/action/skipReason`) | Пользователь не видит план отката | Единая модель `RecoveryPreview` | Исправлено |
| DNS-05 | `internal/portable/dns_journal.go`, `dns_unix.go:46-97` | Плоский `dnsBackup` (нет IPv6/search domains/multi-iface), поломка на IPv6 zone ID, `resolvectl dns ""` вместо `revert`, нет `LookPath`/`euid==0` | Потеря настроек, отказ без systemd-resolved, зависание `pkexec` от root | Расширенная схема + `netip.ParseAddr` + `revert` + `LookPath` + `euid==0` | Исправлено |
| PY-03 | `bug_reports/service/server.py:62,268-281,310,364-379` | Общий `BoundedSemaphore(2)`, безлимитный `body()` на login/status, открытая транзакция при `wfile.write`, `SELECT *` | 2 картинки блокируют `/health` и весь сервис | Раздельные семафоры, лимиты тела, закрывать БД до ответа, узкие `SELECT` | Исправлено |
| PY-04 | `bug_reports/service/server.py:71,191,193,357` | Полный скан таблицы на каждый `POST /reports` под `BEGIN IMMEDIATE`; нет индекса по `status` | Деградация при 1000–5000 отчётах | `reports_meta` + триггеры + backfill + индекс `reports(status, created DESC, id)` | Исправлено |
| PY-05 | `bug_reports/service/server.py:90-102` (`Reports.rate`) | `OrderedDict` по времени вставки для смешанных TTL (60/900/3600 с), вытеснение глобальных ключей | Утечка записей, обход глобальных лимитов | Раздельные бакеты по TTL, отдельные глобальные ключи | Исправлено |
| PY-06 | `bug_reports/service/server.py:254,393`, `controller.py.patch:25`, `dagami_menu.py.patch:274` | `compare_digest(str, str)` на non-ASCII падает `TypeError`; `token != confirm_token` | HTTP 500 вместо 403/404; timing side-channel | `.encode('utf-8')` + `compare_digest` | Исправлено |
| PY-07 | `deployment/reserve/pool_admin.py:287-313,336-343` | `dashboard()` падает при ошибке `publish()`; нет проверки drift; спам в `expire()` | Недоступность админки при битом маршруте | `Inventory.drift()`, не падающий `dashboard()`, дедупликация логов | Исправлено |
| EXT-01 | `browser-extension/route.js:28-33,44-49,66`, `background.js:17,25-33`, `popup.js:60` | Гонка между `read()` и `apply()` через `storage.local.remove`, `disable()` не проверяет владение, нет проверки `dagamiConfig`, `alarms.create` сбрасывается при рестарте SW, `offlineReason` не чистится | Перезапись чужих настроек, падение при битом `config.js`, зависание popup | Валидация конфига, canonical compare, ownership re-check, сериализация, `alarms.get` | Исправлено |

### 2.3. P2 / P3 — Ключевые пункты

- **C#**: 156 пустых `catch` (выделить значимые ошибки в `DnsAgent`, `DnsProviders`, `DnsBenchmark`, `BrowserDiagnostics`, `SystemDnsManager`, `ProxyEngine`); O(N^2) `Encoding.ASCII.GetString` в `ReadConnection`; мёртвый блок `_routeCounts` (`DevProxyApp.cs:1688-1696`); 112 строк >300 символов; `IDisposable` для `_connectionSlots`, `_trayMenu`, `Process` в `RunGitCmd`.
- **Go**: удаление секретов из keychain при откате/удалении профиля; `Lstat` для `state.json`; `fileDigest` >64 МБ возвращает ошибку; `fsync` директории на Unix; быстрый 503 в `Bridge.accept`; последовательный keychain в `CompareRoutes`; `Response.Body.Close()` в `httpConnect`/`dialLegacy`; буферизованное чтение в `httpConnect`; `stty` только не на Windows.
- **DNS**: `Flush(true)` в `Write-Json`; атомарный `jobs/<id>.json` и `benchmark-history.json`; `$KeepExternalChanges` для NRPT; `Domain`/`SearchList`/DoH в бэкапе; `Win32Exception(1223)` (отмена UAC) в `SystemDnsManager.Execute`; суффиксное перекрытие в `SystemDns.ps1`.
- **Android**: отмена фоновых Go-вызовов в `mobile/mobile.go`, расхождение бюджета 22 с vs 25 с, сохранение состояния при повороте `MainActivity`, `NetworkCallback`, защита от `RejectedExecutionException`/`Error`, проверки `KeystoreSigner`.
- **Python**: LF-окончания для `*.py`/`*.patch`/`*.service`/`*.timer`/`*.env.example` (исправлено в `.gitattributes` + нормализовано), `encoding='utf-8'` в `read_text()`, `fsync` в `refresh.py` и `maintenance.py`.

## 3. Инвентаризация списков правил

Обнаружено 13 различных источников правил (подробнее в `ARCHITECTURE.md` и `REFACTORING_PLAN.md`), которые имеют разную семантику (PAC, route-group, exact Smart DNS, NRPT пресеты `Full`/`Development`, DPI hostlist, HTTP/HEAD health-probes, обнаружение приложений, DoH-диагностика браузеров). Слепое объединение недопустимо.
