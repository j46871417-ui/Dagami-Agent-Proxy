using System;
using System.IO;
using System.Text;

namespace DevProxyApp
{
    internal static class ApplicationRuntime
    {
        internal static AppTarget Register(ConfigManager config,string executable,string label)
        {
            string path=Path.GetFullPath(executable);
            string extension=Path.GetExtension(path).ToLowerInvariant();
            if(Array.IndexOf(new[]{".exe",".cmd",".bat",".ps1"},extension)<0||!File.Exists(path))
                throw new ArgumentException("Укажите существующий файл EXE, CMD, BAT или PS1.");
            string name=string.IsNullOrWhiteSpace(label)?Path.GetFileNameWithoutExtension(path):label.Trim();
            if(name.Length>80||Array.Exists(name.ToCharArray(),char.IsControl))
                throw new ArgumentException("Введите название приложения длиной до 80 символов.");
            string id="custom-"+AntigravityIntegration.Hash(Encoding.UTF8.GetBytes(path.ToLowerInvariant())).Substring(0,16);
            var target=config.CustomTargets.Find(item=>item.Id==id);
            bool added=target==null;
            if(added){target=new AppTarget{Id=id,ExePath=path,IsCustom=true};config.CustomTargets.Add(target);}
            string oldName=target.DisplayName;
            target.DisplayName=name;
            if(config.Save())return target;
            if(added)config.CustomTargets.Remove(target);else target.DisplayName=oldName;
            throw new IOException("Не удалось сохранить приложение. "+config.LastSaveError);
        }

        internal static bool IsDirectProxyValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            return v.Equals("direct", StringComparison.OrdinalIgnoreCase) ||
                   v.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                   v.Equals("прямой", StringComparison.OrdinalIgnoreCase) ||
                   v.Equals("прямое", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasConfiguredConnection(string proxyValue, bool smartDnsEnabled, bool useProxy = true)
        {
            Uri parsed;
            if (useProxy && ManagedAccess.IsProfile(proxyValue)) return ManagedAccess.HasActiveDevice();
            if (useProxy && (UpstreamProxyDiagnostics.TryParse(proxyValue, out parsed) || IsDirectProxyValue(proxyValue))) return true;
            return smartDnsEnabled||!useProxy;
        }

        internal sealed class AppFileCheck {
            public bool Installed, IsCommand, CanRepairLauncher, LauncherReadFailed;
            public string Launcher, ClientStatus;
        }

        internal static AppFileCheck CheckAppFiles(AppTarget target)
        {
            var result = new AppFileCheck { Installed = target.IsInstalled, IsCommand = NativeCliApps.IsCommandTarget(target) };
            string label = result.IsCommand ? "Команда CLI" : "Ярлыки";
            string issue;
            try {
                int count = result.IsCommand ? NativeCliApps.Current.VerifiedCount(target.Id, out issue) :
                    NativeShortcuts.Current.VerifiedCount(target.Id, target, out issue);
                result.CanRepairLauncher = issue != null;
                result.Launcher = label + " · " + (issue ?? (count == 0 ? "обычный запуск" : "настроен запуск через Dagami"));
            } catch (Exception error) {
                Logger.Log("[App check] " + BugReports.Clean(error.ToString()));
                result.Launcher = label + " · не удалось прочитать настройки.";
                result.LauncherReadFailed = true;
            }
            if (result.Installed && AntigravityIntegration.Supports(target.ExePath))
                result.ClientStatus = AntigravityIntegration.ClientPreparationStatus(target.ExePath);
            return result;
        }

        internal static string NormalizeCustomProxy(string raw, int bridgePort)
        {
            string value = (raw ?? "").Trim();
            if (IsDirectProxyValue(value)) return "direct";
            if (!value.Contains("://") && value.Contains(":")) value = "http://" + value;
            Uri proxy;
            if (value.Length > 2048 || !UpstreamProxyDiagnostics.TryParse(value, out proxy) || UpstreamProxyDiagnostics.IsDnsEndpointMistakenForProxy(value))
                throw new ArgumentException("Укажите HTTP, HTTPS, SOCKS4/4a, SOCKS5 или socks5s:// для SOCKS5 поверх TLS. Для системного VPN введите direct.");
            if (LocalProxyBridge.IsBridgeEndpoint(proxy, bridgePort))
                throw new ArgumentException("Этот порт занят мостом Dagami. Введите порт вашего прокси.");
            return value;
        }

    }
}
