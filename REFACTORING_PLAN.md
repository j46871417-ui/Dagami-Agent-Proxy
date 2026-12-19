# План рефакторинга — Dagami Agent Proxy

## Принципы

1. Никаких «больших взрывов»: каждый этап проверяется сборкой и тестами.
2. Полное сохранение существующих конфигураций, API, профилей и безопасности.
3. Разделение форматирования и функциональных изменений по разным коммитам.
4. Не трогать пользовательский DNS, реестр, ярлыки, ключи и production-серверы.
5. При переносе `.cs`-файлов синхронно обновлять `nativeSources`, `uiOnly`, `sourceZip` и `audit.go`.

## Порядок выполнения

1. **Этап 1 (выполнено):** Аудит `release/0.8.6` (`d05662d`), baseline тестов и сборок, рабочие документы.
2. **Этап 2 (выполнено):** `.editorconfig`, `.gitattributes` (LF для Python/patch/service), автономные фикстуры `deployment/managed/fixtures/`, `.github/workflows/ci.yml`.
3. **Этап 3:** Python-сервисы и SQLite (`bug_reports/service/`, `deployment/reserve/`, `deployment/dns-catalogue/`): исправление P0/P1 багов, `reports_meta`, разделение семафоров, `drift()`, тесты + бенчмарки 100/1000/5000.
4. **Этап 4:** Расширение браузера (`browser-extension/`): валидация `config.js`, ownership re-check, защита от гонок и рестарта SW, расширение `tests/browser_extension.mjs`.
5. **Этап 5:** Go-клиент и `internal/managed`: P0-исправления, вынос внешних вызовов из `Controller.mu`, сквозной `context.Context`, `WaitGroup`, раздельные таймауты/слоты, тесты конкурентности.
6. **Этап 6:** DNS и восстановление (`SystemDns.ps1`, `SystemDnsManager.cs`, `RecoveryTool.cs`, `dns*.go`, `recovery.go`): согласование хранилищ Windows, защита запуска скриптов, `PendingFamilyExpected`, `RecoveryPreview`, расширенный Unix backup.
7. **Этап 7:** Декомпозиция `src/DevProxyApp.cs` (5 290 строк) в `src/Core/`, `src/Configuration/`, `src/Proxy/`, `src/Dns/`, `src/Ui/` с сохранением `namespace DevProxyApp` и всех сигнатур; исправление `async void`, значимых пустых `catch`, `IDisposable`, `ListenLoop`, `KeepAlive`, O(N^2) аллокаций.
8. **Этап 8:** Единый декларативный реестр правил `rules/catalog.json` с явными `scopes`, валидатором схемы и тестом паритета.
9. **Этап 9:** Диагностика «Почему не работает?», мониторинг на базе `RouteStatistics.cs`, профили (экспорт/импорт без секретов, превью).
10. **Этап 10:** Android (`mobile/mobile.go`, `MainActivity.java`, `KeystoreSigner.java`): отмена операций, бюджет таймаутов, сохранение состояния, `NetworkCallback`.
11. **Этап 11:** Экспериментальное единое ядро `internal/core/` и оценка миграции на .NET 10 LTS (`experimental/Dagami.Net10/`).
12. **Этап 12:** Итоговый прогон проверок, обновление `CHANGELOG.md` и `IMPLEMENTATION_STATUS.md`.
