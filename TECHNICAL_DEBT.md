# Технический долг — Dagami Agent Proxy

Список задач, которые осознанно откладываются после приоритетных P0/P1 исправлений:

1. **Оставшаяся декомпозиция `src/`:** перенести оставшиеся 48 файлов из корня `src/` в `Networking/`, `Applications/`, `Platform/`, `Cli/` (модули `Core/`, `Configuration/`, `Proxy/`, `Dns/`, `Diagnostics/`, `Ui/`, `Updates/`, `Recovery/`, `Security/` уже выделены).
2. **Форматирование и сжатые строки:** 158 строк длиннее 300 символов в `src/**/*.cs` (`NativeUpdates.cs`, `DnsAgent.cs`, `NativeCliApps.cs`, `SystemDnsManager.cs`, `BugReports.cs`, `UpdateUi.cs` и др.) — приводить к единому стилю отдельными коммитами без смешивания с функциональными правками.
3. **Замена ручного JSON-парсинга в `ConfigManager.ParseJsonConfig`:** полностью перевести с Regex-эвристик на строгий `JavaScriptSerializer` с миграцией старых конфигов.
4. **Оставшиеся `async void` и пустые `catch` в `src/`:** в `src/` осталось 14 `async void` и 133 однострочных пустых `catch` (многострочные также требуют инвентаризации) — после обработки значимых ошибок промаркировать безопасные dispose/cleanup блоки единообразным helper'ом `SafeCleanup` или комментарием.
5. **Полная интеграция `rules/catalog.json` и `internal/core/`:** подписанные обновления Ed25519 (`internal/rules/signed.go`) и экспериментальный режим CLI (`dagami-cli core status|rules`, `DAGAMI_EXPERIMENTAL_CORE=1`) готовы; перевод основных маршрутов Windows/portable на единое ядро и каталог остаётся отдельным этапом.
6. **Полный переход на .NET 10 LTS:** экспериментальный проект `experimental/Dagami.Net10/Dagami.Net10.csproj` обновлён на рекурсивный glob `../../src/**/*.cs`, но сборка и замеры требуют установки .NET 10 SDK (на машине установлен только .NET 8 runtime).
7. **Автоматическое сетевое обновление правил:** криптографическая проверка/установка/откат Ed25519 уже реализованы в `internal/rules/signed.go`; остаётся подключить источник доставки и публичный ключ релиза.
8. **HTTP/2 `ReadIdleTimeout` / `PingTimeout`:** в `internal/portable/http2.go` требуется `golang.org/x/net/http2` или проверка возможностей Go stdlib (сейчас `go.mod` намеренно имеет только `purego`).
9. **Linux/macOS живые интеграционные проверки DNS:** проверить `resolvectl revert`, `networksetup`, IPv6 zone ID и `euid == 0` на реальных Linux/macOS раннерах (в рамках CI).
10. **Android AAR и UI-тесты:** сборка `android/` требует Android SDK/Gradle и `gomobile` для генерации `libs/dagami-mobile.aar`.
11. **Двухуровневый UI (Простой / Расширенный режимы):** сейчас добавлены модальные диалоги поверх существующей навигации (`ModernizationDialogs.cs`); полноценное разделение на простой и расширенный режимы остаётся отдельной UI-итерацией.
12. **`tests/native/SystemDnsChecks.ps1`:** при запуске через `powershell -Command "& '.\tests\native\SystemDnsChecks.ps1'"` проходят все 193 проверки, однако прямой вызов через `-File` на PowerShell 5.1 в непривилегированной сессии упирается в `Get-DnsClientNrptRule` — требуется стабилизировать изоляцию мока.
