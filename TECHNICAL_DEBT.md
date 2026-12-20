# Технический долг — Dagami Agent Proxy

Список задач, которые осознанно откладываются после приоритетных P0/P1 исправлений:

1. **Форматирование и сжатые строки:** 158 строк длиннее 300 символов в `src/**/*.cs` (`Updates/NativeUpdates.cs`, `Dns/DnsAgent.cs`, `Cli/NativeCliApps.cs`, `Dns/SystemDnsManager.cs`, `Core/BugReports.cs`, `Updates/UpdateUi.cs` и др.) — приводить к единому стилю отдельными коммитами без смешивания с функциональными правками.
2. **Замена ручного JSON-парсинга в `ConfigManager.ParseJsonConfig`:** полностью перевести с Regex-эвристик на строгий `JavaScriptSerializer` с миграцией старых конфигов.
3. **Оставшиеся `async void` и пустые `catch` в `src/`:** в `src/` осталось 14 `async void` (UI-обработчики с `try/catch`) и 133 однострочных пустых `catch` (многострочные также требуют инвентаризации) — промаркировать безопасные dispose/cleanup блоки единообразным helper'ом `SafeCleanup` или комментарием.
4. **Полная интеграция `rules/catalog.json` и `internal/core/`:** подписанные обновления Ed25519 (`internal/rules/signed.go`) и экспериментальный режим CLI (`dagami-cli core status|rules`, `DAGAMI_EXPERIMENTAL_CORE=1`) готовы; перевод основных маршрутов Windows/portable на единое ядро и каталог остаётся отдельным этапом.
5. **Полный переход на .NET 10 LTS:** экспериментальный проект `experimental/Dagami.Net10/Dagami.Net10.csproj` обновлён на рекурсивный glob `../../src/**/*.cs`, но сборка и замеры требуют установки .NET 10 SDK (на машине установлен только .NET 8 runtime).
6. **Автоматическое сетевое обновление правил:** криптографическая проверка/установка/откат Ed25519 уже реализованы в `internal/rules/signed.go`; остаётся подключить источник доставки и публичный ключ релиза.
7. **HTTP/2 `ReadIdleTimeout` / `PingTimeout`:** в `internal/portable/http2.go` требуется `golang.org/x/net/http2` или проверка возможностей Go stdlib (сейчас `go.mod` намеренно имеет только `purego`).
8. **Linux/macOS живые интеграционные проверки DNS:** проверить `resolvectl revert`, `networksetup`, IPv6 zone ID и `euid == 0` на реальных Linux/macOS раннерах (в рамках CI).
9. **Android AAR и UI-тесты:** сборка `android/` требует Android SDK/Gradle и `gomobile` для генерации `libs/dagami-mobile.aar`.
10. **Двухуровневый UI (Простой / Расширенный режимы):** сейчас добавлены модальные диалоги поверх существующей навигации (`Ui/ModernizationDialogs.cs`); полноценное разделение на простой и расширенный режимы остаётся отдельной UI-итерацией.
