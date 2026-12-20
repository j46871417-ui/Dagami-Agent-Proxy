# Матрица тестирования — Dagami Agent Proxy

## Уровни проверок

### 1. Быстрые проверки каждого коммита (`push` / `pull_request`)
- **Гигиена и секреты:** `go run ./cmd/dagami-build audit`
- **Go:** `gofmt`, `go vet ./...`, `go test ./...`, `go test -tags routing_only ./...`, `go test -race ./...` (Linux/macOS)
- **Python:** `py_compile`, `unittest` для `deployment/dns-catalogue`, `deployment/reserve`, `deployment/managed`, `bug_reports/service`
- **JavaScript:** `node --check`, `node tests/browser_extension.mjs`

### 2. Расширенные интеграционные проверки (Windows + локальные стенды)
- `go run ./cmd/dagami-build -test -source -windows-native -native-checks -cli-checks`
- `SecurityReviewChecks` (168 проверок лимитов туннелей, auth, framing, lifecycle)
- `LocalUiChecks` (1254 проверки UI, страниц, размеров)
- `ConnectionRecoveryChecks` (104 проверки миграции, сохранения конфига, ownership)
- `SystemDnsUiChecks` (64 проверки валидации DNS и UI без изменения реального DNS)
- `AntigravityPatchChecks` (67 проверок патчинга и отката)
- `ManagedAccessChecks` + `TestWindowsProofInteroperability`
- `ModernizationChecks` (53 проверки: дельты/временные ряды/персистентность мониторинга, санитизация и QR-перенос профилей, диагностика и редакция секретов, `ConfigManager.ParseJsonConfig`, `UiModePreference`)
- `checkConsole` (подсистема console, коды возврата, меню)
- Тесты гонок дубликатов SQLite и производительности (100 / 1000 / 5000 отчётов)

### 3. Полная релизная сборка (ручной запуск `portable.yml`)
- Матрица: `ubuntu-22.04`, `ubuntu-24.04-arm`, `macos-15-intel`, `macos-15`, `windows-2022`
- `go run ./cmd/dagami-build -release -test -source` (и `-windows-native -native-checks -cli-checks` на Windows)

## Статус покрытия на локальной машине (Windows)

| Компонент | Команда / Набор | Инструмент доступен | Статус |
|---|---|---|---|
| Go unit & vet | `go vet ./...`, `go test ./...`, `-tags routing_only` | Да (portable Go) | PASS |
| Go benchmarks | `go test -run=NONE -bench=. -benchmem ./internal/core ./internal/rules` | Да (portable Go) | PASS |
| Go `-race` | `go test -race ./...` | Нет (нет C-компилятора gcc) | Только CI (Linux/macOS) |
| Windows GUI/CLI build | `dagami-build -windows-native -native-checks -cli-checks` | Да (`csc.exe` .NET Framework 4.x) | PASS (7 нативных наборов) |
| Python `dns-catalogue` | `unittest discover -s deployment/dns-catalogue` | Да (Python 3.14.7) | PASS (4/4) |
| Python `reserve` | `unittest discover -s deployment/reserve` | Да (Python 3.14.7) | PASS (8/8) |
| Python `managed` | `unittest discover -s deployment/managed` | Да (фикстуры в репо + MinGit) | PASS (2/2) |
| Python `bug_reports` | `unittest discover -s bug_reports/service` (`DAGAMI_RUN_SQLITE_BENCH=1`) | Да (Python 3.14.7 + Pillow) | PASS (18 OK, 1 skipped) |
| JS `browser-extension` | `node tests/browser_extension.mjs` | Да (Node v24.21.0) | PASS (11/11 групп) |
| PowerShell DNS checks | `tests/native/SystemDnsChecks.ps1 -File` | Да (PowerShell 5.1) | PASS (193/193; добавлены моки `Get-DnsClient*`, автозагрузка `DnsClient` исключена) |
| Android Gradle / AAR | `android/` | Нет Android SDK / `gomobile` | Не проверено локально |
| .NET 10 LTS SDK build | `experimental/Dagami.Net10/` | Нет .NET 10 SDK (только .NET 8 runtime) | Не проверено локально |
