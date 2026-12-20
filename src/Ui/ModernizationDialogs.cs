using System;
using System.Collections.Generic;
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
        private readonly Func<DiagnosticReport> _runner;
        private readonly ListView _steps;
        private readonly TextBox _details;
        private readonly Label _summary;
        private readonly Button _rerun;
        private readonly Button _copy;
        private readonly Button _saveTxt;
        private readonly Button _saveJson;
        private DiagnosticReport _lastReport;
        private bool _running;

        internal DiagnosticCenterDialog(Func<DiagnosticReport> runner)
        {
            _runner = runner;
            Text = "Диагностика — «Почему не работает?»";
            ClientSize = new Size(820, 560);
            MinimumSize = new Size(680, 440);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 4
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            _summary = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                Text = "Готово к проверке. Секреты автоматически скрываются."
            };
            root.Controls.Add(_summary, 0, 0);

            _steps = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            _steps.Columns.Add("Статус", 95);
            _steps.Columns.Add("Этап", 210);
            _steps.Columns.Add("Время", 75);
            _steps.Columns.Add("Объяснение", 390);
            _steps.SelectedIndexChanged += (s, e) => ShowSelectedDetails();
            root.Controls.Add(_steps, 0, 1);

            _details = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                WordWrap = true, Font = new Font("Consolas", 9.5f),
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            root.Controls.Add(_details, 0, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 6, 0, 0) };
            _rerun = new Button { Text = "Запустить снова", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            _copy = new Button { Text = "Копировать отчёт", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
            _saveTxt = new Button { Text = "Сохранить .txt", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
            _saveJson = new Button { Text = "Сохранить .json", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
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

            actions.Controls.AddRange(new Control[] { _rerun, _copy, _saveTxt, _saveJson, close });
            root.Controls.Add(actions, 0, 3);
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
            _summary.Text = "Выполняется проверка этапов…";
            _steps.Items.Clear();
            _details.Clear();
            try
            {
                var report = await Task.Run(_runner);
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

        internal MonitoringDialog(LocalMonitoringHistory history, Func<LocalProxyBridge> bridgeProvider)
        {
            _history = history;
            _bridgeProvider = bridgeProvider;
            Text = "Локальный мониторинг и статистика";
            ClientSize = new Size(760, 480);
            MinimumSize = new Size(620, 380);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 4 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            top.Controls.Add(new Label { Text = "Период:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            _windowPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
            _windowPicker.Items.AddRange(new object[] { "15 мин (15m)", "1 час (1h)", "24 часа (24h)", "7 дней (7d)" });
            _windowPicker.SelectedIndex = 0;
            _windowPicker.SelectedIndexChanged += (s, e) => RenderView();
            top.Controls.Add(_windowPicker);
            top.Controls.Add(new Label { Text = "   Данные хранятся только локально (без URL и секретов).", AutoSize = true, ForeColor = FluentTheme.Muted, Margin = new Padding(8, 6, 0, 0) });
            root.Controls.Add(top, 0, 0);

            _metrics = new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(10),
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text,
                Font = new Font("Consolas", 10f)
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
                    RefreshData();
                }
            };
            bottom.Controls.AddRange(new Control[] { refresh, clear, close });
            root.Controls.Add(bottom, 0, 3);
            CancelButton = close;
            Controls.Add(root);

            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += (s, e) => RefreshData();
            Shown += (s, e) => { RefreshData(); _timer.Start(); };
            FormClosed += (s, e) => { _timer.Stop(); _timer.Dispose(); };
        }

        private void RefreshData()
        {
            if (IsDisposed || Disposing) return;
            var bridge = _bridgeProvider != null ? _bridgeProvider() : null;
            int active = bridge != null ? bridge.ActiveConnections : 0;
            long sent = bridge != null ? bridge.TotalSentBytes : 0;
            long recv = bridge != null ? bridge.TotalReceivedBytes : 0;
            _history.Record(bridge != null && bridge.ServesSelectivePac, 0, sent, recv);
            _snapshots = _history.Snapshots(active);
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
            string rate = snap.SampleCount == 0 ? "—" : (snap.SuccessRate * 100.0).ToString("0.0") + "%";
            _metrics.Text = string.Format(
                "Активных сессий: {0}    Всего соединений: {1}    Туннелей: {2}\r\n" +
                "Окно {3}: выборок {4}  ошибок {5}  успешность {6}\r\n" +
                "Трафик (снимок): ↑ {7}  ↓ {8}",
                snap.ActiveSessions, totalConn, tunnels,
                snap.WindowLabel, snap.SampleCount, snap.ErrorCount, rate,
                FormatBytes(bridge != null ? bridge.TotalSentBytes : 0),
                FormatBytes(bridge != null ? bridge.TotalReceivedBytes : 0));
            _chart.Invalidate();
        }

        private void PaintChart(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(FluentTheme.Surface);
            if (_snapshots.Count == 0) return;
            int w = _chart.ClientSize.Width;
            int h = _chart.ClientSize.Height;
            int pad = 28;
            int count = _snapshots.Count;
            int slotW = Math.Max(40, (w - pad * 2) / Math.Max(1, count));
            for (int i = 0; i < count; i++)
            {
                var snap = _snapshots[i];
                int barMaxH = Math.Max(20, h - pad * 2 - 20);
                int okH = (int)(barMaxH * snap.SuccessRate);
                int x = pad + i * slotW + 12;
                int barW = Math.Max(18, slotW - 24);
                int yBase = h - pad;
                using (var bg = new SolidBrush(FluentTheme.Pick(0xe8ebf0, 0x2f3542)))
                    g.FillRectangle(bg, x, yBase - barMaxH, barW, barMaxH);
                using (var fg = new SolidBrush(snap.ErrorCount == 0 ? FluentTheme.Accent : Color.FromArgb(204, 130, 20)))
                    g.FillRectangle(fg, x, yBase - okH, barW, okH);
                TextRenderer.DrawText(g, snap.WindowLabel + " (" + (snap.SampleCount == 0 ? "—" : (snap.SuccessRate * 100).ToString("0") + "%") + ")",
                    Font, new Rectangle(x - 10, yBase + 4, barW + 20, 20), FluentTheme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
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
            Text = "Профили подключения — импорт и экспорт";
            ClientSize = new Size(720, 440);
            MinimumSize = new Size(580, 340);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = FluentTheme.Background;
            ForeColor = FluentTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            _status = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Text = "Экспорт автоматически исключает пароли, токены и ключи устройств Dagami."
            };
            root.Controls.Add(_status, 0, 0);

            _list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
                BackColor = FluentTheme.Surface, ForeColor = FluentTheme.Text
            };
            _list.Columns.Add("Название", 240);
            _list.Columns.Add("Адрес (без пароля)", 420);
            root.Controls.Add(_list, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
            var dup = new Button { Text = "Дублировать", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var exp = new Button { Text = "Экспорт JSON…", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var imp = new Button { Text = "Импорт JSON…", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var close = new Button { Text = "Закрыть", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            dup.Click += (s, e) => DuplicateSelected();
            exp.Click += (s, e) => ExportProfiles();
            imp.Click += (s, e) => ImportProfiles();
            actions.Controls.AddRange(new Control[] { dup, exp, imp, close });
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
            foreach (var p in cfg.Profiles)
            {
                string display = ManagedAccess.IsProfile(p.Url) ? "[управляемый профиль — скрыт]" : Logger.Redact(p.Url ?? "");
                _list.Items.Add(new ListViewItem(new[] { p.Name ?? "", display }) { Tag = p });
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
            ConfigManager.Instance.Profiles.Add(new ProxyProfileItem { Name = (src.Name ?? "Профиль") + " (копия)", Url = src.Url });
            ConfigManager.Instance.Save();
            LoadProfiles();
            _status.Text = "Копия профиля создана.";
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
                            Url = p.Scheme + "://" + p.Host + ":" + p.Port
                        });
                    }
                    ConfigManager.Instance.Save();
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
#endif
}
