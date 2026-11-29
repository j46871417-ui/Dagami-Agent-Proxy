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

  internal AiRoute(string name,string proxy,string dns,bool publicProxy=false) {
   Name=name;Proxy=proxy;Dns=dns;PublicProxy=publicProxy;
  }

  internal bool SameRoute(AiRoute other) {
   if(other==null||Dns!=other.Dns||PublicProxy!=other.PublicProxy)return false;
   if(Proxy==other.Proxy)return true;
   return Dns!=null&&(Proxy==null&&other.Proxy=="direct"||Proxy=="direct"&&other.Proxy==null);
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

 internal sealed class AutomaticPublicRoutes {
  PublicProxySearch search;
  bool unavailable;
  internal PublicProxyScan Latest {get;private set;}
  internal bool HasRemaining {get {return !unavailable&&(search==null||search.HasRemaining);}}

  internal string Next(string service,IProgress<string> progress,CancellationToken token) {
   token.ThrowIfCancellationRequested();
   if(search==null) {
    if(progress!=null)progress.Report("Загружаем список публичных прокси…");
    try {search=new PublicProxySearch(PublicProxyCandidates.LoadCandidates());}
    catch(IOException) {unavailable=true;throw;}
   }
   Latest=search.Next(uri=>AutomaticAiRoute.ProbePublic(uri,service),progress,token);
   return Latest.Proxy;
  }
 }

 internal static class AutomaticAiRoute {
  internal static readonly string[] Services={"Gemini","Antigravity","Codex","Claude","Cursor"};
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
   new Check("daily-cloudcode-pa.googleapis.com",AntigravityDiagnostics.ModelProbePath,status=>status==401,"{}",supplemental:true),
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

  internal static List<AiRoute> Candidates(string service,AiRoute current,bool hasKey,string custom,string dns,bool allowPublic) {
   var routes=new List<AiRoute>();
   Action<AiRoute> add=route=>{if(!routes.Exists(route.SameRoute))routes.Add(route);};
   if(SupportsDns(service)) {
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
      (current.Proxy!=null||current.Dns!=null))add(current);
   if(custom!=null&&custom!="direct")add(new AiRoute("Свой прокси",custom,null));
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

  internal static IEnumerable<AiRoute> PublicProxyCombinations(PublicProxyScan scan,IList<AiRoute> configured) {
   if(scan==null)yield break;
   var proxies=scan.RespondedNumbers().Select(number=>new AiRoute("публичный прокси №"+number,scan.Address(number),null,true));
   var known=new HashSet<Tuple<string,string>>(configured.Where(route=>Stage(route)==2)
    .Select(route=>Tuple.Create(route.Proxy,route.Dns)));
   foreach(var route in CombinedRoutes(proxies,configured.Where(route=>Stage(route)==0)))
    if(known.Add(Tuple.Create(route.Proxy,route.Dns)))yield return route;
  }

  internal static List<AiRoute> BackgroundAntigravityCandidates(IEnumerable<AiRoute> candidates,AiRoute current,
   bool proxyEnabled,bool dnsEnabled,string savedDns) {
   if(current!=null&&ManagedAccess.IsPaidProfile(current.Proxy))return new List<AiRoute>();
   return candidates.Where(route=>!route.PublicProxy&&!route.SameRoute(current)&&
    (route.Proxy==null||proxyEnabled&&route.Proxy!="direct")&&
    !ManagedAccess.IsPaidProfile(route.Proxy)&&
    (route.Dns==null||dnsEnabled&&(route.Dns==savedDns||route.Dns=="dns.dagami.ru"||route.Dns==DagamiReserveDoh))).ToList();
  }

  internal static string Probe(AiRoute route,string service) {
   using(var bridge=new LocalProxyBridge()) {
    if(!bridge.Start(0,route.Proxy??"direct",route.Dns))return "временный мост не запустился";
    return VerifyRunning(bridge.BoundPort,service,ManagedAccess.IsProfile(route.Proxy));
   }
  }

  internal static PublicProxyProbe ProbePublic(Uri proxy,string service) {
   using(var bridge=new LocalProxyBridge()) {
    if(!bridge.Start(0,proxy.AbsoluteUri))return new PublicProxyProbe(false,"временный мост не запустился");
    string failure=VerifyRunning(bridge.BoundPort,service);
    if(!bridge.UpstreamAnswered)return new PublicProxyProbe(false,failure??"ответ прокси не подтверждён");
    return new PublicProxyProbe(true,failure);
   }
  }

  internal static string ProbeAntigravity(AiRoute route,HashSet<IPAddress> refused) {
   using(var bridge=new LocalProxyBridge()) {
    if(!bridge.Start(0,route.Proxy??"direct",route.Dns))return "временный мост не запустился";
    return VerifyAntigravity(bridge,refused);
   }
  }

  internal static string VerifyAntigravity(LocalProxyBridge bridge,HashSet<IPAddress> refused) {
   if(bridge==null)return "локальный мост не запустился";
   if(refused.Count==0&&bridge.SelectedDnsProvider==null)return VerifyRunning(bridge.BoundPort,"Antigravity",bridge.IsManagedRoute);
   int pid;
   using(var process=Process.GetCurrentProcess())pid=process.Id;
   long before=bridge.AntigravityApiConnections;
   string failure=VerifyRunning(bridge.BoundPort,"Antigravity");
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

  internal static string VerifyRunning(int port,string service,bool managed=false) {
   return VerifyChecks(port,Checks(service),managed?15000:ProbeTimeout);
  }

  internal static string VerifySystem(string service,bool proxy) {
   foreach(var check in Checks(service).Where(check=>!check.Supplemental)) {
    try {
     var request=(HttpWebRequest)WebRequest.Create("https://"+check.Host+check.Path);
     request.Proxy=proxy?WebRequest.GetSystemWebProxy():null;
     request.Timeout=ProbeTimeout;request.ReadWriteTimeout=ProbeTimeout;request.AllowAutoRedirect=false;request.KeepAlive=false;
     if(check.Headers!=null)foreach(string line in check.Headers.Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries)) {
      int at=line.IndexOf(':');if(at>0)request.Headers.Add(line.Substring(0,at),line.Substring(at+1).Trim());
     }
     if(check.Body!=null){request.Method="POST";request.ContentType=check.ContentType;byte[] body=System.Text.Encoding.UTF8.GetBytes(check.Body);request.ContentLength=body.Length;using(var stream=request.GetRequestStream())stream.Write(body,0,body.Length);}
     HttpWebResponse response;
     try{response=(HttpWebResponse)request.GetResponse();}
     catch(WebException error){response=error.Response as HttpWebResponse;if(response==null)throw;}
     using(response){
      int status=(int)response.StatusCode;
      using(var reader=new StreamReader(response.GetResponseStream())){
       var chars=new char[8192];int count=reader.Read(chars,0,chars.Length);string body=new string(chars,0,count);
       if(body.IndexOf("User location is not supported",StringComparison.OrdinalIgnoreCase)>=0||body.IndexOf("UNSUPPORTED_LOCATION",StringComparison.OrdinalIgnoreCase)>=0||body.IndexOf("unsupported_country",StringComparison.OrdinalIgnoreCase)>=0)return check.Host+" — региональный отказ";
      }
      if(!check.Accept(status)&&!(check.GoogleLogin&&IsGoogleLoginRedirect(status,response.Headers["Location"])))return check.Host+" — HTTP "+status;
     }
    }catch(Exception error){return check.Host+" — "+error.GetType().Name;}
   }
   return null;
  }

  internal static string AntigravityApiReport(int port) {
   string failure=VerifyChecks(port,AntigravityApiChecks,includeSupplemental:true);
   return failure==null
    ?"API Antigravity: сетевые проверки прошли. Вход и ответ модели проверяются в Antigravity."
    :"API Antigravity: "+failure+".";
  }

  static string VerifyChecks(int port,Check[] checks,int timeout=ProbeTimeout,bool includeSupplemental=false) {
   if(port<=0)return "локальный мост не запустился";
   var errors=new string[checks.Length];
   Parallel.For(0,checks.Length,index=>{
    var check=checks[index];
    if(check.Supplemental&&!includeSupplemental)return;
    for(int attempt=0;attempt<2;attempt++) {
     try {
      string location;
      int status=AntigravityDiagnostics.ProbeHttpStatus(check.Host,check.Path,check.Body,port,check.Headers,timeout,out location,check.ContentType);
      if(check.Accept(status)||(check.GoogleLogin&&IsGoogleLoginRedirect(status,location)))return;
      if(attempt==0&&RetryableStatus(status))continue;
      errors[index]=check.Host+" — HTTP "+status;
      return;
     } catch(Exception error) {
      var failure=error as UpstreamConnectException;
      bool transient=error is TimeoutException||error is System.Net.Sockets.SocketException||error is ObjectDisposedException
       ||error is EndOfStreamException||failure!=null&&RetryableStatus(failure.Status);
      if(attempt==0&&transient)continue;
      errors[index]=check.Host+" — "+error.Message;
      return;
     }
    }
   });
   return Array.Exists(errors,error=>error!=null)?string.Join("; ",Array.FindAll(errors,error=>error!=null)):null;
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

  internal static void SaveProfile(ConfigManager config,AiRoute route) {
   config.ChangeConnection(settings=>{
    if(route.Proxy!=null) {
     string custom=settings.SavedCustomProxy;
     settings.LastProxy=route.Proxy;
     settings.PublicProxySelected=route.PublicProxy;
     settings.CustomProxy=route.PublicProxy||ManagedAccess.IsProfile(route.Proxy)?custom:route.Proxy;
     string mode=ManagedAccess.IsPaidProfile(route.Proxy)?"paid":ManagedAccess.IsProfile(route.Proxy)?"key":route.PublicProxy?"public":"custom";
     settings.SetProxySelectionDraft(mode,settings.CustomProxy,settings.SavedProxyRequireGemini);
    }
    settings.UseProxy=route.Proxy!=null;
    settings.UseDagamiDns=route.Dns!=null;
    if(route.Dns!=null)settings.DnsHost=route.Dns;
   });
  }

  internal static AiRouteSelection Select(IList<AiRoute> routes,Func<AiRoute,string> probe,Func<string> findPublic,
   IProgress<AiRouteProgress> progress=null,Func<IEnumerable<AiRoute>> publicCombinations=null,
   CancellationToken token=default(CancellationToken)) {
   const int parallelism=4;
   var result=new AiRouteSelection();
   var pending=new List<AiRoute>(routes);
   var gate=new object();
   var clock=Stopwatch.StartNew();
   int checkedCount=0,passed=0,start=0;
   bool publicPending=findPublic!=null||publicCombinations!=null;
   if(progress!=null)progress.Report(new AiRouteProgress(0,pending.Count,0));
   while(result.Route==null) {
    token.ThrowIfCancellationRequested();
    if(publicPending&&(start==pending.Count||Stage(pending[start])>=2)) {
     publicPending=false;
     if(findPublic!=null) {
      try {
       string proxy=findPublic();
       if(proxy!=null) {
        result.Route=new AiRoute("Публичный прокси",proxy,null,true);
        break;
       }
       result.Report.Add("Публичный прокси — в списке не осталось подходящих адресов");
      } catch(IOException) {result.Report.Add("Публичный прокси — список адресов недоступен");}
     }
     if(publicCombinations!=null) {
      int direct=pending.FindIndex(start,route=>Stage(route)==3);
      pending.InsertRange(direct<0?pending.Count:direct,publicCombinations());
     }
    }
    if(start==pending.Count)break;
    int stage=Stage(pending[start]),end=start+1;
    while(end<pending.Count&&end-start<parallelism&&Stage(pending[end])==stage)end++;
    var errors=new string[end-start];
    Parallel.For(start,end,new ParallelOptions{MaxDegreeOfParallelism=parallelism,CancellationToken=token},index=>{
     string failure;
     try {failure=probe(pending[index]);}
     catch(IOException error) {failure="сбой подключения ("+error.GetType().Name+")";}
     catch(TimeoutException) {failure="истёк тайм-аут";}
     catch(System.Net.Sockets.SocketException error) {failure="сбой подключения ("+error.SocketErrorCode+")";}
     errors[index-start]=failure;
     lock(gate) {
      if(failure==null)passed++;
      checkedCount++;
      if(progress!=null&&(checkedCount==pending.Count||clock.ElapsedMilliseconds>=250)) {
       progress.Report(new AiRouteProgress(checkedCount,pending.Count,passed));
       clock.Restart();
      }
     }
    });
    for(int i=start;i<end;i++) {
     string failure=errors[i-start];
     if(failure!=null)result.Report.Add(pending[i].Name+" — "+failure);
     else if(result.Route==null)result.Route=pending[i];
     else result.Alternatives.Add(pending[i]);
    }
    start=end;
   }
   result.Remaining=pending.GetRange(start,pending.Count-start);
   result.Progress=new AiRouteProgress(checkedCount,pending.Count,passed);
   return result;
  }
 }
}
