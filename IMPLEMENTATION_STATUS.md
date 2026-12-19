# Статус реализации модернизации — Dagami Agent Proxy

- Ветка: `refactor/modernization` (от `release/0.8.6` / `d05662d89becc283fadddd666e931cbf8ce165c8`)
- Последнее обновление: 2026-12-19

## Прогресс по этапам

| Этап | Название | Статус | Примечание |
|---|---|---|---|
| 1 | Аудит актуальной версии и baseline | DONE | Все 5 аудитов выполнены, Go + все 6 Windows native checks PASS |
| 2 | Автоматические тесты, CI, `.editorconfig`, фикстуры | DONE | `.github/workflows/ci.yml`, `.editorconfig`, `.gitattributes` (LF), `deployment/managed/fixtures/` (2/2 OK) |
| 3 | Python-сервисы и SQLite (`server.py`, `pool_admin.py`, `refresh.py`, `maintenance.py`) | PENDING | Следующий этап |
| 4 | Расширение браузера и тесты | PENDING | |
| 5 | Go-клиент и `internal/managed` (P0/P1, конкурентность) | PENDING | |
| 6 | DNS и восстановление (`SystemDns.ps1`, `SystemDnsManager.cs`, `dns*.go`, `recovery.go`) | PENDING | |
| 7 | Рефакторинг Windows C# (`DevProxyApp.cs` декомпозиция, `async void`, `catch`, `IDisposable`) | PENDING | |
| 8 | Единый декларативный реестр правил (`rules/catalog.json`) | PENDING | |
| 9 | Центр диагностики, мониторинг и профили | PENDING | |
| 10 | Android и `mobile/mobile.go` | PENDING | |
| 11 | Экспериментальное единое ядро (`internal/core/`) и `.NET 10` проект | PENDING | |
| 12 | Комплексная проверка, benchmarks, `CHANGELOG.md`, финальный отчёт | PENDING | |

## Ограничения локального окружения

- Не установлен `Pillow` (`PIL`) — тесты `bug_reports/service/test_server.py` (Pillow-зависимые) нужно проверять в CI или после установки Pillow; для SQLite/rate-limit/logic проверим изолированными тестами без Pillow.
- Не установлен C-компилятор `gcc` — `go test -race ./...` настроен в `.github/workflows/ci.yml` для Linux/macOS.
- Не установлены Android SDK / Gradle / `gomobile` — сборка Android APK/AAR не может быть выполнена локально.
- Не установлен .NET 10 SDK (есть только runtime и .NET Framework 4.x `csc.exe`) — экспериментальный `.csproj` не компилируется локально.
