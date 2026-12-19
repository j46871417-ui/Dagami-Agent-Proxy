using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public class ConfigManager

    {

        static readonly object instanceLock = new object();
        static ConfigManager instance;

        public static ConfigManager Instance

        {

            get

            {

                if (instance == null)

                {

                    lock (instanceLock)
                    {
                        if (instance == null)
                        {
                            var created = new ConfigManager();
                            created.Load();
                            instance = created;
                        }
                    }

                }

                return instance;

            }

        }

        private string _lastProxy;
        public string LastProxy {
            get { return _lastProxy; }
            set {
                if(_lastProxy!=value){ActiveAutomaticHttpsReserve=false;ActiveExternalDns=false;}
                _lastProxy=value;
            }
        }
        internal bool ActiveAutomaticHttpsReserve { get; set; }
        public string CustomProxy { get; set; }
        internal string AutomaticHttpsReserve { get; private set; }
        internal bool AutomaticHttpsFailover { get; private set; }
        internal bool ActiveExternalDns { get; set; }
        internal string SelectedExternalClient { get; private set; }
        private Dictionary<string,string[]> _externalProfiles=new Dictionary<string,string[]>();

        internal ExternalConnectionProfile SavedExternalProfile(string id) {
            string[] record;
            return id!=null&&_externalProfiles.TryGetValue(id,out record)&&record!=null&&record.Length==2?
                new ExternalConnectionProfile(record[0],record[1]):null;
        }

        internal ExternalConnectionProfile SelectedExternalProfile(string mode,string proxy) {
            var profile=mode=="custom"?SavedExternalProfile(SelectedExternalClient):null;
            return profile!=null&&profile.Proxy==proxy?profile:null;
        }

        internal ExternalConnectionProfile ExternalProfileForDraft() {
            return SelectedExternalProfile(SelectedProxyMode,SelectedProxyAddress);
        }

        internal void SaveExternalProfile(string id,string proxy,string dns,int bridgePort) {
            var profile=ApplicationRuntime.ExternalProfile(id,proxy,dns,bridgePort);
            ChangeConnection(cfg=>{
                var profiles=new Dictionary<string,string[]>(_externalProfiles);
                profiles[id]=new[]{profile.Proxy,profile.Dns};
                cfg._externalProfiles=profiles;
                cfg.SetProxySelectionDraft("custom",profile.Proxy,cfg.SavedProxyRequireGemini);
                cfg.SelectedExternalClient=id;
            });
        }

        internal bool UsesProfileDns(string proxy,string dns) {
            if(dns==null)return false;
            proxy=ApplicationRuntime.IsDirectProxyValue(proxy)?"direct":proxy;
            var profile=SelectedExternalProfile(SelectedProxyMode,proxy);
            return (ActiveExternalDns&&LastProxy==proxy&&DnsHost==dns)||(profile!=null&&profile.Dns==dns);
        }

        internal string HttpsReserveFor(string primary,bool publicProxy) {
            if(!AutomaticHttpsFailover||publicProxy||ApplicationRuntime.IsDirectProxyValue(primary)||
               string.IsNullOrEmpty(AutomaticHttpsReserve))return null;
            Uri address,backup;
            if(UpstreamProxyDiagnostics.TryParse(primary,out address)&&
               UpstreamProxyDiagnostics.TryParse(AutomaticHttpsReserve,out backup)&&address.Authority==backup.Authority&&
               address.Scheme==backup.Scheme)return null;
            return AutomaticHttpsReserve;
        }
        private Dictionary<string,string[]> _verifiedAiRoutes = new Dictionary<string,string[]>();
        const string AntigravityLaunchRouteKey = "AntigravityLaunch";
        internal AiRoute VerifiedAiRoute(string service) {
            string[] record;
            if(!_verifiedAiRoutes.TryGetValue(service,out record)||record==null||(record.Length<3||record.Length>5))return null;
            return new AiRoute("Последний рабочий маршрут",record[0],record[1],record[2]=="public") {
                ProfileDns=record.Length>=4&&record[3]!=null?(bool?)(record[3]=="profile-dns"):null
            };
        }
        internal void RememberVerifiedAiRoute(string service,AiRoute route) {
            var updated=new Dictionary<string,string[]>(_verifiedAiRoutes);
            string access=route.PublicProxy?"public":"";
            updated[service]=route.ProfileDns.HasValue
                ?new[]{route.Proxy,route.Dns,access,route.ProfileDns.Value?"profile-dns":""}
                :new[]{route.Proxy,route.Dns,access};
            _verifiedAiRoutes=updated;
        }
        const string NetworkRoutePrefix = "network:";
        static string NetworkRouteKey(string network,string service,bool systemProxy) {
            return NetworkRoutePrefix+network+":"+(systemProxy?"windows:":"app:")+service;
        }

        internal AiRoute VerifiedNetworkRoute(string network,string service,bool systemProxy) {
            if(network==null)return null;
            var route=VerifiedAiRoute(NetworkRouteKey(network,service,systemProxy));
            return route==null?null:new AiRoute("Последний рабочий маршрут этой сети",route.Proxy,route.Dns,route.PublicProxy) {
                ProfileDns=route.ProfileDns
            };
        }

        internal void RememberNetworkRoute(string network,string service,bool systemProxy,AiRoute route) {
            if(network==null)return;
            ChangeConnection(cfg=>{
                string key=NetworkRouteKey(network,service,systemProxy);
                var updated=new Dictionary<string,string[]>(cfg._verifiedAiRoutes);
                updated[key]=new[]{route.Proxy,route.Dns,route.PublicProxy?"public":"",
                    (route.ProfileDns??cfg.UsesProfileDns(route.Proxy,route.Dns))?"profile-dns":"",
                    DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                long ticks;
                var stale=updated.Where(entry=>entry.Key!=key&&entry.Key.StartsWith(NetworkRoutePrefix,StringComparison.Ordinal))
                    .OrderByDescending(entry=>entry.Value!=null&&entry.Value.Length==5&&
                        long.TryParse(entry.Value[4],out ticks)?ticks:0).Skip(31).Select(entry=>entry.Key).ToArray();
                foreach(string old in stale)updated.Remove(old);
                cfg._verifiedAiRoutes=updated;
            });
        }

        internal bool HasAntigravityLaunchRoute {
            get { return _verifiedAiRoutes.ContainsKey(AntigravityLaunchRouteKey); }
        }
        internal AiRoute AntigravityLaunchRoute() {
            var route=VerifiedAiRoute(AntigravityLaunchRouteKey);
            return route!=null&&ManagedAccess.IsProfile(route.Proxy)&&!ManagedAccess.HasActiveDevice()?null:route;
        }
        internal void SaveAntigravityLaunchRoute(AiRoute route) {
            ChangeConnection(cfg=>{
                var saved=new AiRoute(route.Name,route.Proxy,route.Dns,route.PublicProxy) {
                    ProfileDns=route.ProfileDns??cfg.UsesProfileDns(route.Proxy,route.Dns)
                };
                cfg.RememberVerifiedAiRoute(AntigravityLaunchRouteKey,saved);
                cfg.RememberVerifiedAiRoute("Antigravity",saved);
            });
        }
        internal void ClearAntigravityLaunchRoute() {
            if(!HasAntigravityLaunchRoute)return;
            ChangeConnection(cfg=>{
                var updated=new Dictionary<string,string[]>(cfg._verifiedAiRoutes);
                updated.Remove(AntigravityLaunchRouteKey);
                updated.Remove("Antigravity");
                cfg._verifiedAiRoutes=updated;
            });
        }
        internal void SaveAutomaticHttpsReserve(string proxy,bool enableFailover=false) {
            if(!string.IsNullOrEmpty(proxy)){
                Uri address;
                if(!UpstreamProxyDiagnostics.TryParse(proxy,out address)||address.Scheme!=Uri.UriSchemeHttps)
                    throw new ArgumentException("Укажите резервный прокси в формате https://имя:порт.");
            }
            ChangeConnection(cfg=>{
                cfg.AutomaticHttpsReserve=proxy;
                cfg.AutomaticHttpsFailover=enableFailover&&!string.IsNullOrEmpty(proxy);
            });
        }
        public bool PublicProxySelected { get; set; }
        public string SavedCustomProxy {
            get { return PublicProxySelected || ManagedAccess.IsProfile(LastProxy) || ActiveAutomaticHttpsReserve || string.IsNullOrWhiteSpace(LastProxy) ? CustomProxy ?? "" : LastProxy; }
        }
        internal void SelectCustomRoute(string proxy) { SelectExplicitProxy(proxy,false); }
        internal void SelectPublicRoute(string proxy) { SelectExplicitProxy(proxy,true); }

        void SelectExplicitProxy(string proxy,bool publicProxy) {
            ChangeConnection(cfg => {
                cfg.CustomProxy = publicProxy ? cfg.SavedCustomProxy : proxy;
                cfg.LastProxy = proxy;
                cfg.ActiveAutomaticHttpsReserve = false;
                cfg.ActiveExternalDns = false;
                cfg.SelectedExternalClient = null;
                cfg.PublicProxySelected = publicProxy;
                cfg.UseProxy = true;
                cfg.UseDagamiDns = false;
                cfg.SetProxySelectionDraft(publicProxy?"public":"custom",cfg.CustomProxy,cfg.SavedProxyRequireGemini);
            });
        }
        public string SavedProxyMode { get; private set; }
        public string SavedProxyAddress { get; private set; }
        public bool SavedProxyRequireGemini { get; private set; }
        public string SelectedProxyMode {
            get { return SavedProxyMode ?? (ManagedAccess.IsPaidProfile(LastProxy)?"paid":ManagedAccess.IsProfile(LastProxy) ? "key" : PublicProxySelected ? "public" : "custom"); }
        }
        public string SelectedProxyAddress {
            get { return SavedProxyMode == null ? SavedCustomProxy : SavedProxyAddress ?? ""; }
        }
        internal void SaveProxySelection(string mode, string address, bool requireGemini) {
            ChangeConnection(cfg => cfg.SetProxySelectionDraft(mode,address,requireGemini));
        }
        internal void SetProxySelectionDraft(string mode,string address,bool requireGemini) {
            if (mode != "key" && mode != "paid" && mode != "public" && mode != "custom") throw new ArgumentException("Неизвестный источник прокси.");
            if(mode!="custom"||address!=SavedProxyAddress)SelectedExternalClient=null;
            SavedProxyMode=mode;SavedProxyAddress=address;SavedProxyRequireGemini=requireGemini;
        }
        public bool UseProxy { get; set; }
        internal string SettingsPath { get { return configFile; } }
        public string LastLoadError { get; private set; }
        public string EffectiveProxy { get {
            if (!string.IsNullOrEmpty(LastLoadError)) throw new IOException(LastLoadError);
            if (!UseProxy) return "direct";
            if (ApplicationRuntime.IsDirectProxyValue(LastProxy)) return "direct";
            if (ManagedAccess.IsProfile(LastProxy)) return LastProxy;
            Uri parsed;
            if (!UpstreamProxyDiagnostics.TryParse(LastProxy, out parsed))
                throw new IOException("Прокси включён, но настройки отсутствуют или недоступны. Сохраните подключение.");
            return LastProxy;
        } }

        public bool SetSystemEnv { get; set; }

        public bool UseDagamiDns { get; set; }

        public string DnsHost { get; set; }

        public bool PrepareAntigravityClient { get; set; }

        public bool BlockAntigravityUpdates { get; set; }

        public bool DnsObfuscation { get; set; }

        public string DpiDesyncMode { get; set; }

        public List<ProxyProfileItem> Profiles { get; set; }

        public List<string> CheckedIds { get; set; }

        public List<AppTarget> CustomTargets { get; set; }

        public Dictionary<string, string> EnvironmentBackup { get; set; }

        string configDir;

        string configFile;

        string localConfigDir;

        string localConfigFile;

        public ConfigManager()

        {

            Profiles = new List<ProxyProfileItem>();

            CheckedIds = new List<string>();

            CustomTargets = new List<AppTarget>();

            EnvironmentBackup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            SetSystemEnv = true;

            UseProxy = true;
            UseDagamiDns = false;

            DnsHost = DnsProviders.MagicDnsHost;

            PrepareAntigravityClient = true;

            BlockAntigravityUpdates = false;

            // Opt in: splitting can interfere with working TLS routes.

            DnsObfuscation = false;

            DpiDesyncMode = "AutoSplit";

            LastProxy = "direct";

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            configDir = WindowsCli.StateDirectory ?? Path.Combine(appData, "devproxy");

            configFile = Path.Combine(configDir, "config.json");

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            localConfigDir = WindowsCli.StateDirectory ?? Path.Combine(localAppData, "devproxy");

            localConfigFile = Path.Combine(localConfigDir, "config.json");

        }

        public void Load()

        {

            LastLoadError = null;
            try

            {

                if (!Directory.Exists(configDir)) Directory.CreateDirectory(configDir);

                if (File.Exists(configFile))

                {

                    string content = File.ReadAllText(configFile, Encoding.UTF8);

                    ParseJsonConfig(content);

                }

                else if (!string.IsNullOrEmpty(localConfigFile) && File.Exists(localConfigFile))

                {

                    string content = File.ReadAllText(localConfigFile, Encoding.UTF8);

                    configFile = localConfigFile;
                    configDir = localConfigDir;
                    ParseJsonConfig(content);

                }

            }

            catch (Exception error) {
                LastLoadError = "Не удалось загрузить настройки подключения (" + error.GetType().Name + "). Запуск заблокирован до повторного сохранения настроек.";
                LastProxy = "";
                Logger.Log("[Config] " + LastLoadError);
                EnsureDefaultProfiles();
                return;
            }

            // Old settings without a source should start on the system route.
            if (string.IsNullOrWhiteSpace(LastProxy)) LastProxy = "direct";

            // Ensure baseline presets exist in profiles

            EnsureDefaultProfiles();

        }

        public string LastSaveError { get; private set; }
        public bool Save()

        {

            try

            {

                if (!Directory.Exists(configDir)) Directory.CreateDirectory(configDir);

                StringBuilder sb = new StringBuilder();

                sb.AppendLine("{");
                sb.AppendLine("  \"connection_policy_version\": 1,");

                sb.AppendFormat("  \"last_proxy_protected\": \"{0}\",\n", EscapeJson(ProtectString(LastProxy)));
                sb.AppendFormat("  \"public_proxy_selected\": {0},\n", PublicProxySelected ? "true" : "false");
                if (SavedProxyMode != null) {
                    sb.AppendFormat("  \"saved_proxy_mode\": \"{0}\",\n", EscapeJson(SavedProxyMode));
                    sb.AppendFormat("  \"saved_proxy_address_protected\": \"{0}\",\n", EscapeJson(ProtectString(SavedProxyAddress)));
                    sb.AppendFormat("  \"saved_proxy_require_gemini\": {0},\n", SavedProxyRequireGemini ? "true" : "false");
                }
                if (!string.IsNullOrEmpty(AutomaticHttpsReserve))
                    sb.AppendFormat("  \"automatic_https_reserve_protected\": \"{0}\",\n", EscapeJson(ProtectString(AutomaticHttpsReserve)));
                if (AutomaticHttpsFailover) sb.AppendLine("  \"automatic_https_failover\": true,");
                if (ActiveExternalDns) sb.AppendLine("  \"active_external_dns\": true,");
                if (SelectedExternalClient!=null)
                    sb.AppendFormat("  \"selected_external_client\": \"{0}\",\n", EscapeJson(SelectedExternalClient));
                if (_externalProfiles.Count>0)
                    sb.AppendFormat("  \"external_profiles_protected\": \"{0}\",\n", EscapeJson(ProtectString(new JavaScriptSerializer().Serialize(_externalProfiles))));
                if (ActiveAutomaticHttpsReserve) sb.AppendLine("  \"active_automatic_https_reserve\": true,");
                if (_verifiedAiRoutes.Count>0)
                    sb.AppendFormat("  \"verified_ai_routes_protected\": \"{0}\",\n", EscapeJson(ProtectString(new JavaScriptSerializer().Serialize(_verifiedAiRoutes))));
                string customProxy = SavedCustomProxy;
                if (!string.IsNullOrEmpty(customProxy) && customProxy != LastProxy)
                    sb.AppendFormat("  \"custom_proxy_protected\": \"{0}\",\n", EscapeJson(ProtectString(customProxy)));

                sb.AppendFormat("  \"set_system_env\": {0},\n", SetSystemEnv ? "true" : "false");

                sb.AppendFormat("  \"use_proxy\": {0},\n", UseProxy ? "true" : "false");
                sb.AppendFormat("  \"use_dagami_dns\": {0},\n", UseDagamiDns ? "true" : "false");

                sb.AppendFormat("  \"dns_host\": \"{0}\",\n", EscapeJson(DnsHost));

                sb.AppendFormat("  \"prepare_antigravity_client\": {0},\n", PrepareAntigravityClient ? "true" : "false");

                sb.AppendFormat("  \"block_antigravity_updates\": {0},\n", BlockAntigravityUpdates ? "true" : "false");

                sb.AppendFormat("  \"dns_obfuscation\": {0},\n", DnsObfuscation ? "true" : "false");

                sb.AppendFormat("  \"dpi_desync_mode\": \"{0}\",\n", EscapeJson(DpiDesyncMode ?? "AutoSplit"));

                // Checked IDs

                sb.Append("  \"checked_ids\": [");

                for (int i = 0; i < CheckedIds.Count; i++)

                {

                    sb.AppendFormat("\"{0}\"{1}", EscapeJson(CheckedIds[i]), (i < CheckedIds.Count - 1 ? ", " : ""));

                }

                sb.AppendLine("],");

                // Profiles

                sb.AppendLine("  \"profiles\": [");

                for (int i = 0; i < Profiles.Count; i++)

                {

                    sb.AppendFormat("    {{\"name\": \"{0}\", \"url_protected\": \"{1}\"}}{2}\n",

                        EscapeJson(Profiles[i].Name),

                        EscapeJson(ProtectString(Profiles[i].Url)),

                        (i < Profiles.Count - 1 ? "," : ""));

                }

                sb.AppendLine("  ],");

                sb.AppendLine("  \"environment_backup\": [");

                int envIndex = 0;

                foreach (var entry in EnvironmentBackup)

                {

                    sb.AppendFormat("    {{\"name\": \"{0}\", \"value_protected\": \"{1}\"}}{2}\n",

                        EscapeJson(entry.Key), EscapeJson(ProtectString(entry.Value)),

                        envIndex < EnvironmentBackup.Count - 1 ? "," : "");

                    envIndex++;

                }

                sb.AppendLine("  ],");

                // Custom Targets

                sb.AppendLine("  \"custom_targets\": [");

                for (int i = 0; i < CustomTargets.Count; i++)

                {

                    sb.AppendFormat("    {{\"id\": \"{0}\", \"name\": \"{1}\", \"exe\": \"{2}\"}}{3}\n",

                        EscapeJson(CustomTargets[i].Id),

                        EscapeJson(CustomTargets[i].DisplayName),

                        EscapeJson(CustomTargets[i].ExePath),

                        (i < CustomTargets.Count - 1 ? "," : ""));

                }

                sb.AppendLine("  ]");

                sb.AppendLine("}");

                SafeWriteConfig(configFile, sb.ToString());
                LastSaveError = null;
                LastLoadError = null;
                return true;
            }
            catch (Exception ex) {
                LastSaveError = "Не удалось сохранить параметры (" + ex.GetType().Name + "). Проверьте права доступа к профилю пользователя.";
                Logger.Log("[Config] " + LastSaveError);
                return false;
            }
        }
        private static void SafeWriteConfig(string path, string content)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir, ".devproxy-config-" + Guid.NewGuid().ToString("N") + ".tmp");
            try {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(content);
                    file.Write(bytes, 0, bytes.Length); file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            } finally {
                if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        public void ChangeConnection(Action<ConfigManager> update)
        {
            string proxy = LastProxy, customProxy = CustomProxy, dns = DnsHost, dpiMode = DpiDesyncMode;
            bool useProxy = UseProxy, useDns = UseDagamiDns, obfuscation = DnsObfuscation, block = BlockAntigravityUpdates;
            bool prepare = PrepareAntigravityClient, systemEnv = SetSystemEnv, publicProxy = PublicProxySelected;
            string savedMode = SavedProxyMode, savedAddress = SavedProxyAddress, reserve = AutomaticHttpsReserve;
            var verifiedAiRoutes = _verifiedAiRoutes;
            var externalProfiles = _externalProfiles;
            string externalClient = SelectedExternalClient;
            bool activeExternalDns = ActiveExternalDns, httpsFailover = AutomaticHttpsFailover;
            bool savedGemini = SavedProxyRequireGemini, activeReserve = ActiveAutomaticHttpsReserve;
            try {
                update(this);
                if (!Save()) throw new IOException(LastSaveError);
            } catch {
                PublicProxySelected = publicProxy;
                SavedProxyMode = savedMode; SavedProxyAddress = savedAddress; SavedProxyRequireGemini = savedGemini;
                AutomaticHttpsReserve = reserve; _verifiedAiRoutes = verifiedAiRoutes;
                _externalProfiles = externalProfiles; SelectedExternalClient = externalClient; AutomaticHttpsFailover = httpsFailover;
                LastProxy = proxy; ActiveAutomaticHttpsReserve = activeReserve; ActiveExternalDns = activeExternalDns; CustomProxy = customProxy; DnsHost = dns; DpiDesyncMode = dpiMode;
                UseProxy = useProxy; UseDagamiDns = useDns; DnsObfuscation = obfuscation; BlockAntigravityUpdates = block;
                PrepareAntigravityClient = prepare; SetSystemEnv = systemEnv;
                throw;
            }
        }
        void ParseJsonConfig(string json)

        {

            var selection = string.IsNullOrWhiteSpace(json) || json.Length > 1024*1024 ? null :
                new JavaScriptSerializer { MaxJsonLength=1024*1024 }.DeserializeObject(json) as Dictionary<string,object>;
            if (selection == null) throw new InvalidDataException("Некорректный файл настроек.");
            object selectedMode, selectedAddress, selectedGemini, reserve, verifiedRoutes, activeReserve;
            object external, externalRecords, activeExternal, useFailover;
            _externalProfiles = selection.TryGetValue("external_profiles_protected",out externalRecords)
                ? new JavaScriptSerializer().Deserialize<Dictionary<string,string[]>>(UnprotectString(externalRecords as string ?? "") ?? "{}")
                  ?? new Dictionary<string,string[]>()
                : new Dictionary<string,string[]>();
            string externalId=selection.TryGetValue("selected_external_client",out external)?external as string:null;
            SelectedExternalClient=SavedExternalProfile(externalId)==null?null:externalId;
            AutomaticHttpsFailover=selection.TryGetValue("automatic_https_failover",out useFailover)&&object.Equals(useFailover,true);
            AutomaticHttpsReserve = selection.TryGetValue("automatic_https_reserve_protected",out reserve) ? UnprotectString(reserve as string ?? "") : null;
            _verifiedAiRoutes = selection.TryGetValue("verified_ai_routes_protected",out verifiedRoutes)
                ? new JavaScriptSerializer().Deserialize<Dictionary<string,string[]>>(UnprotectString(verifiedRoutes as string ?? "") ?? "{}")
                  ?? new Dictionary<string,string[]>()
                : new Dictionary<string,string[]>();
            string mode = selection.TryGetValue("saved_proxy_mode",out selectedMode) ? selectedMode as string : null;
            SavedProxyMode = mode == "key" || mode == "paid" || mode == "public" || mode == "custom" ? mode : null;
            SavedProxyAddress = selection.TryGetValue("saved_proxy_address_protected",out selectedAddress) ? UnprotectString(selectedAddress as string ?? "") : null;
            SavedProxyRequireGemini = selection.TryGetValue("saved_proxy_require_gemini",out selectedGemini) && object.Equals(selectedGemini,true);
            // Protected values are preferred; legacy plaintext is read only for migration.

            Match mProtectedProxy = Regex.Match(json, @"\""last_proxy_protected\""\s*:\s*\""([^\""]*)\""");

            if (mProtectedProxy.Success)

                LastProxy = UnprotectString(UnescapeJson(mProtectedProxy.Groups[1].Value));

            else

            {

                Match mProxy = Regex.Match(json, @"\""last_proxy\""\s*:\s*\""([^\""]*)\""");

                if (mProxy.Success) LastProxy = UnescapeJson(mProxy.Groups[1].Value);

            }

            ActiveAutomaticHttpsReserve = selection.TryGetValue("active_automatic_https_reserve",out activeReserve) && object.Equals(activeReserve,true);
            ActiveExternalDns = selection.TryGetValue("active_external_dns",out activeExternal)&&object.Equals(activeExternal,true);
            Match customProxy = Regex.Match(json, @"\""custom_proxy_protected\""\s*:\s*\""([^\""]*)\""");
            if (customProxy.Success) CustomProxy = UnprotectString(UnescapeJson(customProxy.Groups[1].Value));
            // set_system_env

            Match mEnv = Regex.Match(json, @"\""set_system_env\""\s*:\s*(true|false)");

            if (mEnv.Success) SetSystemEnv = mEnv.Groups[1].Value.ToLower() == "true";

            // use_dagami_dns

            PublicProxySelected = Regex.IsMatch(json, @"""public_proxy_selected""\s*:\s*true\b");
            Match mUseProxy = Regex.Match(json, @"\""use_proxy\""\s*:\s*(true|false)");
            if (mUseProxy.Success) UseProxy = mUseProxy.Groups[1].Value.ToLower() == "true";
            Match mDns = Regex.Match(json, @"\""use_dagami_dns\""\s*:\s*(true|false)");

            if (mDns.Success) UseDagamiDns = mDns.Groups[1].Value.ToLower() == "true";

            Match mDnsHost = Regex.Match(json, @"\""dns_host\""\s*:\s*\""([^\""]+)\""");

            if (mDnsHost.Success) DnsHost = UnescapeJson(mDnsHost.Groups[1].Value);

            Match mPrepare = Regex.Match(json, @"\""prepare_antigravity_client\""\s*:\s*(true|false)");

            if (mPrepare.Success) PrepareAntigravityClient = mPrepare.Groups[1].Value == "true";

            Match mBlockUpdates = Regex.Match(json, @"\""block_antigravity_updates\""\s*:\s*(true|false)");

            if (mBlockUpdates.Success) BlockAntigravityUpdates = mBlockUpdates.Groups[1].Value == "true";

            Match mDnsObf = Regex.Match(json, @"\""dns_obfuscation\""\s*:\s*(true|false)");

            if (mDnsObf.Success) DnsObfuscation = mDnsObf.Groups[1].Value == "true";

            Match mDpiMode = Regex.Match(json, @"\""dpi_desync_mode\""\s*:\s*\""([^\""]+)\""");

            if (mDpiMode.Success) DpiDesyncMode = UnescapeJson(mDpiMode.Groups[1].Value);
            if (!Regex.IsMatch(json, @"""connection_policy_version""\s*:\s*1(?:\s*[,}])")) {
                if (DnsObfuscation || BlockAntigravityUpdates)
                    Logger.Log("[Config] Старый формат: дробление TLS и блокировка обновлений отключены. Их можно включить явно в дополнительных параметрах и сохранить.");
                DnsObfuscation = false;
                BlockAntigravityUpdates = false;
            }

            // checked_ids

            Match mChecked = Regex.Match(json, @"\""checked_ids\""\s*:\s*\[([^\]]*)\]");

            if (mChecked.Success)

            {

                CheckedIds.Clear();

                foreach (Match idMatch in Regex.Matches(mChecked.Groups[1].Value, @"\""([^\""]+)\"""))

                {

                    CheckedIds.Add(idMatch.Groups[1].Value);

                }

            }

            // profiles

            Match mProf = Regex.Match(json, @"\""profiles\""\s*:\s*\[(.*?)\]\s*,\s*\""custom", RegexOptions.Singleline);

            if (mProf.Success)

            {

                Profiles.Clear();

                foreach (Match pMatch in Regex.Matches(mProf.Groups[1].Value, @"\{\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""url_protected\""\s*:\s*\""([^\""]+)\""\s*\}"))

                {

                    Profiles.Add(new ProxyProfileItem {

                        Name = UnescapeJson(pMatch.Groups[1].Value),

                        Url = UnprotectString(UnescapeJson(pMatch.Groups[2].Value))

                    });

                }

                foreach (Match pMatch in Regex.Matches(mProf.Groups[1].Value, @"\{\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""url\""\s*:\s*\""([^\""]+)\""\s*\}"))

                {

                    Profiles.Add(new ProxyProfileItem {

                        Name = UnescapeJson(pMatch.Groups[1].Value),

                        Url = UnescapeJson(pMatch.Groups[2].Value)

                    });

                }

            }

            // custom_targets

            Match mCust = Regex.Match(json, @"\""custom_targets\""\s*:\s*\[(.*?)\]", RegexOptions.Singleline);

            if (mCust.Success)

            {

                CustomTargets.Clear();

                foreach (Match cMatch in Regex.Matches(mCust.Groups[1].Value, @"\{\s*\""id\""\s*:\s*\""([^\""]+)\""\s*,\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""exe\""\s*:\s*\""([^\""]*)\""\s*\}"))

                {

                    CustomTargets.Add(new AppTarget {

                        Id = UnescapeJson(cMatch.Groups[1].Value),

                        DisplayName = UnescapeJson(cMatch.Groups[2].Value),

                        ExePath = UnescapeJson(cMatch.Groups[3].Value),

                        IsCustom = true

                    });

                }

            }

            Match mEnvBackup = Regex.Match(json, @"\""environment_backup\""\s*:\s*\[(.*?)\]", RegexOptions.Singleline);

            if (mEnvBackup.Success)

            {

                EnvironmentBackup.Clear();

                foreach (Match entry in Regex.Matches(mEnvBackup.Groups[1].Value, @"\{\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""value_protected\""\s*:\s*\""([^\""]*)\""\s*\}"))

                    EnvironmentBackup[UnescapeJson(entry.Groups[1].Value)] = UnprotectString(UnescapeJson(entry.Groups[2].Value));

            }

        }

        public void CaptureEnvironmentBackup(IEnumerable<string> names) {
            bool created = EnvironmentBackup.Count == 0;
            if (created) foreach (string name in names)
                EnvironmentBackup[name] = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? "__DEVPROXY_NULL__";
            if (!Save()) {
                if (created) EnvironmentBackup.Clear();
                throw new IOException("Не удалось сохранить копию переменных Windows. Настройки не менялись. " + LastSaveError);
            }
        }

        public void RestoreEnvironmentBackup() {
            var before = new Dictionary<string,string>(EnvironmentBackup, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in before) {
                string value = entry.Value == "__DEVPROXY_NULL__" ? null : entry.Value;
                Environment.SetEnvironmentVariable(entry.Key, value, EnvironmentVariableTarget.User);
                Environment.SetEnvironmentVariable(entry.Key, value, EnvironmentVariableTarget.Process);
            }
            EnvironmentBackup.Clear();
            if (!Save()) {
                EnvironmentBackup = before;
                throw new IOException("Переменные возвращены, но журнал отката не закрыт. Копия сохранена. " + LastSaveError);
            }
        }

        public void AddProfileIfMissing(string name, string url)

        {

            foreach (var p in Profiles)

            {

                if (p.Url.Equals(url, StringComparison.OrdinalIgnoreCase)) return;

            }

            Profiles.Add(new ProxyProfileItem { Name = name, Url = url });

        }

        void EnsureDefaultProfiles()

        {

            AddProfileIfMissing("v2rayN / Xray HTTP (:10809)", "http://127.0.0.1:10809");

            AddProfileIfMissing("Clash / Sing-box (:7890)", "http://127.0.0.1:7890");

            AddProfileIfMissing("NekoBox / Nekoray HTTP (:2080)", "http://127.0.0.1:2080");

        }

        static string EscapeJson(string str)

        {

            if (str == null) return "";

            return str.Replace("\\", "\\\\").Replace("\"", "\\\"");

        }

        static string UnescapeJson(string str)

        {

            if (str == null) return "";

            return str.Replace("\\\"", "\"").Replace("\\\\", "\\");

        }

        static string ProtectString(string value)

        {

            if (string.IsNullOrEmpty(value)) return "";

            byte[] plain = Encoding.UTF8.GetBytes(value);

            byte[] protectedBytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

            return Convert.ToBase64String(protectedBytes);

        }

        static string UnprotectString(string value)

        {

            if (string.IsNullOrEmpty(value)) return "";

            byte[] protectedBytes = Convert.FromBase64String(value);

            byte[] plain = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);

            return Encoding.UTF8.GetString(plain);

        }

    }
}
