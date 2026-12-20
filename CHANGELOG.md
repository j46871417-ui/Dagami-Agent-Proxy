# Changelog

## Unreleased (refactor/modernization)

- Windows C#: монолит `src/DevProxyApp.cs` разбит на модули в `src/Core/`, `src/Configuration/`, `src/Proxy/`, `src/Dns/` и `src/Ui/`; обновлены `nativeSources`, `uiOnly`, `audit.go` и `.gitignore`.
- Windows C#: `LocalProxyBridge.PipeAsync` переведён с `async void` на `Task` с наблюдением ошибок; добавлены `try/catch` в `async void` (`CheckSelectedAppRoute`, `OnBenchPageOpened`, `RefreshBenchCatalogue`); исправлен `ListenLoop` при транзиентных сбоях; `TrackConnection` перенесён до `BeginConnect`; добавлен TCP Keep-Alive; убран O(N^2) поиск `\r\n\r\n`; исправлен `LocalDnsAgent.Dispose` (цикл O(N^2) и `slots.Dispose()`); добавлена потокобезопасность `ConfigManager.Instance`, `using Process` в `RunGitCmd`, `_trayMenu.Dispose()`; добавлено логирование в `UpdateAppShortcut` и `DnsAgent`.
- Windows C#: добавлены модули `DiagnosticRunner.cs` (8-этапная диагностика с проверкой конфликтов окружения, loopback-зондом и редакцией секретов), `LocalMonitoringSummary.cs` (кольцевой буфер с учётом дельт трафика, задержками, временными рядами `15m`/`1h`/`24h`/`7d`, хранением до 7 дней и атомарным JSON) и `ProfileTransfer.cs` (экспорт/импорт и QR-ссылка `dagami://profile/v1?data=...` без секретов и ключей устройств, раздельное хранение метаданных цвета/избранного/DNS).
- Windows C# UI (`Ui/ModernizationDialogs.cs`): подключены диалоги диагностики (с выбором приложения/сервиса и добровольной кнопкой перехода в поддержку), мониторинга (исправлен подсчёт дельт вместо суммирования накопительных счётчиков, добавлен график временных рядов и задержка), предпросмотра восстановления DNS и управления профилями (создание, редактирование, цвет, избранное, дублирование, QR-ссылка, экспорт/импорт).
- Тесты и бенчмарки: добавлен набор `tests/native/ModernizationChecks.cs` (включён в `dagami-build -native-checks`), исправлено ожидание `93` доменов в `tests/native/SystemDnsChecks.ps1`, добавлены Go-бенчмарки `internal/core/core_bench_test.go` и `internal/rules/catalog_bench_test.go`.
- `bug_reports/service/`: `server.py` декомпозирован на модули `sanitize.py`, `auth.py`, `ratelimit.py`, `images.py`, `storage.py`, `http_api.py` с сохранением всех публичных экспортов в `server.py`.
- `internal/rules`: добавлен `signed.go` (проверка подписи Ed25519, SHA-256, защита от downgrade, атомарная установка и откат `rules/catalog.json` только на Go stdlib без выполнения кода) + тесты `signed_test.go`.
- `cmd/dagami-cli`: добавлен экспериментальный opt-in режим `core status` / `core rules [PATH]` и переключатель `DAGAMI_EXPERIMENTAL_CORE=1` (использует `internal/core` и `internal/rules` без изменения стандартного поведения).
- `internal/core`: добавлены кроссплатформенные `profiles.go` (санитизация публичных профилей, белый список схем, QR-перенос `dagami://profile/v1?data=...` в паритете с C#), `sessions.go` (ограниченный реестр сессий с `context.Context` и `CancelAll`) и тесты `profiles_sessions_test.go`.
- `cmd/dagami-cli`: добавлена подкоманда `core qr <URI>` с регрессионным тестом.
- Windows C# UI (`Ui/ModernizationDialogs.cs`, `Ui/FluentUi.cs`, `Configuration/ProfileTransfer.cs`): добавлено сохранение стартового режима UI (`UiModePreference`, файл `ui-mode.txt`, чекбокс «Открывать простой режим при запуске»); `ModernizationChecks` расширен до 53/53 PASS.
- Форматирование: приведены к читаемому стилю `src/Updates/UpdateInstaller.cs` и `src/Recovery/RecoveryTool.cs` (без изменения логики).
- `internal/rules`: добавлен HTTPS/loopback-клиент доставки подписанных обновлений каталога (`updater.go` + `updater_test.go`: запрет не-HTTPS и учётных данных в URL, лимит размера 6 МБ, лимит редиректов, `context.Context` таймаут, проверка Ed25519/SHA-256 и защита от downgrade).
- Windows C# UI (`Ui/ModernizationDialogs.cs`, `Ui/AntigravityUi.cs`): добавлен `SimpleModeDialog` («Простой режим» с понятным статусом, выбором приложения, кнопками «Почему не работает?», «Восстановление (просмотр)», «Поддержка» и переходом в расширенный режим); `LocalUiChecks` расширен до 1254/1254 PASS.
- Windows C#: `ConfigManager.ParseJsonConfig` полностью переведён с 16 Regex-выражений на типизированный разбор через `JavaScriptSerializer` (с сохранением обратной совместимости и legacy-миграции); добавлены 7 регрессионных проверок в `ModernizationChecks.cs` (47/47 PASS).
- Windows C#: добавлено безопасное логирование (только тип исключения) в значимые пустые `catch`-блоки в `DnsProviders.cs`, `SystemDnsManager.cs` и `LocalProxyBridge.cs`.
- Windows C#: завершена декомпозиция структуры `src/` — все оставшиеся 48 `.cs`-файлов разнесены по 13 подпапкам (`Applications/`, `Cli/`, `Configuration/`, `Core/`, `Diagnostics/`, `Dns/`, `Networking/`, `Platform/`, `Proxy/`, `Recovery/`, `Security/`, `Ui/`, `Updates/`); в корне `src/` осталось `0` `.cs`-файлов.
- `tests/native/SystemDnsChecks.ps1`: добавлены моки `Get-DnsClient`, `Get-DnsClientGlobalSetting`, `Get-DnsClientDohServerAddress` для предотвращения автозагрузки реального модуля `DnsClient` и перезаписи мок-функций при запуске через `-File` (193/193 PASS).
- Windows C#: выделены подпапки `src/Updates/` (`NativeUpdates.cs`, `UpdateInstaller.cs`, `UpdateUi.cs`), `src/Recovery/` (`RecoveryTool.cs`) и `src/Security/` (`ManagedAccess.cs`, `ProxyAccess.cs`); обновлены `nativeSources`, `uiOnly` и `Dagami.Net10.csproj`.
- `experimental/Dagami.Net10/`: исправлен glob `../../src/**/*.cs` (с исключением `obj/`/`bin/` и `Ui/ModernizationDialogs.cs` в CLI-варианте) и обновлены ссылки в `README.md`.
- Go (`internal/portable`, `internal/managed`, `cmd/dagami-cli`): исправлены P0 (паника `protectSecret` на пустой строке, unchecked `*net.TCPConn` в `CloseWrite`, `defer close(done/finished)`, глубокое копирование в `Snapshot()`, гонка `trafficMeter.saved`); внешние вызовы вынесены из `Controller.mu`; добавлены `WaitGroup`, отмена `Bridge.dial`, раздельные таймеры `http2Stream`, `controlSlots` и скользящий idle-таймаут в `Gateway`, `signal.NotifyContext` до dispatch в `dagami-cli`, проверка `stty` вне Windows.
- DNS и восстановление: согласовано хранилище Go Windows DNS с `%ProgramData%\DevProxy-SystemDns\state.json`; усилен запуск временных скриптов (`defer RemoveAll`, проверка SHA-256, `SystemRoot`, mutex, `Win32Exception(1223)`); исправлено crash-окно `PendingFamilyExpected` и `$KeepExternalChanges` для NRPT в `SystemDns.ps1`; добавлен предпросмотр восстановления (`RecoveryPreview`) в `SystemDns.ps1`, `SystemDnsManager.cs`, `RecoveryTool.cs`, `WindowsCli.cs` и `internal/portable`; расширен Unix DNS backup (`netip.ParseAddr` с IPv6 zone ID, `resolvectl revert`, `LookPath`, пропуск `pkexec`/`osascript` от root).
- Python и SQLite: исправлена гонка дубликата отчёта на последнем слоте квоты, разделены семафоры (`request_slots`/`image_slots`/`auth_slots`), добавлены `reports_meta` + триггеры + индекс `status`, исправлена очистка mixed-TTL в rate limiter и невытесняемость глобальных ключей, `hmac.compare_digest` переведён на UTF-8; в `pool_admin.py` запрещён коммит БД/settings при ошибке публикации `routes.json`, добавлена проверка `drift()` и дедупликация логов `expire()`; добавлены автономные фикстуры `deployment/managed/fixtures/`.
- Расширение браузера: добавлена валидация `config.js`, `validPort`, каноническое сравнение `stableEqual`, проверка владения в `disable()` и повторная проверка перед `apply()`, `chrome.alarms.get` для MV3 SW, сериализация задач и защита `offlineReason` от гонок; расширен `tests/browser_extension.mjs` до 11 групп тестов.
- Android и `mobile/mobile.go`: добавлена отмена активных операций (`Operation.Cancel`, `CancelActive`), увеличен бюджет `RedeemAccess` до 30 с, сохранена безопасная причина `Discover`, добавлены `ACCESS_NETWORK_STATE`, save/restore состояния, `NetworkCallback` и проверки `KeystoreSigner`.
- Добавлены: `.github/workflows/ci.yml`, `.editorconfig`, правила LF в `.gitattributes`, декларативный реестр `rules/catalog.json` с валидатором `internal/rules/` (паритет 228/228 с `dagami-proxy-domains.txt`), экспериментальное ядро `internal/core/`, экспериментальный проект `experimental/Dagami.Net10/` и рабочие документы (`AUDIT_REPORT.md`, `REFACTORING_PLAN.md`, `ARCHITECTURE.md`, `TECHNICAL_DEBT.md`, `TEST_MATRIX.md`, `MIGRATION_PLAN.md`, `ROADMAP.md`, `IMPLEMENTATION_STATUS.md`).

## 0.8.6 beta

- Режим «Все сервисы» может назначить группы доменов разным проверенным прокси или DNS через один локальный порт. Схема применяется только после проверки доступности, с откатом при ухудшении.

- Групповой подбор проверяет запущенные локальные HTTP/SOCKS5-прокси перед перебором DNS и показывает, был ли применён маршрут Windows.

- На главной Windows по умолчанию выбран режим «Все сервисы». Dagami ищет общий маршрут через системный прокси, проверяет доступ по каждому сервису и откатывает вариант, если он нарушает доступность.

- Windows запоминает проверенный маршрут отдельно для каждой сети, сервиса и области действия. Следующий подбор начинает с короткой перепроверки доступного сохранённого варианта.
- Если сеть меняется во время применения маршрута, Dagami отменяет операцию и восстанавливает прежние настройки.
- «Закрепить» отключает автоматическую смену и HTTPS-резерв до снятия флажка или выхода из Dagami. Диагностика отдельно показывает результат HTTPS и причину сбоя применения.

- Windows. В «Замере DNS» выбранный профиль можно применить для приложений одной кнопкой.
- Автоподбор различает прохождение HTTPS и успешное применение маршрута. При сбое применения пробует уже проверенные альтернативы, в том числе при автовосстановлении.
- Если включено автовосстановление, Dagami предпочитает недавние проверенные резервы после сбоя активного прокси. Смена одного параметра действует только в текущем поиске.
- Codex и ChatGPT проверяются отдельно, в том числе в режиме «Для всей Windows».
- Подготовлена выключенная по умолчанию статистика подбора Windows с дневными агрегатами на сервере.

## 0.8.5 beta

- Флажок «Для всей Windows» применяет автоподбор и автовосстановление к системному прокси для поддерживаемых ИИ-сервисов. При выборе Codex дополнительно проверяется HTTPS-доступ к ChatGPT.

- Windows показывает уведомление о новом релизе и открывает окно обновлений по нажатию.
- Некорректная запись в списке выпусков GitHub больше не блокирует проверку остальных релизов.
- Обновлятор учитывает соединения, открытые до и после смены маршрута.
- В разделе поддержки проекта появились CloudTips, канал и чат Telegram.

- После неудачного автоподбора главный экран показывает время до повтора. Поиск проверяет доступные локальные прокси и повторно проверяет ранее загруженные адреса, если публичный каталог временно недоступен.

- В Windows добавлен автоподбор «Без ограничений» с ручной отменой. Отдельные сетевые проверки имеют собственные тайм-ауты.
- Если маршрут использует прокси и DNS, автоподбор проверяет каждый компонент отдельно. Сбой комбинации не исключает её самостоятельные варианты.

- Исправлено падение Windows-клиента при одновременном закрытии прокси-туннеля и завершении передачи данных.
- Кнопка запуска на главной странице теперь помещается в строке статуса вместе с надписью.

- Главная страница показывает этап подбора, применение сети и готовность приложения отдельно от подтверждения ответа модели. Проверенный профиль Antigravity можно запустить с главной.
- Ручной подбор для открытой сессии Antigravity через Dagami применяет маршрут к новым соединениям. Если путь приложения не подтверждён, интерфейс предлагает запуск через Dagami. Сохранённый маршрут также используется при запуске agy.exe из интерфейса.
- Закрытие временного моста во время TCP-подключения больше не обращается к очищенной ссылке TcpClient.

- На главной странице Windows добавлено автоматическое восстановление. Dagami повторно проверяет активный маршрут и подбирает другой после подтверждённого сбоя. Новые подключения переключаются на проверенный маршрут на прежнем локальном порту.
- Отмена проверки шлюза закрывает сокеты, зарегистрированные мостом во время установления TCP/TLS.

- Windows ищет рабочий локальный прокси среди сохранённых адресов и портов известных клиентов и сравнивает найденные варианты по HTTPS с системным маршрутом.
- После автоподбора можно сменить прокси с сохранением DNS или DNS с сохранением прокси. Отклонённый адрес прокси исключается из автоматических проверок до перезапуска программы.

- В Windows, macOS и Linux можно сравнить рабочие профили с системным маршрутом по результатам контрольных HTTPS-запросов. CLI `compare` принимает до трёх сохранённых профилей.
- В переносимом клиенте выбранный профиль применяется к новым запускам. Открытые приложения сохраняют свой мост.
- Мост показывает объём отправленных и полученных данных платного профиля. В Windows отдельно учитывается HTTPS-резерв.

- Диагностика переносимого клиента показывает этап и время сбоя и учитывает итоговый HTTP-ответ.
- Отмена запроса прерывает установление туннеля при зависшем ответе прокси.

## 0.8.4 beta

- Явно выбранный внешний профиль получает приоритет над сохранённым маршрутом. Автоподбор не проверяет тот же прокси с другими настройками DNS. CLI сохраняет маршрут Antigravity отдельно от общего подключения.
- Добавлены профили Happ, Hiddify, sing-box и Xray / V2Ray. Обновлены подсказки v2rayN и Mihomo / Clash.
- После подтверждённого сбоя обязательной HTTPS-проверки автоподбор отменяет оставшиеся запросы того же маршрута.
- В Windows CLI добавлен `auto --local` для проверки системного маршрута, своего прокси и HTTPS-резерва без каталога DNS, публичного списка и прокси Dagami.
- Автоподбор и проверка сохранённого маршрута Antigravity теперь требуют HTTPS-ответа от `daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist`.
- Перед повторным запуском Antigravity Windows кратко проверяет сохранённый маршрут. Проверку можно отменить, а при сбое выбрать прежний маршрут или начать новый подбор.
- При региональном отказе Antigravity показывает причину в карточке. Повторный подбор запускается вручную.
- Добавлены README на упрощённом китайском и сценарий пилотной проверки Antigravity в Windows для версии 0.8.4 beta.

## 0.8.3 beta

- Исправлена кнопка «Отменить подбор». Она принимает нажатие во время поиска и применения маршрута. Если помощник DNS уже работает, остановка ждёт безопасного завершения операции.
- В Windows ZIP восстановлено имя консольного файла, которое проверяют старые версии программы при обновлении.

- В Windows добавлены профили внешнего VPN, HTTP- и SOCKS-прокси. В том числе доступны шаблоны для Shadowsocks и Hysteria 2 с редактируемым локальным адресом и проверкой порта.
- Каждый профиль внешнего клиента запоминает свой DoH / DoT или DNS маршрута. Для HTTPS к выбранным сервисам Dagami может разрешить имя по DoH / DoT и передать внешнему прокси адрес назначения.
- HTTPS-резерв можно включить для новых туннелей при повторных сетевых сбоях. Открытые туннели продолжают работать по своим соединениям.

- Обычный поиск в Windows длится до 60 секунд, расширенный — до 120. Лимит отдельной проверки освобождает время для резервов. Отмена прерывает сетевые запросы.
- Dagami сначала перепроверяет последний рабочий маршрут для выбранного сервиса. В «Подключении» можно настроить резервный HTTPS-прокси. Адрес, реквизиты и история сохраняются с защитой Windows.
- Публичные прокси требуют явного выбора. Обычный поиск проверяет до 32 адресов, расширенный — до 128. Каталоги загружаются параллельно.
- Автоподбор проверяет разные источники маршрутов в одном раунде. Если публичные прокси включены, он чередует небольшие группы публичных адресов с остальными проверками. Повторные адреса и псевдонимы DNS пропускаются в рамках одной попытки.
- Если помощник DNS ещё работает или его результат не подтверждён, автоподбор прекращает перебор и показывает состояние операции.
- При автоподборе Dagami проверяет выбор системного прокси Windows и запрос HTTPS через выбранный мост. Отчёт различает ошибки PAC, DNS, TCP, TLS и HTTP.
- «Подробности» автоподбора показывают итоговые счётчики, время по этапам и этап остановки при таймауте или отмене. Если лимит истёк во время проверки нового маршрута Windows, Dagami откатывает его изменения.
- Как только маршрут проходит HTTPS-проверку, автоподбор завершает медленные параллельные проверки и переходит к применению. При сбое Windows сначала использует уже проверенные запасные варианты.
- Автоподбор Antigravity сохраняет проверенный маршрут для запуска через Dagami. Antigravity получает отдельный локальный мост, поэтому ошибка системного PAC или занятый системный DNS больше не запускают перебор заново.

## 0.8.2

- Окна GTK и AppKit поставляются отдельными GUI-пакетами рядом с CLI. На macOS восстановлены список с прокруткой, подсказки путей и запуск CLI в Terminal по образцу 0.8.1 beta.
- В Windows кнопка разового запуска стоит первой, дополнительные строки появляются по необходимости. В CLI Linux и macOS приложения, профили и проверяемые сервисы выбираются по номеру.

- Архив исходников включает единый скрипт DNS для Windows GUI и Go. Ошибка упаковки сохраняет предыдущий ZIP.
- Windows сохраняет право на откат собственного PAC при смене порта и оставляет сторонний PAC в системе. Команда `dns status` показывает текущие DNS активных адаптеров вместе с журналом, а `doctor` учитывает выбранный транспорт и режим прокси.
- Linux и macOS читают изменяемый профиль после получения блокировки. Восстановление использует отдельный путь при повреждении настроек. Журнал DNS поддерживает возврат длинного списка серверов. Ограничение размера файла настроек проверяется до записи.

- Windows CLI показывает выбранный маршрут, настройки DNS, состояние Windows PAC и счётчики активного моста.
- Добавлены консольные пакеты Linux и macOS для AMD64 и ARM64. Сборочный тест запускает консольный EXE, пропускает трафик через тестовый прокси и проверяет результат дочернего приложения.

### Изменения Windows

- Лёгкий консольный `DagamiCli.exe` с меню по номерам и поддержкой PowerShell, cmd и скриптов. Поддерживает запуск CLI, диагностику, настройку прокси и DNS, автоматический подбор и локальный HTTP-мост.
- Консольная и графическая версии используют общий профиль. Ключ прокси можно ввести скрыто или передать через stdin.

- Автоматический подбор проверяет публичные прокси параллельно по всему списку и продолжает с оставшихся адресов при отказе применения в Windows.
- Подбор проверяет все доступные пары DNS с настроенным прокси и с ответившими публичными прокси. Длительный поиск можно отменить.

- В «Замере DNS» виден весь список с прокруткой. Строки обновляются после синхронизации каталога. В этом же разделе можно обновить каталог вручную.
- Опубликованные DoH и DoT отображаются сразу после обновления списка. Для замера используются профили с проверенными из текущей сети адресами.

- При первом запуске показываются условия использования «как есть» и информация о поддержке.
- Ключ запрашивается только для выбранных маршрутов Dagami. Старые пустые настройки используют системное подключение.
- Подбор проверяет DNS из синхронизируемого каталога, затем отдельный прокси и сочетание DNS с прокси. Windows получает выбранный DoH, DoT или указанный вручную DNS.
- Проверка прокси повторяет временные ошибки и использует путь локального моста, который обслуживает приложения. Необязательные сервисные адреса не блокируют основной маршрут.
- В подключении оставлены только поля выбранного источника, ключ скрыт для своего и публичного прокси.

- Активация прокси и проверка привязки используют резервный HTTPS-вход Dagami при сетевом сбое. После потери ответа активация проверяет статус устройства перед повтором запроса.

## 0.8.1 beta

- Windows загружает общий каталог Dagami с проверенными DoH и DoT. Провайдеры добавляются вручную на сервере, обновление IPv4 выполняется по расписанию. Клиент проверяет доступность из своей сети и сохраняет предыдущую копию при сбое загрузки.

- Windows показывает размер списка публичных прокси, прогресс проверки, число ответивших, подходящих и не ответивших адресов, а также номер подключённого прокси. Подробности включают статус каждого проверенного адреса. Повторный поиск переходит к следующей группе.
- Подбор сохраняет уже проверенные варианты для повторной попытки, если применение маршрута в Windows завершилось ошибкой.
- Исправлено восстановление режима приватных прокси по ключу при повторном запуске Dagami.

- После подтверждённого регионального отказа Antigravity Dagami проверяет уже настроенные альтернативные маршруты в фоне и предлагает найденный вариант в карточке приложения. Подготовка варианта сохраняет текущую сессию и системные настройки.
- Отчёт о сбое отдельно показывает подготовку Antigravity, наблюдаемый маршрут API и результат запроса модели.

## 0.8.0 beta

- Windows: автоматическая разблокировка применяет проверенный DNS для ИИ через службу Windows и системный PAC, повторно проверяет доступ через Windows и возвращает изменения при ошибке. Конфликтующая действующая настройка DNS сохраняется; подбор пробует другой маршрут.
- Windows, macOS и Linux: отдельный оплаченный серверный пул с тем же ключом устройства. Режим подписан отдельно и не переключается на собственные или бесплатные выходы при отказе платных.
- Из PR №7 адаптированы замер DNS и диагностика браузеров/порта 53. Замер использует общий каталог, исключает пустые/ошибочные ответы и частные IP, проверяет TLS и доступ к API. Неизвестные настройки браузера не считаются системным DNS. Скрипт принудительного завершения Dagami не включён.
- Панель оплаченных прокси: отдельная cookie, защита формы входа и понятное восстановление устаревшего сеанса вместо сообщения «Запрещено».
- Сервер: независимый резерв существующих привязок, проверки выходов Google/OpenAI и закрытая панель приватных прокси. Реквизиты остаются на серверах; поддержаны сроки действия, удаление, отключение и приоритет без обновления клиента.
- Публичный режим доступен без ключа; приватный пул — только после подтверждения ключа. Обычный серверный маршрут не использует приватные выходы неявно. В панели упрощены подписи и редактирование срока; даты вводятся по Екатеринбургу (UTC+5).
- Windows: при сбое разрешения имени шлюза клиент пробует текущий US-IP напрямую с проверкой сертификата. В журнале видны адрес попытки и этап ошибки TCP или TLS.

## 0.7.4 beta

- Windows: карточка Antigravity показывает фактический DNS для модельного API и отмечает переход на резерв. Подбор учитывает выбранного провайдера и распознаёт новый формат регионального отказа Google.
- Windows: встроенный список DNS обновляется по адресам известных имён провайдеров. Новые адреса проверяются запросом DNS с проверкой TLS, а при сбое сохраняется последний доступный список.
- Windows: на экране DNS появились отдельные действия для проверки выбранного источника, сохранения настроек приложения и включения DNS в Windows. Проверка показывает адреса, протокол, время ответа и IP из DNS-ответа.
- MagicDNS переведён на официальный DoH `https://api.magicinfo.art/rpc`. Старый выбор MagicDNS открывается с новым адресом, устаревшие IP удаляются из кеша этого провайдера.
- MagicDNS выбран по умолчанию в новых профилях Windows. Сохранённый выбор DNS учитывается при обновлении.

## 0.7.3 beta

- Windows: подбор маршрута Antigravity проверяет вход Google, обмен кода, потоковый API и aicode.googleapis.com. Проверки используют вымышленные данные. Добавлен резервный Dagami DoH.
- Windows: отчёт `diagnose login` показывает источник прокси и результат сетевой проверки API Antigravity.
- Windows: для Antigravity, запущенного через Dagami, карточка приложения показывает начало ответа модели или региональный отказ по свежим записям журнала. Подбор учитывает недавний результат на маршруте, а ссылка «Другой маршрут» проверяет резервные варианты без публичных прокси.
- Windows: после регионального отказа Antigravity подбор отклоняет DNS-профили, использующие тот же адрес ретранслятора. В журнале видны этапы подбора, результат сети и отдельный результат модели.

## 0.7.2 beta

- Windows: исправлена ошибка SSL/TLS при вводе ключа и проверке привязки.
- Windows: API привязки может использовать резервный вход при сбое до отправки запроса. Запрос выдачи доступа не повторяется после неоднозначного тайм-аута.

## 0.7.1 beta

- Windows: «Применить» сохраняет источник и реквизиты, «Включить прокси Windows» запускает собственный, публичный или Dagami-прокси.
- Gemini Desktop: патч обрабатывает ярлыки основного EXE и лаунчера в одной установке. Откат возвращает исходные ярлыки.
- Android: добавлен прототип экрана маршрута, привязка ключа через Android Keystore и диагностика общего Go-транспорта.
- Свои прокси: добавлены TCP-режимы SOCKS4/4a и SOCKS5 поверх TLS. Go-клиент требует SOCKS5-аутентификацию при заданных реквизитах, ограничивает дренирование после закрытия туннеля и принимает весь диапазон статусов 2xx для HTTP/1.1 CONNECT.
- Шлюз по ключам: опциональный HTTP/2 CONNECT для Go-клиента и диагностики Android с тем же отзывом устройств и учётом трафика.
- Windows: ожидание входящих данных в TCP-обёртке Smart DNS больше не блокирует отправку запроса в том же соединении.

- Linux и macOS: отдельные ярлыки запуска IDE, независимое восстановление и работа прямого режима без моста.
- Linux и macOS: защита очереди окна при закрытии, прокрутка и перенос действий, скрытый ввод ключа и реквизитов. DNS-откат сохраняет журнал при конфликте.

- Удалена активация самого приложения: ключ нужен только для прокси Dagami. Свой/публичный прокси, интерфейс, CLI и восстановление доступны без ключа.
- Windows: кнопка «Восстановить интернет», независимый помощник восстановления и удаление с предварительным откатом. При ошибке отката файлы не удаляются.
- Windows: запись переменных прокси требует сохранённой копии; ошибка записи откатывает изменения и сохраняет журнал.
- Windows: сетевые диагностические записи вынесены в ограниченную фоновую очередь, чтобы медленный диск или UI не задерживали CONNECT и освобождение слотов. Журналы восстановления остаются синхронными.
- Windows: завершённый со стороны сервера TLS-туннель освобождает слот после ограниченного времени дренирования; активные стримы не ограничены этим таймером.
- Обычный выход больше не убивает запущенные IDE. Закрытие моста всё ещё требует перезапуска таких приложений для прямого маршрута.
- Исключён RU из резервов прокси, повторяется TCP+TLS до передачи данных. Контрольный API отделён от маршрута прокси.
- Расширение 0.3 проверяет маршрут и отключает свои настройки при потере соединения, сохраняя объяснение пользователю. Ключ не нужен для своего выбранного маршрута.
- Подготовлен интерфейс неэкспортируемой подписи устройства для Android Keystore; APK пока отсутствует.

## 0.7.0 beta

- Linux: приложения, запущенные из интерфейса Dagami, больше не приостанавливаются из-за управления заданиями терминала.

- Windows: «Автоматическая разблокировка ИИ» доступна на главном экране. Dagami включает подходящие настройки, запускает локальный мост и сохраняет маршрут после повторной проверки. Результат отображается рядом с кнопкой.

- Windows: мастер открывает страницу расширений Chrome, Edge или Brave и копирует путь к папке. В расширении один переключатель, виден статус локального моста, а при его недоступности браузер может подключаться напрямую.

- Windows: обычный DoH переиспользует проверенные TLS-соединения и закрывает простаивающие соединения. После сетевой ошибки транспорт открывает новое соединение в пределах исходного таймаута.

- Windows: обновлены адреса встроенного DoH и запасной адрес шлюза ключей. Старый адрес DoH заменяется при чтении сохранённых настроек.

- Windows: команды `doctor APP_ID` и `doctor --apps` доступны без активации и выводят локальный отчёт в JSON.

- Windows: карточка приложения отдельно показывает состояние процесса, результат проверки тестового адреса и подтверждённый пользователем ответ модели.

- Windows: в карточке приложения доступны «Пропатчить», «Запустить через Dagami» и «Отменить патч». «Проверить и восстановить» появляется при проблеме с запуском или подготовкой клиента. Если для запуска нужна активация, приложение предложит ввести ключ.

- Windows: исправлена отрисовка кнопки «Настройки» и шапки списка приложений. Результат настройки подключения можно прокручивать и копировать.

- Windows: явный выбор своего прокси, Dagami по ключу или публичного прокси. Выбор публичного адреса сохраняет настройки своего прокси.

- Windows: адрес сценария PAC для выборочного прокси по ключу доступен на вкладке подключения.

- Исправлена подготовка локальной службы DNS: актуализированы DoH и резервный адрес, выбранный DNS сохраняется при установке службы.

- Добавлен проверяемый преобразователь TCP-пакетов IPv4/IPv6 для ClientHello; захват и отправка пакетов пока не подключены.

- Windows: поддержан SOCKS5-прокси с авторизацией через локальный мост; имя назначения передаётся прокси.

## Managed access

- Update the gateway IP used when system DNS cannot resolve its hostname.
- Use the verified gateway's time for Windows device signatures and retry
  once after a clock-related 401 without changing the system clock.
- Allow users to rotate their access key and invalidate the old code without
  removing paired devices or resetting their limit.
- Add private, aggregate key and traffic statistics for the Telegram bot owner.
- Keep one revocable Telegram access key per account for up to three devices.
  Repeated requests and gateway restarts preserve the key and paired devices.
- Allow bounded clock drift during key redemption and clarify activation errors.

## Smart DNS

- Launch manually added Chromium browsers through the selected Windows proxy
  route in a separate profile. Use the Dagami key route for Gemini and ChatGPT
  when the direct Smart DNS connection stalls during TLS.
- Route the Microsoft 365 Copilot chat endpoints through Dagami in the
  Windows Smart DNS preset.

## Documentation after 0.5.0 beta

- Add the shared Dagami community, support and donation header to README,
  release notes and user guides, plus GitHub funding metadata.
- Add a short Russian quick start, a platform-specific user guide with
  troubleshooting and a fork maintainer guide covering build, configuration,
  infrastructure, tests, licensing and release packaging.
- Link the guides from README. Include user instructions in binary packages
  and all three guides in the desktop source archive.

## Source maintenance after 0.5.0 beta

- Remove the retired Python/Tk desktop client, its packaging/install scripts
  and tests, unused artwork and the source-only TUN experiment.
- Move current desktop artwork into assets and use the Go builder and index
  audit as the maintained build and source-policy entry points.
- Consolidate current installation and application guidance. Remove empty
  agent templates and obsolete native UI/session fixtures.
- Remove the unused bulk checkbox action and old HTTP-header helper. The
  transport regression fixture now exercises the production HttpWire path.
- Collapse 5,240 redundant blank lines in the Windows core while preserving
  code tokens, string literals and comments.

## 0.5.0 beta

- Merge the published 0.4.1 beta security baseline before release. Preserve
  failed-config refusal, Windows loopback ownership, live relay capacity,
  framed HTTP transactions, Gemini proxy-only sessions and verified updater
  restart without elevation.
- Keep a separate, protected custom proxy address in the Windows connection
  page. Use explicit route selection and preserve unsaved edits across tabs.
- Restore Windows application icons with loading on the app discovery worker.
- Build updater-compatible Windows ZIPs, publishable SHA-256 manifests and
  versioned Windows and portable clients.

- Activate the app and shared Dagami route with one Telegram access key.
  Discover the gateway over HTTPS and preserve hostname verification when
  dialing the bootstrap IP after a DNS failure.

- Prepare the managed gateway for a parallel deployment with the legacy entry.
  Preserve existing bot administration and WARP while replacing proxy details
  with device approval.

- Show pairing progress and gateway errors where the Telegram actions are used.
  Move service probes to Diagnostics and keep one shared application route.
- Keep the pairing actions visible after opening Telegram in the portable client.
- Batch connection layout changes and keep application list labels consistent
  when switching tabs and selecting rows.

- Default to the device-bound Dagami proxy for a new installation and remove
  the legacy Basic authentication path from the managed server adapter.
- Show the Windows window before discovering applications. Move shortcut and
  startup checks off the UI thread and simplify the connection screen.

- Fix a WinForms crash when dismissing the appearance menu with an outside click.

## Native appearance and managed Dagami access

- Add system, light and dark appearance modes to the WinForms client.
- Pair an installation in Telegram and sign each managed proxy connection
  with the device key. Add a Go gateway and adapters for the existing bot
  and policy controller. See [MANAGED_ACCESS.md](MANAGED_ACCESS.md).

## Native desktop windows and smaller builds

- Make WinForms the primary Windows package. Use Win32, AppKit and GTK 3
  controls for the portable client and remove the HTTP interface server.
- Stream binary inspection through a 128 KiB buffer with Go's byte matcher.
- Deliver WinForms journal updates on demand and refresh session status only
  when a managed app is running and the window is visible.

## App routing and smaller desktop package

- Add separate launch presets for Gemini Desktop, Codex Desktop, Claude Desktop
  and Claude Code, with per-service connectivity checks.
- Build a routing-only package without system DNS changes or binary inspection.
- Open the Windows UI through ShellExecute and support verified Authenticode
  signing before packaging.

See [APP_ROUTING.md](APP_ROUTING.md) for routing and release instructions.

## Go/Rust portable client and flat Windows UI — 2026-11-07

- Add a compiled portable client with profiles, local proxy sessions, route
  checks, manual DNS, and a read-only Rust backend inspector.
- Use a Go build and packaging path without Python for desktop packages.
- Put DNS setup and NRPT reset on the main DNS page, and give Journal and
  Diagnostics their own sections. Keep patch and restore actions in one menu.

See [NATIVE_NEXT.md](NATIVE_NEXT.md) for scope and remaining migration gaps.


## macOS-style Windows UI — 2026-11-03

- Bring the Mac fork visual style to Windows: a light sidebar, colored vector
  marks, blue route card, rounded panels and soft controls.
- Show app icons in roomier rows, keep native list keyboard access, and give
  the launch action clear priority over patch tools.
- Add styled settings tabs and visible page descriptions. Keep Windows
  network controls and the existing three-page navigation.


## External TUN experiment — 2026-11-03

- Add a source-only external TUN helper with a loopback SOCKS5 check,
  child-only env cleanup, conflict checks and a no-write launch plan.
- Document fork ideas, DLL hooks, endpoint patch limits and Codex routing.

## 0.4.0 beta — 2026-10-31

- Use a shared GUI/CLI binary restore path; report partial rollback explicitly
  and distinguish restored ownership records from active patches.
- Stop conflicting processes only by verified executable paths; wait for exit
  before patch/launch. Remove leaking basename-only process enumeration.
- Make unknown applications launcher/environment-only, honor actual console PE
  type, explain capabilities on add, avoid duplicate EXE entries and reject
  removing active/patched custom entries. Check custom-list save failures.
- Bound bridge work to 128 concurrent connections, return 503 under saturation,
  serialize expensive binary status checks, remove repeated verification from
  the 300 ms status refresh, and use skip-based binary signature search.
- Document per-application settings, CLI wrapper limits, Google-only scoped DNS,
  remote/daemon boundaries and the manual-add workflow in APPLICATIONS.md.
- Resolve Node entrypoints only from recognized invocation lines, skipping
  quoted paths in echo/comments; retain native CLI argument/stdin handling.

- Offer to force-close the listed active Dagami sessions before switching
  proxy/DNS or saving a changed connection. Wait for managed processes to exit;
  cancellation or stop failure leaves connection settings unchanged.

- Keep proxy failures explicit instead of silently connecting directly when Smart
  DNS is also enabled. Local backend/OAuth loopback routing remains available.
- Fix the OAuth route/resolver allowlist mismatch for `accounts.google.com`;
  direct connections use the Windows route without a second Smart DNS lookup.
- Preserve disabled proxy settings on save, honor the proxy flag in diagnostic
  and CLI patch routes, and retain DNS nodes in cooldown as final reserves.
- Preserve configured DNS provider order for AI dependencies. Clarify that an
  unauthenticated userinfo check does not verify Gemini model responses/region.
- Distinguish server-side model/region refusals from local routing failures;
  login success and fixture checks do not prove availability of every model.


- Prioritize active Dagami (`89.22.224.205`) and MagicDNS (`2.56.175.196`) DoH
  seeds, verify candidate nodes in parallel and prune unreachable fallback seeds
  when official `.mobileconfig` downloads fail.
- Require a two-target HTTPS preflight quorum in `SystemDns.ps1`, remove the
  broad `microsoft.com` wildcard from NRPT rules and add the ten Antigravity /
  Google Cloud Companion domains to NRPT and Unix split-DNS presets.
- Support `direct` and Smart DNS-only routes in `NativeCliApps.Run`,
  `diagnose login` and `patch`; support EDNS0 UDP payloads up to 1232 bytes and
  cache `dns-custom.json` by timestamp in `LocalDnsAgent`.
- Improve `ActivationForm` text contrast, add `<dpiAware>true</dpiAware>` to the
  Windows manifest, rotate `devproxy.log` at 2 MB and prune stale staged updates
  and DNS job history.
- Prepare the eight verified regional protobuf metadata signatures in supported
  combined CLI/IDE backends as well as the CLI gate; detect incomplete older
  CLI preparation instead of reporting the IDE ready.
- Normalize legacy UTF-8 BOM settings even when their JSON text is unchanged.

- Refuse Low-integrity startup before opening the bridge or launching children;
  explain how to use a normal user copy and add `--permissions-info` diagnostics.

- Restore the selected Smart DNS route for Cloud Code. A configured upstream no
  longer overrides it for the two core Antigravity API hosts.
- Check TLS/userinfo through the actual Dagami bridge, including direct Windows/VPN
  mode. A failed diagnostic no longer replaces or blocks the launch action.
- Launch using saved connection settings without rewriting the configuration.
- Keep Dagami → MagicDNS as the default chain. Other providers require explicit
  selection; DNS attempt budgets leave time for reserve nodes.
- Disable experimental TLS splitting and update blocking when loading older,
  unversioned settings. Explicit choices saved with the new policy are retained.
- Save settings atomically without changing ACLs/attributes or truncating the
  destination after a replacement failure. Report save failures, keep the active
  connection unchanged and avoid writing a second configuration that is not loaded.
- Restore only managed proxy fields; preserve unrelated update/extension settings.
- Do not adopt managed local proxy settings as an upstream during discovery.
- After a failed optional client preparation, verify rollback and allow ordinary
  proxy launch. A failed rollback still stops launch.
- Remove recursive elevation/deletion fallback for legacy startup tasks.
- CLI connection setup supports `direct` and reports failed persistence.
- Preserve prior fixes for late DNS probe completion, metadata requests, normal
  Windows privileges, optional shortcuts and GUI lifetime after a proxy crash.

## 0.3.6 alpha — 2026-10-28

- Show whether the selected Antigravity backend is actually prepared and make
  ordinary-launch setup the primary action until a shortcut or CLI shim exists.
  Report setup results explicitly and explain automatic background startup.
- Simplify Windows navigation to Applications, DNS and Settings; put diagnostics,
  journal, launch preferences and system DNS controls in the settings pages.
- Add encrypted DNS for managed application routes and an optional Windows
  loopback DNS service. Refresh verified addresses from official Dagami and
  MagicDNS profiles, retain the last working list and use Dagami before MagicDNS.
  The whole-network option requires selected adapters and verified IPv4/IPv6.
- Recognize the local eligibility gate in compatible x64 Antigravity CLI builds,
  preserve the original file with hash-checked rollback and reject unknown shapes.
  Server-side account, region and subscription decisions are not changed.
- Add CLI doctor, error classification, a read-only patch preview and DNS commands.
- Detect the IDE-downloaded backend at `%USERPROFILE%/.gemini/bin/agy.exe` in
  native IDE preparation/CLI discovery and the portable CLI adapter. Keep fixture
  profile roots separate from installed user backends during regression checks.

- Managed Smart DNS uses verified DNS-over-HTTPS nodes; custom resolvers stay
  separate and retry over TCP when UDP fails.
- Validate DNS question/answer ownership and CNAME chains; respect short/zero TTL.
- System DNS/NRPT can store several verified addresses. Unavailable nodes are
  excluded before any changes; old single-server backups remain restorable.
- Replace the obsolete system DNS default with `45.147.31.32`.
- TLS diagnostics identify the host, connection layer and certificate policy/chain
  error codes while retaining validation and omitting certificate identities.
- Login diagnostics expose upstream CONNECT failures such as HTTP 407 instead
  of reporting only the bridge's HTTP 502.
- Add loopback DNS/TLS regression suites and reject native test runs without a
  PASS report, including silent execution failures.

## 0.3.0 alpha — 2026-10-28

- Fixed Codex Desktop detection for Microsoft Store/MSIX installations whose main
  executable is `app/ChatGPT.exe`: query current-user package registration and
  validate package identity/manifest, independent of a running process.
- Added detection of `Antigravity IDE.exe` alongside Manager, separate IDE settings,
  the `extensions/agy/bin` layout and the shared per-user `agy/bin/agy.exe` backend.
- Kept local RPC/CONNECT traffic on loopback in the native and Python bridges;
  preserved CSRF/auth, request bodies and streaming trailers without proxy credentials.
- Rejected a proxy bridge used as `antigravity.serverUrl`; stopped old active
  bridge connections on shutdown and kept partial preparation warnings visible.
- Removed the shortcut toggle, duplicate journal bug-report button and duplicate
  Antigravity action menu. Preparation/rollback now use the application actions.
- Added confirmation before resetting managed settings or restoring a backend.
- Added IDE 2.6 regression fixtures and repaired the static UI-preview check.
- Followed up on previous-version user logs: CONNECT/authentication checks replace
  TCP-only checks, bridge startup falls back to a Windows-assigned port, synthetic
  OAuth diagnostics compare routes, and UI/updater errors retain sanitized reasons.

## 0.2.0 alpha — 2026-10-22

- Native C# sources, manifest and DNS resource moved into `src/`.
- Build/install scripts moved into `tools/`; packaging, tests and guides updated.
- Added project agent guidance and empty hook/MCP configuration templates.
- Added a global bug-report button and journal export with a Save File dialog.
- Admin website/API removed from public access; administration requires an SSH
  tunnel to a loopback-only interface. Public report submission remains available.

- Repaired shortcut discovery/recovery and partial-failure rollback.
- Expanded application policies and compatible Antigravity/agy preparation.
- Preserved interactive CLI console/input through a console-subsystem launcher.
- Added report submission with sanitized logs, optional image and protected queue.
- Added the report service, private authenticated viewer and status management.
- Preserved source cleanup and kept license issuance/private data outside Git.

See `RELEASE_NOTES.md` for installation details and remaining alpha limitations.
