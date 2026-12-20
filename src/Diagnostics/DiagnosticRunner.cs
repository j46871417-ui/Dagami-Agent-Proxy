using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public sealed class DiagnosticStep
    {
        public string Stage { get; set; }
        public string Status { get; set; } // "ok", "warning", "error", "skipped"
        public long DurationMs { get; set; }
        public string Explanation { get; set; }
        public string TechnicalDetails { get; set; }
        public string RecommendedAction { get; set; }
    }

    public sealed class DiagnosticReport
    {
        public string Target { get; set; }
        public string GeneratedUtc { get; set; }
        public string OverallStatus { get; set; }
        public List<DiagnosticStep> Steps { get; set; }

        public DiagnosticReport()
        {
            Steps = new List<DiagnosticStep>();
        }

        public string ToRedactedText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Dagami Agent Proxy - Diagnostics (" + Logger.Redact(Target ?? "") + ")");
            sb.AppendLine("Generated: " + GeneratedUtc);
            sb.AppendLine("Overall: " + OverallStatus);
            sb.AppendLine();
            foreach (var step in Steps)
            {
                sb.AppendLine("[" + (step.Status ?? "unknown").ToUpperInvariant() + "] " + step.Stage + " (" + step.DurationMs + " ms)");
                if (!string.IsNullOrEmpty(step.Explanation))
                    sb.AppendLine("  " + Logger.Redact(step.Explanation));
                if (!string.IsNullOrEmpty(step.TechnicalDetails))
                    sb.AppendLine("  Details: " + Logger.Redact(step.TechnicalDetails));
                if (!string.IsNullOrEmpty(step.RecommendedAction))
                    sb.AppendLine("  Action: " + Logger.Redact(step.RecommendedAction));
            }
            return sb.ToString();
        }

        public string ToRedactedJson()
        {
            var sanitized = new DiagnosticReport
            {
                Target = Logger.Redact(Target ?? ""),
                GeneratedUtc = GeneratedUtc,
                OverallStatus = OverallStatus
            };
            foreach (var step in Steps)
            {
                sanitized.Steps.Add(new DiagnosticStep
                {
                    Stage = step.Stage,
                    Status = step.Status,
                    DurationMs = step.DurationMs,
                    Explanation = Logger.Redact(step.Explanation ?? ""),
                    TechnicalDetails = Logger.Redact(step.TechnicalDetails ?? ""),
                    RecommendedAction = Logger.Redact(step.RecommendedAction ?? "")
                });
            }
            return new JavaScriptSerializer().Serialize(sanitized);
        }
    }

    // Read-only step-by-step "Why is it not working?" diagnostic runner.
    public static class DiagnosticRunner
    {
        public static DiagnosticReport Run(string target, int bridgePort, bool bridgeRunning, string lastError)
        {
            var report = new DiagnosticReport
            {
                Target = string.IsNullOrWhiteSpace(target) ? "Все сервисы" : target.Trim(),
                GeneratedUtc = DateTime.UtcNow.ToString("o"),
                OverallStatus = "ok"
            };

            RunStep(report, "Сетевое подключение", delegate
            {
                bool available = NetworkInterface.GetIsNetworkAvailable();
                return available
                    ? Ok("Сетевой интерфейс активен.", "NetworkInterface.GetIsNetworkAvailable=true")
                    : Error("Сеть недоступна.", "NetworkInterface.GetIsNetworkAvailable=false", "Проверьте Wi-Fi/Ethernet или VPN.");
            });

            RunStep(report, "Системные компоненты", delegate
            {
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                bool psOk = File.Exists(ps);
                return psOk
                    ? Ok("PowerShell доступен для операций DNS.", "powershell.exe present")
                    : Warning("PowerShell не найден в стандартном каталоге.", "missing powershell.exe", "Проверьте системную установку Windows PowerShell.");
            });

            RunStep(report, "Состояние DNS и журнала", delegate
            {
                string stateErr = SystemDnsManager.EncryptedDnsStateError();
                if (!string.IsNullOrEmpty(stateErr))
                    return Error("Состояние зашифрованного DNS повреждено или недоступно.", stateErr, "Выполните предпросмотр восстановления в разделе восстановления.");
                bool active = SystemDnsManager.EncryptedDnsActive();
                return Ok(active ? "Активно управление системным DNS." : "Системный DNS не удерживается Dagami.", "EncryptedDnsActive=" + active);
            });

            RunStep(report, "Выбранный профиль", delegate
            {
                var cfg = ConfigManager.Instance;
                if (cfg == null)
                    return Error("Конфигурация не загружена.", "ConfigManager.Instance=null", "Проверьте права на каталог настроек.");
                if (!string.IsNullOrEmpty(cfg.LastLoadError))
                    return Error("Ошибка чтения конфигурации.", Logger.Redact(cfg.LastLoadError), "Проверьте файл настроек или восстановите резервную копию.");
                string mode = cfg.UseProxy ? "proxy-enabled" : "direct";
                if (cfg.UseProxy && string.IsNullOrWhiteSpace(cfg.LastProxy))
                    return Error("Прокси включён, но адрес сервера не указан.", "mode=proxy-enabled address=empty", "Выберите профиль или укажите адрес прокси.");
                return Ok("Профиль загружен корректно.", "mode=" + mode + " dns=" + (string.IsNullOrWhiteSpace(cfg.DnsHost) ? "system" : "configured"));
            });

            RunStep(report, "Конфликтующие настройки окружения", delegate
            {
                var setVars = new List<string>();
                foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" })
                {
                    string upper = Environment.GetEnvironmentVariable(name);
                    string lower = Environment.GetEnvironmentVariable(name.ToLowerInvariant());
                    if (!string.IsNullOrWhiteSpace(upper) && !string.IsNullOrWhiteSpace(lower) && upper != lower)
                    {
                        return Warning(
                            "Обнаружено расхождение регистра переменной " + name + ".",
                            name + " и " + name.ToLowerInvariant() + " заданы разными значениями (значения скрыты).",
                            "Удалите конфликтующие глобальные переменные прокси.");
                    }
                    if (!string.IsNullOrWhiteSpace(upper)) setVars.Add(name);
                    else if (!string.IsNullOrWhiteSpace(lower)) setVars.Add(name.ToLowerInvariant());
                }
                if (setVars.Count > 0)
                    return Warning(
                        "В окружении процесса заданы переменные прокси.",
                        "variables=" + string.Join(",", setVars.ToArray()),
                        "Убедитесь, что они не конфликтуют с выбранным профилем Dagami.");
                return Ok("Конфликтующих переменных прокси не обнаружено.", "env-proxy=none");
            });

            RunStep(report, "Локальный мост", delegate
            {
                if (!bridgeRunning || bridgePort <= 0)
                    return Warning("Локальный мост сейчас не запущен.", "running=" + bridgeRunning + " port=" + bridgePort, "Запустите подключение с главной страницы.");
                long probeMs;
                string probeErr;
                bool reachable = ProbeLoopbackPort(bridgePort, 250, out probeMs, out probeErr);
                if (!reachable)
                    return Error(
                        "Локальный мост не принимает TCP-соединения.",
                        "127.0.0.1:" + bridgePort + " error=" + probeErr,
                        "Перезапустите подключение или проверьте антивирус/брандмауэр.");
                return Ok(
                    "Локальный мост слушает и принимает loopback-подключения.",
                    "127.0.0.1:" + bridgePort + " tcpConnectMs=" + probeMs);
            });

            RunStep(report, "Результат последней операции", delegate
            {
                if (!string.IsNullOrWhiteSpace(lastError))
                    return Warning("Последняя операция завершилась с ошибкой.", Logger.Redact(lastError), "Повторите проверку или запустите восстановление.");
                return Ok("Ошибок в последней операции не зафиксировано.", "lastError=none");
            });

            RunStep(report, "Предпросмотр восстановления", delegate
            {
                var preview = RecoveryTool.PreviewDns();
                int pending = 0;
                int skipped = 0;
                foreach (var item in preview)
                {
                    if (item.ProposedAction == "restore") pending++;
                    else if (item.ProposedAction == "skip") skipped++;
                }
                if (pending > 0 || skipped > 0)
                    return Warning("Есть записи в журнале восстановления DNS.", "restore=" + pending + " skip=" + skipped, "Откройте предпросмотр восстановления перед применением.");
                return Ok("Незавершённых операций восстановления DNS нет.", "entries=" + preview.Count);
            });

            foreach (var step in report.Steps)
            {
                if (step.Status == "error") { report.OverallStatus = "error"; break; }
                if (step.Status == "warning" && report.OverallStatus == "ok") report.OverallStatus = "warning";
            }
            return report;
        }

        public static bool ProbeLoopbackPort(int port, int timeoutMs, out long elapsedMs, out string error)
        {
            elapsedMs = 0;
            error = "";
            if (port <= 0 || port > 65535)
            {
                error = "invalid-port";
                return false;
            }
            var sw = Stopwatch.StartNew();
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(Math.Max(50, timeoutMs)))
                    {
                        error = "timeout";
                        return false;
                    }
                    client.EndConnect(ar);
                    sw.Stop();
                    elapsedMs = sw.ElapsedMilliseconds;
                    return true;
                }
            }
            catch (SocketException ex)
            {
                sw.Stop();
                error = ex.SocketErrorCode.ToString();
                return false;
            }
            catch (Exception ex)
            {
                sw.Stop();
                error = ex.GetType().Name;
                return false;
            }
        }

        private static void RunStep(DiagnosticReport report, string stage, Func<DiagnosticStep> action)
        {
            var sw = Stopwatch.StartNew();
            DiagnosticStep step;
            try
            {
                step = action();
            }
            catch (Exception error)
            {
                step = Error("Этап завершился с ошибкой.", error.GetType().Name + ": " + Logger.Redact(error.Message), "Сохраните отчёт и проверьте права доступа.");
            }
            sw.Stop();
            step.Stage = stage;
            step.DurationMs = sw.ElapsedMilliseconds;
            report.Steps.Add(step);
        }

        private static DiagnosticStep Ok(string explanation, string details)
        {
            return new DiagnosticStep { Status = "ok", Explanation = explanation, TechnicalDetails = details, RecommendedAction = "" };
        }

        private static DiagnosticStep Warning(string explanation, string details, string action)
        {
            return new DiagnosticStep { Status = "warning", Explanation = explanation, TechnicalDetails = details, RecommendedAction = action };
        }

        private static DiagnosticStep Error(string explanation, string details, string action)
        {
            return new DiagnosticStep { Status = "error", Explanation = explanation, TechnicalDetails = details, RecommendedAction = action };
        }
    }
}
