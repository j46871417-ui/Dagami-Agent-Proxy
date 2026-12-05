# Dagami Agent Proxy

[Русский](https://github.com/j46871417-ui/Dagami-Agent-Proxy/blob/v0.8.4-beta/README.md)

Dagami Agent Proxy 是一款免费、开源的 IDE 和命令行工具代理启动器。使用海外 AI 开发工具时，如果遇到网络访问限制，Dagami 可以检测可用的连接线路，并单独配置通过 Dagami 启动的应用。首次试用建议从 Windows 上的 Antigravity 开始。

## 下载 0.8.4 beta

- **Windows 10 / 11**（.NET Framework 4.8）— [图形界面 ZIP](https://github.com/j46871417-ui/Dagami-Agent-Proxy/releases/download/v0.8.4-beta/Dagami-Agent-Proxy-v0.8.4-beta-windows.zip)
- **Linux 和 macOS** — [全部发行包](https://github.com/j46871417-ui/Dagami-Agent-Proxy/releases/tag/v0.8.4-beta)。Linux 提供 x86-64 和 ARM64 版本，图形界面需要 GTK 3。macOS 提供 Intel 和 Apple Silicon 版本。
- **校验下载文件** — [SHA-256 校验值](https://github.com/j46871417-ui/Dagami-Agent-Proxy/releases/download/v0.8.4-beta/SHA256SUMS.txt)

## Windows 快速开始

当前界面为俄语。下文保留了实际按钮名称，方便在界面中找到相应操作。

1. 解压整个 ZIP，运行 `DagamiAgentProxy.exe`。如果正在升级，先从系统托盘彻底退出旧版 Dagami。
2. 打开 **Приложения**（应用），在自动选择线路的下拉列表中选择 **Antigravity**，点击 **Подобрать подключение**（选择连接线路）。首次试用保留默认的 **60 с**，并保持 **Публичные прокси**（公共代理）未勾选。点击 **Отменить подбор** 可取消选择。
3. 看到 **Antigravity · маршрут сохранён**（线路已保存）后，保存工作并关闭已打开的 Antigravity。在应用列表中选中 Antigravity，点击 **Запустить через Dagami**（通过 Dagami 启动）。找不到应用时，可通过 **Добавить**（添加）选择已安装的程序。
4. 使用自己的账号，在 Antigravity 中发一条不含私人信息的短消息。收到模型回复后，本次测试才算成功。保存线路只表示 HTTPS 检测已通过。

试用期间请保持 Dagami 运行。通过 Dagami 启动的 Antigravity 使用独立的本地代理，Windows 系统代理和 DNS 设置保持原样。使用系统线路或自备代理时，无需 Dagami 密钥。服务仍会按自身规则检查地区及账号资格。 [Google Antigravity 可用地区](https://antigravity.google/docs/faq/#what-is-google-antigravitys-geographical-availability)

## 反馈问题

点击 **Подробности**（详情）查看自动选择线路的结果。需要导出日志时，打开 **Журнал**（日志），点击 **Сохранить в файл…**（保存到文件）。

反馈时请注明 Dagami 版本、Windows 版本、停止的步骤和错误原文。分享前请检查日志和截图，删除账号、令牌、代理凭据、私人地址和项目内容。可通过 [GitHub Issues](https://github.com/j46871417-ui/Dagami-Agent-Proxy/issues) 提交简体中文反馈。

[Windows 试用流程与录屏脚本](docs/PILOT.zh-CN.md) · [MIT 许可证](LICENSE)
