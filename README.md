**[Группа Dagami](https://t.me/dagamvi) | [Канал Dagami](https://t.me/dagamivibe) | [Донаты](https://pay.cloudtips.ru/p/671fda86) | [dns.dagami.ru](https://dns.dagami.ru) | [Обсуждение и техподдержка](https://t.me/dagamvi/2140) | [Сообщить об ошибке](https://dns.dagami.ru/support/agent-proxy/)**

# Dagami Agent Proxy

[简体中文](README.zh-CN.md)

<p align="center">
  <img src="assets/dagami-logo.jpg" alt="Dagami Agent Proxy" width="380" />
</p>

Нативный менеджер запуска IDE и CLI через прокси. Windows использует WinForms,
macOS — AppKit, Linux — GTK 3.

[Скачать](https://github.com/j46871417-ui/Dagami-Agent-Proxy/releases/)
· [Изменения релиза](RELEASE_NOTES.md)
· [Бот доступа](https://t.me/bright26bot)

**[Быстрый старт](docs/QUICK_START.md)** ·
**[Руководство пользователя](docs/USER_GUIDE.md)** ·
**[Как сделать свой форк](docs/FORKING.md)**

## Поддержать Dagami

Если приложение вам помогает, можно поддержать разработку донатом, рассказать
о Dagami коллегам или поделиться результатом проверки и предложениями в чате.

[Поддержать через CloudTips](https://pay.cloudtips.ru/p/671fda86) ·
[Канал Dagami в Telegram](https://t.me/dagamivibe) ·
[Обсуждение и техподдержка](https://t.me/dagamvi/2140)

## Подключение

При первом открытии приложение показывает условия использования «как есть».
Приложение открывается без ключа и подключения к серверу.
Ключ нужен только для прокси Dagami:

1. Получите ключ через `/key` в [@bright26bot](https://t.me/bright26bot).
2. В Windows откройте «Подключение → Добавить ключ прокси», затем включите прокси Windows.
3. Выберите приложение и запустите его через Dagami.

Для своего прокси, публичных прокси и системного маршрута ключ Dagami не нужен.
Наличие ключа не гарантирует доступность удалённого сервера.

Кнопка «Подобрать подключение» проверяет DNS, прокси и их сочетания.
Включите «Для всей Windows», чтобы автоподбор и автовосстановление применяли маршрут
через системный прокси. Браузеры и приложения, которые используют прокси Windows,
получат этот маршрут для доменов из правил Dagami. При выборе Codex программа
проверяет API и HTTPS-доступ к ChatGPT.
Без флажка автоподбор Antigravity сохраняет отдельный маршрут для запуска через Dagami.

«Приватные прокси по ключу» использует тот же подтверждённый ключ Dagami. URL, логины и пароли
поставщиков остаются на серверах. Если администратор не добавил доступные
оплаченные выходы, режим сообщает об ошибке и не включает неработающий прокси.
Обновление списка и сроки действия управляются сервером; выходной IP
остаётся виден сайтам и проверкам IP.

Публичные прокси доступны отдельным режимом без ключа. Обычный маршрут Dagami
и приватный пул не заменяют друг друга неявно.

Свой прокси вводится на странице «Подключение». Поддерживаются HTTP, HTTPS,
SOCKS4/4a, SOCKS5 и SOCKS5 поверх TLS (`socks5s://`). «Применить» сохраняет
выбранный источник. «Включить прокси Windows» запускает сохранённый маршрут.
Windows также принимает `host:port` и `direct` для системного VPN. В macOS и
Linux доступны отдельные профили. Реквизиты сохраняются в хранилище ОС.

Для обычного запуска через ярлык или команду CLI нажмите «Пропатчить» в карточке
приложения в Windows. После изменения PATH перезапустите терминал.
[Привязка и отзыв устройств](MANAGED_ACCESS.md) · [Поддержка приложений](APPLICATIONS.md)

[Восстановление интернета и удаление](docs/RECOVERY.md) · [Подготовка Android](docs/ANDROID_PORT.md)

## Установка и требования

- Windows 10/11 с .NET Framework 4.8. Пакет содержит `DagamiAgentProxy.exe`, `DagamiCli.exe`, независимый `DagamiRecovery.exe` и `DagamiUninstall.exe`. CLI доступен и отдельным ZIP. [Команды Windows CLI](docs/WINDOWS_CLI.md).
- macOS для Intel и Apple Silicon. Интерфейс использует AppKit, секреты — Keychain.
- Linux для x64 и ARM64. Для окна нужен GTK 3, для секретов — Secret Service и `secret-tool`.

macOS и Linux проверены кросс-компиляцией. Сборки без цифровой подписи и нотаризации.
Перед заменой Windows EXE завершите Dagami через «Выход» в трее.

[Пакеты, сборка и требования](NATIVE_NEXT.md) · [Запуск и восстановление на Linux/macOS](docs/LINUX_MACOS.md) · [Маршрутизация](APP_ROUTING.md)

**[Группа Dagami](https://t.me/dagamvi) | [Канал Dagami](https://t.me/dagamivibe) | [Донаты](https://pay.cloudtips.ru/p/671fda86) | [dns.dagami.ru](https://dns.dagami.ru) | [Обсуждение и техподдержка](https://t.me/dagamvi/2140) | [Сообщить об ошибке](https://dns.dagami.ru/support/agent-proxy/)**

## Сборка и проверки

Из корня репозитория с Go 1.23 или новее выполните команду для своей ОС.

```sh
go run ./cmd/dagami-build -test -source
```

На Windows для отдельного EXE и проверок WinForms добавьте флаги.

```powershell
go run ./cmd/dagami-build -test -source -windows-native -native-checks
```

Для кросс-сборки всех архитектур используйте `-target all`. Пакеты, исходники и
SHA-256 появятся в `dist-portable/native-next`. На Windows используется системный
компилятор .NET Framework.

Настольный клиент собирается без Python. Python используется сервисом баг-репортов,
адаптерами рабочего бота и частью тестовых инструментов.
[Проверки Windows](tests/native/README.md) · [Правила исходников](SOURCE_POLICY.md)

## Состав репозитория

| Каталог | Назначение |
| --- | --- |
| `src/` | Нативный Windows-клиент, прокси-мост, патчи и DNS |
| `cmd/` | Go-клиент, шлюз и единый сборщик |
| `internal/` | Переносимый интерфейс, транспорт и управляемый доступ |
| `assets/` | Используемые иконки и логотип |
| `tests/native/` | Windows-фикстуры |
| `deployment/managed/` | Серверный unit и адаптеры Telegram |
| `bug_reports/` | Сервис и форма баг-репортов |
| `tools/` | Расширенный прогон Windows-проверок |

Прежний Python/Tk-клиент и его установщики доступны в истории Git и в теге
`v0.5.0-beta`.

## Документация

[Краткая инструкция](docs/QUICK_START.md) · [Полное руководство](docs/USER_GUIDE.md)
· [Разработка и выпуск форков](docs/FORKING.md)

[DNS и откат](SYSTEM_DNS.md) · [Автозапуск Windows](STARTUP.md)
· [Баг-репорты](BUG_REPORTS.md) · [Сервер управляемого доступа](MANAGED_ACCESS.md)
· [История изменений](CHANGELOG.md) · [Сторонние компоненты](THIRD_PARTY_NOTICES.md)

Управляемый запуск передаёт прокси совместимым приложениям. Приложения с собственным
сетевым стеком, WSL, SSH, контейнеры и удалённые процессы требуют отдельной настройки.
Проверка маршрута подтверждает сетевой ответ, а вход и доступ к моделям проверяются
в самом сервисе. Системный DNS и его полный сброс доступны отдельными действиями
с резервной копией и подтверждением.

**[Группа Dagami](https://t.me/dagamvi) | [Канал Dagami](https://t.me/dagamivibe) | [Донаты](https://pay.cloudtips.ru/p/671fda86) | [dns.dagami.ru](https://dns.dagami.ru) | [Обсуждение и техподдержка](https://t.me/dagamvi/2140) | [Сообщить об ошибке](https://dns.dagami.ru/support/agent-proxy/)**
