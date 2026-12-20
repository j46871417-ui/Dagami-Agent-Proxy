using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DevProxyApp {
 internal static class ConsoleProgram {
#if DAGAMI_CLI
  [STAThread]
  static int Main(string[] args) {
   try {
    Program.ConfigureConsoleEncoding();
    string problem=WindowsExecutionContext.StartupProblem(WindowsExecutionContext.IntegrityRid());
    if(problem!=null){Console.Error.WriteLine(problem);return 5;}
    if(args.Length==1&&args[0]=="--dns-service"){DnsServiceHost.Run();return 0;}
    if(args.Length==1&&args[0]=="--remove-dns-service"){DnsServiceHost.RemoveOwned();return 0;}
    if(args.Length==3&&args[0]=="--system-dns-helper")return SystemDnsManager.RunElevatedHelper(args[1],args[2]);
    using(NativeUpdates.AcquireActivity(false)) {
     if(NativeCliApps.TryRunShim(args))return Environment.ExitCode;
     if(args.Length>0&&args[0]=="--state-dir") {
      if(args.Length<2||string.IsNullOrWhiteSpace(args[1]))throw new ArgumentException("--state-dir ПАПКА [КОМАНДА]");
      WindowsCli.StateDirectory=Path.GetFullPath(args[1]);
      args=args.Skip(2).ToArray();
     }
     if(args.Length==0)return WindowsMenu.Run();
     if(!NativeCli.HandleCommand(args,true))throw new ArgumentException("Неизвестная команда. Список команд: DagamiCli.exe help.");
     return Environment.ExitCode;
    }
   } catch(Exception error) {
    Console.Error.WriteLine(BugReports.Clean(error.Message));
    if(error is ArgumentException)return 2;
    if(error is OperationCanceledException)return 130;
    return 1;
   }
  }
#endif
 }

 internal static class WindowsCli {
  internal static string StateDirectory {get;set;}
  static Tuple<bool,string,bool,string> lastCheckedProfile;
  static string lastCheck;
  internal static bool Handle(string command,string[] args,bool standalone) {
   switch(command) {
    case "help":
    case "-h":
    case "--help":
     if(args.Length!=1)throw new ArgumentException("help");
     PrintHelp(standalone);
     return true;
    case "version":
    case "--version":
     if(args.Length!=1)throw new ArgumentException("version");
     Console.WriteLine(Brand.ReleaseTag);
     return true;
    case "terms":
     if(args.Length>2||args.Length==2&&args[1]!="accept")throw new ArgumentException("terms [accept]");
     Console.WriteLine(FirstRunNotice.Message);
     if(args.Length==2) {
      FirstRunNotice.Accept();
      Console.WriteLine("Условия приняты.");
     }
     return true;
    case "auto": Auto(args,standalone);return true;
    case "bridge": Bridge(args,standalone);return true;
    case "status":
     if(args.Length>2||args.Length==2&&args[1]!="--json")throw new ArgumentException("status [--json]");
     Status(args.Length==2);
     return true;
    case "check": Check(args,standalone);return true;
    case "compare": Compare(args,standalone);return true;
    case "app":
     if(args.Length<3||args.Length>4||args[1]!="add")throw new ArgumentException("app add ПУТЬ [ИМЯ]");
     RequireTerms(standalone);
     ChangeProfile(()=>Console.WriteLine(ApplicationRuntime.Register(ConfigManager.Instance,args[2],args.Length==4?args[3]:null).Id));
     return true;
    case "recover": Recover(args,standalone);return true;
    case "proxy":
     if(args.Length<2||args[1]!="select")return false;
     SelectProxy(args,standalone);
     return true;
    case "dns": return ConfigureDns(args,standalone);
    default: return false;
   }
  }

  static void PrintHelp(bool standalone) {
   string exe=standalone?"DagamiCli.exe":"DagamiAgentProxy.exe";
   Console.WriteLine(Brand.Name+" "+Brand.ReleaseTag+" · Windows");
   Console.WriteLine("Использование: "+exe+" КОМАНДА");
   Console.WriteLine("  help | version | terms [accept]");
   Console.WriteLine("  status [--json] | check СЕРВИС | compare СЕРВИС");
   Console.WriteLine("  apps [--json | --details] | doctor [APP_ID | --apps]");
   Console.WriteLine("  app add ПУТЬ [ИМЯ]");
   Console.WriteLine("  run APP_ID [-- АРГУМЕНТЫ] | bridge [--port ПОРТ] [--windows-proxy]");
   Console.WriteLine("  auto СЕРВИС [--local | --public] [--extended] [--apply] [--json]");
   Console.WriteLine("      "+string.Join(", ",AutomaticAiRoute.Services)+"; --apply сохраняет профиль приложений");
   Console.WriteLine("  proxy status | proxy set | proxy select direct|key|paid");
   Console.WriteLine(standalone?"  activate [--stdin] — привязать ключ прокси Dagami":"  activate КЛЮЧ — привязать прокси Dagami");
   Console.WriteLine("  dns catalog [--refresh] | dns set АДРЕС | dns off | dns benchmark");
   Console.WriteLine("  dns status | dns adapters | dns enable | dns apply REQUEST.json | dns restore — DNS Windows");
   Console.WriteLine("  diagnose login | diagnose error REPORT.log | logs");
   Console.WriteLine("  patch APP_ID [--dry-run] | unpatch APP_ID | shortcuts APP_ID");
   Console.WriteLine("  recover --dry-run | --apply");
   Console.WriteLine("  update check | update download");
   Console.WriteLine(standalone?"  Запуск без аргументов открывает меню; --state-dir ПАПКА перед командой изолирует профиль.":"  --status | --remove — команды совместимости");
  }

  internal static void CheckTerms(string command,string[] args) {
   bool changes=command=="activate"||command=="run"||command=="diagnose"&&(args.Length>1&&args[1]=="login")||
    command=="patch"&&(args.Length!=3||args[2]!="--dry-run")||command=="unpatch"||
    command=="proxy"&&args.Length>1&&args[1]=="set"||
    command=="dns"&&args.Length>1&&Array.IndexOf(new[]{"refresh","enable","apply","restore"},args[1])>=0||
    command=="update"&&args.Length>1&&args[1]=="download";
   if(changes)RequireTerms(true);
  }

  internal static void RequireTerms(bool standalone) {
   if(standalone&&!FirstRunNotice.Accepted)
    throw new InvalidOperationException(FirstRunNotice.Message+"\r\n\r\nДля начала работы выполните DagamiCli.exe terms accept.");
  }

  internal static string ReadSecret(string prompt,bool requirePipe=false) {
   if(Console.IsInputRedirected) {
    var line=Console.ReadLine();
    if(line==null)throw new ArgumentException("Во входном потоке нет значения.");
    return line;
   }
   if(requirePipe)throw new ArgumentException("--stdin требует перенаправленного ввода.");
   Console.Error.Write(prompt);
   var value=new StringBuilder();
   while(true) {
    var key=Console.ReadKey(true);
    if(key.Key==ConsoleKey.Enter)break;
    if(key.Key==ConsoleKey.Backspace) {
     if(value.Length>0)value.Length--;
    } else if(!char.IsControl(key.KeyChar)&&value.Length<4096)value.Append(key.KeyChar);
   }
   Console.Error.WriteLine();
   return value.ToString();
  }

  internal static void ChangeProfile(Action change,bool system=false) {
   string name=NativeLaunchBroker.UserName;
   if(!system&&StateDirectory!=null)
    name+=".Profile."+AntigravityIntegration.Hash(Encoding.UTF8.GetBytes(StateDirectory.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant()));
   using(var mutex=new Mutex(false,@"Local\"+name)) {
    bool owned;
    try {owned=mutex.WaitOne(0);}
    catch(AbandonedMutexException) {owned=true;}
    if(!owned)throw new InvalidOperationException("Для изменения профиля завершите Dagami Agent Proxy через «Выход» в трее и дождитесь других команд Dagami.");
    try {ConfigManager.Instance.Load();change();}
    finally {mutex.ReleaseMutex();}
   }
  }

  static void SelectProxy(string[] args,bool standalone) {
   const string usage="proxy select direct|key|paid";
   if(args.Length!=3)throw new ArgumentException(usage);
   string mode=args[2];
   if(mode!="direct"&&mode!="key"&&mode!="paid")throw new ArgumentException(usage);
   RequireTerms(standalone);
   ChangeProfile(()=>{
    var cfg=ConfigManager.Instance;
    if(mode=="direct"){cfg.SelectCustomRoute("direct");return;}
    if(!ManagedAccess.HasActiveDevice())throw new InvalidOperationException("Прокси Dagami не привязан. Выполните activate.");
    AutomaticAiRoute.SaveProfile(cfg,new AiRoute("Прокси Dagami",mode=="key"?ManagedAccess.Profile:ManagedAccess.PaidProfile,null));
   });
   Console.WriteLine("Профиль подключения сохранён.");
  }

  static bool ConfigureDns(string[] args,bool standalone) {
   if(args.Length<2)return false;
   string action=args[1];
   if(action=="benchmark") {
    if(args.Length!=2)throw new ArgumentException("dns benchmark");
    RequireTerms(standalone);
    RunCancellable(BenchmarkDns);
    return true;
   }
   if(action=="catalog") {
    if(args.Length>3||args.Length==3&&args[2]!="--refresh")throw new ArgumentException("dns catalog [--refresh]");
    DnsProviders.Initialize(null,false);
    if(args.Length==3) {
     RequireTerms(standalone);
     DnsProviders.RefreshSharedCatalogue();
    }
    var providers=DnsCatalogue.PublishedOptions().Select(provider=>new{
     id=provider.Id,name=provider.Name,url=provider.Url,available=provider.Addresses.Length>0
    }).ToArray();
    WriteJson(new{status=DnsCatalogue.Status,providers=providers});
    return true;
   }
   if(action!="set"&&action!="off")return false;
   if(args.Length!=(action=="set"?3:2))throw new ArgumentException("dns set АДРЕС | dns off");
   RequireTerms(standalone);
   DnsProviders.Initialize(null,false);
   string value=action=="set"?args[2].Trim():null;
   if(value!=null&&!DnsProviders.IsValidSpec(value))throw new ArgumentException("Укажите IP, имя DNS или URL DoH/DoT.");
   ChangeProfile(()=>ConfigManager.Instance.ChangeConnection(settings=>{
    settings.UseDagamiDns=value!=null;
    if(value!=null)settings.DnsHost=value;
   }));
   Console.WriteLine("Профиль DNS для приложений сохранён.");
   return true;
  }

  static void Bridge(string[] args,bool standalone) {
   int port=0;
   bool windowsProxy=false;
   for(int index=1;index<args.Length;index++) {
    if(args[index]=="--windows-proxy"&&!windowsProxy){windowsProxy=true;continue;}
    if(args[index]=="--port"&&port==0&&index+1<args.Length&&
       int.TryParse(args[++index],NumberStyles.None,CultureInfo.InvariantCulture,out port)&&port>=1&&port<=65535)continue;
    throw new ArgumentException("bridge [--port 1–65535] [--windows-proxy]");
   }
   RequireTerms(standalone);
   if(windowsProxy)ChangeProfile(()=>StartBridge(port,true),true);else StartBridge(port,false);
  }

  static void StartBridge(int port,bool windowsProxy) {
   var cfg=ConfigManager.Instance;
   if(AppDnsEnabled(cfg))DnsProviders.Initialize();
   using(NativeUpdates.AcquireActivity(true))
   using(var stopped=new ManualResetEventSlim(false))
   using(var bridge=new LocalProxyBridge()) {
    ConsoleCancelEventHandler interrupt=(sender,e)=>{e.Cancel=true;stopped.Set();};
    Console.CancelKeyPress+=interrupt;
    string owned=null;
    FileStream activity=null;
    try {
     Console.Error.WriteLine("[ЗАПУСК] Открываем локальный HTTP-мост…");
     string upstream=cfg.EffectiveProxy,dns=AppDnsEnabled(cfg)?cfg.DnsHost:null;
     if(!bridge.StartProfile(port,upstream,dns,cfg.UsesProfileDns(upstream,dns))||port!=0&&bridge.BoundPort!=port)
      throw new IOException("Не удалось запустить локальный HTTP-мост на указанном порту.");
     Directory.CreateDirectory(BridgeDirectory);
     activity=new FileStream(Path.Combine(BridgeDirectory,bridge.BoundPort.ToString(CultureInfo.InvariantCulture)),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose);
     bridge.ConfigureHttpsReserve(cfg.HttpsReserveFor(upstream,cfg.PublicProxySelected));
     if(windowsProxy) {
      WindowsSelectiveProxy.Enable(bridge.BoundPort);
      owned="http://127.0.0.1:"+bridge.BoundPort+SelectiveProxyRules.Path;
     }
     Console.WriteLine("http://127.0.0.1:"+bridge.BoundPort);
     Console.Error.WriteLine("[РАБОТАЕТ] "+RouteMode(cfg)+" · DNS Dagami для приложений: "+(AppDnsEnabled(cfg)?"настроен":"выкл.")+
      " · прокси Windows: "+(owned!=null?"включён этим процессом":"без изменений")+" · Ctrl+C для остановки");
     while(!stopped.Wait(2000)) {
      string traffic=bridge.MeteredTrafficStatus;
      Console.Error.WriteLine("[МОСТ] активно: "+bridge.ActiveConnections+
       " · подключений: "+bridge.TotalConnections+" · открыто CONNECT-туннелей: "+bridge.EstablishedTunnels+
       (bridge.IsHttpsReserveInUse?" · новые туннели через HTTPS-резерв":"")+
       (traffic.Length==0?"":" · "+traffic));
     }
    } finally {
     if(activity!=null)activity.Dispose();
     Console.CancelKeyPress-=interrupt;
     if(owned!=null&&WindowsSelectiveProxy.ActiveUrl()==owned)WindowsSelectiveProxy.Disable();
     if(bridge.BoundPort>0)Console.Error.WriteLine("[СТОП] Локальный мост завершает работу.");
    }
   }
  }

  static string BridgeDirectory {get{return Path.Combine(StateDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DagamiAgentProxy"),"cli-bridges");}}

  static List<int> ActiveBridgePorts() {
   var ports=new List<int>();
   if(!Directory.Exists(BridgeDirectory))return ports;
   foreach(var path in Directory.GetFiles(BridgeDirectory)) {
    int port;
    if(!int.TryParse(Path.GetFileName(path),out port)||port<1||port>65535)continue;
    try { using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){} }
    catch(IOException e) { if((e.HResult&0xffff)==32)ports.Add(port); }
   }
   ports.Sort();
   return ports;
  }

  internal static string AppDnsDescription(ConfigManager cfg) {
   if(!AppDnsEnabled(cfg))return "выкл.";
   var pool=DnsProviders.ForServer(cfg.DnsHost);
   if(pool==null)return "UDP/TCP";
   if(pool.Length==0)return "нет доступных адресов";
   return string.Join(", ",pool.Select(endpoint=>(endpoint.Protocol=="TLS"?"DoT":endpoint.Protocol=="HTTPS"?"DoH":endpoint.Protocol)+" · "+DnsProviders.ProviderName(endpoint.Provider)).Distinct());
  }

  internal static bool AppDnsEnabled(ConfigManager cfg) {
   return cfg.UseDagamiDns&&!(cfg.UseProxy&&ManagedAccess.IsProfile(cfg.LastProxy));
  }

  static string RouteMode(ConfigManager cfg) {
   if(!string.IsNullOrEmpty(cfg.LastLoadError))return "ошибка профиля";
   if(!cfg.UseProxy||ApplicationRuntime.IsDirectProxyValue(cfg.LastProxy))return "системный маршрут / VPN";
   if(ManagedAccess.IsProfile(cfg.LastProxy))
    return (ManagedAccess.IsPaidProfile(cfg.LastProxy)?"приватные прокси Dagami":"прокси Dagami по ключу")+
     (ManagedAccess.HasActiveDevice()?"":" · ключ не привязан");
   Uri uri;
   if(!UpstreamProxyDiagnostics.TryParse(cfg.LastProxy,out uri))return "ошибка: адрес прокси не настроен";
   return cfg.PublicProxySelected?"публичный прокси":"свой прокси";
  }

  static Tuple<bool,string,bool,string> ProfileKey(ConfigManager cfg) {
   return Tuple.Create(cfg.UseProxy,cfg.LastProxy,AppDnsEnabled(cfg),cfg.DnsHost);
  }

  internal static void Status(bool json=false) {
   var cfg=ConfigManager.Instance;
   cfg.Load();
   string route=RouteMode(cfg), pac=WindowsSelectiveProxy.ActiveUrl();
   bool dns=AppDnsEnabled(cfg), service=DnsServiceHost.IsRunning();
   string systemDns=SystemDnsManager.BriefStatus();
   string internet=string.IsNullOrEmpty(cfg.LastLoadError)&&ProfileKey(cfg).Equals(lastCheckedProfile)?lastCheck:"не проверен; команда check проверяет выбранный маршрут";
   var bridgePorts=ActiveBridgePorts();
   if(json)WriteJson(new{route=route,bridgePorts=bridgePorts,appDns=dns,windowsProxyConfigured=pac!=null,windowsDns=systemDns,dnsServiceRunning=service,connectivity=internet});
   else {
    Console.WriteLine("Профиль приложений: "+route+" · DNS Dagami: "+(dns?"настроен":"выкл."));
    Console.WriteLine("Прокси Windows: "+(pac==null?"Dagami не управляет":"записан PAC Dagami")+" · DNS Windows: "+systemDns+
     (service?" · служба DNS Dagami работает":""));
    Console.WriteLine("Отдельно запущенные мосты CLI: "+(bridgePorts.Count==0?"выключены":string.Join(", ",bridgePorts.Select(p=>"127.0.0.1:"+p))));
    Console.WriteLine("Интернет: "+internet);
   }
  }

  static void Check(string[] args,bool standalone) {
   if(args.Length!=2)throw new ArgumentException("check Gemini|Antigravity|Codex|Claude|Cursor");
   string service=Array.Find(AutomaticAiRoute.Services,name=>name.Equals(args[1],StringComparison.OrdinalIgnoreCase));
   if(service==null)throw new ArgumentException("Неизвестный сервис для проверки.");
   RequireTerms(standalone);
   Console.Error.WriteLine("[ПРОВЕРКА] HTTPS до "+service+" через текущий профиль…");
   var cfg=ConfigManager.Instance;
   DnsProviders.Initialize(null,false);
   string failure=AutomaticAiRoute.Probe(new AiRoute("Текущий маршрут",cfg.EffectiveProxy,AppDnsEnabled(cfg)?cfg.DnsHost:null),service);
   lastCheckedProfile=ProfileKey(cfg);
   lastCheck=service+(failure==null?" · HTTPS проверен":" · проверка маршрута не прошла");
   Console.WriteLine("[ИТОГ] "+lastCheck);
   if(failure!=null){Console.Error.WriteLine(BugReports.Clean(failure));Environment.ExitCode=3;}
  }

  static void Compare(string[] args,bool standalone) {
   const string usage="compare Gemini|Antigravity|Codex|Claude|Cursor";
   if(args.Length!=2)throw new ArgumentException(usage);
   string service=Array.Find(AutomaticAiRoute.Services,name=>name.Equals(args[1],StringComparison.OrdinalIgnoreCase));
   if(service==null)throw new ArgumentException(usage);
   RequireTerms(standalone);
   var routes=AutomaticAiRoute.ComparisonRoutes(ConfigManager.Instance);
   RunCancellable(token=>{
    foreach(var report in AutomaticAiRoute.CompareRoutes(routes,service,token))Console.WriteLine(report);
    Console.WriteLine("Вход и работу модели проверьте в самом сервисе.");
   },25000);
  }

  static void Recover(string[] args,bool standalone) {
   if(args.Length!=2||(args[1]!="--dry-run"&&args[1]!="--apply"))throw new ArgumentException("recover --dry-run | --apply");
   if(args[1]=="--dry-run") {
    foreach(var step in RecoveryTool.Plan(false))Console.WriteLine(step.Name);
    foreach(var item in RecoveryTool.PreviewDns()) {
     string detail=string.IsNullOrEmpty(item.SkipReason)?"":" ("+item.SkipReason+")";
     Console.WriteLine("  ["+item.ProposedAction+"] "+item.Item+": "+item.Current+" -> "+item.Original+detail);
    }
    return;
   }
   RequireTerms(standalone);
   using(RecoveryTool.AcquireIdle()) {
    ConfigManager.Instance.Load();
    var report=RecoveryTool.Execute(RecoveryTool.Plan(false),Console.Error.WriteLine);
    Console.WriteLine(report.Success?"Восстановление завершено.":"Некоторые настройки требуют восстановления.");
    foreach(string line in report.Completed)Console.WriteLine(line);
    foreach(string line in report.Errors)Console.Error.WriteLine(line);
    if(!report.Success)Environment.ExitCode=1;
   }
  }

  static void BenchmarkDns(CancellationToken token) {
   DnsProviders.Initialize(null,false);
   DnsProviders.EnsureSharedCatalogue();
   token.ThrowIfCancellationRequested();
   var profiles=DnsBenchmarkEngine.GetDefaultProfiles();
   foreach(var profile in profiles.Where(item=>!item.IsCustom&&item.Servers.Length==0))
    Console.WriteLine(profile.Name+" · нет проверенных адресов");
   var run=DnsBenchmarkEngine.RunBenchmark(profiles.FindAll(item=>item.IsCustom||item.Servers.Length>0),progress=>{
    if(progress.ProfileFinished)Console.Error.WriteLine("Замер DNS · "+progress.Done+"/"+progress.Total);
   },token);
   foreach(var result in run.Results.OrderBy(item=>item.Rank))
    Console.WriteLine(result.Name+" · "+(int)Math.Round(result.Availability*100)+"% · "+
     (result.MedianMs<0?"—":result.MedianMs+" мс")+(result.Best?" · лучший":""));
   token.ThrowIfCancellationRequested();
  }

  internal static void FindPublic(string service) {
   RequireTerms(true);
   ChangeProfile(()=>RunCancellable(token=>{
    var search=new AutomaticPublicRoutes();
    string address=search.Next(service,new TerminalProgress<string>(Console.Error.WriteLine),token);
    token.ThrowIfCancellationRequested();
    if(address==null){Console.WriteLine("Подходящий публичный прокси не найден.");return;}
    AutomaticAiRoute.SaveProfile(ConfigManager.Instance,new AiRoute("Публичный прокси",address,null,true));
    Console.WriteLine("Публичный прокси №"+search.Latest.SelectedNumber+" сохранён для запусков через Dagami.");
   },AutomaticAiRoute.SearchTimeout));
  }

  static void RunCancellable(Action<CancellationToken> run,int timeout=Timeout.Infinite) {
   using(var cancellation=new CancellationTokenSource())
   using(var deadline=new CancellationTokenSource(timeout))
   using(var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token,deadline.Token)) {
    ConsoleCancelEventHandler interrupt=(sender,e)=>{e.Cancel=true;cancellation.Cancel();};
    Console.CancelKeyPress+=interrupt;
    try {run(lifetime.Token);}
    catch(OperationCanceledException) {
     if(cancellation.IsCancellationRequested||!deadline.IsCancellationRequested)throw;
     throw new IOException("Достигнут лимит времени поиска ("+timeout/1000+" секунд). Профиль подключения сохранён без изменений.");
    } finally {Console.CancelKeyPress-=interrupt;}
   }
  }

  static void Auto(string[] args,bool standalone) {
   const string usage="auto СЕРВИС [--local | --public] [--extended] [--apply] [--json]";
   if(args.Length<2)throw new ArgumentException(usage);
   string service=Array.Find(AutomaticAiRoute.Services,name=>name.Equals(args[1],StringComparison.OrdinalIgnoreCase));
   var options=new HashSet<string>();
   if(service==null)throw new ArgumentException(usage+" · "+string.Join(", ",AutomaticAiRoute.Services));
   for(int index=2;index<args.Length;index++) {
    string option=args[index];
    if((option!="--local"&&option!="--public"&&option!="--extended"&&option!="--apply"&&option!="--json")||!options.Add(option))throw new ArgumentException(usage);
   }
   bool local=options.Contains("--local");
   if(local&&options.Contains("--public"))throw new ArgumentException(usage);
   RequireTerms(standalone);
   bool apply=options.Contains("--apply");
   Action run=()=>Auto(service,options.Contains("--public"),apply,options.Contains("--json"),options.Contains("--extended"),local);
   if(apply)ChangeProfile(run);else run();
  }

  static void Auto(string service,bool allowPublic,bool apply,bool json,bool extended,bool local) {
   var config=ConfigManager.Instance;
   if(!string.IsNullOrEmpty(config.LastLoadError))throw new IOException(config.LastLoadError);
   string effectiveProxy=local?null:config.EffectiveProxy;
   var current=local||config.UseProxy&&config.ActiveAutomaticHttpsReserve&&effectiveProxy!=config.AutomaticHttpsReserve?null:
    new AiRoute("Текущий маршрут",config.UseProxy?effectiveProxy:null,
    config.UseDagamiDns?config.DnsHost:null,config.UseProxy&&config.PublicProxySelected);
   string custom=string.IsNullOrWhiteSpace(config.SavedCustomProxy)?null:ApplicationRuntime.NormalizeCustomProxy(config.SavedCustomProxy,0);
   RunCancellable(token=>{
     token.ThrowIfCancellationRequested();
     string reserve=config.AutomaticHttpsReserve;
     string mode=config.SelectedProxyMode;
     List<AiRoute> candidates;
     IEnumerable<AiRoute> priority;
     if(local) {
      var selectedProfile=config.ExternalProfileForDraft();
      candidates=AutomaticAiRoute.LocalCandidates(selectedProfile==null?custom:selectedProfile.Proxy,reserve);
      priority=null;
     } else {
      DnsProviders.Initialize(null,false);
      string dns=DnsProviders.IsValidSpec(config.DnsHost,token)?config.DnsHost:null;
      bool hasKey=ManagedAccess.HasActiveDevice();
      var profile=config.ExternalProfileForDraft();
      candidates=AutomaticAiRoute.Candidates(service,current,hasKey,custom,dns,allowPublic,reserve);
      AutomaticAiRoute.IncludeSelectedManagedProfile(candidates,mode,hasKey);
      AutomaticAiRoute.IncludeExternalProfile(candidates,profile);
      candidates=candidates.OrderBy(AutomaticAiRoute.Stage).ToList();
      priority=AutomaticAiRoute.PreferredRoutes(config.VerifiedAiRoute(service),current,custom,reserve,profile,mode);
     }
     var progress=new TerminalProgress<string>(Console.Error.WriteLine);
     var publicRoutes=allowPublic?new AutomaticPublicRoutes(extended):null;
      var history=new AiRouteSearchHistory();
      var refused=new HashSet<IPAddress>();
     var result=AutomaticAiRoute.Select(candidates,
      (route,waveToken)=>AutomaticAiRoute.ProbeWithinBudget(attempt=>service=="Antigravity"?AutomaticAiRoute.ProbeAntigravity(route,refused,attempt):
        AutomaticAiRoute.Probe(route,service,attempt),waveToken,extended),
      allowPublic?(Func<string>)(()=>publicRoutes.NextBatch(service,progress,token,history)):null,
      new TerminalProgress<AiRouteProgress>(value=>Console.Error.WriteLine(value.Summary)),
      allowPublic?(Func<IEnumerable<AiRoute>>)(()=>AutomaticAiRoute.PublicProxyCombinations(publicRoutes.Latest,candidates,recent:true)):null,token,priority,history,
      ()=>publicRoutes!=null&&publicRoutes.HasRemaining);
     token.ThrowIfCancellationRequested();
     var selected=result.Route;
     if(selected!=null&&apply) {
      if(service=="Antigravity")config.SaveAntigravityLaunchRoute(selected);
      else AutomaticAiRoute.SaveProfile(config,selected,service);
     }
     if(json)WriteJson(new{
      service=service,found=selected!=null,applied=selected!=null&&apply,route=selected==null?null:selected.Name,
      dns=selected!=null&&selected.Dns!=null,publicProxy=selected!=null&&selected.PublicProxy,
      checkedRoutes=result.Progress.Checked,checkedPublic=publicRoutes==null||publicRoutes.Latest==null?0:publicRoutes.Latest.Checked
     });
     else if(selected!=null)Console.WriteLine(selected.Name+(apply?" · профиль сохранён":" · профиль проверен"));
     else {
      Console.Error.WriteLine("Подходящий маршрут не найден.");
      foreach(string line in result.Report)Console.Error.WriteLine(BugReports.Clean(line));
     }
     if(selected==null)Environment.ExitCode=3;
    },extended?AutomaticAiRoute.ExtendedSearchTimeout:AutomaticAiRoute.SearchTimeout);
  }

  static void WriteJson(object value) {Console.WriteLine(new JavaScriptSerializer().Serialize(value));}

  sealed class TerminalProgress<T>:IProgress<T> {
   readonly Action<T> report;
   internal TerminalProgress(Action<T> report) {this.report=report;}
   public void Report(T value) {report(value);}
  }
 }
}
