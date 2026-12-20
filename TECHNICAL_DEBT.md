# Технический долг — Dagami Agent Proxy

Список задач, которые осознанно откладываются после приоритетных P0/P1 исправлений:

1. **Оставшееся форматирование сжатых строк:** `Updates/UpdateInstaller.cs` и `Recovery/RecoveryTool.cs` уже отформатированы; в остальных файлах (`Updates/NativeUpdates.cs`, `Dns/DnsAgent.cs`, `Cli/NativeCliApps.cs`, `Dns/SystemDnsManager.cs`, `Core/BugReports.cs`, `Updates/UpdateUi.cs` и др.) остаются длинные строки >300 символов для постепенного приведения к единому стилю отдельными коммитами.
2. **Оставшиеся `async void` и пустые `catch` в `src/`:** в `src/` осталось 14 `async void` (UI-обработчики с `try/catch`) и ~132 однострочных пустых `catch` (в основном безвредные `Close`/`Dispose`/`Stop`; значимые ошибки в `DnsProviders`, `SystemDnsManager`, `LocalProxyBridge` уже логируются через `Logger.Trace`/`Logger.Log`).
3. **Полная интеграция `rules/catalog.json` и `internal/core/`:** `internal/rules` (валидатор, Ed25519-подпись/откат, HTTPS/loopback-клиент доставки), `internal/core` (модели, конфиг, статистика, диагностика, публичные профили/QR-паритет, реестр сессий с `CancelAll`) и opt-in команды `dagami-cli core status|rules|qr` готовы; перевод основных маршрутов Windows/portable на единое ядро остаётся отдельным этапом.
4. **Публичный ключ релиза для `internal/rules/updater.go`:** транспорт, проверка подписи, SHA-256, защита от downgrade и откат уже реализованы; остаётся закрепить боевой Ed25519-ключ и URL публикации.
5. **Полный переход на .NET 10 LTS:** экспериментальный проект `experimental/Dagami.Net10/Dagami.Net10.csproj` обновлён на рекурсивный glob `../../src/**/*.cs`, но сборка и замеры требуют установки .NET 10 SDK (на машине установлен только .NET 8 runtime).
6. **HTTP/2 `ReadIdleTimeout` / `PingTimeout`:** в `internal/portable/http2.go` требуется `golang.org/x/net/http2` или проверка возможностей Go stdlib (сейчас `go.mod` намеренно имеет только `purego`).
7. **Linux/macOS живые интеграционные проверки DNS:** проверить `resolvectl revert`, `networksetup`, IPv6 zone ID и `euid == 0` на реальных Linux/macOS раннерах (в рамках CI).
8. **Android AAR и UI-тесты:** сборка `android/` требует Android SDK/Gradle и `gomobile` для генерации `libs/dagami-mobile.aar`.
9. **Стартовый режим UI:** `SimpleModeDialog` («Простой режим») и сохранение выбора (`ui-mode.txt`, `UiModePreference`) уже реализованы; при необходимости можно перенести виджет выбора также на вкладку настроек.
