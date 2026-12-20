using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace DevProxyApp
{
    public partial class MainForm
    {
        private TextBox _antigravityReport;
        private readonly LocalMonitoringHistory _monitoringHistory = new LocalMonitoringHistory();

        private void OpenDiagnosticCenter()
        {
            string target = _probeService != null ? _probeService.Text : "Все сервисы";
            int port = _bridgePort;
            bool running = _rescueBridge != null && _rescueBridge.ServesSelectivePac;
            string lastErr = _appFeedback != null ? _appFeedback.Text : "";
            using (var dialog = new DiagnosticCenterDialog(selected => DiagnosticRunner.Run(selected, port, running, lastErr), target))
                ShowThemedDialog(dialog);
        }

        private void OpenMonitoringDialog()
        {
            using (var dialog = new MonitoringDialog(_monitoringHistory, () => _rescueBridge))
                ShowThemedDialog(dialog);
        }

        private void OpenRecoveryPreviewDialog()
        {
            using (var dialog = new RecoveryPreviewDialog())
                ShowThemedDialog(dialog);
        }

        private void OpenProfilesDialog()
        {
            using (var dialog = new ProfilesDialog())
                ShowThemedDialog(dialog);
        }

        private void OpenSimpleModeDialog()
        {
            string target = _probeService != null ? _probeService.Text : "Все сервисы";
            int port = _bridgePort;
            bool running = _rescueBridge != null && _rescueBridge.ServesSelectivePac;
            string lastErr = _appFeedback != null ? _appFeedback.Text : "";
            using (var dialog = new SimpleModeDialog(
                running,
                port,
                target,
                selected =>
                {
                    using (var diag = new DiagnosticCenterDialog(t => DiagnosticRunner.Run(t, port, running, lastErr), selected))
                        ShowThemedDialog(diag);
                },
                OpenRecoveryPreviewDialog))
            {
                ShowThemedDialog(dialog);
            }
        }

        private async void RunBrowserDnsDiagnostics() {
            if(_preview||_nativeBusy)return;
            _nativeBusy=true;SetNativeButtonsEnabled(false);_antigravityReport.Text="Проверяем настройки браузеров и порт 53…";
            try {
                string report=await System.Threading.Tasks.Task.Run(()=>{
                    var text=new StringBuilder();bool complete;
                    var holders=LocalPort53.Find(53,out complete);
                    text.AppendLine("Порт 53: "+(holders.Count>0?LocalPort53.Describe(holders):complete?"слушатели не обнаружены":"не удалось проверить все таблицы"));
                    if(!complete)text.AppendLine("Результат порта 53 неполный; состояние не считается свободным.");
                    foreach(var browser in BrowserDiagnostics.DetectAndInspect())text.AppendLine(browser.Name+": "+browser.Explanation);
                    text.AppendLine("Это чтение сохранённых настроек. Политики, активный профиль и VPN могут влиять на фактический DNS. Настройки не менялись.");
                    return text.ToString();
                });
                if(!IsDisposed)_antigravityReport.Text=report;
            }catch(Exception error){if(!IsDisposed)_antigravityReport.Text="Не удалось завершить диагностику: "+error.GetType().Name;}
            finally{_nativeBusy=false;if(!IsDisposed)SetNativeButtonsEnabled(true);}
        }

        private Panel BuildAntigravityPage()
        {
            var page = new FluentLayout { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = FluentTheme.Background };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 146));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var card = new FluentCard { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 0, 0, 8) };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = FluentTheme.Surface };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.Controls.Add(FluentLabel("Проверка общего маршрута", 15, true), 0, 0);
            _prepareAntigravity = new CheckBox { Text = "Подготавливать совместимые версии Antigravity", AutoSize = true, Checked = ConfigManager.Instance.PrepareAntigravityClient };

            body.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = FluentTheme.Muted,
                Text = "Выбор сервиса задаёт адрес тестового запроса. Общий маршрут для приложений сохраняется." }, 0, 1);
            var routeActions = new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=false, AutoScroll=true, Margin=Padding.Empty };
            _probeService = new ComboBox { Name="ProbeServicePicker", Width=132, DropDownStyle=ComboBoxStyle.DropDownList,
                AccessibleName="Сервис для проверки общего маршрута", Margin=new Padding(3,6,8,0) };
            _probeService.Items.AddRange(new object[] { "Antigravity", "Gemini", "Cursor", "Codex", "Claude" });
            _probeService.SelectedIndex = 0;
            PreventAccidentalScroll(_probeService);
            routeActions.Controls.Add(_probeService);
            AddNativeButton(routeActions, "Проверить маршрут", CheckFluentProxy);
            ((FluentButton)_nativeButtons[_nativeButtons.Count - 1]).Primary = true;
            AddNativeButton(routeActions, "Сравнить маршруты", CompareFluentRoutes);
            body.Controls.Add(routeActions, 0, 2);
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); body.RowStyles.Add(new RowStyle(SizeType.Absolute, 36)); body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.Controls.Add(body); page.Controls.Add(card, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, AutoScroll = false };
            AddNativeButton(actions, "Почему не работает?", OpenDiagnosticCenter).Primary = true;
            AddNativeButton(actions, "Мониторинг", OpenMonitoringDialog);
            AddNativeButton(actions, "Простой режим", OpenSimpleModeDialog);
            AddNativeButton(actions, "Предпросмотр DNS", OpenRecoveryPreviewDialog);
            AddNativeButton(actions, "Вход в Antigravity", OpenAntigravityLogin);
            AddNativeButton(actions, "Проверить Antigravity", () => RunAntigravityOperation("diagnose"));
            AddNativeButton(actions,"Браузеры и порт 53",RunBrowserDnsDiagnostics);
            page.Controls.Add(actions, 0, 1);
            var reportCard = new FluentCard { Dock = DockStyle.Fill };
            _antigravityReport = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true,
                ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 10),
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text, AccessibleName = "Отчёт проверки Antigravity",
                Text = "Проверка выполняет GET /oauth2/v2/userinfo без токена и POST /token с вымышленными данными. Проверяются HTTP-ответы внутри TLS, сигнатуры клиента и DNS.\r\n\r\nHTTP 401 для userinfo ожидаем без токена; 502 означает ошибку маршрута. При сбое userinfo сравниваются два маршрута без изменения настроек.\r\n\r\nВход аккаунта нужно завершить в Antigravity. Отчёт можно выделить и скопировать Ctrl+A, Ctrl+C." };
            reportCard.Controls.Add(_antigravityReport); page.Controls.Add(reportCard, 0, 2);
            return page;
        }

        private void RunAntigravityOperation(string operation)
        {
            if (operation == "diagnose" && _bridgePort <= 0) {
                _antigravityReport.Text = "Для проверки Antigravity нужен активный маршрут. Откройте вкладку «Подключение».";
                return;
            }
            AppTarget target = _targetList.SelectedItems.Count > 0 ? _targetList.SelectedItems[0].Tag as AppTarget : null;
            if (operation != "diagnose" && (target == null || !target.IsInstalled || !AntigravityIntegration.Supports(target.ExePath)))
                throw new InvalidOperationException("Выберите Antigravity или agy в списке приложений.");
            if (target == null || !target.IsInstalled || !AntigravityIntegration.Supports(target.ExePath))
                target = _cachedTargets.Find(x => x.IsInstalled && AntigravityIntegration.Supports(x.ExePath));
            if (target == null) throw new InvalidOperationException("Antigravity не найден. Добавьте Antigravity.exe, Antigravity IDE.exe или agy.exe в список приложений.");
            if (operation == "restore" && MessageBox.Show(this, "Вернуть оригинальный backend выбранного клиента из резервной копии? Если IDE использует общий agy, изменение затронет и CLI.",
                "Отмена подготовки", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (operation == "restore" && !EnsureSessionStoppedForPatch(target, "Восстановление Antigravity")) return;
            _nativeBusy = true; SetNativeButtonsEnabled(false);
            _antigravityReport.Text = "Выполняется проверка…";
            int bridgePort = _bridgePort;
            string dnsHost = ConfigManager.Instance.DnsHost;
            bool useDns = ConfigManager.Instance.UseDagamiDns;
            string proxy = ConfigManager.Instance.EffectiveProxy;
            System.Threading.ThreadPool.QueueUserWorkItem(o => {
                var report = new StringBuilder();bool successful=false;
                try {
                    report.AppendLine("Выбран клиент: " + target.ExePath);
                    if (operation == "restore") {report.AppendLine(AntigravityIntegration.RestoreClient(target.ExePath));successful=true;}
                    else {
                        report.AppendLine(AntigravityDiagnostics.LoginRouteReport(bridgePort,useDns,dnsHost,proxy));
                        try { report.AppendLine(AntigravityIntegration.InspectClient(target.ExePath)); }
                        catch (Exception ex) { report.AppendLine("Клиент: " + ex.Message); }
                        try { report.AppendLine(AntigravityDiagnostics.TokenRouteReport(bridgePort,useDns,dnsHost,proxy)); }
                        catch (Exception ex) { report.AppendLine("OAuth POST /token: " + ex.GetType().Name + ": " + ex.Message); }
                        foreach (string host in new[] { "accounts.google.com", "lh3.googleusercontent.com", "gemini.google.com" }) {
                            try { report.AppendLine(AntigravityDiagnostics.ProbePublic(host, bridgePort)); }
                            catch (Exception ex) { report.AppendLine(host + ": " + ex.Message); }
                        }
                        foreach (string host in ScopedDnsResolver.Hosts) {
                            try {
                                if (useDns) report.AppendLine("DNS " + dnsHost + ": " + host + " → " + new ScopedDnsResolver(dnsHost).Resolve(host));
                                report.AppendLine(AntigravityDiagnostics.Probe(host, bridgePort));
                            } catch (Exception ex) { report.AppendLine(host + ": " + ex.Message); }
                        }
                        report.AppendLine(AutomaticAiRoute.AntigravityApiReport(bridgePort));
                        if (_rescueBridge != null) report.AppendLine(_rescueBridge.RouteReport());
                        report.AppendLine("Защита от автообновлений Antigravity: " + (ConfigManager.Instance.BlockAntigravityUpdates ? "включена (обновления заблокированы)" : "выключена"));
                        try { report.AppendLine(VpnDiagnostics.Inspect(proxy, bridgePort).DetailedReport); }
                        catch (Exception ex) { report.AppendLine("Проверка VPN: " + ex.Message); }
                        try { report.AppendLine(DpiEngineManager.ProbeStrategies().Summary); }
                        catch (Exception ex) { report.AppendLine("Проверка обфускации DPI: " + ex.Message); }
                        report.AppendLine("Авторизация и ответ модели: не проверены. Завершите вход в Antigravity.");
                    }
                } catch (UnauthorizedAccessException) {
                    report.AppendLine("Недостаточно прав на установленный клиент. Запустите Dagami Agent Proxy от имени администратора для этой операции.");
                } catch (Exception ex) { report.AppendLine("Ошибка: " + ex.Message); }
                try { BeginInvoke(new Action(() => {
                    _nativeBusy = false; SetNativeButtonsEnabled(true); _antigravityReport.Text = report.ToString();
                    Logger.Log("[Antigravity] " + report.ToString()); UpdateNativeStatus();
                    if(operation!="diagnose"){QueueClientStatus(true);UpdateAppActionState();MessageBox.Show(this,report.ToString(),"Бинарная подготовка Antigravity",MessageBoxButtons.OK,successful?MessageBoxIcon.Information:MessageBoxIcon.Warning);}
                })); } catch (InvalidOperationException) { }
            });
        }
    }
}
