# План миграции — Dagami Agent Proxy

## 1. Миграция конфигураций и совместимость

- Существующие `config.json`, профили пользователей, `state.json` и ключи устройств **полностью совместимы** — новые поля имеют безопасные значения по умолчанию.
- `deployment/managed/test_adapters.py` по умолчанию использует обезличенные фикстуры `deployment/managed/fixtures/`, но переменная окружения `DAGAMI_BOT_SNAPSHOT` сохранена для проверки на внешнем снапшоте.
- `bug_reports/service/server.py`: таблица `reports_meta(count, bytes)` создаётся с `CREATE TABLE IF NOT EXISTS`, заполняется однократным backfill для существующих баз и поддерживается триггерами `AFTER INSERT` / `AFTER DELETE`. Совместима с `maintenance.py`.
- `internal/portable/dns_journal.go`: расширенные поля `dnsBackup` (`interfaces`, `search_domains`, `applied_servers`, `reset_mode`) обратно совместимы со старыми JSON-файлами (`before`, `applied`, `interface`).

## 2. Постепенная декомпозиция Windows-клиента (`src/`)

- `src/DevProxyApp.cs` разделяется на модули в `src/Core/`, `src/Configuration/`, `src/Proxy/`, `src/Dns/`, `src/Ui/` с сохранением `namespace DevProxyApp` и всех `public`/`internal` контрактов.
- Сборочная цепочка (`cmd/dagami-build/main.go`, `nativeSources`, `uiOnly`, `sourceZip`, `audit.go`) обновляется в том же коммите, что и перенос файлов.
- Откат выполняется обычным `git revert` соответствующего этапа.

## 3. Экспериментальный переход на единое ядро (`internal/core/`)

1. Выделить платформенно-независимые модели, валидацию конфигурации, диагностику и статистику в `internal/core/`.
2. Сохранить C#-реализацию как основной рабочий путь на Windows.
3. Предоставить опциональный экспериментальный режим и план проверки паритета через локальные фикстуры.

## 4. Оценка миграции Windows-клиента на .NET 10 LTS

- Экспериментальный SDK-style проект размещается в `experimental/Dagami.Net10/Dagami.Net10.csproj`.
- Текущая сборка на .NET Framework 4.x `csc.exe` сохраняется без изменений.
- Обязательная проверка перед решением о переходе: WinForms, DPI scaling, x64/ARM64, размер self-contained сборки, холодный старт, RAM, автообновление, CLI, системные API (`GetExtendedTcpTable`, JobObject, DPAPI).

## 5. Процедура отката

- Любой этап оформляется отдельным логическим коммитом в ветке `refactor/modernization`.
- Для отката до исходного состояния `release/0.8.6`: `git checkout d05662d` (или `git revert` нужного диапазона коммитов).
- БД `bug_reports`: перед миграцией существующей БД делать резервную копию (SQLite online backup). Таблица `reports_meta` и триггеры безопасны и могут быть удалены без потери отчётов.
