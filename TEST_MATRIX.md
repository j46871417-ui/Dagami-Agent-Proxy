# Матрица тестирования — Dagami Agent Proxy

## Уровни проверок

### 1. Быстрые проверки каждого коммита (`push` / `pull_request`)
- **Гигиена и секреты:** `go run ./cmd/dagami-build audit`
- **Go:** `gofmt`, `go vet ./...`, `go test ./...`, `go test -tags routing_only ./...`, `go test -race ./...` (Linux/macOS)
- **Python:** `py_compile`, `unittest` для `deployment/dns-catalogue`, `deployment/reserve`, `deployment/managed`, `bug_reports/service`
- **JavaScript:** `node --check`, `node tests/browser_extension.mjs`

### 2. Расширенные интеграционные проверки (Windows + локальные стенды)
- `go run ./cmd/dagami-build -test -source -windows-native -native-checks -cli-checks`
- `SecurityReviewChecks` (168+ проверок лимитов туннелей, auth, framing, lifecycle)
- `LocalUiChecks` (1242+ проверки UI, страниц, размеров)
- `ConnectionRecoveryChecks` (104+ проверки миграции, сохранения конфига, ownership)
- `SystemDnsUiChecks` (64+ проверки валидации DNS и UI без изменения реального DNS)
- `AntigravityPatchChecks` (67+ проверок патчинга и отката)
- `ManagedAccessChecks` + `TestWindowsProofInteroperability`
- `checkConsole` (подсистема console, коды возврата, меню)
- Тесты гонок дубликатов SQLite и производительности (100 / 1000 / 5000 отчётов)

### 3. Полная релизная сборка (ручной запуск `portable.yml`)
- Матрица: `ubuntu-22.04`, `ubuntu-24.04-arm`, `macos-15-intel`, `macos-15`, `windows-2022`
- `go run ./cmd/dagami-build -release -test -source` (и `-windows-native -native-checks -cli-checks` на Windows)

## Статус покрытия на локальной машине (Windows)

| Компонент | Команда / Набор | Инструмент доступен | Статус |
|---|---|---|---|
| Go unit & vet | `go vet ./...`, `go test ./...` | Да (portable Go 1.23.12) | Доступно |
| Go `-race` | `go test -race ./...` | Нет (нет C-компилятора gcc) | Только CI (Linux/macOS) |
| Windows GUI/CLI build | `dagami-build -windows-native -native-checks` | Да (`csc.exe` .NET Framework 4.x) | Доступно |
| Python `dns-catalogue` | `unittest discover -s deployment/dns-catalogue` | Да (Python 3.13.1) | Доступно |
| Python `reserve` | `unittest discover -s deployment/reserve` | Да (Python 3.13.1) | Доступно |
| Python `managed` | `unittest discover -s deployment/managed` | Да (фикстуры в репо + MinGit) | Доступно |
| Python `bug_reports` | `unittest discover -s bug_reports/service` | Нет `Pillow` (`PIL`) | Требует Pillow / CI |
| JS `browser-extension` | `node tests/browser_extension.mjs` | Да (Node v19.9.0) | Доступно |
| Android Gradle / AAR | `android/` | Нет Android SDK / `gomobile` | Не проверено локально |
| .NET 10 LTS SDK build | `experimental/Dagami.Net10/` | Нет .NET 10 SDK | Не проверено локально |
