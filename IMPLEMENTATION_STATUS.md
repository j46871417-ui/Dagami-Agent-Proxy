# Статус реализации модернизации — Dagami Agent Proxy

- Ветка: `refactor/modernization` (от `release/0.8.6` / `d05662d89becc283fadddd666e931cbf8ce165c8`)
- Последнее обновление: 2026-12-20

## Прогресс по этапам

| Этап | Название | Статус | Примечание |
|---|---|---|---|
| 1 | Аудит актуальной версии и baseline | DONE | Все 5 аудитов выполнены, базовые Go + 6 Windows native checks PASS |
| 2 | Автоматические тесты, CI, `.editorconfig`, фикстуры | DONE | `.github/workflows/ci.yml`, `.editorconfig`, `.gitattributes` (LF), `deployment/managed/fixtures/` (2/2 OK) |
| 3 | Python-сервисы и SQLite (`bug_reports/service/`, `pool_admin.py`, `refresh.py`) | DONE | `server.py` разбит на 6 модулей; 17 OK / 2 skipped (без `DAGAMI_RUN_SQLITE_BENCH=1`) и 18 OK / 1 skipped с бенчмарком SQLite 100/1000/5000 (Pillow доступен) |
| 4 | Расширение браузера и тесты | DONE | `node --check` + 11/11 групп `browser_extension.mjs` PASS |
| 5 | Go-клиент и `internal/managed` (P0/P1, конкурентность) | DONE | `go vet`, `go test ./...`, `routing_only` + кросс-сборка 4 архитектур (`CGO_ENABLED=0`) PASS |
| 6 | DNS и восстановление (`SystemDns.ps1`, `SystemDnsManager.cs`, `dns*.go`, `recovery.go`) | DONE | `SystemDnsChecks.ps1 -File` (93 домена, моки `Get-DnsClient*` без автозагрузки `DnsClient`) — 193/193 PASS |
| 7 | Рефакторинг Windows C# (полная 13-каталожная структура `src/`) | DONE | Все 67 `.cs`-файлов разнесены по 13 подпапкам (в корне `src/` **0** `.cs`-файлов); `ConfigManager.ParseJsonConfig` переведён на `JavaScriptSerializer`; добавлено логирование значимых `catch`; отформатированы `UpdateInstaller.cs` и `RecoveryTool.cs` |
| 8 | Единый декларативный реестр правил (`rules/catalog.json`) | DONE | `internal/rules` 7/7 PASS (паритет 228/228 с PAC, бенчмарки, Ed25519-подпись/откат в `signed.go`, HTTPS/loopback-доставка в `updater.go`) |
| 9 | Центр диагностики, мониторинг, DNS-превью, профили и простой режим | DONE | Подключены `ModernizationDialogs.cs` (`DiagnosticCenterDialog`, `MonitoringDialog`, `RecoveryPreviewDialog`, `ProfilesDialog`, `SimpleModeDialog` с сохранением `ui-mode.txt`); `LocalUiChecks` 1254/1254 PASS, `ModernizationChecks` 53/53 PASS |
| 10 | Android и `mobile/mobile.go` | DONE | Коммит `3775103`; `mobile` PASS (сборка APK/AAR не проверялась — нет Android SDK) |
| 11 | Единое ядро (`internal/core/`) и `.NET 10` проект | DONE (ограничено SDK) | `internal/core` расширен (`profiles.go` с QR-паритетом, `sessions.go` с `CancelAll`), подключён opt-in `dagami-cli core status|rules|qr` и `DAGAMI_EXPERIMENTAL_CORE=1`; `Dagami.Net10.csproj` исправлен на `../../src/**/*.cs` (сборка требует .NET 10 SDK) |
| 12 | Комплексная проверка, бенчмарки, `CHANGELOG.md`, обновление `bin/` | DONE | Все доступные сборки, кросс-сборка 4 архитектур и 7 Windows native suites PASS; в `bin/` обновлены все незаблокированные файлы |

## Измеренные результаты производительности (Windows, AMD Ryzen 5 PRO 3500U)

### Go Benchmarks (`go test -run=NONE -bench=. -benchmem`)
- `BenchmarkParseConfig-8`: `18 155 ns/op` (`1 336 B/op`, `14 allocs/op`)
- `BenchmarkStatsBufferAdd-8`: `54.34 ns/op` (`0 B/op`, `0 allocs/op`)
- `BenchmarkStatsBufferSummary-8`: `70 601 ns/op` (`26 680 B/op`, `4 allocs/op`)
- `BenchmarkCatalogParseAndValidate-8`: `5 512 381 ns/op` (`417 559 B/op`, `3 185 allocs/op`)
- `BenchmarkCatalogExportPAC-8`: `231 613 ns/op` (`31 163 B/op`, `188 allocs/op`)

### SQLite `bug_reports/service` (`DAGAMI_RUN_SQLITE_BENCH=1`, с `reports_meta` + триггерами)
- `n=100` (batch=100): mean=`33.204 ms`, p95=`37.791 ms`, max=`78.391 ms`
- `n=1000` (batch=900): mean=`34.823 ms`, p95=`49.633 ms`, max=`135.114 ms`
- `n=5000` (batch=4000): mean=`34.082 ms`, p95=`44.888 ms`, max=`563.123 ms`

## Оставшиеся ограничения и непроверенные компоненты

- `bin/DagamiAgentProxy.exe`: был заблокирован запущенным процессом (PID `1448`) при копировании; актуальный бинарник сохранён внутри `bin/Dagami-Agent-Proxy-v0.8.6-beta-windows.zip`.
- `bug_reports/service/test_server.py`: `test_native_client_end_to_end` skipped (не передан путь к нативному exe-интеграции).
- `go test -race ./...`: НЕ запускался локально (нет `gcc`); включён в `.github/workflows/ci.yml` для Linux/macOS.
- `android/`: сборка Gradle и `libs/dagami-mobile.aar` НЕ выполнялись (нет Android SDK/Gradle/`gomobile`).
- `experimental/Dagami.Net10/`: сборка и бенчмарки .NET 10 LTS НЕ выполнялись (установлен только .NET 8 runtime, SDK отсутствует).
- `internal/rules/updater.go`: ожидает боевого Ed25519 публичного ключа и URL публикации.
- Оставшееся форматирование `src/`: `UpdateInstaller.cs` и `RecoveryTool.cs` уже переформатированы; оставшиеся длинные строки (>300 символов) перечислены в `TECHNICAL_DEBT.md`.
