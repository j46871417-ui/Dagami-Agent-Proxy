using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace DevProxyApp {
 internal sealed class AiRoute {
  internal readonly string Name, Proxy, Dns;
  internal readonly bool PublicProxy;
  internal bool? ProfileDns {get;set;}

  internal AiRoute(string name,string proxy,string dns,bool publicProxy=false) {
   Name=name;Proxy=proxy;Dns=dns;PublicProxy=publicProxy;
  }

  internal string UpstreamKey {
   get {
    if(string.IsNullOrWhiteSpace(Proxy)||ApplicationRuntime.IsDirectProxyValue(Proxy))return "direct";
    Uri address;
    return UpstreamProxyDiagnostics.TryParse(Proxy,out address)?address.AbsoluteUri:Proxy;
   }
  }

  internal string SearchKey { get {return UpstreamKey+"\n"+DnsKey;} }

  internal string DnsKey {
   get {
    string dns=(Dns??"").Trim().TrimEnd('.');
    string provider=DnsProviders.MatchBuiltInProvider(dns);
    Uri address;
    if(provider!=null)dns="builtin:"+provider;
    else if(Uri.TryCreate(dns,UriKind.Absolute,out address))dns=address.AbsoluteUri;
    else dns=dns.ToLowerInvariant();
    return dns;
   }
  }

  internal bool SameRoute(AiRoute other) {
   if(other==null||Dns!=other.Dns||PublicProxy!=other.PublicProxy)return false;
   if(Proxy==other.Proxy)return true;
   return Dns!=null&&(Proxy==null&&other.Proxy=="direct"||Proxy=="direct"&&other.Proxy==null);
  }

 }

 internal static class AiRouteExclusions {
  internal static string ProxyKey(AiRoute route) {
   Uri endpoint;
   if(!UpstreamProxyDiagnostics.TryParse(route.Proxy,out endpoint))return route.UpstreamKey;
   string host=endpoint.IdnHost.Trim('[',']').TrimEnd('.');
   IPAddress address;
   if(IPAddress.TryParse(host,out address))host=(address.IsIPv4MappedToIPv6?address.MapToIPv4():address).ToString();
   if(string.Equals(host,"localhost",StringComparison.OrdinalIgnoreCase))host="127.0.0.1";
   return host+"\n"+endpoint.Port;
  }

  internal static bool MatchesRetry(AiRoute route,AiRoute previous,bool changeDns) {
   if(previous==null)return true;
   if(changeDns)return route.UpstreamKey==previous.UpstreamKey&&route.Dns!=null&&route.DnsKey!=previous.DnsKey;
   return route.UpstreamKey!="direct"&&route.DnsKey==previous.DnsKey&&
    !StringComparer.OrdinalIgnoreCase.Equals(ProxyKey(route),ProxyKey(previous));
  }
 }

 internal enum AiRouteSearchStage {
  Preparation, Routes, PublicCatalog, PublicAddresses, AppSave, WindowsApply, WindowsVerify
 }

 internal sealed class AiRouteSearchHistory {
  readonly object sync=new object();
  readonly HashSet<string> probed=new HashSet<string>(StringComparer.Ordinal);
  readonly Stopwatch clock=Stopwatch.StartNew();
  readonly Dictionary<AiRouteSearchStage,TimeSpan> durations=new Dictionary<AiRouteSearchStage,TimeSpan>();
  AiRouteSearchStage stage=AiRouteSearchStage.Preparation;
  TimeSpan stageStarted;
  int publicRouteChecks,publicRoutePasses;
  internal int Checked {get;private set;}
  internal int Passed {get;private set;}

  internal bool HasProbed(AiRoute route) {
   lock(sync)return probed.Contains(route.SearchKey);
  }

  internal void MarkProbed(AiRoute route) {
   lock(sync)probed.Add(route.SearchKey);
  }

  internal void RecordRoute(AiRoute route,bool passed) {
   MarkProbed(route);
   Checked++;
   if(passed)Passed++;
   if(route.PublicProxy) {
    publicRouteChecks++;
    if(passed)publicRoutePasses++;
   }
  }

  internal void SetStage(AiRouteSearchStage next) {
   lock(sync) {
    if(!clock.IsRunning||stage==next)return;
    RecordTime();
    stage=next;
   }
  }

  internal void Finish() {
   lock(sync) {
    if(!clock.IsRunning)return;
    clock.Stop();
    RecordTime();
   }
  }

  void RecordTime() {
   TimeSpan elapsed=clock.Elapsed,total;
   durations.TryGetValue(stage,out total);
   durations[stage]=total+elapsed-stageStarted;
   stageStarted=elapsed;
  }

  internal string Details(bool allowPublic,PublicProxyScan publicScan,bool interrupted=false) {
   Finish();
   var lines=new List<string>{
    "Время подбора — "+Seconds(clock.Elapsed),
    (interrupted?"Поиск остановился на этапе «":"Последний этап — «")+StageName(stage)+"».",
    "Настроенные маршруты и DNS: проверено "+(Checked-publicRouteChecks)+" · прошли "+(Passed-publicRoutePasses)
   };
   if(!allowPublic)lines.Add("Проверка публичных прокси выключена.");
   else if(publicScan==null)lines.Add("Проверка публичных адресов не началась.");
   else {
    lines.Add("Публичные адреса: проверено "+publicScan.Checked+" из "+publicScan.Total+
     " · ответили "+publicScan.Responded+" · прошли "+publicScan.Passed+
     (publicScan.Skipped==0?"":" · уже проверены "+publicScan.Skipped));
   }
   if(publicRouteChecks>0)lines.Add("Маршруты с публичным прокси: проверено "+publicRouteChecks+" · прошли "+publicRoutePasses);
   lines.Add("Время по этапам");
   foreach(var entry in durations.OrderByDescending(item=>item.Value))
    lines.Add(StageName(entry.Key)+" — "+Seconds(entry.Value));
   return string.Join("\r\n",lines);
  }

  static string Seconds(TimeSpan time) {return time.TotalSeconds.ToString("0.0")+" с";}

  static string StageName(AiRouteSearchStage value) {
   switch(value) {
    case AiRouteSearchStage.Routes:return "Проверка маршрутов и DNS";
    case AiRouteSearchStage.PublicCatalog:return "Загрузка списка публичных прокси";
    case AiRouteSearchStage.PublicAddresses:return "Проверка публичных адресов";
    case AiRouteSearchStage.AppSave:return "Сохранение маршрута приложения";
    case AiRouteSearchStage.WindowsApply:return "Применение настроек Windows";
    case AiRouteSearchStage.WindowsVerify:return "Проверка через настройки Windows";
    default:return "Подготовка";
   }
  }
 }

 internal sealed class AiRouteSelection {
  internal AiRoute Route;
  internal AiRouteProgress Progress;
  internal List<AiRoute> Remaining;
  internal readonly List<AiRoute> Alternatives=new List<AiRoute>();
  internal readonly List<string> Report=new List<string>();
 }

 internal sealed class AiRouteProgress {
  internal readonly int Checked, Total, Passed;
  internal AiRouteProgress(int completed,int total,int passed) {Checked=completed;Total=total;Passed=passed;}
  internal string Summary {get {return "Маршруты · проверено "+Checked+"/"+Total+" · прошли "+Passed+" · не прошли "+(Checked-Passed);}}
 }

 internal sealed class PublicCandidateCache {
  readonly object sync=new object();
  Uri[] lastGood=new Uri[0];

  internal IList<Uri> Load(Func<IList<Uri>> download,CancellationToken token) {
   try {
    var candidates=download();
    token.ThrowIfCancellationRequested();
    if(candidates.Count>0)lock(sync)lastGood=candidates.ToArray();
    return candidates;
   } catch(IOException) {
    token.ThrowIfCancellationRequested();
    lock(sync) {
     if(lastGood.Length==0)throw;
     Logger.Trace("[Public proxy] Каталог недоступен. Повторно проверяем адреса из памяти.");
     return lastGood;
    }
   }
  }
 }

 internal sealed class AutomaticPublicRoutes {
  static readonly PublicCandidateCache cache=new PublicCandidateCache();
  const int StandardCandidates=32, ExtendedCandidates=128;
  static int nextOffset;
  readonly int maxCandidates;
  readonly bool extended;
  readonly Predicate<Uri> allowed;
  PublicProxySearch search;

  internal AutomaticPublicRoutes(bool extended=false,Predicate<Uri> allowed=null) {
   this.extended=extended;
   this.allowed=allowed;
   maxCandidates=extended?ExtendedCandidates:StandardCandidates;
  }

  internal static Uri[] CandidateWindow(IList<Uri> candidates,int limit,uint offset) {
   int count=Math.Min(candidates.Count,limit);
   if(count==candidates.Count)return candidates.ToArray();
   int start=(int)(offset%(uint)candidates.Count);
   var window=new Uri[count];
   for(int i=0;i<count;i++)window[i]=candidates[(start+i)%candidates.Count];
   return window;
  }
  bool unavailable;
  internal PublicProxyScan Latest {get;private set;}
  internal bool HasRemaining {get {return !unavailable&&(search==null||search.HasRemaining);}}
  internal PublicProxyScan Snapshot() {return search==null?null:search.Snapshot();}

  internal string Next(string service,IProgress<string> progress,CancellationToken token) {
   return Search(service,progress,token,null);
  }

  internal string NextBatch(string service,IProgress<string> progress,CancellationToken token,AiRouteSearchHistory history) {
   return Search(service,progress,token,history);
  }

  string Search(string service,IProgress<string> progress,CancellationToken token,AiRouteSearchHistory history) {
   token.ThrowIfCancellationRequested();
   if(search==null) {
    if(history!=null)history.SetStage(AiRouteSearchStage.PublicCatalog);
    Logger.Trace("[Auto AI route] Загрузка каталога публичных прокси");
    if(progress!=null)progress.Report("Загружаем список публичных прокси…");
    try {
     var candidates=cache.Load(()=>PublicProxyCandidates.LoadCandidates(token),token);
     if(allowed!=null)candidates=candidates.Where(uri=>allowed(uri)).ToList();
     if(candidates.Count==0){unavailable=true;return null;}
     int offset=Interlocked.Add(ref nextOffset,maxCandidates);
     search=new PublicProxySearch(CandidateWindow(candidates,maxCandidates,unchecked((uint)(offset-maxCandidates))));
    }
    catch(IOException) {unavailable=true;throw;}
   }
   if(history!=null)history.SetStage(AiRouteSearchStage.PublicAddresses);
   Func<Uri,CancellationToken,PublicProxyProbe> verify=(uri,attempt)=>{
    if(history!=null&&history.HasProbed(new AiRoute("Публичный прокси",uri.GetLeftPart(UriPartial.Authority),null,true)))
     return PublicProxyProbe.AlreadyChecked;
    return AutomaticAiRoute.ProbePublic(uri,service,attempt,extended);
   };
   Latest=history==null?search.Next(verify,progress,token):search.NextBatch(verify,progress,token);
   if(history!=null)foreach(int number in Latest.RecentCheckedNumbers())
    history.MarkProbed(new AiRoute("Публичный прокси",Latest.Address(number),null,true));
   return Latest.Proxy;
  }
 }

 internal sealed class RouteComparisonResult {
  internal readonly string Name, Failure;
  internal readonly long Milliseconds;
  internal RouteComparisonResult(string name,string failure,long milliseconds) {
   Name=name;Failure=failure;Milliseconds=milliseconds;
  }
  internal string Report {get{return Name+" · "+Milliseconds+" мс · "+
   (Failure==null?"контрольные HTTPS-проверки пройдены":BugReports.Clean(Failure));}}
 }

 internal static class AutomaticAiRoute {
  internal const string AllServices="Все сервисы";
  internal static readonly string[] Services={"Gemini","Antigravity","Codex","Claude","Cursor","ChatGPT"};
  internal const int SearchTimeout=60000;
  internal const int ExtendedSearchTimeout=120000;
  internal const int BackgroundSearchTimeout=25000;
  const int RouteProbeTimeout=12000, ExtendedRouteProbeTimeout=20000;

  internal static int SearchDuration(int selection,bool background) {
   if(background)return BackgroundSearchTimeout;
   switch(selection) {
    case 1:return ExtendedSearchTimeout;
    case 2:return Timeout.Infinite;
    default:return SearchTimeout;
   }
  }

  internal static string ProbeWithinBudget(Func<CancellationToken,string> probe,CancellationToken token,bool extended) {
   return ProbeWithDeadline(probe,token,extended?ExtendedRouteProbeTimeout:RouteProbeTimeout);
  }

  internal static string CheckSavedAntigravityRoute(AiRoute route,CancellationToken token) {
   return ProbeWithinBudget(attempt=>ProbeAntigravity(route,new HashSet<IPAddress>(),attempt),token,false);
  }

  internal static string ProbeWithDeadline(Func<CancellationToken,string> probe,CancellationToken token,int milliseconds) {
   using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)) {
    token.ThrowIfCancellationRequested();
    deadline.CancelAfter(milliseconds);
    try {
     string failure=probe(deadline.Token);
     token.ThrowIfCancellationRequested();
     if(!deadline.IsCancellationRequested)return failure;
    } catch(OperationCanceledException) {
     token.ThrowIfCancellationRequested();
     if(!deadline.IsCancellationRequested)throw;
    }
    return "истёк лимит проверки маршрута";
   }
  }
  const int ProbeTimeout=6500;
  const string DagamiReserveDoh="https://test-dns.dagami.ru/dns-query";

  sealed class Check {
   internal readonly string Host, Path, Body, Headers, ContentType;
   internal readonly Func<int,bool> Accept;
   internal readonly bool GoogleLogin, Supplemental;
   internal Check(string host,string path,Func<int,bool> accept,string body=null,string headers=null,bool googleLogin=false,string contentType="application/json",bool supplemental=false) {
    Host=host;Path=path;Accept=accept;Body=body;Headers=headers;GoogleLogin=googleLogin;ContentType=contentType;Supplemental=supplemental;
   }
  }

  static readonly Check[] AntigravityApiChecks={
   new Check("cloudcode-pa.googleapis.com",AntigravityDiagnostics.ModelProbePath,status=>status==401,"{}"),
   new Check("daily-cloudcode-pa.googleapis.com",AntigravityDiagnostics.LoadCodeAssistPath,status=>status==401,"{}"),
   new Check("aicode.googleapis.com","/",status=>Ok(status)||status==401||status==404,supplemental:true)
  };

  static bool Ok(int status) {return status>=200&&status<300;}
  static bool ApiAvailable(int status) {return Ok(status)||status==400||status==401||status==404||status==405;}
  internal static bool IsGoogleLoginRedirect(int status,string location) {
   Uri url;
   return (status==302||status==303||status==307||status==308)&&Uri.TryCreate(location,UriKind.Absolute,out url)&&
    url.Scheme=="https"&&url.IsDefaultPort&&url.UserInfo.Length==0&&url.IdnHost=="accounts.google.com";
  }

  static Check[] Checks(string service) {
   switch(service) {
    case "Gemini": return new[]{
     new Check("gemini.google.com","/app",Ok,googleLogin:true),
     new Check("geminiweb-pa.clients6.google.com","/",ApiAvailable,supplemental:true)
    };
    case "Antigravity": return new[]{
     new Check("accounts.google.com","/o/oauth2/v2/auth?client_id=dagami-connection-check.invalid&response_type=code",
      status=>status==400,googleLogin:true),
     new Check("oauth2.googleapis.com","/token",status=>status==400||status==401,
      AntigravityDiagnostics.TokenProbeBody,contentType:AntigravityDiagnostics.TokenProbeContentType),
     new Check("www.googleapis.com","/oauth2/v2/userinfo",status=>status==401)
    }.Concat(AntigravityApiChecks).ToArray();
    case "Codex": return new[]{new Check("api.openai.com","/v1/models",status=>status==401)};
    case "ChatGPT": return new[]{new Check("chatgpt.com","/robots.txt",status=>status==200)};
    case "Claude": return new[]{new Check("api.anthropic.com","/v1/models",status=>status==401,null,"anthropic-version: 2023-06-01\r\n")};
    case "Cursor": return new[]{new Check("api2.cursor.sh","/",ApiAvailable)};
    default: throw new ArgumentException("Выберите ИИ-сервис для проверки.");
   }
  }

  internal static bool SupportsDns(string service) {return Array.IndexOf(Services,service)>=0;}

  internal static int Stage(AiRoute route) {
   if(route.Dns!=null)return route.Proxy==null||route.Proxy=="direct"?0:2;
   return route.Proxy=="direct"?3:1;
  }

  internal static List<AiRoute> Candidates(string service,AiRoute current,bool hasKey,string custom,string dns,bool allowPublic,string httpsReserve=null) {
   var routes=new List<AiRoute>();
   Action<AiRoute> add=route=>{if(!routes.Exists(route.SameRoute))routes.Add(route);};
   if(service==AllServices||SupportsDns(service)) {
    if(dns!=null)add(new AiRoute("Выбранный DNS",null,dns));
    foreach(var provider in DnsCatalogue.Options())add(new AiRoute(provider.Name,null,provider.Url));
    add(new AiRoute("Dagami DNS",null,"dns.dagami.ru"));
    add(new AiRoute("Резервный Dagami DoH",null,DagamiReserveDoh));
    add(new AiRoute("MagicDNS",null,DnsProviders.MagicDnsHost));
    add(new AiRoute("Comss.one",null,"dns.comss.one"));
    add(new AiRoute("GeoHide",null,"dns.geohide.ru"));
   }
   if(current!=null&&(!current.PublicProxy||allowPublic)&&
      (!ManagedAccess.IsProfile(current.Proxy)||hasKey)&&
      (current.Proxy!=null||current.Dns!=null)) {
    add(current);
    IncludeIndependentRoutes(routes,current);
   }
   if(custom!=null&&custom!="direct")add(new AiRoute("Свой прокси",custom,null));
    if(httpsReserve!=null)add(new AiRoute("Резервный HTTPS-прокси",httpsReserve,null));
   foreach(var route in CombinedRoutes(routes.Where(route=>Stage(route)==1),routes.Where(route=>Stage(route)==0)).ToArray())
    add(route);
   add(new AiRoute("Системный маршрут","direct",null));
   return routes.OrderBy(Stage).ToList();
  }

  internal static IEnumerable<AiRoute> CombinedRoutes(IEnumerable<AiRoute> proxies,IEnumerable<AiRoute> resolvers) {
   var dns=new HashSet<string>();
   var uniqueResolvers=resolvers.Where(resolver=>dns.Add(resolver.Dns)).ToArray();
   foreach(var proxy in proxies) {
    // Managed modes resolve destinations at the gateway.
    if(ManagedAccess.IsProfile(proxy.Proxy))continue;
    foreach(var resolver in uniqueResolvers)
     yield return new AiRoute(resolver.Name+" + "+proxy.Name,proxy.Proxy,resolver.Dns,proxy.PublicProxy);
   }
  }

  internal static List<AiRoute> LocalCandidates(string custom,string reserve) {
   var routes=new List<AiRoute>();
   if(!string.IsNullOrWhiteSpace(custom)&&!ApplicationRuntime.IsDirectProxyValue(custom)&&!ManagedAccess.IsProfile(custom))
    routes.Add(new AiRoute("Свой прокси",custom,null));
   if(!string.IsNullOrWhiteSpace(reserve)&&!ManagedAccess.IsProfile(reserve))
    routes.Add(new AiRoute("Резервный HTTPS-прокси",reserve,null));
   routes.Add(new AiRoute("Системный маршрут / VPN","direct",null));
   return routes;
  }

  internal static IEnumerable<AiRoute> PublicProxyCombinations(PublicProxyScan scan,IList<AiRoute> configured,bool recent=false) {
   if(scan==null)yield break;
   var numbers=recent?scan.RecentRespondedNumbers().Take(2):scan.RespondedNumbers();
   var proxies=numbers.Select(number=>new AiRoute("публичный прокси №"+number,scan.Address(number),null,true));
   var known=new HashSet<string>(configured.Where(route=>Stage(route)==2).Select(route=>route.SearchKey),StringComparer.Ordinal);
   var resolvers=configured.Where(route=>Stage(route)==0);
   if(recent)resolvers=resolvers.Take(2);
   foreach(var route in CombinedRoutes(proxies,resolvers))
    if(known.Add(route.SearchKey))yield return route;
  }

  internal static void IncludeExternalProfile(List<AiRoute> routes,ExternalConnectionProfile profile) {
   if(profile==null)return;
   var selected=ExternalRoute(profile);
   string upstream=selected.UpstreamKey;
   routes.RemoveAll(route=>route.Proxy==profile.Proxy||
    upstream!="direct"&&route.UpstreamKey==upstream);
   routes.Add(selected);
   IncludeIndependentRoutes(routes,selected);
  }

  internal static void IncludeIndependentRoutes(List<AiRoute> routes,AiRoute combined) {
   if(combined.Dns==null||combined.UpstreamKey=="direct"||ManagedAccess.IsProfile(combined.Proxy))return;
   var proxy=new AiRoute(combined.Name+" · только прокси",combined.Proxy,null,combined.PublicProxy);
   var dns=new AiRoute(combined.Name+" · только DNS",null,combined.Dns){ProfileDns=true};
   if(!routes.Any(route=>route.SearchKey==proxy.SearchKey))routes.Add(proxy);
   if(!routes.Any(route=>route.SearchKey==dns.SearchKey))routes.Add(dns);
  }

  static AiRoute ExternalRoute(ExternalConnectionProfile profile) {
   return new AiRoute("Профиль внешнего клиента",profile.Proxy,profile.Dns){ProfileDns=profile.Dns!=null};
  }

  internal static void IncludeSelectedManagedProfile(List<AiRoute> routes,string mode,bool hasKey) {
   if(!hasKey)return;
   var selected=SelectedManagedProfile(mode);
   if(selected!=null&&!routes.Exists(selected.SameRoute))routes.Add(selected);
  }

  static AiRoute SelectedManagedProfile(string mode) {
   if(mode=="key")return new AiRoute("Прокси Dagami",ManagedAccess.Profile,null);
   if(mode=="paid")return new AiRoute("Приватные прокси Dagami",ManagedAccess.PaidProfile,null);
   return null;
  }

  internal static IEnumerable<AiRoute> PreferredRoutes(AiRoute preferred,AiRoute current,string custom,string reserve,
   ExternalConnectionProfile profile=null,string mode="custom") {
   if(profile!=null) {
    var selected=ExternalRoute(profile);
    yield return selected;
    var alternatives=new List<AiRoute>();
    IncludeIndependentRoutes(alternatives,selected);
    foreach(var route in alternatives)yield return route;
   }
   if(preferred!=null)yield return preferred;
   if(current!=null)yield return current;
   if(custom!=null&&custom!="direct")yield return new AiRoute("Свой прокси",custom,null);
   var managed=SelectedManagedProfile(mode);
   if(managed!=null)yield return managed;
   if(reserve!=null)yield return new AiRoute("Резервный HTTPS-прокси",reserve,null);
   if(mode=="custom"&&(string.IsNullOrWhiteSpace(custom)||ApplicationRuntime.IsDirectProxyValue(custom))&&
      (current==null||string.IsNullOrWhiteSpace(current.Proxy)||ApplicationRuntime.IsDirectProxyValue(current.Proxy)))
    yield return new AiRoute("Системный маршрут","direct",null);
  }

  internal static List<AiRoute> BackgroundAntigravityCandidates(IEnumerable<AiRoute> candidates,AiRoute current,
   bool proxyEnabled,bool dnsEnabled,string savedDns) {
   if(current!=null&&ManagedAccess.IsPaidProfile(current.Proxy))return new List<AiRoute>();
   return candidates.Where(route=>!route.PublicProxy&&!route.SameRoute(current)&&
    (route.Proxy==null||proxyEnabled&&route.Proxy!="direct")&&
    !ManagedAccess.IsPaidProfile(route.Proxy)&&
    (route.Dns==null||dnsEnabled&&(route.Dns==savedDns||route.Dns=="dns.dagami.ru"||route.Dns==DagamiReserveDoh))).ToList();
  }

  internal static string Probe(AiRoute route,string service,CancellationToken token=default(CancellationToken),bool? profileDns=null) {
   using(var bridge=new LocalProxyBridge()) {
    bool useProfileDns=profileDns??route.ProfileDns??ConfigManager.Instance.UsesProfileDns(route.Proxy,route.Dns);
    if(!bridge.StartForProbe(route.Proxy??"direct",route.Dns,token,useProfileDns))return "временный мост не запустился";
    return VerifyRunning(bridge.BoundPort,service,ManagedAccess.IsProfile(route.Proxy),token);
   }
  }

  internal static AiRoute[] ComparisonRoutes(ConfigManager config) {
   if(!string.IsNullOrEmpty(config.LastLoadError))throw new IOException(config.LastLoadError);
   var routes=new List<AiRoute> {
    new AiRoute("Системный маршрут / VPN","direct",null) {ProfileDns=false},
    new AiRoute("Текущий профиль",config.EffectiveProxy,WindowsCli.AppDnsEnabled(config)?config.DnsHost:null,config.PublicProxySelected)
   };
   var external=config.ExternalProfileForDraft();
   if(external!=null)
    routes.Add(new AiRoute("Внешний профиль",external.Proxy,external.Dns) {ProfileDns=true});
   var reserve=config.HttpsReserveFor(config.EffectiveProxy,config.PublicProxySelected);
   if(reserve!=null)routes.Add(new AiRoute("HTTPS-резерв",reserve,null) {ProfileDns=false});
   return routes.GroupBy(route=>route.SearchKey).Select(group=>group.First()).ToArray();
  }

  internal static string[] CompareRoutes(AiRoute[] routes,string service,CancellationToken token=default(CancellationToken)) {
   return CompareCandidates(routes,service,token).Select(result=>result.Report).ToArray();
  }

  internal static RouteComparisonResult[] CompareCandidates(AiRoute[] routes,string service,CancellationToken token) {
   DnsProviders.Initialize(null,false);
   var reports=new RouteComparisonResult[routes.Length];
   Parallel.For(0,routes.Length,new ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=4},index=>{
    var route=routes[index];
    var elapsed=Stopwatch.StartNew();
    string failure;
    try {
     failure=ProbeWithinBudget(attempt=>service=="Antigravity"
      ?ProbeAntigravity(route,new HashSet<IPAddress>(),attempt):Probe(route,service,attempt),token,true);
    } catch(Exception error) {
     token.ThrowIfCancellationRequested();
     failure="проверка прервана ("+error.GetType().Name+")";
    }
    reports[index]=new RouteComparisonResult(route.Name,failure,elapsed.ElapsedMilliseconds);
   });
   return reports;
  }

  internal static PublicProxyProbe ProbePublic(Uri proxy,string service,CancellationToken token,bool extended=false) {
   token.ThrowIfCancellationRequested();
   using(var bridge=new LocalProxyBridge()) {
    string failure=ProbeWithDeadline(attempt=>{
     if(!bridge.StartForProbe(proxy.AbsoluteUri,null,attempt))return "временный мост не запустился";
     return VerifyRunning(bridge.BoundPort,service,token:attempt);
    },token,extended?14000:8000);
    if(!bridge.UpstreamAnswered)return new PublicProxyProbe(false,failure??"ответ прокси не подтверждён");
    return new PublicProxyProbe(true,failure);
   }
  }

  internal static LocalProxyBridge StartAntigravityBridge(AiRoute route,CancellationToken token=default(CancellationToken)) {
   var bridge=new LocalProxyBridge();
   try {
    bool profileDns=route.ProfileDns??ConfigManager.Instance.UsesProfileDns(route.Proxy,route.Dns);
    if(bridge.StartForProbe(route.Proxy??"direct",route.Dns,token,profileDns))
     return bridge;
   } catch {bridge.Dispose();throw;}
   bridge.Dispose();
   return null;
  }

  internal static string ProbeAntigravity(AiRoute route,HashSet<IPAddress> refused,CancellationToken token=default(CancellationToken)) {
   using(var bridge=StartAntigravityBridge(route,token))
    return VerifyAntigravity(bridge,refused,token);
  }

  internal static string VerifyAntigravity(LocalProxyBridge bridge,HashSet<IPAddress> refused,CancellationToken token=default(CancellationToken)) {
   if(bridge==null)return "локальный мост не запустился";
   if(refused.Count==0&&bridge.SelectedDnsProvider==null)return VerifyRunning(bridge.BoundPort,"Antigravity",bridge.IsManagedRoute,token);
   int pid;
   using(var process=Process.GetCurrentProcess())pid=process.Id;
   long before=bridge.AntigravityApiConnections;
   string failure=VerifyRunning(bridge.BoundPort,"Antigravity",token:token);
   if(failure!=null)return failure;
   var connections=bridge.AntigravityApiPeers(before,new HashSet<int>{pid});
   return UnexpectedDnsProvider(bridge.SelectedDnsProvider,connections.Select(peer=>peer.DnsSource)) ??
    RefusedSmartDnsAddress(connections.Select(peer=>peer.SmartDnsAddress),refused);
  }

  internal static string UnexpectedDnsProvider(string expected,IEnumerable<DnsEndpoint> sources) {
   if(expected==null)return null;
   var providers=sources.Select(source=>source==null?null:source.Provider).Distinct().ToArray();
   if(providers.Length==0||providers.Contains(null))return "выбранный Smart DNS не подтверждён для модельного API";
   var alternatives=providers.Where(provider=>provider!=expected).Select(DnsProviders.ProviderName).ToArray();
   return alternatives.Length==0?null:"API ответил через резервный DNS: "+string.Join(", ",alternatives);
  }

  internal static string RefusedSmartDnsAddress(IEnumerable<IPAddress> addresses,HashSet<IPAddress> refused) {
   var shared=addresses.FirstOrDefault(address=>address!=null&&refused.Contains(address));
   return shared==null?null:"повторяет адрес Smart DNS с региональным отказом ("+shared+")";
  }

  internal static string VerifyRunning(int port,string service,bool managed=false,CancellationToken token=default(CancellationToken)) {
   return VerifyChecks(port,Checks(service),managed?15000:ProbeTimeout,token:token);
  }

  internal static async Task<string> VerifySystem(string service,int proxyPort,
   Func<IWebProxy> readProxy=null,int timeout=15000,CancellationToken cancellation=default(CancellationToken)) {
   using(var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation)) {
    cancellation.ThrowIfCancellationRequested();
    var token=stop.Token;
    var pending=Task.Run(()=>VerifySystemChecks(service,proxyPort,readProxy,token));
    var limit=Task.Delay(timeout,token);
    try {
     var completed=await Task.WhenAny(pending,limit).ConfigureAwait(false);
     cancellation.ThrowIfCancellationRequested();
     if(completed==pending)return await pending.ConfigureAwait(false);
     return "Истёк лимит проверки маршрута Windows.";
    } finally {stop.Cancel();}
   }
  }

  static string VerifySystemChecks(string service,int proxyPort,Func<IWebProxy> readProxy,CancellationToken token) {
   IWebProxy systemProxy=null;
   if(proxyPort>0||readProxy!=null) {
    try { systemProxy=(readProxy??WebRequest.GetSystemWebProxy)(); }
    catch(System.Security.SecurityException) {return "PAC · Windows запретила доступ к настройкам прокси.";}
    catch(Exception error) {return "PAC · не удалось прочитать настройки прокси Windows ("+error.GetType().Name+").";}
   }
   foreach(var check in Checks(service).Where(check=>!check.Supplemental)) {
    var destination=new Uri("https://"+check.Host+check.Path);
    IWebProxy verifiedProxy=proxyPort<=0?systemProxy:null;
    if(proxyPort>0) {
     try {
      token.ThrowIfCancellationRequested();
      Uri resolved=systemProxy==null?null:systemProxy.GetProxy(destination);
      token.ThrowIfCancellationRequested();
      if(resolved==null||resolved==destination)return check.Host+" · PAC вернул прямой маршрут.";
      if(resolved.Scheme!=Uri.UriSchemeHttp||resolved.Host!="127.0.0.1"||resolved.Port!=proxyPort||resolved.UserInfo.Length!=0)
       return check.Host+" · PAC выбрал другой прокси вместо моста Dagami.";
      verifiedProxy=new WebProxy(resolved);
     } catch(OperationCanceledException) {return "Истёк лимит проверки маршрута Windows.";}
     catch(Exception error) {return check.Host+" · PAC не определил маршрут ("+error.GetType().Name+").";}
    }

    try {
     token.ThrowIfCancellationRequested();
     var request=(HttpWebRequest)WebRequest.Create(destination);
     request.Proxy=verifiedProxy;
     request.Timeout=ProbeTimeout;
     request.ReadWriteTimeout=ProbeTimeout;
     request.AllowAutoRedirect=false;
     request.KeepAlive=false;
     if(check.Headers!=null)foreach(string line in check.Headers.Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries)) {
      int at=line.IndexOf(':');
      if(at>0)request.Headers.Add(line.Substring(0,at),line.Substring(at+1).Trim());
     }
     using(token.Register(request.Abort)) {
      token.ThrowIfCancellationRequested();
      if(check.Body!=null) {
       request.Method="POST";
       request.ContentType=check.ContentType;
       byte[] body=System.Text.Encoding.UTF8.GetBytes(check.Body);
       request.ContentLength=body.Length;
       using(var stream=request.GetRequestStream())stream.Write(body,0,body.Length);
      }
      HttpWebResponse response;
      try {response=(HttpWebResponse)request.GetResponse();}
      catch(WebException error) {response=error.Response as HttpWebResponse;if(response==null)throw;}
      using(response) {
       int status=(int)response.StatusCode;
       using(var reader=new StreamReader(response.GetResponseStream())) {
        var chars=new char[8192];
        string body=new string(chars,0,reader.Read(chars,0,chars.Length));
        if(body.IndexOf("User location is not supported",StringComparison.OrdinalIgnoreCase)>=0||
         body.IndexOf("UNSUPPORTED_LOCATION",StringComparison.OrdinalIgnoreCase)>=0||
         body.IndexOf("unsupported_country",StringComparison.OrdinalIgnoreCase)>=0)
         return check.Host+" · сервис сообщил о региональном отказе.";
       }
       if(!check.Accept(status)&&!(check.GoogleLogin&&IsGoogleLoginRedirect(status,response.Headers["Location"])))
        return check.Host+" · HTTP "+status;
      }
     }
    } catch(WebException error) {
     return check.Host+" · "+SystemProbeError(error.Status);
    } catch(OperationCanceledException) {
     return "Истёк лимит проверки маршрута Windows.";
    } catch(Exception error) {
     return check.Host+" · "+error.GetType().Name;
    }
   }
   return null;
  }

  internal static string SystemProbeError(WebExceptionStatus status) {
   switch(status) {
    case WebExceptionStatus.NameResolutionFailure: return "DNS · имя сервиса не разрешилось.";
    case WebExceptionStatus.ProxyNameResolutionFailure: return "DNS · имя прокси не разрешилось.";
    case WebExceptionStatus.ConnectFailure: return "TCP · соединение не установилось.";
    case WebExceptionStatus.TrustFailure: return "TLS · сертификат не прошёл проверку.";
    case WebExceptionStatus.SecureChannelFailure: return "TLS · защищённый канал не установлен.";
    case WebExceptionStatus.Timeout:
    case WebExceptionStatus.RequestCanceled: return "Истёк лимит сетевого запроса.";
    default: return "Ошибка сетевого запроса ("+status+").";
   }
  }

  internal static string AntigravityApiReport(int port) {
   string failure=VerifyChecks(port,AntigravityApiChecks,includeSupplemental:true);
   return failure==null
    ?"API Antigravity: сетевые проверки прошли. Вход и ответ модели проверяются в Antigravity."
    :"API Antigravity: "+failure+".";
  }

  static string VerifyChecks(int port,Check[] checks,int timeout=ProbeTimeout,bool includeSupplemental=false,CancellationToken token=default(CancellationToken)) {
   token.ThrowIfCancellationRequested();
   if(port<=0)return "локальный мост не запустился";
   if(checks.Length==0)return null;
   var errors=new string[checks.Length];
   RunProbeWave(checks.Length,checks.Length,token,(index,attemptToken,stopSoon)=>{
    var check=checks[index];
    if(check.Supplemental&&!includeSupplemental)return;
    errors[index]=VerifyCheck(port,check,timeout,attemptToken);
    if(errors[index]!=null&&!includeSupplemental)stopSoon();
   });
   token.ThrowIfCancellationRequested();
   return Array.Exists(errors,error=>error!=null)?string.Join("; ",Array.FindAll(errors,error=>error!=null)):null;
  }

  static string VerifyCheck(int port,Check check,int timeout,CancellationToken token) {
   bool retry=true;
   while(true) {
    token.ThrowIfCancellationRequested();
     try {
      string location;
      int status=AntigravityDiagnostics.ProbeHttpStatus(check.Host,check.Path,check.Body,port,check.Headers,timeout,out location,check.ContentType,token);
      if(check.Accept(status)||(check.GoogleLogin&&IsGoogleLoginRedirect(status,location)))return null;
      if(!retry||!RetryableStatus(status))return check.Host+" — HTTP "+status;
     } catch(Exception error) {
      token.ThrowIfCancellationRequested();
       var failure=error as UpstreamConnectException;
      bool transient=error is TimeoutException||error is System.Net.Sockets.SocketException||error is ObjectDisposedException
       ||error is EndOfStreamException||failure!=null&&RetryableStatus(failure.Status);
      if(!retry||!transient)return ProbeFailureLabel(error)+check.Host+" — "+FriendlyProbeError(error);
     }
    retry=false;
   }
  }

  internal static string FriendlyProbeError(Exception error) {
   var socket=error as System.Net.Sockets.SocketException ?? error.InnerException as System.Net.Sockets.SocketException;
   if(socket!=null&&(socket.SocketErrorCode==System.Net.Sockets.SocketError.Interrupted||socket.SocketErrorCode==System.Net.Sockets.SocketError.OperationAborted))
    return "превышен тайм-аут проверки или соединение прервано.";
   if(socket!=null&&socket.SocketErrorCode==System.Net.Sockets.SocketError.TimedOut)
    return "превышен тайм-аут соединения.";
   if(error is ObjectDisposedException)
    return "превышен тайм-аут проверки.";
   return error.Message;
  }

  internal static string ProbeFailureLabel(Exception error) {
   if(error is System.Security.Authentication.AuthenticationException)return "TLS · ";
   if(error is UpstreamConnectException)return "CONNECT · ";
   var socket=error as System.Net.Sockets.SocketException;
   if(socket==null)return "";
   return socket.SocketErrorCode==System.Net.Sockets.SocketError.HostNotFound||
    socket.SocketErrorCode==System.Net.Sockets.SocketError.TryAgain||
    socket.SocketErrorCode==System.Net.Sockets.SocketError.NoData?"DNS · ":"TCP · ";
  }

  static bool RetryableStatus(int status) {
   return status==408||status==429||status==502||status==503||status==504;
  }

  internal static async Task StartAndVerify(Func<int> start,Func<int,Task<string>> verify,Action persist) {
   int port=start();
   if(port<=0)throw new IOException("Новый локальный мост не запустился.");
   string failure=await verify(port);
   if(failure!=null)throw new IOException("Проверка запущенного маршрута не прошла. "+failure+".");
   persist();
  }

  internal static void SaveProfile(ConfigManager config,AiRoute route,string service=null) {
   config.ChangeConnection(settings=>{
    bool profileDns=route.ProfileDns??settings.UsesProfileDns(route.Proxy,route.Dns);
    if(route.Proxy!=null) {
     string custom=settings.SavedCustomProxy;
     settings.LastProxy=route.Proxy;
     settings.PublicProxySelected=route.PublicProxy;
     bool usingReserve=route.Proxy==settings.AutomaticHttpsReserve;
     settings.ActiveAutomaticHttpsReserve=usingReserve;
     settings.CustomProxy=route.PublicProxy||ManagedAccess.IsProfile(route.Proxy)||usingReserve?custom:route.Proxy;
     string mode=ManagedAccess.IsPaidProfile(route.Proxy)?"paid":ManagedAccess.IsProfile(route.Proxy)?"key":route.PublicProxy?"public":"custom";
     if(!usingReserve)settings.SetProxySelectionDraft(mode,settings.CustomProxy,settings.SavedProxyRequireGemini);
     else if(settings.SavedProxyMode==null)settings.SetProxySelectionDraft("custom",custom,settings.SavedProxyRequireGemini);
    }
    settings.UseProxy=route.Proxy!=null;
    settings.UseDagamiDns=route.Dns!=null;
    settings.ActiveExternalDns=profileDns;
    if(route.Dns!=null)settings.DnsHost=route.Dns;
    if(service!=null)settings.RememberVerifiedAiRoute(service,route);
   });
  }

  static List<AiRoute> TakeWave(List<AiRoute> pending,int size) {
   var wave=new List<AiRoute>(size);
   var upstreams=new HashSet<string>(StringComparer.Ordinal);
   foreach(var route in pending) {
    if(upstreams.Add(route.UpstreamKey))wave.Add(route);
    if(wave.Count==size)break;
   }
   if(wave.Count<size) {
    foreach(var route in pending) {
     if(!wave.Contains(route))wave.Add(route);
     if(wave.Count==size)break;
    }
   }
   foreach(var route in wave)pending.Remove(route);
   return wave;
  }

  internal static void RunProbeWave(int count,int parallelism,CancellationToken token,
   Action<int,CancellationToken,Action> probe) {
   const int settleMilliseconds=250;
   using(var wave=CancellationTokenSource.CreateLinkedTokenSource(token)) {
    int found=0;
    // Keep fast alternatives and let the preferred route finish if it is already close.
    Action passed=()=>{if(Interlocked.Exchange(ref found,1)==0)wave.CancelAfter(settleMilliseconds);};
    try {
    Parallel.For(0,count,new ParallelOptions{MaxDegreeOfParallelism=parallelism,CancellationToken=wave.Token},
      index=>probe(index,wave.Token,passed));
    } catch(OperationCanceledException) {
     token.ThrowIfCancellationRequested();
     if(!wave.IsCancellationRequested||found==0)throw;
    }
   }
  }

  internal static AiRouteSelection Select(IList<AiRoute> routes,Func<AiRoute,CancellationToken,string> probe,Func<string> findPublic,
   IProgress<AiRouteProgress> progress=null,Func<IEnumerable<AiRoute>> publicCombinations=null,
   CancellationToken token=default(CancellationToken),IEnumerable<AiRoute> preferred=null,
   AiRouteSearchHistory history=null,Func<bool> publicRemaining=null,bool publicFirst=false,Predicate<AiRoute> allowed=null) {
   const int parallelism=4;
   var result=new AiRouteSelection();
   history=history??new AiRouteSearchHistory();
   var scheduled=new HashSet<string>(StringComparer.Ordinal);
   var pending=routes.Where(route=>(allowed==null||allowed(route))&&!history.HasProbed(route)&&scheduled.Add(route.SearchKey)).ToList();
   var priority=new List<AiRoute>();
   if(preferred!=null)foreach(var route in preferred) {
    int index=route==null?-1:pending.FindIndex(candidate=>candidate.SearchKey==route.SearchKey);
    if(index<0)continue;
    priority.Add(pending[index]);
    pending.RemoveAt(index);
   }
   pending.InsertRange(0,priority);
   var gate=new object();
   var clock=Stopwatch.StartNew();
   bool publicPossible=findPublic!=null;
   bool publicTurn=publicFirst;
   if(progress!=null)progress.Report(new AiRouteProgress(history.Checked,history.Checked+pending.Count,history.Passed));
   while(result.Route==null) {
    token.ThrowIfCancellationRequested();
    if(publicPossible&&(publicTurn||pending.Count==0)) {
     publicTurn=false;
     string proxy=null;
     try {
      proxy=findPublic();
      publicPossible=publicRemaining!=null&&publicRemaining();
      if(proxy==null&&!publicPossible)result.Report.Add("Публичный прокси — в списке не осталось подходящих адресов");
     } catch(IOException) {
      publicPossible=false;
      result.Report.Add("Публичный прокси — список адресов недоступен");
     }
     if(publicCombinations!=null) {
      var extra=publicCombinations().Where(route=>(allowed==null||allowed(route))&&!history.HasProbed(route)&&scheduled.Add(route.SearchKey)).ToList();
      int direct=pending.FindIndex(route=>Stage(route)==3);
      pending.InsertRange(direct<0?pending.Count:direct,extra);
     }
     if(proxy!=null) {
      var publicRoute=new AiRoute("Публичный прокси",proxy,null,true);
      if(allowed==null||allowed(publicRoute)) {
       result.Route=publicRoute;
       break;
      }
     }
    }
    pending.RemoveAll(history.HasProbed);
    if(pending.Count==0) {
     if(publicPossible)continue;
     break;
    }

    history.SetStage(AiRouteSearchStage.Routes);
    var wave=TakeWave(pending,parallelism);
    int total=history.Checked+wave.Count+pending.Count;
    var errors=new string[wave.Count];
    var completed=new bool[wave.Count];
    RunProbeWave(wave.Count,parallelism,token,(index,attempt,passed)=>{
     string failure;
     try {failure=probe(wave[index],attempt);}
     catch(IOException error) {failure="сбой подключения ("+error.GetType().Name+")";}
     catch(TimeoutException) {failure="истёк тайм-аут";}
     catch(System.Net.Sockets.SocketException error) {failure="сбой подключения ("+error.SocketErrorCode+")";}
     attempt.ThrowIfCancellationRequested();
     lock(gate) {
      attempt.ThrowIfCancellationRequested();
      completed[index]=true;
      errors[index]=failure;
      history.RecordRoute(wave[index],failure==null);
      if(failure==null)passed();
      if(progress!=null&&(history.Checked==total||clock.ElapsedMilliseconds>=250)) {
       progress.Report(new AiRouteProgress(history.Checked,total,history.Passed));
       clock.Restart();
      }
     }
    });
    for(int i=0;i<wave.Count;i++) {
     if(!completed[i]){pending.Add(wave[i]);continue;}
     string failure=errors[i];
     if(failure!=null)result.Report.Add(wave[i].Name+" — "+failure);
     else if(result.Route==null)result.Route=wave[i];
     else result.Alternatives.Add(wave[i]);
    }
    publicTurn=true;
   }
   token.ThrowIfCancellationRequested();
   result.Remaining=pending;
   result.Progress=new AiRouteProgress(history.Checked,history.Checked+pending.Count,history.Passed);
   if(progress!=null)progress.Report(result.Progress);
   return result;
  }
 }
}
