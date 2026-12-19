# Технический долг — Dagami Agent Proxy

Список задач, которые осознанно откладываются после приоритетных P0/P1 исправлений:

1. **Оставшаяся декомпозиция `src/`:** перенести оставшиеся 54 файла из корня `src/` в `Networking/`, `Proxy/`, `Dns/`, `Applications/`, `Recovery/`, `Updates/`, `Security/`, `Platform/`, `Ui/`, `Cli/` после стабилизации выделения `DevProxyApp.cs`.
2. **Форматирование и сжатые строки:** 112 строк длиннее 300 символов в `src/` (`NativeUpdates.cs`, `DnsAgent.cs`, `NativeCliApps.cs`, `SystemDnsManager.cs`, `BugReports.cs`, `UpdateUi.cs` и др.) — приводить к единому стилю отдельными коммитами без смешивания с функциональными правками.
3. **Замена ручного JSON-парсинга в `ConfigManager.ParseJsonConfig`:** полностью перевести с Regex-эвристик на строгий `JavaScriptSerializer` с миграцией старых конфигов.
4. **Оставшиеся 156 пустых `catch` в `src/`:** после обработки значимых ошибок (сеть/конфиг/DNS/ярлыки) промаркировать безопасные dispose/cleanup блоки единообразным helper'ом `SafeCleanup` или комментарием.
5. **Декомпозиция `bug_reports/service/server.py`:** вынести модули `sanitize.py`, `auth.py`, `ratelimit.py`, `images.py`, `storage.py`, `http_api.py` (сохраняя совместимые экспорты в `server.py`).
6. **Полный переход на .NET 10 LTS:** экспериментальный проект `experimental/Dagami.Net10/Dagami.Net10.csproj` подготовлен, но сборка и замеры требуют установки .NET 10 SDK.
7. **Автоматическое обновление декларативных правил:** подписанные (Ed25519 / RSA из стандартных библиотек) обновления `rules/catalog.json` отдельно от бинарника — без выполнения кода.
8. **HTTP/2 `ReadIdleTimeout` / `PingTimeout`:** в `internal/portable/http2.go` требуется `golang.org/x/net/http2` или проверка возможностей Go stdlib (сейчас `go.mod` намеренно имеет только `purego`).
9. **Linux/macOS живые интеграционные проверки DNS:** проверить `resolvectl revert`, `networksetup`, IPv6 zone ID и `euid == 0` на реальных Linux/macOS раннерах (в рамках CI).
10. **Android AAR и UI-тесты:** сборка `android/` требует Android SDK/Gradle и `gomobile` для генерации `libs/dagami-mobile.aar`.
