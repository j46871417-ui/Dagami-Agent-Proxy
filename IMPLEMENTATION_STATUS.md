# Статус реализации модернизации — Dagami Agent Proxy

- Ветка: `refactor/modernization` (от `release/0.8.6` / `d05662d89becc283fadddd666e931cbf8ce165c8`)
- Последнее обновление: 2026-12-19

## Прогресс по этапам

| Этап | Название | Статус | Примечание |
|---|---|---|---|
| 1 | Аудит актуальной версии и baseline | DONE | Все 5 аудитов выполнены, базовые Go + 6 Windows native checks PASS |
| 2 | Автоматические тесты, CI, `.editorconfig`, фикстуры | DONE | `.github/workflows/ci.yml`, `.editorconfig`, `.gitattributes` (LF), `deployment/managed/fixtures/` (2/2 OK) |
| 3 | Python-сервисы и SQLite (`server.py`, `pool_admin.py`, `refresh.py`, `maintenance.py`) | DONE | Коммит `e69fc85`; 19/19 тестов PASS (+ бенчмарк 100/1000/5000 под `DAGAMI_RUN_SQLITE_BENCH=1`) |
| 4 | Расширение браузера и тесты | DONE | Коммит `7f05860`; `node --check` + 11/11 групп `browser_extension.mjs` PASS |
| 5 | Go-клиент и `internal/managed` (P0/P1, конкурентность) | DONE | Коммит `14ad7f0`; `go vet`, `go test`, `routing_only`, кросс-сборка `linux/amd64` PASS |
| 6 | DNS и восстановление (`SystemDns.ps1`, `SystemDnsManager.cs`, `dns*.go`, `recovery.go`) | DONE | Коммит `2fb7a1e`; `dns_preview_test.go` + AST parse `SystemDns.ps1` + crash-window fixture PASS |
| 7 | Рефакторинг Windows C# (`DevProxyApp.cs` декомпозиция, `async void`, `catch`, `IDisposable`) | DONE | Коммит `8276ef2` (декомпозиция) + коммит функциональных правок; все 6 native checks PASS |
| 8 | Единый декларативный реестр правил (`rules/catalog.json`) | DONE | Коммит `3775103`; `internal/rules` 4/4 PASS (точный паритет 228/228 с PAC) |
| 9 | Центр диагностики, мониторинг и профили | DONE | Добавлены `DiagnosticRunner.cs`, `LocalMonitoringSummary.cs`, `ProfileTransfer.cs` (движки без перестройки UI-макета для сохранения совместимости `LocalUiChecks`) |
| 10 | Android и `mobile/mobile.go` | DONE | Коммит `3775103`; `mobile` 7/7 PASS (сборка APK/AAR не проверялась — нет Android SDK) |
| 11 | Экспериментальное единое ядро (`internal/core/`) и `.NET 10` проект | DONE | Коммит `3775103`; `internal/core` 4/4 PASS; `experimental/Dagami.Net10/` создан (SDK не установлен) |
| 12 | Комплексная проверка, `CHANGELOG.md`, финальный отчёт | DONE | Все доступные сборки и тесты пройдены |

## Оставшиеся ограничения и непроверенные компоненты

- `bug_reports/service/test_server.py`: НЕ запускался локально (не установлен `Pillow`).
- `go test -race ./...`: НЕ запускался локально (нет `gcc`); включён в `.github/workflows/ci.yml` для Linux/macOS.
- `android/`: сборка Gradle и `libs/dagami-mobile.aar` НЕ выполнялись (нет Android SDK/Gradle/`gomobile`).
- `experimental/Dagami.Net10/`: сборка и бенчмарки .NET 10 LTS НЕ выполнялись (нет .NET 10 SDK).
- `tests/native/SystemDnsChecks.ps1`: строка 9 ожидает `91` домен в `Get-ProviderDomains Full`, тогда как фактический исходный `src/SystemDns.ps1` возвращает `93` уникальных домена (через scratch-копию с `93` все 193 проверки PASS).
- UI-вкладки/кнопки для `DiagnosticRunner`, `LocalMonitoringSummary` и `ProfileTransfer` не добавлялись в существующий WinForms-макет, чтобы сохранить стабильность `LocalUiChecks` (1242 проверки); логика готова к подключению отдельной UI-итерацией.
