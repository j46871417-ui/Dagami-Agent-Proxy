# Статус реализации модернизации — Dagami Agent Proxy

- Ветка: `refactor/modernization` (от `release/0.8.6` / `d05662d89becc283fadddd666e931cbf8ce165c8`)
- Последнее обновление: 2026-12-20

## Прогресс по этапам

| Этап | Название | Статус | Примечание |
|---|---|---|---|
| 1 | Аудит актуальной версии и baseline | DONE | Все 5 аудитов выполнены, базовые Go + 6 Windows native checks PASS |
| 2 | Автоматические тесты, CI, `.editorconfig`, фикстуры | DONE | `.github/workflows/ci.yml`, `.editorconfig`, `.gitattributes` (LF), `deployment/managed/fixtures/` (2/2 OK) |
| 3 | Python-сервисы и SQLite (`bug_reports/service/`, `pool_admin.py`, `refresh.py`) | DONE | `server.py` разбит на `sanitize.py`, `auth.py`, `ratelimit.py`, `images.py`, `storage.py`, `http_api.py`; 18 OK / 1 skipped (`test_server.py` с Pillow пройден) + бенчмарк SQLite 100/1000/5000 |
| 4 | Расширение браузера и тесты | DONE | Коммит `7f05860`; `node --check` + 11/11 групп `browser_extension.mjs` PASS |
| 5 | Go-клиент и `internal/managed` (P0/P1, конкурентность) | DONE | Коммит `14ad7f0`; `go vet`, `go test ./...`, `routing_only` PASS |
| 6 | DNS и восстановление (`SystemDns.ps1`, `SystemDnsManager.cs`, `dns*.go`, `recovery.go`) | DONE | Коммит `2fb7a1e`; `SystemDnsChecks.ps1` обновлён на `93` домена и защищён от автозагрузки `DnsClient` (193/193 PASS через `-File`) |
| 7 | Рефакторинг Windows C# (полная структура `src/` на 13 подпапок) | DONE | Все 67 `.cs`-файлов разнесены по `Applications/`, `Cli/`, `Configuration/`, `Core/`, `Diagnostics/`, `Dns/`, `Networking/`, `Platform/`, `Proxy/`, `Recovery/`, `Security/`, `Ui/`, `Updates/`; в корне `src/` **0** `.cs`-файлов |
| 8 | Единый декларативный реестр правил (`rules/catalog.json`) | DONE | `internal/rules` PASS (паритет 228/228 с PAC, бенчмарки, проверка подписи Ed25519/SHA-256 и откат в `signed.go`) |
| 9 | Центр диагностики, мониторинг, DNS-превью и профили | DONE | Подключены `ModernizationDialogs.cs`; исправлены дельты/латентность/график/персистентность мониторинга, выбор сервиса и добровольный переход в поддержку в диагностике, CRUD/цвет/избранное/QR-ссылка в профилях, строгий белый список схем в `ProfileTransfer.cs`, типизированный `JavaScriptSerializer` в `ConfigManager.ParseJsonConfig`; `ModernizationChecks` 47/47 PASS |
| 10 | Android и `mobile/mobile.go` | DONE | Коммит `3775103`; `mobile` PASS (сборка APK/AAR не проверялась — нет Android SDK) |
| 11 | Экспериментальное единое ядро (`internal/core/`) и `.NET 10` проект | DONE (ограничено SDK) | `internal/core` PASS + бенчмарки; добавлен opt-in режим `dagami-cli core status|rules` и `DAGAMI_EXPERIMENTAL_CORE=1`; исправлен glob `../../src/**/*.cs` в `Dagami.Net10.csproj` (сборка требует .NET 10 SDK) |
| 12 | Комплексная проверка, бенчмарки, `CHANGELOG.md`, обновление `bin/` | DONE | Все доступные сборки и 7 Windows native suites PASS; артефакты `bin/` пересобраны |

## Измеренные результаты производительности (Windows, AMD Ryzen 5 PRO 3500U)

### Go Benchmarks (`go test -run=NONE -bench=. -benchmem`)
- `BenchmarkParseConfig-8`: `23 527 ns/op` (`1 336 B/op`, `14 allocs/op`)
- `BenchmarkStatsBufferAdd-8`: `54.33 ns/op` (`0 B/op`, `0 allocs/op`)
- `BenchmarkStatsBufferSummary-8`: `90 367 ns/op` (`26 680 B/op`, `4 allocs/op`)
- `BenchmarkCatalogParseAndValidate-8`: `6 227 464 ns/op` (`417 984 B/op`, `3 185 allocs/op`)
- `BenchmarkCatalogExportPAC-8`: `236 314 ns/op` (`31 162 B/op`, `188 allocs/op`)

### SQLite `bug_reports/service` (`DAGAMI_RUN_SQLITE_BENCH=1`, с `reports_meta` + триггерами)
- `n=100` (batch=100): mean=`33.204 ms`, p95=`37.791 ms`, max=`78.391 ms`
- `n=1000` (batch=900): mean=`34.823 ms`, p95=`49.633 ms`, max=`135.114 ms`
- `n=5000` (batch=4000): mean=`34.082 ms`, p95=`44.888 ms`, max=`563.123 ms`

## Оставшиеся ограничения и непроверенные компоненты

- `bug_reports/service/test_server.py`: `test_native_client_end_to_end` skipped (не передан путь к нативному exe-интеграции).
- `go test -race ./...`: НЕ запускался локально (нет `gcc`); включён в `.github/workflows/ci.yml` для Linux/macOS.
- `tests/native/SystemDnsChecks.ps1`: 193/193 PASS при прямом запуске через `-File` (добавлены моки `Get-DnsClient`, `Get-DnsClientGlobalSetting`, `Get-DnsClientDohServerAddress`).
- `android/`: сборка Gradle и `libs/dagami-mobile.aar` НЕ выполнялись (нет Android SDK/Gradle/`gomobile`).
- `experimental/Dagami.Net10/`: сборка и бенчмарки .NET 10 LTS НЕ выполнялись (установлен только .NET 8 runtime, SDK отсутствует).
- `rules/catalog.json` и `internal/core/`: Ed25519-подпись/откат (`internal/rules/signed.go`) и opt-in режим `dagami-cli core status|rules` (`DAGAMI_EXPERIMENTAL_CORE=1`) готовы; перевод основных маршрутов клиентов остаётся отдельным этапом.
- Оставшийся техдолг C# (`TECHNICAL_DEBT.md`): 14 `async void` (UI-обработчики с `try/catch`), ~132 однострочных пустых `catch` (в основном cleanup), 158 строк >300 символов, двухуровневый UI (Простой / Расширенный режимы).
