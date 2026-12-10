using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DevProxyApp
{
    internal sealed class ExternalClientPreset
    {
        internal readonly string Id, Label, Address;
        internal ExternalClientPreset(string id,string label,string address) { Id=id; Label=label; Address=address; }
        public override string ToString() { return Label; }
    }

    internal sealed class ExternalConnectionProfile
    {
        internal readonly string Proxy, Dns;
        internal ExternalConnectionProfile(string proxy,string dns) { Proxy=proxy; Dns=dns; }
    }

    internal sealed class LocalProxyCandidate
    {
        internal readonly ExternalClientPreset Preset;
        internal readonly AiRoute Route;
        internal LocalProxyCandidate(ExternalClientPreset preset,AiRoute route) { Preset=preset;Route=route; }
    }

    internal static class ApplicationRuntime
    {
        internal static readonly ExternalClientPreset[] ExternalClients={
            new ExternalClientPreset("vpn","Системный VPN / TUN","direct"),
            new ExternalClientPreset("http","Локальный HTTP-прокси","http://127.0.0.1:8080"),
            new ExternalClientPreset("socks","Локальный SOCKS5-прокси","socks5://127.0.0.1:1080"),
            new ExternalClientPreset("happ","Happ","socks5://127.0.0.1:10808"),
            new ExternalClientPreset("v2rayn","v2rayN (mixed / SOCKS5)","socks5://127.0.0.1:10808"),
            new ExternalClientPreset("hiddify","Hiddify (mixed)","socks5://127.0.0.1:12334"),
            new ExternalClientPreset("clash","Mihomo / Clash Verge Rev","http://127.0.0.1:7890"),
            new ExternalClientPreset("singbox","sing-box (локальный вход)",""),
            new ExternalClientPreset("xray","Xray / V2Ray (локальный вход)",""),
            new ExternalClientPreset("nekobox","NekoBox / Nekoray","http://127.0.0.1:2080"),
            new ExternalClientPreset("shadowsocks","Shadowsocks (внешний клиент)","socks5://127.0.0.1:1080"),
            new ExternalClientPreset("hysteria","Hysteria 2 (внешний клиент)","socks5://127.0.0.1:1080")
        };

        internal static ExternalConnectionProfile ExternalProfile(string client,string address,string dns,int bridgePort)
        {
            if(!Array.Exists(ExternalClients,item=>item.Id==client))throw new ArgumentException("Выберите внешний клиент.");
            string proxy="direct";
            if(client!="vpn") {
                if(string.IsNullOrWhiteSpace(address))
                    throw new ArgumentException("Возьмите локальный HTTP- или SOCKS5-адрес из настроек внешнего клиента.");
                proxy=NormalizeCustomProxy(address,bridgePort);
                Uri uri; IPAddress ip;
                if(!UpstreamProxyDiagnostics.TryParse(proxy,out uri)||
                   !IPAddress.TryParse(uri.IdnHost.Trim('[',']'),out ip)||!IPAddress.IsLoopback(ip))
                    throw new ArgumentException("Укажите HTTP- или SOCKS-адрес на 127.0.0.1 либо [::1] и порт внешнего клиента.");
            }
            string spec=(dns??"").Trim();
            if(spec.Length!=0) {
                Uri url;
                if(spec.Length>1024||!Uri.TryCreate(spec,UriKind.Absolute,out url)||
                   (url.Scheme!="https"&&url.Scheme!="tls")||string.IsNullOrEmpty(url.Host)||url.UserInfo.Length!=0||url.Port==0)
                    throw new ArgumentException("Укажите URL DoH (https://…) или DoT (tls://…).");
                if(url.Fragment.Length>1)foreach(string addressPart in url.Fragment.Substring(1).Split(',')) {
                    IPAddress bootstrap;
                    if(!IPAddress.TryParse(addressPart,out bootstrap))throw new ArgumentException("В части после # нужны IP-адреса DNS-сервера.");
                }
            }
            return new ExternalConnectionProfile(proxy,spec.Length==0?null:spec);
        }

        internal static LocalProxyCandidate[] LocalProxyCandidates(ConfigManager config,ISet<int> ownPorts) {
            var result=new List<LocalProxyCandidate>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var preset in ExternalClients) {
                var saved=config.SavedExternalProfile(preset.Id);
                if(saved!=null)AddLocalProxy(result,seen,ownPorts,preset,saved.Proxy,saved.Dns);
            }
            foreach(var preset in ExternalClients)
                AddLocalProxy(result,seen,ownPorts,preset,preset.Address,null);
            return result.ToArray();
        }

        internal static LocalProxyCandidate[] OpenLocalProxyCandidates(LocalProxyCandidate[] candidates,CancellationToken token) {
            var open=new LocalProxyCandidate[candidates.Length];
            Parallel.For(0,candidates.Length,new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},index=>{
                if(ExternalPortOpen(candidates[index].Route.Proxy))open[index]=candidates[index];
            });
            return open.Where(candidate=>candidate!=null).ToArray();
        }

        static void AddLocalProxy(List<LocalProxyCandidate> result,HashSet<string> seen,ISet<int> ownPorts,
            ExternalClientPreset preset,string proxy,string dns) {
            Uri uri;
            IPAddress address;
            if(!UpstreamProxyDiagnostics.TryParse(proxy,out uri)||
               !IPAddress.TryParse(uri.IdnHost.Trim('[',']'),out address)||
               !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6?address.MapToIPv4():address)||
               ownPorts.Contains(uri.Port))return;
            string key=uri.Scheme+"://"+uri.GetComponents(UriComponents.HostAndPort,UriFormat.UriEscaped);
            if(!seen.Add(key))return;
            var route=new AiRoute(preset.Label+" · "+key,proxy,dns){ProfileDns=dns!=null};
            result.Add(new LocalProxyCandidate(preset,route));
        }

        internal static bool ExternalPortOpen(string proxy) {
            Uri endpoint; IPAddress address;
            if(!UpstreamProxyDiagnostics.TryParse(proxy,out endpoint)||
               !IPAddress.TryParse(endpoint.IdnHost.Trim('[',']'),out address)||!IPAddress.IsLoopback(address))return false;
            using(var socket=new TcpClient(address.AddressFamily)) {
                try {
                    var pending=socket.BeginConnect(address,endpoint.Port,null,null);
                    using(var ready=pending.AsyncWaitHandle) {
                        if(!ready.WaitOne(1000))return false;
                        socket.EndConnect(pending);
                        return true;
                    }
                } catch(SocketException) { return false; }
            }
        }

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
