using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DevProxyApp
{
#if !DAGAMI_CLI
    internal sealed class DiagnosticCenterDialog : Form
    {
        private readonly Func<string, DiagnosticReport> _runner;
        private readonly ComboBox _targetPicker;
        private readonly ListView _steps;
        private readonly TextBox _details;
        private readonly Label _summary;
        private readonly Button _rerun;
        private readonly Button _copy;
        private readonly Button _saveTxt;
        private readonly Button _saveJson;
        private readonly Button _sendSupport;
        private DiagnosticReport _lastReport;
        private bool _running;

        internal DiagnosticCenterDialog(Func<DiagnosticReport> runner)
            : this(target => runner(), "Все сервисы")
        {
        }

        internal DiagnosticCenterDialog(Func<string, DiagnosticReport> runner, string initialTarget)
        {
            _runner = runner;
            Text = "Диагностика — «Почему не работает?»";
            ClientSize = new Size(860, 580);
            MinimumSize = new Size(700, 460);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 5
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            top.Controls.Add(new Label { Text = "Приложение / сервис:", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            _targetPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
            _targetPicker.Items.AddRange(new object[] { "Все сервисы", "Antigravity", "Gemini", "Cursor", "Codex", "Claude" });
            int idx = _targetPicker.Items.IndexOf(initialTarget ?? "");
            _targetPicker.SelectedIndex = idx >= 0 ? idx : 0;
            top.Controls.Add(_targetPicker);
            root.Controls.Add(top, 0, 0);

            _summary = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = "Готово к проверке. Секреты автоматически скрываются."
            };
            root.Controls.Add(_summary, 0, 1);

            _steps = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            _steps.Columns.Add("Статус", 95);
            _steps.Columns.Add("Этап", 230);
            _steps.Columns.Add("Время", 75);
            _steps.Columns.Add("Объяснение", 410);
            _steps.SelectedIndexChanged += (s, e) => ShowSelectedDetails();
            root.Controls.Add(_steps, 0, 2);

            _details = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                WordWrap = true, Font = new Font("Consolas", 9.5f),
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            root.Controls.Add(_details, 0, 3);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 6, 0, 0) };
            _rerun = new Button { Text = "Запустить снова", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            _copy = new Button { Text = "Копировать отчёт", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
            _saveTxt = new Button { Text = "Сохранить .txt", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
            _saveJson = new Button { Text = "Сохранить .json", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
            _sendSupport = new Button { Text = "Отправить в поддержку…", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
            var close = new Button { Text = "Закрыть", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };

            _rerun.Click += async (s, e) => await RunAsync();
            _copy.Click += (s, e) =>
            {
                if (_lastReport == null) return;
                Clipboard.SetText(_lastReport.ToRedactedText());
                _summary.Text = "Очищенный от секретов отчёт скопирован в буфер обмена.";
            };
            _saveTxt.Click += (s, e) => SaveReport(false);
            _saveJson.Click += (s, e) => SaveReport(true);
            _sendSupport.Click += (s, e) => OpenSupportWithConsent();

            actions.Controls.AddRange(new Control[] { _rerun, _copy, _saveTxt, _saveJson, _sendSupport, close });
            root.Controls.Add(actions, 0, 4);
            CancelButton = close;
            Controls.Add(root);

            Shown += async (s, e) => await RunAsync();
        }

        private async Task RunAsync()
        {
            if (_running || IsDisposed) return;
            _running = true;
            _rerun.Enabled = false;
            _copy.Enabled = false;
            _saveTxt.Enabled = false;
            _saveJson.Enabled = false;
            _sendSupport.Enabled = false;
            string target = Convert.ToString(_targetPicker.SelectedItem);
            _summary.Text = "Выполняется проверка этапов…";
            _steps.Items.Clear();
            _details.Clear();
            try
            {
                var report = await Task.Run(() => _runner(target));
                if (IsDisposed || Disposing) return;
                _lastReport = report;
                foreach (var step in report.Steps)
                {
                    string statusText = step.Status == "ok" ? "OK" : step.Status == "warning" ? "Внимание" : step.Status == "error" ? "Ошибка" : step.Status;
                    var item = new ListViewItem(new[] { statusText, step.Stage ?? "", step.DurationMs + " мс", step.Explanation ?? "" }) { Tag = step };
                    item.ForeColor = step.Status == "ok" ? Color.FromArgb(24, 134, 75) : step.Status == "error" ? Color.FromArgb(196, 43, 28) : Color.FromArgb(190, 120, 0);
                    _steps.Items.Add(item);
                }
                _summary.Text = "Итог: " + (report.OverallStatus == "ok" ? "критических проблем не найдено" : report.OverallStatus == "warning" ? "есть предупреждения" : "обнаружены ошибки") + " (" + report.Steps.Count + " этапов)";
                _details.Text = report.ToRedactedText();
                _copy.Enabled = true;
                _saveTxt.Enabled = true;
                _saveJson.Enabled = true;
                _sendSupport.Enabled = true;
            }
            catch (Exception error)
            {
                if (!IsDisposed && !Disposing)
                {
                    _summary.Text = "Не удалось выполнить диагностику.";
                    _details.Text = error.GetType().Name + ": " + Logger.Redact(error.Message);
                }
            }
            finally
            {
                _running = false;
                if (!IsDisposed && !Disposing) _rerun.Enabled = true;
            }
        }

        private void OpenSupportWithConsent()
        {
            if (_lastReport == null) return;
            var answer = MessageBox.Show(
                this,
                "Очищенный от секретов отчёт будет скопирован в буфер обмена, а затем откроется форма поддержки " + BugReports.Site + ".\r\n\r\n" +
                "Автоматическая отправка НЕ выполняется — вы сами решаете, что отправить.\r\n\r\nПродолжить?",
                "Добровольная отправка в поддержку",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (answer != DialogResult.Yes) return;
            try
            {
                Clipboard.SetText(BugReports.Clean(_lastReport.ToRedactedText()));
                Process.Start(new ProcessStartInfo(BugReports.Site) { UseShellExecute = true });
                _summary.Text = "Очищенный отчёт скопирован. Открыта страница поддержки.";
            }
            catch (Exception error)
            {
                MessageBox.Show(this, "Не удалось открыть страницу поддержки: " + error.GetType().Name, "Диагностика", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ShowSelectedDetails()
        {
            if (_steps.SelectedItems.Count == 0) return;
            var step = _steps.SelectedItems[0].Tag as DiagnosticStep;
            if (step == null) return;
            var sb = new StringBuilder();
            sb.AppendLine("Этап: " + step.Stage);
            sb.AppendLine("Статус: " + step.Status + " (" + step.DurationMs + " мс)");
            sb.AppendLine("Объяснение: " + Logger.Redact(step.Explanation ?? ""));
            if (!string.IsNullOrEmpty(step.TechnicalDetails))
                sb.AppendLine("Технические детали: " + Logger.Redact(step.TechnicalDetails));
            if (!string.IsNullOrEmpty(step.RecommendedAction))
                sb.AppendLine("Что сделать: " + Logger.Redact(step.RecommendedAction));
            _details.Text = sb.ToString();
        }

        private void SaveReport(bool asJson)
        {
            if (_lastReport == null) return;
            using (var picker = new SaveFileDialog
            {
                Title = "Сохранить отчёт диагностики",
                Filter = asJson ? "JSON (*.json)|*.json" : "Текст (*.txt)|*.txt",
                DefaultExt = asJson ? "json" : "txt",
                AddExtension = true,
                FileName = "dagami-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + (asJson ? ".json" : ".txt")
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string content = asJson ? _lastReport.ToRedactedJson() : _lastReport.ToRedactedText();
                    File.WriteAllText(picker.FileName, content, Encoding.UTF8);
                    _summary.Text = "Отчёт сохранён (секреты удалены).";
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "Не удалось сохранить отчёт: " + error.GetType().Name, "Диагностика", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }

    internal sealed class MonitoringDialog : Form
    {
        private readonly LocalMonitoringHistory _history;
        private readonly Func<LocalProxyBridge> _bridgeProvider;
        private readonly ComboBox _windowPicker;
        private readonly Label _metrics;
        private readonly Panel _chart;
        private readonly System.Windows.Forms.Timer _timer;
        private List<MonitoringWindowSnapshot> _snapshots = new List<MonitoringWindowSnapshot>();
        private List<MonitoringTimeBucket> _series = new List<MonitoringTimeBucket>();
        private bool _loaded;

        internal MonitoringDialog(LocalMonitoringHistory history, Func<LocalProxyBridge> bridgeProvider)
        {
            _history = history;
            _bridgeProvider = bridgeProvider;
            Text = "Локальный мониторинг и статистика";
            ClientSize = new Size(780, 500);
            MinimumSize = new Size(640, 400);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 4 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            top.Controls.Add(new Label { Text = "Период:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            _windowPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
            _windowPicker.Items.AddRange(new object[] { "15 мин (15m)", "1 час (1h)", "24 часа (24h)", "7 дней (7d)" });
            _windowPicker.SelectedIndex = 0;
            _windowPicker.SelectedIndexChanged += (s, e) => RenderView();
            top.Controls.Add(_windowPicker);
            top.Controls.Add(new Label { Text = "   Локальное хранение до 7 дней (без URL и секретов).", AutoSize = true, ForeColor = FluentTheme.Muted, Margin = new Padding(8, 6, 0, 0) });
            root.Controls.Add(top, 0, 0);

            _metrics = new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(10),
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text,
                Font = new Font("Consolas", 9.5f)
            };
            root.Controls.Add(_metrics, 0, 1);

            _chart = new Panel { Dock = DockStyle.Fill, BackColor = FluentTheme.Surface, Margin = new Padding(0, 8, 0, 8) };
            _chart.Paint += PaintChart;
            root.Controls.Add(_chart, 0, 2);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 4, 0, 0) };
            var refresh = new Button { Text = "Обновить", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var clear = new Button { Text = "Очистить историю", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var close = new Button { Text = "Закрыть", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            refresh.Click += (s, e) => RefreshData();
            clear.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Очистить локальную историю мониторинга?", "Мониторинг", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _history.Clear();
                    _history.ResetBaseline();
                    _history.SaveToFile(LocalMonitoringHistory.DefaultStoragePath);
                    RefreshData();
                }
            };
            bottom.Controls.AddRange(new Control[] { refresh, clear, close });
            root.Controls.Add(bottom, 0, 3);
            CancelButton = close;
            Controls.Add(root);

            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += (s, e) => RefreshData();
            Shown += (s, e) =>
            {
                if (!_loaded)
                {
                    _history.LoadFromFile(LocalMonitoringHistory.DefaultStoragePath);
                    _history.ResetBaseline();
                    _loaded = true;
                }
                RefreshData();
                _timer.Start();
            };
            FormClosed += (s, e) =>
            {
                _timer.Stop();
                _timer.Dispose();
                _history.SaveToFile(LocalMonitoringHistory.DefaultStoragePath);
            };
        }

        private string SelectedWindowLabel()
        {
            switch (_windowPicker.SelectedIndex)
            {
                case 1: return "1h";
                case 2: return "24h";
                case 3: return "7d";
                default: return "15m";
            }
        }

        private void RefreshData()
        {
            if (IsDisposed || Disposing) return;
            var bridge = _bridgeProvider != null ? _bridgeProvider() : null;
            int active = bridge != null ? bridge.ActiveConnections : 0;
            long sent = bridge != null ? bridge.TotalSentBytes : 0;
            long recv = bridge != null ? bridge.TotalReceivedBytes : 0;
            long totalConn = bridge != null ? bridge.TotalConnections : 0;
            long tunnels = bridge != null ? bridge.EstablishedTunnels : 0;
            bool running = bridge != null && bridge.ServesSelectivePac && bridge.BoundPort > 0;
            long latencyMs = 0;
            bool reachable = false;
            if (running)
            {
                string err;
                reachable = DiagnosticRunner.ProbeLoopbackPort(bridge.BoundPort, 150, out latencyMs, out err);
            }
            _history.RecordBridgeDelta(running && reachable, sent, recv, totalConn, tunnels, latencyMs);
            _snapshots = _history.Snapshots(active);
            _series = _history.Series(SelectedWindowLabel(), 24);
            RenderView();
        }

        private void RenderView()
        {
            if (_snapshots.Count == 0) return;
            int idx = Math.Max(0, Math.Min(_windowPicker.SelectedIndex, _snapshots.Count - 1));
            var snap = _snapshots[idx];
            var bridge = _bridgeProvider != null ? _bridgeProvider() : null;
            long totalConn = bridge != null ? bridge.TotalConnections : 0;
            long tunnels = bridge != null ? bridge.EstablishedTunnels : 0;
            long curSent = bridge != null ? bridge.TotalSentBytes : 0;
            long curRecv = bridge != null ? bridge.TotalReceivedBytes : 0;
            string rate = snap.SampleCount == 0 ? "—" : (snap.SuccessRate * 100.0).ToString("0.0") + "%";
            string lat = snap.AverageLatencyMs <= 0 ? "—" : snap.AverageLatencyMs.ToString("0.0") + " мс (макс " + snap.MaxLatencyMs + " мс)";
            string lastOk = string.IsNullOrEmpty(snap.LastSuccessUtc) ? "нет" : snap.LastSuccessUtc;
            _metrics.Text = string.Format(
                "Активных сессий: {0}   Всего соединений: {1}   Туннелей: {2}\r\n" +
                "Окно {3}: выборок {4}  ошибок {5}  успешность {6}  задержка: {7}\r\n" +
                "Трафик (дельта за {3}): ↑ {8}  ↓ {9}   (всего с запуска: ↑ {10}  ↓ {11})\r\n" +
                "Последняя успешная проверка: {12}",
                snap.ActiveSessions, totalConn, tunnels,
                snap.WindowLabel, snap.SampleCount, snap.ErrorCount, rate, lat,
                FormatBytes(snap.BytesSent), FormatBytes(snap.BytesReceived),
                FormatBytes(curSent), FormatBytes(curRecv), lastOk);
            _series = _history.Series(SelectedWindowLabel(), 24);
            _chart.Invalidate();
        }

        private void PaintChart(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(FluentTheme.Surface);
            if (_series == null || _series.Count == 0) return;
            int w = _chart.ClientSize.Width;
            int h = _chart.ClientSize.Height;
            int padX = 24;
            int padTop = 28;
            int padBottom = 26;
            int plotH = Math.Max(20, h - padTop - padBottom);
            int plotW = Math.Max(40, w - padX * 2);
            int count = _series.Count;
            float slotW = (float)plotW / count;
            int barW = Math.Max(4, (int)slotW - 4);
            int yBase = h - padBottom;

            TextRenderer.DrawText(g, "История успешности и ошибок по интервалам (" + SelectedWindowLabel() + ")",
                Font, new Rectangle(padX, 6, plotW, 18), FluentTheme.Muted, TextFormatFlags.Left);

            using (var axisPen = new Pen(FluentTheme.Pick(0xd0d7de, 0x3b4252)))
                g.DrawLine(axisPen, padX, yBase, padX + plotW, yBase);

            for (int i = 0; i < count; i++)
            {
                var b = _series[i];
                int x = padX + (int)(i * slotW) + 2;
                using (var bg = new SolidBrush(FluentTheme.Pick(0xeef1f5, 0x2a2f3a)))
                    g.FillRectangle(bg, x, yBase - plotH, barW, plotH);
                if (b.SampleCount == 0) continue;
                int okH = (int)(plotH * b.SuccessRate);
                Color barColor = b.ErrorCount == 0 ? FluentTheme.Accent : (b.SuccessRate < 0.5 ? Color.FromArgb(196, 43, 28) : Color.FromArgb(204, 130, 20));
                using (var fg = new SolidBrush(barColor))
                    g.FillRectangle(fg, x, yBase - okH, barW, Math.Max(2, okH));
            }

            string leftLabel = _series[0].StartUtc.ToLocalTime().ToString("HH:mm");
            string rightLabel = _series[_series.Count - 1].EndUtc.ToLocalTime().ToString("HH:mm");
            TextRenderer.DrawText(g, leftLabel, Font, new Rectangle(padX, yBase + 4, 70, 18), FluentTheme.Muted, TextFormatFlags.Left);
            TextRenderer.DrawText(g, rightLabel, Font, new Rectangle(padX + plotW - 70, yBase + 4, 70, 18), FluentTheme.Muted, TextFormatFlags.Right);
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " Б";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " КБ";
            return (bytes / (1024.0 * 1024.0)).ToString("0.00") + " МБ";
        }
    }

    internal sealed class RecoveryPreviewDialog : Form
    {
        private readonly ListView _list;
        private readonly Label _info;

        internal RecoveryPreviewDialog()
        {
            Text = "Предпросмотр восстановления DNS (без изменений)";
            ClientSize = new Size(860, 440);
            MinimumSize = new Size(680, 340);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            _info = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            root.Controls.Add(_info, 0, 0);

            _list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            _list.Columns.Add("Элемент", 170);
            _list.Columns.Add("Исходное", 130);
            _list.Columns.Add("Применено Dagami", 130);
            _list.Columns.Add("Текущее", 130);
            _list.Columns.Add("Действие", 90);
            _list.Columns.Add("Причина пропуска", 170);
            root.Controls.Add(_list, 0, 1);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0) };
            var refresh = new Button { Text = "Обновить", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var close = new Button { Text = "Закрыть", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            refresh.Click += (s, e) => LoadPreview();
            bottom.Controls.AddRange(new Control[] { refresh, close });
            root.Controls.Add(bottom, 0, 2);
            CancelButton = close;
            Controls.Add(root);
            LoadPreview();
        }

        private void LoadPreview()
        {
            _list.Items.Clear();
            try
            {
                var items = RecoveryTool.PreviewDns();
                if (items == null || items.Count == 0)
                {
                    _info.Text = "Журнал системного DNS пуст — изменений для восстановления нет.";
                    return;
                }
                _info.Text = "Найдено записей: " + items.Count + ". Режим только для чтения — система не изменяется.";
                foreach (var it in items)
                {
                    _list.Items.Add(new ListViewItem(new[]
                    {
                        it.Item ?? "", it.Original ?? "", it.Applied ?? "",
                        it.Current ?? "", it.ProposedAction ?? "", it.SkipReason ?? ""
                    }));
                }
            }
            catch (Exception error)
            {
                _info.Text = "Не удалось прочитать план восстановления: " + error.GetType().Name;
            }
        }
    }

    internal sealed class ProfilesDialog : Form
    {
        private readonly ListView _list;
        private readonly Label _status;

        internal ProfilesDialog()
        {
            Text = "Профили подключения — управление, импорт и экспорт";
            ClientSize = new Size(780, 460);
            MinimumSize = new Size(640, 360);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

            _status = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Text = "Экспорт и QR-ссылка автоматически исключают пароли, токены и ключи устройств Dagami."
            };
            root.Controls.Add(_status, 0, 0);

            _list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            _list.Columns.Add("★", 34);
            _list.Columns.Add("Цвет", 74);
            _list.Columns.Add("Название", 220);
            _list.Columns.Add("Адрес (без пароля)", 330);
            _list.Columns.Add("DNS", 90);
            root.Controls.Add(_list, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0), WrapContents = true };
            var add = new Button { Text = "Создать", AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            var edit = new Button { Text = "Изменить", AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            var dup = new Button { Text = "Дублировать", AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            var qr = new Button { Text = "QR для Android…", AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            var exp = new Button { Text = "Экспорт JSON…", AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            var imp = new Button { Text = "Импорт JSON…", AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            var close = new Button { Text = "Закрыть", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(7, 2, 7, 2) };
            add.Click += (s, e) => EditProfile(null);
            edit.Click += (s, e) => EditSelected();
            dup.Click += (s, e) => DuplicateSelected();
            qr.Click += (s, e) => ShowQrLink();
            exp.Click += (s, e) => ExportProfiles();
            imp.Click += (s, e) => ImportProfiles();
            actions.Controls.AddRange(new Control[] { add, edit, dup, qr, exp, imp, close });
            root.Controls.Add(actions, 0, 2);
            CancelButton = close;
            Controls.Add(root);
            LoadProfiles();
        }

        private void LoadProfiles()
        {
            _list.Items.Clear();
            var cfg = ConfigManager.Instance;
            if (cfg == null || cfg.Profiles == null) return;
            ProfileTransfer.LoadMetadata(cfg.Profiles);
            foreach (var p in cfg.Profiles)
            {
                string display = ManagedAccess.IsProfile(p.Url) ? "[управляемый профиль — скрыт]" : Logger.Redact(p.Url ?? "");
                _list.Items.Add(new ListViewItem(new[]
                {
                    p.Favorite ? "★" : "",
                    p.ColorTag ?? "",
                    p.Name ?? "",
                    display,
                    p.DnsHost ?? ""
                }) { Tag = p });
            }
        }

        private void EditSelected()
        {
            if (_list.SelectedItems.Count == 0) return;
            var src = _list.SelectedItems[0].Tag as ProxyProfileItem;
            if (src == null || ManagedAccess.IsProfile(src.Url))
            {
                _status.Text = "Нельзя редактировать управляемый профиль устройства.";
                return;
            }
            EditProfile(src);
        }

        private void EditProfile(ProxyProfileItem target)
        {
            using (var form = new Form
            {
                Text = target == null ? "Новый профиль" : "Редактирование профиля",
                ClientSize = new Size(440, 240),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent,
                BackColor = FluentTheme.Background,
                ForeColor = FluentTheme.Text,
                Font = Font
            })
            {
                var nameBox = new TextBox { Left = 130, Top = 18, Width = 285, Text = target != null ? (target.Name ?? "") : "" };
                var urlBox = new TextBox { Left = 130, Top = 52, Width = 285, Text = target != null ? (target.Url ?? "") : "http://127.0.0.1:8080" };
                var colorBox = new ComboBox { Left = 130, Top = 86, Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
                colorBox.Items.AddRange(new object[] { "", "blue", "green", "orange", "red", "purple", "gray" });
                int cIdx = colorBox.Items.IndexOf(ProfileTransfer.NormalizeColorTag(target != null ? target.ColorTag : ""));
                colorBox.SelectedIndex = cIdx >= 0 ? cIdx : 0;
                var dnsBox = new TextBox { Left = 130, Top = 120, Width = 285, Text = target != null ? (target.DnsHost ?? "") : "" };
                var favBox = new CheckBox { Left = 130, Top = 154, Width = 220, Text = "Избранный профиль", Checked = target != null && target.Favorite };
                var ok = new Button { Text = "Сохранить", Left = 240, Top = 192, Width = 85, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Отмена", Left = 330, Top = 192, Width = 85, DialogResult = DialogResult.Cancel };
                form.Controls.AddRange(new Control[]
                {
                    new Label { Left = 16, Top = 21, Width = 110, Text = "Название:" }, nameBox,
                    new Label { Left = 16, Top = 55, Width = 110, Text = "URL прокси:" }, urlBox,
                    new Label { Left = 16, Top = 89, Width = 110, Text = "Цветовая метка:" }, colorBox,
                    new Label { Left = 16, Top = 123, Width = 110, Text = "DNS (опц.):" }, dnsBox,
                    favBox, ok, cancel
                });
                form.AcceptButton = ok;
                form.CancelButton = cancel;
                if (form.ShowDialog(this) != DialogResult.OK) return;

                string name = nameBox.Text.Trim();
                string url = urlBox.Text.Trim();
                Uri parsed;
                if (string.IsNullOrEmpty(name) || !Uri.TryCreate(url, UriKind.Absolute, out parsed))
                {
                    MessageBox.Show(this, "Укажите название и корректный URL прокси.", "Профили", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (target == null)
                {
                    target = new ProxyProfileItem();
                    ConfigManager.Instance.Profiles.Add(target);
                }
                target.Name = name;
                target.Url = url;
                target.ColorTag = ProfileTransfer.NormalizeColorTag(Convert.ToString(colorBox.SelectedItem));
                target.Favorite = favBox.Checked;
                target.DnsHost = dnsBox.Text.Trim();
                ConfigManager.Instance.Save();
                ProfileTransfer.SaveMetadata(ConfigManager.Instance.Profiles);
                LoadProfiles();
                _status.Text = "Профиль сохранён.";
            }
        }

        private void DuplicateSelected()
        {
            if (_list.SelectedItems.Count == 0) return;
            var src = _list.SelectedItems[0].Tag as ProxyProfileItem;
            if (src == null || ManagedAccess.IsProfile(src.Url))
            {
                _status.Text = "Нельзя дублировать управляемый профиль устройства.";
                return;
            }
            ConfigManager.Instance.Profiles.Add(new ProxyProfileItem
            {
                Name = (src.Name ?? "Профиль") + " (копия)",
                Url = src.Url,
                ColorTag = src.ColorTag,
                Favorite = src.Favorite,
                DnsHost = src.DnsHost
            });
            ConfigManager.Instance.Save();
            ProfileTransfer.SaveMetadata(ConfigManager.Instance.Profiles);
            LoadProfiles();
            _status.Text = "Копия профиля создана.";
        }

        private void ShowQrLink()
        {
            if (_list.SelectedItems.Count == 0) return;
            var src = _list.SelectedItems[0].Tag as ProxyProfileItem;
            string error;
            string uri = ProfileTransfer.BuildQrTransferUri(src, out error);
            if (!string.IsNullOrEmpty(error))
            {
                MessageBox.Show(this, error, "Перенос через QR-код", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Clipboard.SetText(uri);
            MessageBox.Show(
                this,
                "Безопасная ссылка для переноса профиля на Android (без паролей, токенов и device ID) скопирована в буфер обмена (" + uri.Length + " байт):\r\n\r\n" + uri,
                "QR-перенос (без секретов)",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            _status.Text = "QR-ссылка без секретов скопирована.";
        }

        private void ExportProfiles()
        {
            using (var picker = new SaveFileDialog
            {
                Title = "Экспорт профилей без секретов",
                Filter = "JSON (*.json)|*.json", DefaultExt = "json", AddExtension = true,
                FileName = "dagami-profiles-public.json"
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string json = ProfileTransfer.ExportSanitizedJson(ConfigManager.Instance.Profiles);
                    File.WriteAllText(picker.FileName, json, Encoding.UTF8);
                    _status.Text = "Профили экспортированы без секретов и ключей устройств.";
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "Ошибка экспорта: " + error.GetType().Name, "Профили", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void ImportProfiles()
        {
            using (var picker = new OpenFileDialog
            {
                Title = "Импорт профилей JSON",
                Filter = "JSON (*.json)|*.json"
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string json = File.ReadAllText(picker.FileName, Encoding.UTF8);
                    List<string> errors;
                    var bundle = ProfileTransfer.ParseAndValidate(json, out errors);
                    if (bundle == null)
                    {
                        MessageBox.Show(this, "Импорт отклонён:\r\n" + string.Join("\r\n", errors), "Профили", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    var preview = new StringBuilder();
                    preview.AppendLine("Будет импортировано профилей: " + bundle.Profiles.Count);
                    foreach (var p in bundle.Profiles)
                        preview.AppendLine("• " + p.Name + " → " + p.Scheme + "://" + p.Host + ":" + p.Port);
                    if (MessageBox.Show(this, preview.ToString(), "Предпросмотр импорта", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    foreach (var p in bundle.Profiles)
                    {
                        ConfigManager.Instance.Profiles.Add(new ProxyProfileItem
                        {
                            Name = string.IsNullOrWhiteSpace(p.Name) ? p.Host : p.Name,
                            Url = p.Scheme + "://" + p.Host + ":" + p.Port,
                            ColorTag = p.ColorTag,
                            Favorite = p.Favorite,
                            DnsHost = p.DnsHost
                        });
                    }
                    ConfigManager.Instance.Save();
                    ProfileTransfer.SaveMetadata(ConfigManager.Instance.Profiles);
                    LoadProfiles();
                    _status.Text = "Импортировано профилей: " + bundle.Profiles.Count;
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "Ошибка импорта: " + error.GetType().Name, "Профили", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }
    internal sealed class SimpleModeDialog : Form
    {
        private readonly ComboBox _servicePicker;
        private readonly Action<string> _openDiagnostics;
        private readonly Action _openRecovery;

        internal SimpleModeDialog(
            bool bridgeRunning,
            int bridgePort,
            string initialService,
            Action<string> openDiagnostics,
            Action openRecovery)
        {
            _openDiagnostics = openDiagnostics;
            _openRecovery = openRecovery;

            Text = "Dagami Agent Proxy — Простой режим";
            ClientSize = new Size(520, 382);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 10f);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 6
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            string statusText = bridgeRunning && bridgePort > 0
                ? "Подключение активно. Приложения могут работать через Dagami."
                : "Подключение сейчас остановлено. Запустите его на главном экране или проверьте состояние.";
            var statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12),
                BackColor = FluentTheme.Surface,
                ForeColor = bridgeRunning && bridgePort > 0 ? Color.FromArgb(24, 134, 75) : FluentTheme.Text,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                Text = statusText
            };
            root.Controls.Add(statusLabel, 0, 0);

            var pickerRow = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 0) };
            pickerRow.Controls.Add(new Label { Text = "Приложение:", AutoSize = true, Margin = new Padding(0, 5, 10, 0) });
            _servicePicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
            _servicePicker.Items.AddRange(new object[] { "Все сервисы", "Antigravity", "Gemini", "Cursor", "Codex", "Claude" });
            int idx = _servicePicker.Items.IndexOf(initialService ?? "");
            _servicePicker.SelectedIndex = idx >= 0 ? idx : 0;
            pickerRow.Controls.Add(_servicePicker);
            root.Controls.Add(pickerRow, 0, 1);

            var diagnose = new Button
            {
                Text = "Почему не работает? (Проверить)",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 4),
                Font = new Font("Segoe UI", 10f, FontStyle.Bold)
            };
            diagnose.Click += (s, e) =>
            {
                if (_openDiagnostics != null) _openDiagnostics(Convert.ToString(_servicePicker.SelectedItem));
            };
            root.Controls.Add(diagnose, 0, 2);

            var row3 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var recovery = new Button { Text = "Восстановление (просмотр)", Dock = DockStyle.Fill, Margin = new Padding(0, 4, 6, 4) };
            var support = new Button { Text = "Поддержка", Dock = DockStyle.Fill, Margin = new Padding(6, 4, 0, 4) };
            recovery.Click += (s, e) => { if (_openRecovery != null) _openRecovery(); };
            support.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(BugReports.Site) { UseShellExecute = true }); }
                catch (Exception err) { MessageBox.Show(this, "Не удалось открыть страницу поддержки: " + err.GetType().Name, "Поддержка", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            row3.Controls.Add(recovery, 0, 0);
            row3.Controls.Add(support, 1, 0);
            root.Controls.Add(row3, 0, 3);

            var startSimple = new CheckBox
            {
                Text = "Открывать простой режим при запуске",
                AutoSize = true,
                Checked = UiModePreference.LoadStartInSimpleMode(),
                Margin = new Padding(2, 6, 0, 0)
            };
            startSimple.CheckedChanged += (s, e) => UiModePreference.SaveStartInSimpleMode(startSimple.Checked);
            root.Controls.Add(startSimple, 0, 4);

            var advanced = new Button
            {
                Text = "Перейти в расширенный режим",
                DialogResult = DialogResult.Cancel,
                Dock = DockStyle.Bottom,
                Height = 36
            };
            root.Controls.Add(advanced, 0, 5);
            CancelButton = advanced;
            Controls.Add(root);
        }
    }
#endif
}
