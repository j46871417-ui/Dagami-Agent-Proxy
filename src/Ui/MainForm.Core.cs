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
#if !DAGAMI_CLI
using System.Drawing;
using System.Windows.Forms;
#endif

namespace DevProxyApp
{
#if !DAGAMI_CLI
    public partial class MainForm : Form

    {

        private int _bridgePort = 0;

        private NotifyIcon _trayIcon;

        private ContextMenu _trayMenu;

        private LocalProxyBridge _rescueBridge;
        private AiRoute _rescueAiRoute;

        private Process _activeSessionProc;

        private JobObjectManager _activeJobMgr;

        private List<AppTarget> _cachedTargets = new List<AppTarget>();

        private readonly List<string> _logQueue = new List<string>();

        private readonly object _logLock = new object();

        private readonly bool _preview;

        private readonly bool _shortcutSession;

        private readonly string _shortcutTargetId;

        private bool _exitRequested;

        private readonly bool _startInTray;

        public MainForm(string shortcutTargetId = null, bool shortcutSession = false, bool preview = false, bool startInTray = false)

        {

            _preview = preview;

            _startInTray = startInTray;

            _shortcutTargetId = shortcutTargetId;

            _shortcutSession = shortcutSession;

            this.ShowInTaskbar = false;

            this.Opacity = 0;

            if (!preview) {
                InitLogging();
                _activationKeySaved = ManagedAccess.ReadDeferredKey() != null;
            }

            BuildFluentUi();

            if(_startInTray) { Opacity=0; ShowInTaskbar=false; }

            if (!preview) InitTray();

        }

        protected override void OnLoad(EventArgs e)

        {

            base.OnLoad(e);

            if (!_preview && _startInTray) BeginInvoke(new Action(InitializeBackgroundWork));

            if (_shortcutSession)

            {

                this.Opacity = 0;

                this.ShowInTaskbar = false;

                this.Hide();

                BeginInvoke(new Action(StartShortcutSession));

            }

        }

        protected override void OnShown(EventArgs e) {

            base.OnShown(e);

            if (_startInTray) Hide();
            else if (_preview) BeginInvoke(new Action(RefreshNativeTargets));
            else if (!_shortcutSession) BeginInvoke(new Action(InitializeBackgroundWork));

        }

        protected override void OnFormClosing(FormClosingEventArgs e)

        {

            if (e.CloseReason == CloseReason.UserClosing && !_exitRequested) {

                e.Cancel = true;

                Hide();

                Logger.Log("[Session] Window hidden; proxy remains active in the tray.");

            }

            base.OnFormClosing(e);

        }

        protected override void OnFormClosed(FormClosedEventArgs e)

        {

            DisableWindowsProxyOnBridgeStop();
            try {ProxyEngine.ClearSystemEnvironment();}catch(Exception failure){Logger.Log("[Exit recovery] "+failure.GetType().Name);}
            DisposeNativeSessions();

            if (_rescueBridge != null) _rescueBridge.Dispose();

            if (_trayIcon != null) _trayIcon.Dispose();
            if (_trayMenu != null) { _trayMenu.Dispose(); _trayMenu = null; }

            if (_sessionRefreshTimer != null) _sessionRefreshTimer.Dispose();

            Logger.OnLog = null;

            if(_updateTimer!=null)_updateTimer.Dispose();

            base.OnFormClosed(e);

        }

        private void InitLogging()

        {

            Logger.OnLog = (timestamp, message) => {

                lock (_logLock)

                {

                    _logQueue.Add(timestamp.ToString("HH:mm:ss") + " " + message);

                    if (_logQueue.Count > 1000) _logQueue.RemoveAt(0);
                    if (!_showNativeLog || _logUpdateQueued || !IsHandleCreated || IsDisposed) return;
                    _logUpdateQueued = true;
                }
                try { BeginInvoke(new Action(FlushNativeLog)); }
                catch (InvalidOperationException) { lock (_logLock) _logUpdateQueued = false; }
            };

        }

        private void InitTray()

        {

            _trayMenu = new ContextMenu();

            _trayMenu.MenuItems.Add(new MenuItem("Открыть Dagami Agent Proxy", (s, e) => ShowNativeWindow()));

            _trayMenu.MenuItems.Add("-");

            _trayMenu.MenuItems.Add(new MenuItem("Восстановить обычный интернет", (s,e)=>OpenRecovery(false)));
            _trayMenu.MenuItems.Add(new MenuItem("Удалить Dagami", (s,e)=>OpenRecovery(true)));
            _trayMenu.MenuItems.Add(new MenuItem("Тест прокси-соединения", (s, e) => DoTestProxy()));

            _trayMenu.MenuItems.Add(new MenuItem("Пересканировать IDE", (s, e) => RefreshNativeTargets()));

            _trayMenu.MenuItems.Add("-");

            _trayMenu.MenuItems.Add(new MenuItem("Выход", (s, e) => ExitApplication()));

            _trayIcon = new NotifyIcon();

            _trayIcon.Text = Brand.Name;

            try { _trayIcon.Icon = CreateAppIcon(); } catch { _trayIcon.Icon = SystemIcons.Application; }

            _trayIcon.ContextMenu = _trayMenu;

            _trayIcon.Visible = true;

            _trayIcon.DoubleClick += (s, e) => ShowNativeWindow();

        }

        private Icon CreateAppIcon() { return Brand.LoadIcon(); }

        private bool _backgroundWorkStarted;

        private void InitializeBackgroundWork()
        {
            if (_backgroundWorkStarted || IsDisposed) return;
            _backgroundWorkStarted = true;
            DnsProviders.Initialize();
            RefreshNativeTargets();
            StartUpdateChecks();
            if (_bridgePort == 0) StartRescueBridge();
            System.Threading.Tasks.Task.Run(() => {
                try {
                    int p = _bridgePort > 0 ? _bridgePort : 53200;
                    var updated = BrowserExtensionManager.AutoUpdateInstalled(p, false);
                    foreach (var note in updated) Logger.Log("[Extension] " + note);
                } catch (Exception ex) {
                    Logger.Trace("[Extension] Auto-update: " + ex.Message);
                }
            });
            UpdateNativeStatus();
        }

        private void StartRescueBridge(int preferredPort = 53200, AiRoute candidate = null)

        {

            try

            {

                var settings = ConfigManager.Instance;
                string proxyUrl = candidate == null ? settings.EffectiveProxy : candidate.Proxy ?? "direct";
                string dnsHost = candidate == null ? (settings.UseDagamiDns ? settings.DnsHost : null) : candidate.Dns;
                if (ManagedAccess.IsProfile(proxyUrl) && !ManagedAccess.HasActiveDevice()) return;
                if (ApplicationRuntime.IsDirectProxyValue(proxyUrl)) proxyUrl = "direct";

                if (UpstreamProxyDiagnostics.IsDnsEndpointMistakenForProxy(proxyUrl))

                {

                    Logger.Log("[!] В поле прокси указан DNS-сервер. Укажите адрес HTTP-, HTTPS- или SOCKS-прокси или выберите прямой режим.");

                    return;

                }

                if (proxyUrl == null)

                    return;

                if (!string.IsNullOrEmpty(proxyUrl))

                {

                    if (!proxyUrl.Equals("direct", StringComparison.OrdinalIgnoreCase))

                    {

                        Uri parsedProxy;

                        if (!ManagedAccess.IsProfile(proxyUrl) && !TryParseSupportedProxy(proxyUrl, out parsedProxy))

                        {

                            Logger.Log("[-] Укажите корректный адрес HTTP-, HTTPS- или SOCKS-прокси.");

                            return;

                        }

                    }

                    if (dnsHost != null && !ManagedAccess.IsProfile(proxyUrl)) DnsProviders.Initialize();
                    _rescueBridge = new LocalProxyBridge();

                    if (_rescueBridge.StartProfile(preferredPort,proxyUrl,dnsHost,(candidate==null?null:candidate.ProfileDns)??settings.UsesProfileDns(proxyUrl,dnsHost)))

                    {

                        _bridgePort = _rescueBridge.BoundPort;
                        bool isPublic = candidate == null ? settings.UseProxy && settings.PublicProxySelected : candidate.PublicProxy;
                        _rescueAiRoute = new AiRoute("Текущий маршрут", proxyUrl, dnsHost, isPublic);
                        if(candidate==null)_rescueBridge.ConfigureHttpsReserve(SessionHttpsReserve(settings,proxyUrl,isPublic));

                        Logger.Log("[+] Спасательный мост запущен на 127.0.0.1:" + _bridgePort);

                        var dpiMode = DpiDesyncStream.ParseMode(ConfigManager.Instance.DpiDesyncMode);

                        if (dnsHost != null && !ManagedAccess.IsProfile(proxyUrl) && ConfigManager.Instance.DnsObfuscation && dpiMode == DpiDesyncMode.ExternalEngine) {

                            string dpiError;

                            if (!DpiEngineManager.StartExternal(out dpiError)) Logger.Log("[DPI] " + dpiError);

                            else Logger.Log("[DPI] Запущен внешний движок обхода DPI.");

                        }

                    }

                }

            }

            catch (Exception ex)

            {

                Logger.Log("[-] Ошибка запуска моста: " + ex.Message);

            }

        }

        private void StartShortcutSession()

        {

            string error = HandleShortcutRequest(new NativeLaunchRequest { TargetId = _shortcutTargetId, ShortcutKey = InitialShortcutKey });

            if (!string.IsNullOrEmpty(error)) {

                MessageBox.Show(error, Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);

                ExitApplication();

            }

        }

        private void KillConflictingProcesses(AppTarget target, string executable)
        {
            NativeLogin.StopExactExecutables(ApplicationSupport.RelatedExecutables(target));
        }

        private bool LaunchTarget(AppTarget target, out string error) { return LaunchTarget(target, "", null, out error); }

        private bool LaunchTarget(AppTarget target, string originalArguments, string originalDirectory, out string error)

        {

            error = null;

            if (target == null || string.IsNullOrEmpty(target.ExePath) || !File.Exists(target.ExePath))

            {

                error = "Исполняемый файл приложения не найден.";

                return false;

            }

            NativeSession session;

            _nativeSessions.TryGetValue(target.Id, out session);

            bool reuse = session != null && session.RunningProcess != null;

            if (reuse && string.IsNullOrWhiteSpace(originalArguments)) {

                _activeSessionProc = session.RunningProcess; _activeJobMgr = session.Job;

                FocusSession(_activeSessionProc); Logger.Log("[Shortcut] Уже работающая сессия: " + target.DisplayName); return true;

            }

            LocalProxyBridge pendingBridge=null;
            try

            {

                bool antigravity = AntigravityIntegration.UsesLaunchRoute(target.ExePath);
                var config = ConfigManager.Instance;
                if(!string.IsNullOrEmpty(config.LastLoadError)){error=config.LastLoadError;return false;}
                var launchRoute = !reuse && antigravity ? config.AntigravityLaunchRoute() : null;
                var scopedRoute = reuse && antigravity && session.PrivateBridge!=null ? session.ModelRoute : launchRoute;
                if(launchRoute==null&&(!reuse||session.PrivateBridge==null)) {
                    string sharedUpstream=config.EffectiveProxy;
                    if(_bridgePort<=0)RestartRescueBridge();
                    if(_bridgePort<=0) {
                        error=ManagedAccess.IsProfile(sharedUpstream)&&!ManagedAccess.HasActiveDevice()
                            ?"Откройте Dagami и привяжите устройство через Telegram в разделе «Подключение»."
                            :"Не удалось запустить прокси. Проверьте подключение в Dagami.";
                        return false;
                    }
                }
                bool gemini = AppProxyPolicy.IsGemini(target);

                string executable = AppProxyPolicy.Executable(target);

                try {
                    if(!reuse && (IsElectronTarget(target)||gemini||ApplicationSupport.Kind(target)=="jetbrains"||ApplicationSupport.Kind(target)=="opencode-desktop"))
                        foreach(string path in ApplicationSupport.RelatedExecutables(target))NativeLogin.RequireStopped(path);
                } catch (InvalidOperationException ex) {
                    bool canPrompt = Application.OpenForms.Count > 0 && Environment.UserInteractive;
                    if (canPrompt) {
                        var res = MessageBox.Show(ex.Message + "\n\nЗавершить работающие процессы и продолжить запуск через Dagami?",
                            "Приложение уже запущено", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                        if (res == DialogResult.Yes) {
                            try {
                                KillConflictingProcesses(target, executable);

                            } catch (Exception killEx) {
                                error = "Не удалось завершить процессы: " + killEx.Message;
                                return false;
                            }
                        } else {
                            error = ex.Message;
                            return false;
                        }
                    } else {
                        error = ex.Message;
                        return false;
                    }
                }

                string modelPreparation = ConfigManager.Instance.PrepareAntigravityClient
                    ? "результат подготовки неизвестен" : "внешний режим (файлы приложения не меняются)";
                if (AntigravityIntegration.Supports(target.ExePath) && !reuse && ConfigManager.Instance.PrepareAntigravityClient)

                {

                    var preparation=AntigravityIntegration.PrepareClient(target.ExePath);
                    modelPreparation = preparation.Complete ? "клиент подготовлен" :
                        preparation.Prepared ? "клиент подготовлен частично" : "подготовка не выполнена";

                    if(preparation.Complete)_nativeClientNotices.Remove(target.Id);

                    else _nativeClientNotices[target.Id]=preparation.Message;

                    Logger.Log("[Antigravity] " + preparation.Message);

                }

                string localProxy = "http://127.0.0.1:" + _bridgePort;
                if(reuse&&session.PrivateBridge!=null)localProxy="http://127.0.0.1:"+session.PrivateBridge.BoundPort;
                else if(launchRoute!=null) {
                    pendingBridge=AutomaticAiRoute.StartAntigravityBridge(launchRoute);
                    if(pendingBridge==null) {
                        error="Не удалось запустить сохранённый маршрут Antigravity. Повторите автоподбор для Antigravity.";
                        return false;
                    }
                    localProxy="http://127.0.0.1:"+pendingBridge.BoundPort;
                    Logger.Log("[Antigravity] Используется отдельный маршрут, сохранённый автоподбором.");
                }
                else if(gemini) {
                    var route=ConfigManager.Instance;
                    string upstream=route.EffectiveProxy,dns=route.UseDagamiDns?route.DnsHost:null;
                    pendingBridge=AppProxyPolicy.CreateGeminiBridge(target,route.UseProxy,upstream,dns,
                        route.UsesProfileDns(upstream,dns),SessionHttpsReserve(route,upstream,route.PublicProxySelected));
                    if(pendingBridge!=null)localProxy="http://127.0.0.1:"+pendingBridge.BoundPort;
                }

                var psi = new ProcessStartInfo(executable);

                psi.UseShellExecute = false;

                psi.WorkingDirectory = string.IsNullOrEmpty(originalDirectory) ? Path.GetDirectoryName(target.ExePath) : Environment.ExpandEnvironmentVariables(originalDirectory);
                string packageRoot=ApplicationDiscovery.CodexPackageRoot(target);
                if(packageRoot!=null && (string.IsNullOrWhiteSpace(originalDirectory) ||
                    string.Equals(psi.WorkingDirectory.TrimEnd('\\'),packageRoot,StringComparison.OrdinalIgnoreCase) ||
                    psi.WorkingDirectory.StartsWith(packageRoot+"\\",StringComparison.OrdinalIgnoreCase))) {
                    psi.WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }

                psi.Arguments = originalArguments ?? "";

                if(NativeCliApps.IsConsoleTarget(target)) {

                    // GUI launch gets a real console; ordinary command launch

                    // uses NativeCliApps.Run and retains the caller's console.

                    if (string.IsNullOrEmpty(originalDirectory)) psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    psi=NativeCliApps.CreateStart(executable,NativeCliApps.SplitArguments(originalArguments),localProxy,psi.WorkingDirectory);
                    if (string.IsNullOrEmpty(originalArguments) && string.IsNullOrEmpty(originalDirectory) && NativeCliApps.UsesCommandShim(target)) {
                        string cmdLine = string.IsNullOrEmpty(psi.Arguments) ? NativeShortcuts.Quote(psi.FileName) : (NativeShortcuts.Quote(psi.FileName) + " " + psi.Arguments);
                        psi.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                        psi.Arguments = "/d /k \"" + cmdLine + "\"";
                    }

                }

                string noProxy = "localhost,127.0.0.1,::1";

                foreach (string name in new string[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })

                    psi.EnvironmentVariables[name] = localProxy;

                psi.EnvironmentVariables["NO_PROXY"] = noProxy;

                psi.EnvironmentVariables["no_proxy"] = noProxy;

                // Support a server already prepared by an external unlocker too.

                psi.EnvironmentVariables["AG_LS_PROXY"] = localProxy;

                psi.EnvironmentVariables["AGY_PROXY_URL"] = localProxy;

                psi.EnvironmentVariables["agy_proxy_url"] = localProxy;

                psi.EnvironmentVariables["DEVPROXY_DNS_HOST"] = scopedRoute==null?config.DnsHost:scopedRoute.Dns??"";

                if(!NativeCliApps.IsConsoleTarget(target))ApplicationSupport.ConfigureLaunch(target,psi,localProxy);

                // A previous patch may contain the old/default bridge port.

                // Refresh it before each managed start, never upstream credentials.

                ApplicationSupport.ResolveSettings(target);

                if(scopedRoute==null&&!string.IsNullOrEmpty(target.ConfigPath) && File.Exists(target.ConfigPath+".devproxy.bak")) {
                    string settingsMessage;
                    if(!ProxyEngine.ApplyProxyToTarget(target,localProxy,out settingsMessage)) {
                        Logger.Log("[!] Предупреждение: не удалось обновить " + target.ConfigPath + ": " + settingsMessage + ". Запуск продолжается с параметрами командной строки.");
                    }
                }

                if(gemini) {

                    AppProxyPolicy.ConfigureGemini(psi,localProxy);

                    Logger.Log("[Gemini] Chromium/WebView2/Qt proxy parameters configured; normal account profile retained. Network/account success requires verification.");

                }

                if (IsElectronTarget(target))

                {

                    string profileRoot = Path.Combine(

                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),

                        "devproxy", "profiles", SafeFileName(target.Id));

                    psi.Arguments = AppProxyPolicy.ManagedChromiumArguments((psi.Arguments ?? "") + " " + NativeLogin.ElectronArguments(target, localProxy, profileRoot), localProxy);

                }

                if (!reuse) {

                    if (session != null) session.Dispose();

                    session = new NativeSession(); _nativeSessions[target.Id] = session;

                }

                bool usesPackageAlias=ApplicationDiscovery.UseCodexDesktopAlias(psi,target);
                Logger.Log("[Launch] " + target.Id + " · " + (usesPackageAlias ? "MSIX app execution alias" : "direct executable"));
                if (!reuse && (pendingBridge == null || launchRoute != null))
                {
                    session.ModelLog = AntigravityModelLog.ForExecutable(target.ExePath);
                    if (session.ModelLog != null)
                    {
                        var owner=pendingBridge??_rescueBridge;
                        session.ModelBridge=owner==null?null:owner.CurrentRoute;
                        session.ModelRoute = launchRoute ?? _rescueAiRoute;
                        session.ModelPreparationStatus = modelPreparation;
                        session.LastScannedModelTunnels = session.ModelBridge==null?0:session.ModelBridge.AntigravityApiConnections;
                    }
                }
                Process launched = Process.Start(psi);

                if (launched == null) { error = "Процесс приложения не был создан."; return false; }

                session.Processes.Add(launched);
                if (!reuse && session.ModelLog != null) RememberAntigravityReport(session);
                if(pendingBridge!=null) {
                    session.PrivateBridge=pendingBridge;pendingBridge=null;
                    session.PrivateSupportsHttpsReserve=gemini;
                    session.PrivateRoute=launchRoute??new AiRoute("Маршрут приложения",config.EffectiveProxy,
                        config.UseDagamiDns?config.DnsHost:null,config.PublicProxySelected);
                }
                if(gemini)Logger.Log("[Gemini] effective route="+(session.PrivateBridge!=null?"upstream-only":"shared-explicit-route")+" bridge=127.0.0.1:"+new Uri(localProxy).Port+"; доступ чата не проверен.");

                try { if(!session.Job.AssignProcess(launched.Handle)) Logger.Log("[!] Job Object assignment failed; child-process tracking may be incomplete. Win32="+Marshal.GetLastWin32Error()); }

                catch (Exception jobEx) { Logger.Log("[!] Процесс запущен без Job Object: " + jobEx.GetType().Name); }

                _activeSessionProc = session.RunningProcess ?? launched; _activeJobMgr = session.Job;

                Logger.Log("[✓] Процесс запущен: " + target.DisplayName + " (PID: " + launched.Id + "). Параметры подключения переданы; запросы сервиса не проверены.");

                return true;

            }

            catch (System.ComponentModel.Win32Exception ex)
            {
                Logger.Log("[Launch] " + target.Id + " · Win32=" + ex.NativeErrorCode);
                if (ex.NativeErrorCode == 5 && ApplicationDiscovery.CodexPackageRoot(target) != null)
                    error = "Windows отклонила запуск Codex Desktop (код 5). Откройте «Параметры Windows → Приложения → Дополнительные параметры приложений → Псевдонимы выполнения приложений» и проверьте, что включён chatgpt-desktop.exe. Затем обновите список приложений в Dagami и повторите запуск.";
                else
                    error = "Не удалось запустить " + target.DisplayName + " (Windows, код " + ex.NativeErrorCode + "): " + ex.Message;
                return false;
            }
            catch (Exception ex)

            {

                error = "Не удалось запустить приложение: " + ex.Message;

                Logger.Log("[-] " + error);

                return false;
            }
            finally { if(pendingBridge!=null)pendingBridge.Dispose(); }
        }

        private static bool IsElectronTarget(AppTarget target)

        {

            string kind=ApplicationSupport.Kind(target);

            return kind=="vscode"||kind=="codex-desktop"||kind=="claude-desktop"||kind=="unknown"&&ApplicationSupport.IsElectronDesktop(target);

        }

        private static string SafeFileName(string value)

        {

            if (string.IsNullOrWhiteSpace(value)) return "application";

            foreach (char ch in Path.GetInvalidFileNameChars()) value = value.Replace(ch, '_');

            return value.Trim();

        }

        private bool CheckProxyConnection(string proxyUrl)

        {

            return UpstreamProxyDiagnostics.Check(proxyUrl).Available;

        }

        private void DisableWindowsProxyOnBridgeStop()
        {
            try { WindowsSelectiveProxy.Disable(); }
            catch (Exception error) { Logger.Log("[Windows proxy] " + error.GetType().Name); }
        }

        private void RestartRescueBridge(int preferredPort = 53200, bool keepWindowsProxy = false, AiRoute candidate = null)

        {
            if (!keepWindowsProxy) DisableWindowsProxyOnBridgeStop();

            DpiEngineManager.StopExternal();

            if (_rescueBridge != null)

            {

                _rescueBridge.Dispose();

                _rescueBridge = null;

            }

            _bridgePort = 0;
            _rescueAiRoute = null;

            StartRescueBridge(preferredPort, candidate);

        }

        private string GetIdeProxyUrl()

        {

            if (_bridgePort <= 0)

                throw new InvalidOperationException("Локальный прокси-мост не запущен.");

            return "http://127.0.0.1:" + _bridgePort;

        }

        private static bool TryParseSupportedProxy(string value, out Uri proxy)

        {

            return UpstreamProxyDiagnostics.TryParse(value, out proxy);

        }

        private void DoTestProxy()

        {

            ThreadPool.QueueUserWorkItem((o) => {

                Logger.Log("[*] Запуск тестирования соединения...");

                var probe = ConnectionDiagnostics.Check(_bridgePort);

                Logger.Log("[Proxy check] " + probe.Message);

                try { BeginInvoke(new Action(() => {

                    if (_exitRequested || IsDisposed || _trayIcon == null) return;

                    _trayIcon.ShowBalloonTip(5000, Brand.Name, probe.Message, probe.Available ? ToolTipIcon.Info : ToolTipIcon.Warning);

                })); } catch (InvalidOperationException) { }

            });

        }

        private void ExitApplication()

        {

            if (_patchInProgress||_routeChangeInProgress||_nativeBusy) {

                ShowNativeWindow();

                _appFeedback.Text = "Дождитесь завершения подготовки или изменения сети перед выходом из Dagami Agent Proxy.";

                return;

            }

            DisableWindowsProxyOnBridgeStop();
            _exitRequested = true;

            if (_trayIcon != null)

            {

                _trayIcon.Visible = false;

                _trayIcon.Dispose();

            }
            if (_trayMenu != null) { _trayMenu.Dispose(); _trayMenu = null; }

            if (_rescueBridge != null)

            {

                _rescueBridge.Dispose();

            }

            Application.Exit();

        }

    }
#endif
}
