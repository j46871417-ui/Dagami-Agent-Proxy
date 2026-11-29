using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Web.Script.Serialization;
namespace DevProxyApp {
    public static class NativeCli {
        public static bool Handle(string[] args) {return HandleCommand(args,false);}

        internal static bool HandleCommand(string[] args,bool standalone) {
            Program.ConfigureConsoleEncoding();
            if(args.Length==0)return false;
            string command=args[0].ToLowerInvariant();
            if(WindowsCli.Handle(command,args,standalone))return true;
            if(standalone)WindowsCli.CheckTerms(command,args);
#if !DAGAMI_CLI
            if(command=="--render-preview") {
                if(args.Length!=2)throw new ArgumentException("--render-preview IMAGE.png");
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
                using(var form=new MainForm(null,false,true)) {
                    form.ShowInTaskbar=false;
                    form.StartPosition=System.Windows.Forms.FormStartPosition.Manual;
                    form.Location=new System.Drawing.Point(-32000,-32000);
                    form.Show();System.Windows.Forms.Application.DoEvents();form.PerformLayout();
                    using(var bitmap=new System.Drawing.Bitmap(form.Width,form.Height)) {
                        form.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,form.Width,form.Height));
                        bitmap.Save(args[1],System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                return true;
            }
            if(command=="--brand-info") { using(var icon=Brand.LoadIcon()) Console.WriteLine(new JavaScriptSerializer().Serialize(new{name=Brand.Name,iconWidth=icon.Width,iconHeight=icon.Height})); return true; }
#endif
            if(command=="activate") {
                if(standalone&&args.Length!=1&&(args.Length!=2||args[1]!="--stdin"))
                    throw new ArgumentException("activate [--stdin] — ключ читается из консоли или stdin.");
                if(!standalone&&args.Length!=2)throw new ArgumentException("activate DAGAMI1-КЛЮЧ_ПРОКСИ");
                string key=standalone?WindowsCli.ReadSecret("Ключ DAGAMI1-: ",args.Length==2):args[1];
                Action activate=()=>{string error;if(!ProxyAccess.Connect(key,out error))throw new InvalidOperationException(error);};
                if(standalone)WindowsCli.ChangeProfile(activate);else activate();
                Console.WriteLine("Прокси Dagami подключён. Само приложение не требует активации.");
                return true;
            }
            if(command=="license") {
                Console.WriteLine(new JavaScriptSerializer().Serialize(new {
                    applicationRequiresKey=false,proxyRequiresKey=true,
                    proxyConfigured=ManagedAccess.HasActiveDevice(),bot=ProxyAccess.BotUrl
                }));
                return true;
            }
            if(command=="deactivate") {
                Console.WriteLine("Dagami работает без активации. Для отключения прокси выберите прямой маршрут или recovery.");
                return true;
            }
            if(command=="doctor"){
                if(args.Length>2)throw new ArgumentException("doctor [APP_ID | --apps]");
                if(args.Length==2) {
                    var targets=ProxyEngine.ScanAllTargets();
                    if(args[1]=="--apps") {
                        Console.WriteLine(new JavaScriptSerializer().Serialize(targets.ConvertAll(target=>new{app=target.Id,installed=target.IsInstalled})));
                        return true;
                    }
                    var diagnosedTarget=targets.Find(target=>string.Equals(target.Id,args[1],StringComparison.OrdinalIgnoreCase));
                    if(diagnosedTarget==null)throw new ArgumentException("Приложение не найдено. Список идентификаторов: doctor --apps.");
                    Console.WriteLine(AppDoctorJson(diagnosedTarget,ConfigManager.Instance));
                    return true;
                }
                DnsProviders.Initialize(null,false);
                var config=ConfigManager.Instance;Uri proxy;
                bool configured=ManagedAccess.IsProfile(config.LastProxy)?ManagedAccess.HasActiveDevice():UpstreamProxyDiagnostics.TryParse(config.LastProxy,out proxy);
                Console.WriteLine(new JavaScriptSerializer().Serialize(new{version=Brand.Version,configurationError=config.LastLoadError,proxyConfigured=configured,proxyEnabled=config.UseProxy,dnsEnabled=WindowsCli.AppDnsEnabled(config),dnsTransport=WindowsCli.AppDnsDescription(config),providers=DnsProviders.Snapshot(),systemDns=SystemDnsManager.BriefStatus(),loginVerified=false,modelResponseVerified=false,next="diagnose login; patch APP_ID --dry-run"}));return true;
            }
            if(command=="diagnose"&&args.Length==3&&args[1]=="error"){
                var report=new FileInfo(args[2]);if(!report.Exists||report.Length>1048576)throw new ArgumentException("Нужен текстовый отчёт до 1 МБ.");
                Console.WriteLine(FailureHint(File.ReadAllText(report.FullName)));return true;
            }
            bool help=command=="--help"||command=="-h"||command=="help";
            if(command=="logs"){Console.WriteLine(Logger.LogFilePath);return true;}
            if((command=="run"||command=="diagnose")&&ConfigManager.Instance.UseDagamiDns)DnsProviders.Initialize();
            if(command=="dns")DnsProviders.Initialize(null,false);
            if(command=="update"){
                if(args.Length!=2||(args[1]!="check"&&args[1]!="download"))throw new ArgumentException("update check | download; установка — в окне GUI «Обновления».");
                var release=NativeUpdates.Check(NativeUpdates.Preferences().IncludePrereleases);Console.WriteLine("Установлено: "+Brand.ReleaseTag+"; GitHub: "+(release==null?"нет подходящего релиза":release.Tag));
                if(args[1]=="download"&&NativeUpdates.IsNewer(release))Console.WriteLine("Скачано и проверено: "+NativeUpdates.Download(release,Console.WriteLine));
                return true;
            }
            if(command=="diagnose") {
                if(args.Length!=2 || args[1]!="login")throw new ArgumentException("diagnose login — проверка входа и API Antigravity без учётных данных.");
                var config=ConfigManager.Instance;
                string routeProxy=string.IsNullOrWhiteSpace(config.EffectiveProxy)&&config.UseDagamiDns?"direct":config.EffectiveProxy;
                if(string.IsNullOrWhiteSpace(routeProxy))throw new InvalidOperationException("Прокси не настроен.");
                using(var bridge=new LocalProxyBridge()) {
                    if(!bridge.Start(0,routeProxy,config.UseDagamiDns?config.DnsHost:null))throw new IOException("Не удалось запустить диагностический мост.");
                    Console.WriteLine(AntigravityDiagnostics.LoginRouteReport(bridge.BoundPort,config.UseDagamiDns,config.DnsHost,routeProxy));
                    Console.WriteLine(AntigravityDiagnostics.TokenRouteReport(bridge.BoundPort,config.UseDagamiDns,config.DnsHost,routeProxy));
                    Console.WriteLine(AutomaticAiRoute.AntigravityApiReport(bridge.BoundPort));
                    Console.WriteLine(bridge.RouteReport());
                }
                return true;
            }
            if(command=="apps"){
                if(args.Length>2||args.Length==2&&args[1]!="--details"&&args[1]!="--json")
                    throw new ArgumentException("apps [--details | --json]");
                var targets=ProxyEngine.ScanAllTargets();
                if(args.Length==2&&args[1]=="--json"){
                    Console.WriteLine(new JavaScriptSerializer().Serialize(targets.ConvertAll(target=>new{app=target.Id,name=target.DisplayName,installed=target.IsInstalled})));
                    return true;
                }
                foreach(var target in targets) {
                    Console.WriteLine(target.Id+"\t"+target.DisplayName+"\t"+(target.IsInstalled?"installed":"missing"));
                    if(args.Length>1&&args[1]=="--details")Console.WriteLine("  "+ApplicationSupport.Describe(target)+"\r\n  Config: "+(target.ConfigPath??"—"));
                }
                return true;
            }
            if(command=="proxy") {
                if(args.Length==2&&args[1]=="status") {
                    string activeProxy=ConfigManager.Instance.EffectiveProxy;
                    if(ManagedAccess.IsProfile(activeProxy)) {
                        Console.WriteLine(ManagedAccess.HasActiveDevice()?"Прокси Dagami: устройство привязано.":"Прокси Dagami: привяжите устройство через Telegram.");return true;
                    }
                    if(ApplicationRuntime.IsDirectProxyValue(activeProxy)){Console.WriteLine("Прямой маршрут Windows/VPN.");return true;}
                    Uri proxy;if(!Uri.TryCreate(activeProxy,UriKind.Absolute,out proxy)){Console.WriteLine("Прокси не настроен.");return true;}
                    var safe=new UriBuilder(proxy){UserName="",Password=""};Console.WriteLine(safe.Uri.AbsoluteUri);return true;
                }
                if(args.Length!=2||args[1]!="set")throw new ArgumentException("proxy set — скрытый ввод URL; proxy status — состояние.");
                string input=WindowsCli.ReadSecret("HTTP/HTTPS/SOCKS-прокси или direct: ");
                if(string.IsNullOrWhiteSpace(input))throw new ArgumentException("Введите адрес прокси или direct.");
                string normalized=ApplicationRuntime.NormalizeCustomProxy(input,0);
                WindowsCli.ChangeProfile(()=>ConfigManager.Instance.SelectCustomRoute(normalized));
                Console.WriteLine("Подключение сохранено для CLI и Windows GUI.");return true;
            }
            if(command=="dns"){
                if(args.Length==2&&args[1]=="refresh"){DnsProviders.Refresh();Console.WriteLine(new JavaScriptSerializer().Serialize(new{endpoints=DnsProviders.AllBuiltInEndpoints(),checkedUtc=DnsProviders.LastCheckedUtc,error=DnsProviders.LastError}));return true;}
                if(args.Length==2&&args[1]=="status"){
                    Console.WriteLine(SystemDnsManager.LastStatus());
                    Console.WriteLine("DNS активных сетевых адаптеров:");
                    var adapters=SystemDnsManager.Adapters();
                    if(adapters.Count==0)Console.WriteLine("Подходящие активные адаптеры не найдены.");
                    foreach(var adapter in adapters)Console.WriteLine(adapter);
                    return true;
                }
                if(args.Length==2&&args[1]=="adapters"){Console.WriteLine(new JavaScriptSerializer().Serialize(SystemDnsManager.Adapters()));return true;}
                SystemDnsRequest request;
                if(args.Length==2&&args[1]=="restore")request=new SystemDnsRequest{Operation="Restore",Adapters=new SystemDnsAdapter[0]};
                else if(args.Length==2&&args[1]=="enable"){
                    var config=ConfigManager.Instance;
                    request=new SystemDnsRequest{Operation="Apply",Server="127.0.0.1",EncryptedStub=true,
                        CustomUpstreamSpec=config.UseDagamiDns?DnsCatalogue.ServiceSpec(config.DnsHost):null,
                        Preset="Development",UseNrpt=true,ChangeAdapters=false,Adapters=new SystemDnsAdapter[0]};
                }
                else if(args.Length==3&&args[1]=="apply"){
                    var file=new FileInfo(args[2]);if(!file.Exists||file.Length>65536)throw new ArgumentException("Нужен JSON-файл запроса до 64 КБ.");
                    request=new JavaScriptSerializer().Deserialize<SystemDnsRequest>(File.ReadAllText(file.FullName));
                    if(request==null)throw new ArgumentException("Пустой запрос DNS.");request.Operation="Apply";
                }else throw new ArgumentException("dns status | adapters | refresh | enable | apply REQUEST.json | restore");
                request.JobId=Guid.NewGuid().ToString("N");SystemDnsManager.Validate(request);
                if(standalone)Console.Error.WriteLine("[DNS] Выполняем операцию Windows; может потребоваться подтверждение UAC…");
                Console.WriteLine(SystemDnsManager.Execute(request));return true;
            }
            if(command!="run"&&command!="patch"&&command!="unpatch"&&command!="shortcuts")return false;
            bool dryRun=command=="patch"&&args.Length==3&&args[2]=="--dry-run";
            if(args.Length<2||(command!="run"&&args.Length!=2&&!dryRun))throw new ArgumentException(command+" APP_ID; patch APP_ID --dry-run; run APP_ID [-- ARGS]; список: apps");
            var app=ProxyEngine.ScanAllTargets().Find(x=>string.Equals(x.Id,args[1],StringComparison.OrdinalIgnoreCase));if(app==null)throw new ArgumentException("Неизвестное приложение.");
            if(dryRun){if(!app.IsInstalled)throw new FileNotFoundException("Приложение не установлено.");Console.WriteLine(ApplicationSupport.Describe(app));if(AntigravityIntegration.Supports(app.ExePath)){bool compatible;Console.WriteLine(AntigravityIntegration.InspectClient(app.ExePath,out compatible));if(!compatible)Environment.ExitCode=2;}Console.WriteLine("Проверка завершена. Файлы приложения, ярлыки и PATH не менялись.");return true;}
            string current=Process.GetCurrentProcess().MainModule.FileName;
            string companion=Path.Combine(Path.GetDirectoryName(current),"DevProxy.exe");
            string branded=Path.Combine(Path.GetDirectoryName(current),"DagamiAgentProxy.exe");
            bool commandTarget=NativeCliApps.IsCommandTarget(app);
            string manager=standalone&&commandTarget?current:File.Exists(branded)?branded:File.Exists(companion)?companion:null;
            if(!standalone&&manager==null)manager=current;
            if(command=="run"){
                if(NativeCliApps.IsConsoleTarget(app)) {
                    int offset=args.Length>2&&args[2]=="--"?3:2;
                    string[] forwarded=new string[args.Length-offset];Array.Copy(args,offset,forwarded,0,forwarded.Length);
                    var config=ConfigManager.Instance;
                    if(standalone)Console.Error.WriteLine("[ЗАПУСК] "+app.DisplayName+" через профиль Dagami…");
                    Environment.ExitCode=NativeCliApps.Run(app.ExePath,forwarded,config.EffectiveProxy,config.UseDagamiDns?config.DnsHost:null);
                    if(standalone)Console.Error.WriteLine("[СТОП] Код приложения: "+Environment.ExitCode);
                    return true;
                }
                if(args.Length!=2)throw new ArgumentException("Аргументы run поддерживаются здесь только для CLI.");
                if(manager==null) {
                    if(!app.IsInstalled)throw new FileNotFoundException("Приложение не установлено.");
                    if(ApplicationDiscovery.CodexPackageRoot(app)!=null)
                        throw new InvalidOperationException("Для запуска пакетной версии Codex нужен DagamiAgentProxy.exe рядом с DagamiCli.exe.");
                    var config=ConfigManager.Instance;
                    string executable=AppProxyPolicy.Executable(app);
                    Console.Error.WriteLine("Мост Dagami работает до завершения приложения.");
                    Environment.ExitCode=NativeCliApps.Run(executable,new string[0],config.EffectiveProxy,
                        config.UseDagamiDns?config.DnsHost:null,Path.GetDirectoryName(executable));
                    return true;
                }
                Process.Start(new ProcessStartInfo(manager,"--shortcut-launch "+NativeShortcuts.Quote(app.Id)){UseShellExecute=false,CreateNoWindow=true});Console.WriteLine("Запрос запуска отправлен фоновому Dagami Agent Proxy.");return true;
            }
            var store=NativeShortcuts.Current;
            if(command=="shortcuts"){
                string issue;int count=commandTarget?NativeCliApps.Current.VerifiedCount(app.Id,out issue):store.VerifiedCount(app.Id,out issue);
                Console.WriteLine(new JavaScriptSerializer().Serialize(new{app=app.Id,enabled=count>0&&issue==null,count=count,error=issue}));return true;
            }
            List<string> paths;
            if(command=="patch"){
                if(manager==null)throw new InvalidOperationException("Для настройки графического приложения нужен DagamiAgentProxy.exe рядом с DagamiCli.exe.");
                var cfg=ConfigManager.Instance;string patchProxy=string.IsNullOrWhiteSpace(cfg.EffectiveProxy)&&cfg.UseDagamiDns?"direct":cfg.EffectiveProxy;
                if(!ApplicationRuntime.HasConfiguredConnection(patchProxy,false))throw new ArgumentException("Сначала настройте подключение в Dagami или выберите свой маршрут через proxy set.");
                string summary;
                paths=NativeAppPatcher.Apply(app,manager,NativeShortcuts.UserFolders(),store,patchProxy,out summary,true);
                Console.WriteLine(summary);
            }else {
                paths=NativeAppPatcher.RestoreWithLauncher(app,()=>commandTarget?NativeCliApps.Current.Restore(app.Id):store.Restore(app.Id));
            }
            foreach(string path in paths)Console.WriteLine(path);Console.WriteLine("Файлов запуска: "+paths.Count);return true;
        }

        internal static string AppDoctorJson(AppTarget target, ConfigManager config) {
            var check=ApplicationRuntime.CheckAppFiles(target);
            bool managed=config.UseProxy && ManagedAccess.IsProfile(config.LastProxy);
            bool configured=string.IsNullOrEmpty(config.LastLoadError) &&
                ApplicationRuntime.HasConfiguredConnection(config.LastProxy,config.UseDagamiDns,config.UseProxy);
            string next;
            if(!check.Installed)next="Обновите список приложений или укажите файл вручную.";
            else if(check.CanRepairLauncher)next="Выберите приложение в Dagami и нажмите «Проверить и восстановить».";
            else if(check.LauncherReadFailed)next="Откройте журнал Dagami и проверьте настройки запуска.";
            else if(check.ClientStatus=="Патч: требуется повторная подготовка CLI / IDE" ||
                    check.ClientStatus=="Патч: не удалось проверить данные восстановления")
                next="Откройте «Проверить и восстановить» для выбранного приложения.";
            else if(!configured)next="Откройте «Подключение» в Dagami.";
            else next="Для проверки сетевого маршрута откройте «Диагностика» в Dagami.";

            return new JavaScriptSerializer().Serialize(new {
                version=Brand.ReleaseTag, app=target.Id, installed=check.Installed,
                launcher=check.Launcher, launcherNeedsAttention=check.CanRepairLauncher||check.LauncherReadFailed,
                antigravityPreparation=check.ClientStatus,
                connectionConfigured=configured, configurationError=!string.IsNullOrEmpty(config.LastLoadError),
                proxyEnabled=config.UseProxy, dnsEnabled=WindowsCli.AppDnsEnabled(config),
                managedDevicePaired=managed?(bool?)ManagedAccess.HasActiveDevice():null,
                routeChecked=false, modelResponseVerified=false, next=next
            });
        }

        // Classify a supplied report without echoing account tokens, paths or its body.
        public static string FailureHint(string report){
            string value=(report??"").ToLowerInvariant();
            if(value.Contains("user location is not supported")||value.Contains("region is not supported"))return "Google API отклонил запрос по региону. Запустите diagnose login для проверки маршрута, затем проверьте регион выхода и страну аккаунта в Google. Доступ конкретной модели проверяется в Antigravity.";
            if(value.Contains("subscription_required"))return "Сервер требует подходящую подписку или доступ аккаунта. Региональный патч это ограничение не снимает.";
            if(System.Text.RegularExpressions.Regex.IsMatch(value,@"\b407\b"))return "Прокси отклонил авторизацию (HTTP 407). Обновите данные подключения в настройках.";
            if(value.Contains("certificate")||value.Contains("authenticationexception")||value.Contains("сертификат"))return "Не прошла проверка TLS. Проверьте время, имя сервера и цепочку доверия; отключать проверку сертификата не нужно.";
            if(System.Text.RegularExpressions.Regex.IsMatch(value,@"\b429\b")||value.Contains("resource_exhausted"))return "Сервер сообщил об ограничении запросов или квоте. Повторите позже и проверьте лимиты аккаунта.";
            if(System.Text.RegularExpressions.Regex.IsMatch(value,@"\b(502|503|504)\b"))return "Шлюз или сервер временно недоступен. Сохраните журнал и сравните DNS/прокси через диагностику.";
            return "Причину нельзя определить по этому отчёту. Запустите diagnose login и приложите очищенный журнал через «Сообщить о сбое». Успешная проверка без токена не подтверждает вход и работу модели.";
        }
    }
}
