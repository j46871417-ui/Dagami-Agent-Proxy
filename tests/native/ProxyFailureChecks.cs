using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Reflection;
using System.Collections;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using DevProxyApp;

class ProxyFailureChecks {
 static int checks;
 static void Assert(bool ok,string message){checks++;if(!ok)throw new Exception(message);}

 sealed class CaptureProgress<T> : IProgress<T> {
  readonly Action<object> _capture;
  public CaptureProgress(Action<object> capture) {_capture=capture;}
  public void Report(T value) {_capture(value);}
 }

 static void CheckSearchBudgetAndSources() {
  var assembly=typeof(LocalProxyBridge).Assembly;
  var chooser=assembly.GetType("DevProxyApp.AutomaticAiRoute");
  var flags=BindingFlags.Static|BindingFlags.NonPublic;
  var budget=chooser.GetMethod("ProbeWithDeadline",flags);
  var hung=new Func<CancellationToken,string>(token=>{
   token.WaitHandle.WaitOne(2000);
   token.ThrowIfCancellationRequested();
   return null;
  });
  Assert(((string)budget.Invoke(null,new object[]{hung,CancellationToken.None,80})).Contains("лимит"),
   "One slow route escaped its search budget");
  using(var cancelled=new CancellationTokenSource()) {
   cancelled.Cancel();
   bool stopped=false;
   try{budget.Invoke(null,new object[]{hung,cancelled.Token,3000});}
   catch(TargetInvocationException error){stopped=error.InnerException is OperationCanceledException;}
   Assert(stopped,"Stopping the whole search was mistaken for one route timing out");
  }

  var list=Enumerable.Range(1,8).Select(i=>new Uri("http://192.0.2."+i+":8080")).ToList();
  var window=assembly.GetType("DevProxyApp.AutomaticPublicRoutes").GetMethod("CandidateWindow",flags);
  var rotated=(Uri[])window.Invoke(null,new object[]{list,4,(uint)6});
  Assert(rotated.SequenceEqual(new[]{list[6],list[7],list[0],list[1]}),"Public proxy retries always rechecked the same candidates");

  using(var slowStarted=new ManualResetEventSlim())
  using(var slowStopped=new ManualResetEventSlim()) {
   var load=assembly.GetType("DevProxyApp.PublicProxyCandidates").GetMethod("LoadCandidates",flags);
   var fetch=new Func<string,CancellationToken,List<Uri>>((source,token)=>{
    if(new Uri(source).Host=="raw.githubusercontent.com"){
     slowStarted.Set();
     try {
      if(!token.WaitHandle.WaitOne(4500))throw new IOException("Slow source kept running");
      token.ThrowIfCancellationRequested();
      return null;
     } finally {slowStopped.Set();}
    }
    if(!slowStarted.Wait(2500))throw new IOException("Sources did not open in parallel");
    return list;
   });
   var found=(List<Uri>)load.Invoke(null,new object[]{CancellationToken.None,fetch});
   Assert(found.SequenceEqual(list)&&slowStopped.Wait(2000),"The faster mirror did not win or the slower request was left open");
  }

  var preferred=chooser.GetMethod("PreferredRoutes",flags);
  var routeType=assembly.GetType("DevProxyApp.AiRoute");
  var proxy=routeType.GetField("Proxy",BindingFlags.Instance|BindingFlags.NonPublic);
  var dnsField=routeType.GetField("Dns",BindingFlags.Instance|BindingFlags.NonPublic);
  var local=chooser.GetMethod("LocalCandidates",flags);
  var localRoutes=((IEnumerable)local.Invoke(null,new object[]{"socks5://127.0.0.1:1080","https://backup.fixture.invalid:443"})).Cast<object>().ToArray();
  Assert(localRoutes.Select(item=>(string)proxy.GetValue(item)).SequenceEqual(new[]{
   "socks5://127.0.0.1:1080","https://backup.fixture.invalid:443","direct"})&&
   localRoutes.All(item=>dnsField.GetValue(item)==null),"Local search included downloaded DNS or missed a configured route");
  Assert(((IEnumerable)local.Invoke(null,new object[]{ManagedAccess.Profile,ManagedAccess.PaidProfile})).Cast<object>().Count()==1,
   "Local search accepted a managed proxy");
  var profileType=assembly.GetType("DevProxyApp.ExternalConnectionProfile");
  var profile=Activator.CreateInstance(profileType,BindingFlags.Instance|BindingFlags.NonPublic,null,
   new object[]{"http://127.0.0.1:8080","https://resolver.example.invalid/dns-query"},null);
  var routes=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(routeType));
  var old=Activator.CreateInstance(routeType,BindingFlags.Instance|BindingFlags.NonPublic,null,
   new object[]{"Remembered","http://127.0.0.1:8080/",null,false},null);
  routes.Add(old);
  chooser.GetMethod("IncludeExternalProfile",flags).Invoke(null,new object[]{routes,profile});
  Assert(routes.Count==3&&!routes.Contains(old)&&
   (bool)routeType.GetProperty("ProfileDns",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(routes[0],null),
   "The selected profile did not replace its older alias and retain both independent routes");
  Assert((string)proxy.GetValue(routes[1])=="http://127.0.0.1:8080"&&dnsField.GetValue(routes[1])==null,
   "A failing DNS would remove the standalone proxy");
  Assert(proxy.GetValue(routes[2])==null&&(string)dnsField.GetValue(routes[2])=="https://resolver.example.invalid/dns-query",
   "A failing proxy would remove the standalone DNS");
  var ranked=(IEnumerable)chooser.GetMethod("PreferredRoutes",flags).Invoke(null,new object[]{old,null,null,null,profile,"custom"});
  Assert((string)dnsField.GetValue(ranked.Cast<object>().First())=="https://resolver.example.invalid/dns-query",
   "A remembered route was prioritized over the explicitly selected profile");
  var vpn=((IEnumerable)preferred.Invoke(null,new object[]{null,null,null,null,null,"custom"})).Cast<object>().ToArray();
  Assert(vpn.Length==1&&(string)proxy.GetValue(vpn[0])=="direct","The system/VPN route was left behind the public search");
  var paid=((IEnumerable)preferred.Invoke(null,new object[]{null,null,null,null,null,"paid"})).Cast<object>().ToArray();
  Assert(paid.Length==1&&(string)proxy.GetValue(paid[0])==ManagedAccess.PaidProfile,
   "Selecting a managed route gave early priority to direct traffic instead");
 }

 static void CheckFairSearchAcrossWaves() {
  var assembly=typeof(LocalProxyBridge).Assembly;
  var route=assembly.GetType("DevProxyApp.AiRoute");
  var chooser=assembly.GetType("DevProxyApp.AutomaticAiRoute");
  var historyType=assembly.GetType("DevProxyApp.AiRouteSearchHistory");
  var history=Activator.CreateInstance(historyType,true);
  var f=BindingFlags.Instance|BindingFlags.NonPublic;
  var key=route.GetProperty("SearchKey",f);
  var name=route.GetField("Name",f);
  var candidate=Expression.Parameter(route);
  var attemptToken=Expression.Parameter(typeof(CancellationToken));
  var visits=new List<string>();
  Func<object,string> behavior=item=>{
   lock(visits){
    string value=(string)key.GetValue(item,null);
    if(visits.Contains(value))throw new Exception("A route was probed twice in one search");
    visits.Add(value);
   }
   return "timed out";
  };
  Func<Func<object,CancellationToken,string>,Delegate> makeProbe=run=>Expression.Lambda(
   typeof(Func<,,>).MakeGenericType(route,typeof(CancellationToken),typeof(string)),
   Expression.Invoke(Expression.Constant(run),Expression.Convert(candidate,typeof(object)),attemptToken),candidate,attemptToken).Compile();
  var probe=makeProbe((item,_)=>behavior(item));
  var plan=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(route));
  Func<string,string,string,object> make=(label,proxy,dns)=>Activator.CreateInstance(route,f,null,new object[]{label,proxy,dns,false},null);
  plan.Add(make("Dagami DNS",null,"dns.dagami.ru"));
  plan.Add(make("Same resolver","direct","DAGAMI.RU."));
  for(int index=1;index<=8;index++)plan.Add(make("Other DNS",null,"resolver"+index+".fixture.invalid"));
  var custom=make("Custom", "http://fixture.invalid:80",null);
  plan.Add(custom);
  plan.Add(make("Same custom","http://fixture.invalid/",null));
  var reserve=make("Reserve","https://backup.fixture.invalid:443",null);
  plan.Add(reserve);
  var select=chooser.GetMethod("Select",BindingFlags.Static|BindingFlags.NonPublic);
  var publicWindows=new List<int>();
  Func<string> publicWave=()=>{
   publicWindows.Add(visits.Count);
   if(publicWindows.Count==1) {
    Assert(visits.Contains((string)key.GetValue(custom,null))&&visits.Contains((string)key.GetValue(reserve,null)),
     "The first wave starved configured proxies behind DNS variants");
    return null;
   }
   return "http://192.0.2.63:8080";
  };
  Func<bool> more=()=>publicWindows.Count<2;
  var result=select.Invoke(null,new object[]{plan,probe,publicWave,null,null,CancellationToken.None,null,history,more,false,null});
  Assert(publicWindows.SequenceEqual(new[]{4,8})&&result.GetType().GetField("Route",f).GetValue(result)!=null,
   "Public and configured waves were not interleaved");
  var finished=select.Invoke(null,new object[]{plan,probe,null,null,null,CancellationToken.None,null,history,null,false,null});
  var progress=finished.GetType().GetField("Progress",f).GetValue(finished);
  Assert(visits.Count==11&&(int)progress.GetType().GetField("Checked",f).GetValue(progress)==11,
   "Resuming after apply failure repeated old routes or reset the progress counter");
  string details=(string)historyType.GetMethod("Details",f).Invoke(history,new object[]{false,null,true});
  Assert(details.Contains("проверено 11 · прошли 0")&&details.Contains("Проверка публичных прокси выключена.")&&
   details.Contains("Поиск остановился на этапе «Проверка маршрутов и DNS»"),
   "The interrupted report lost the configured checks or the last stage");

  var smallPlan=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(route));
  smallPlan.Add(custom);
  smallPlan.Add(reserve);
  var earlyHistory=Activator.CreateInstance(historyType,true);
  using(var stalled=new ManualResetEventSlim())
  using(var limit=new CancellationTokenSource(3500)) {
   bool peerStopped=false;
   var quick=makeProbe((item,attempt)=>{
    if(ReferenceEquals(item,reserve)){
     Assert(stalled.Wait(2500),"The configured wave did not launch its probes concurrently");
     return null;
    }
    stalled.Set();
    attempt.WaitHandle.WaitOne();
    peerStopped=true;
    attempt.ThrowIfCancellationRequested();
    return "stalled";
   });
   var chosen=select.Invoke(null,new object[]{smallPlan,quick,null,null,null,limit.Token,null,earlyHistory,null,false,null});
   var remaining=(IList)chosen.GetType().GetField("Remaining",f).GetValue(chosen);
   Assert(ReferenceEquals(chosen.GetType().GetField("Route",f).GetValue(chosen),reserve)&&peerStopped&&
    remaining.Count==1&&ReferenceEquals(remaining[0],custom),"A stalled peer withheld a verified route or got lost");
   var resumed=select.Invoke(null,new object[]{remaining,makeProbe((_,attempt)=>null),null,null,null,limit.Token,null,earlyHistory,null,false,null});
   Assert(ReferenceEquals(resumed.GetType().GetField("Route",f).GetValue(resumed),custom),
    "An interrupted peer was remembered as a completed check after application failed");
  }
 }

 static void CheckProbeCancellation() {
  var verify=typeof(LocalProxyBridge).Assembly.GetType("DevProxyApp.AutomaticAiRoute").GetMethod("VerifyRunning",BindingFlags.Static|BindingFlags.NonPublic);
  foreach(bool deadline in new[]{false,true}) {
   var listener=new TcpListener(IPAddress.Loopback,0);
   listener.Start();
   try {
    using(var cancellation=new CancellationTokenSource())
    using(var accepted=new ManualResetEventSlim()) {
     int port=((IPEndPoint)listener.LocalEndpoint).Port;
     var server=new Thread(()=>{
      try {
       using(var socket=listener.AcceptTcpClient()) {
        socket.ReceiveTimeout=3000;
        Stream stream=socket.GetStream();
        if(stream.ReadByte()<0)return;
        accepted.Set();
        while(stream.ReadByte()>=0) {}
       }
      } catch(IOException) {} catch(SocketException) {}
     }){IsBackground=true};
     server.Start();
     var check=System.Threading.Tasks.Task.Run(()=>{
      try{verify.Invoke(null,new object[]{port,"Codex",false,cancellation.Token});return false;}
      catch(TargetInvocationException error){return error.InnerException is OperationCanceledException;}
     });
     try {
      Assert(accepted.Wait(4000),"The blocking proxy probe was never reached");
      if(deadline)cancellation.CancelAfter(50);else cancellation.Cancel();
      Assert(check.Wait(1300)&&check.Result,"A stalled CONNECT survived cancellation");
      Assert(server.Join(1300),"The canceled probe left its socket open");
     } finally {cancellation.Cancel();}
    }
   } finally {listener.Stop();}
  }
 }

 static TcpClient AcceptFixture(TcpListener listener) {
  var pending=listener.BeginAcceptTcpClient(null,null);
  using(var ready=pending.AsyncWaitHandle){
   Assert(ready.WaitOne(5000),"Timed out waiting for the expected proxy transport");
   var client=listener.EndAcceptTcpClient(pending);
   client.GetStream().ReadTimeout=5000;
   return client;
  }
 }
 static void WriteFixture(Stream stream,string text){
  byte[] data=Encoding.ASCII.GetBytes(text);
  stream.Write(data,0,data.Length);
 }
 static string ReadFixtureHeader(Stream stream){
  var buffer=new byte[4096];
  int length=LocalProxyBridge.ReadConnectResponse(stream,buffer);
  return Encoding.ASCII.GetString(buffer,0,length);
 }
 static void CheckRuntimeHttpsReserve() {
  const string connect="CONNECT fixture.invalid:443 HTTP/1.1\r\nHost: fixture.invalid:443\r\n\r\n";
  var primary=new TcpListener(IPAddress.Loopback,0);primary.Start();
  var reserve=new TcpListener(IPAddress.Loopback,0);reserve.Start();
  try{using(var bridge=new LocalProxyBridge()){
   Assert(bridge.Start(0,"http://127.0.0.1:"+((IPEndPoint)primary.LocalEndpoint).Port),"Failover bridge did not start");
   var flags=BindingFlags.Instance|BindingFlags.NonPublic;
   typeof(LocalProxyBridge).GetMethod("ConfigureHttpsReserve",flags).Invoke(bridge,
    new object[]{"https://127.0.0.1:"+((IPEndPoint)reserve.LocalEndpoint).Port});
   using(var held=new TcpClient("127.0.0.1",bridge.BoundPort)){
    var heldStream=held.GetStream();heldStream.ReadTimeout=5000;
    WriteFixture(heldStream,connect);
    using(var heldPeer=AcceptFixture(primary)){
     var oldStream=heldPeer.GetStream();
     Assert(ReadFixtureHeader(oldStream).StartsWith("CONNECT fixture.invalid:"),"Primary tunnel did not reach its upstream");
     WriteFixture(oldStream,"HTTP/1.1 200 OK\r\n\r\n");
     Assert(ReadFixtureHeader(heldStream).Contains(" 200 "),"Primary tunnel was not established");
     for(int attempt=0;attempt<2;attempt++)using(var client=new TcpClient("127.0.0.1",bridge.BoundPort)){
      var stream=client.GetStream();stream.ReadTimeout=10000;
      WriteFixture(stream,connect);
      using(var peer=AcceptFixture(primary)){
       ReadFixtureHeader(peer.GetStream());
       WriteFixture(peer.GetStream(),"HTTP/1.1 503 Unavailable\r\n\r\n");
      }
      if(attempt==1)using(var tls=AcceptFixture(reserve)){
       Assert(tls.GetStream().ReadByte()==22,"The reserve was dialed without TLS");
      }
      Assert(ReadFixtureHeader(stream).Contains(" 502 "),"A refused or unauthenticated tunnel was reported as open");
      if(attempt==0)Assert(!reserve.Pending(),"One primary outage triggered failover");
     }
     using(var client=new TcpClient("127.0.0.1",bridge.BoundPort)){
      client.GetStream().ReadTimeout=10000;
      WriteFixture(client.GetStream(),connect);
      using(var tls=AcceptFixture(reserve))
       Assert(tls.GetStream().ReadByte()==22&&!primary.Pending(),"A new tunnel bypassed the active HTTPS reserve");
      Assert(ReadFixtureHeader(client.GetStream()).Contains(" 502 "),"An unverified reserve was reported as open");
     }
     heldStream.WriteByte(42);
     Assert(oldStream.ReadByte()==42,"Failover disconnected an open upstream tunnel");
     oldStream.WriteByte(43);
     Assert(heldStream.ReadByte()==43,"Failover interrupted existing downstream traffic");
    }
   }
  }}finally{primary.Stop();reserve.Stop();}
  var failover=typeof(LocalProxyBridge).Assembly.GetType("DevProxyApp.HttpsProxyFailover");
  var networkFailure=failover.GetMethod("IsNetworkFailure",BindingFlags.Static|BindingFlags.NonPublic);
  foreach(Exception failure in new Exception[]{new UpstreamConnectException(407),new UpstreamConnectException(403),
   new System.Security.Authentication.AuthenticationException()})
   Assert(!(bool)networkFailure.Invoke(null,new object[]{failure}),"Authentication or certificate failure permitted failover");
  var clock=DateTime.UtcNow;
  var policy=Activator.CreateInstance(failover,BindingFlags.Instance|BindingFlags.NonPublic,null,
   new object[]{new Uri("https://127.0.0.1:443"),new Func<DateTime>(()=>clock)},null);
  var open=failover.GetMethod("Open",BindingFlags.Instance|BindingFlags.NonPublic).MakeGenericMethod(typeof(string));
  Func<string> unavailable=()=>{throw new SocketException((int)SocketError.ConnectionRefused);};
  Func<string> backup=()=>"reserve";
  bool firstFailed=false;
  try{open.Invoke(policy,new object[]{unavailable,backup});}
  catch(TargetInvocationException error){firstFailed=error.InnerException is SocketException;}
  Assert(firstFailed,"A single transient error opened the reserve");
  Assert((string)open.Invoke(policy,new object[]{unavailable,backup})=="reserve","Repeated network errors did not open the reserve");
  Assert((string)open.Invoke(policy,new object[]{new Func<string>(()=>"primary"),backup})=="reserve","The reserve hold period was ignored");
  clock=clock.AddSeconds(61);
  Assert((string)open.Invoke(policy,new object[]{new Func<string>(()=>"primary"),backup})=="primary","New tunnels did not return to the healthy primary");
 }
 static void CheckPublicProxyScan() {
  var assembly=typeof(LocalProxyBridge).Assembly;
  var scan=assembly.GetType("DevProxyApp.PublicProxyScan");
  var probeType=assembly.GetType("DevProxyApp.PublicProxyProbe");
  var search=assembly.GetType("DevProxyApp.PublicProxyCandidates").GetMethod("Scan",BindingFlags.Static|BindingFlags.NonPublic);
  var members=BindingFlags.Instance|BindingFlags.NonPublic;
  var snapshots=new List<object>();
  var progress=Activator.CreateInstance(typeof(CaptureProgress<>).MakeGenericType(scan),new object[]{new Action<object>(snapshots.Add)});
  var catalog=Enumerable.Range(1,15).Select(i=>new Uri("http://192.0.2."+i+":8080")).ToArray();
  Func<object,string,int> count=(value,name)=>(int)scan.GetField(name,members).GetValue(value);
  Func<bool,string,object> answer=(responded,failure)=>Activator.CreateInstance(probeType,members,null,new object[]{responded,failure},null);
  var candidate=Expression.Parameter(typeof(Uri));
  Func<Func<Uri,object>,Delegate> verifier=run=>Expression.Lambda(
   typeof(Func<,>).MakeGenericType(typeof(Uri),probeType),
   Expression.Convert(Expression.Invoke(Expression.Constant(run),candidate),probeType),candidate).Compile();
  var attemptToken=Expression.Parameter(typeof(CancellationToken));
  Func<Func<Uri,CancellationToken,object>,Delegate> waveVerifier=run=>Expression.Lambda(
   typeof(Func<,,>).MakeGenericType(typeof(Uri),typeof(CancellationToken),probeType),
   Expression.Convert(Expression.Invoke(Expression.Constant(run),candidate,attemptToken),probeType),candidate,attemptToken).Compile();
  var probe=verifier(uri=>{
   if(uri==catalog[12])throw new TimeoutException();
   return answer(true,uri==catalog[13]?null:"прокси ответил HTTP 403");
  });
  var result=search.Invoke(null,new object[]{catalog,12,probe,progress,CancellationToken.None});
  Assert(snapshots.Select(s=>count(s,"Checked")).SequenceEqual(new[]{0,1,2,3}),"Concurrent progress overwrote an earlier result");
  Assert(count(result,"Total")==15&&count(result,"Checked")==3&&count(result,"Passed")==1&&count(result,"Responded")==2,
   "Skipped catalog entries counted as failures");
  Assert(count(result,"SelectedNumber")==14&&
   (string)scan.GetProperty("Proxy",members).GetValue(result,null)=="http://192.0.2.14:8080","Wrong number for later batch winner");
  string report=(string)scan.GetMethod("Details",members).Invoke(result,new object[]{14});
  Assert(report.Contains("№13 — истёк тайм-аут")&&report.Contains("№14 — прошёл, подключён")&&report.Contains("№15 — прокси ответил HTTP 403")&&
   !report.Contains("192.0.2."),"Report misstated failures or exposed addresses");
  var firstBatch=search.Invoke(null,new object[]{catalog,0,verifier(_=>answer(false,"нет ответа")),null,CancellationToken.None});
  Assert(count(firstBatch,"Checked")==12&&count(firstBatch,"SelectedNumber")==0&&count(firstBatch,"Responded")==0,
   "Batch limit or empty result handling broke");
  var alternatives=search.Invoke(null,new object[]{catalog,12,verifier(_=>answer(true,null)),null,CancellationToken.None});
  var other=(IEnumerable<int>)scan.GetMethod("OtherPassedNumbers",members).Invoke(alternatives,null);
  Assert(other.Concat(new[]{count(alternatives,"SelectedNumber")}).OrderBy(i=>i).SequenceEqual(new[]{13,14,15}),
   "Verified public alternatives were lost");

  var automatic=assembly.GetType("DevProxyApp.PublicProxySearch");
  var largeCatalog=Enumerable.Range(1,120).Select(i=>new Uri("http://192.0.2."+i+":8080")).ToArray();
  var state=Activator.CreateInstance(automatic,members,null,new object[]{largeCatalog},null);
  var next=automatic.GetMethod("Next",members);
  var visits=new int[largeCatalog.Length];
  int active=0,overlap=0;
  using(var concurrent=new ManualResetEventSlim(false)) {
   var checkLarge=waveVerifier((uri,_)=>{
    int index=Array.IndexOf(largeCatalog,uri);
    Interlocked.Increment(ref visits[index]);
    if(Interlocked.Increment(ref active)>1){Interlocked.Exchange(ref overlap,1);concurrent.Set();}
    try {
     if(index<2)concurrent.Wait(2000);
     bool passes=index==72||index==78||index==114;
     return answer(passes||index==0,passes?null:"нет ответа");
    } finally {Interlocked.Decrement(ref active);}
   });
   var batchState=Activator.CreateInstance(automatic,members,null,new object[]{largeCatalog},null);
   var single=automatic.GetMethod("NextBatch",members);
   var oneBatch=single.Invoke(batchState,new object[]{waveVerifier((uri,_)=>answer(false,"нет ответа")),null,CancellationToken.None});
   Assert(count(oneBatch,"Checked")==8&&(bool)automatic.GetProperty("HasRemaining",members).GetValue(batchState,null),
    "The automatic search exhausted the public list in a single turn");
   var interrupted=Activator.CreateInstance(automatic,members,null,new object[]{largeCatalog},null);
   var duplicate=probeType.GetField("AlreadyChecked",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
   single.Invoke(interrupted,new object[]{waveVerifier((uri,_)=>uri==largeCatalog[0]?duplicate:answer(false,"нет ответа")),
    null,CancellationToken.None});
   using(var cancel=new CancellationTokenSource()) {
    var cancelAfterResult=new CaptureProgress<string>(message=>{
     if(((string)message).Contains("проверено 8/120"))cancel.Cancel();
    });
    var cancelInBatch=waveVerifier((uri,attempt)=>{
     if(uri==largeCatalog[8]) {Thread.Sleep(300);return answer(true,null);}
     if(!attempt.WaitHandle.WaitOne(4500))throw new Exception("The completed public check never reported progress");
     attempt.ThrowIfCancellationRequested();
     return null;
    });
    bool batchCanceled=false;
    try{single.Invoke(interrupted,new object[]{cancelInBatch,cancelAfterResult,cancel.Token});}
    catch(TargetInvocationException error){batchCanceled=error.InnerException is OperationCanceledException;}
    var partial=automatic.GetMethod("Snapshot",members).Invoke(interrupted,null);
    Assert(batchCanceled&&count(partial,"Checked")==8&&count(partial,"Passed")==1&&count(partial,"Skipped")==1,
     "Timeout lost a completed public check or counted duplicates and unfinished requests as failures");
    var historyType=assembly.GetType("DevProxyApp.AiRouteSearchHistory");
    var stage=assembly.GetType("DevProxyApp.AiRouteSearchStage");
    var history=Activator.CreateInstance(historyType,true);
    var setStage=historyType.GetMethod("SetStage",members);
    setStage.Invoke(history,new[]{Enum.Parse(stage,"PublicCatalog")});
    setStage.Invoke(history,new[]{Enum.Parse(stage,"PublicAddresses")});
    historyType.GetMethod("Finish",members).Invoke(history,null);
    setStage.Invoke(history,new[]{Enum.Parse(stage,"WindowsApply")});
    var details=(string)historyType.GetMethod("Details",members).Invoke(history,new[]{true,partial,true});
    Assert(details.Contains("Поиск остановился на этапе «Проверка публичных адресов»")&&
     details.Contains("Публичные адреса: проверено 8 из 120")&&details.Contains("уже проверены 1")&&
     details.Contains("Загрузка списка публичных прокси — ")&&!details.Contains("Применение настроек Windows"),
     "The report lost public progress, mislabeled the stage or timed cleanup after cancellation");
   }
   var quickState=Activator.CreateInstance(automatic,members,null,new object[]{largeCatalog.Take(3).ToArray()},null);
   using(var stalled=new ManualResetEventSlim())
   using(var limit=new CancellationTokenSource(3500)) {
    bool peerStopped=false;
    var quick=waveVerifier((uri,attempt)=>{
     if(uri==largeCatalog[1]) {
      Assert(stalled.Wait(2500),"The public wave did not start its slower peer");
      return answer(true,null);
     }
     if(uri!=largeCatalog[0])return answer(false,"нет ответа");
     stalled.Set();
     attempt.WaitHandle.WaitOne();
     peerStopped=true;
     attempt.ThrowIfCancellationRequested();
     return null;
    });
    var found=single.Invoke(quickState,new object[]{quick,null,limit.Token});
    Assert(count(found,"SelectedNumber")==2&&peerStopped&&count(found,"Checked")<3,
     "A verified public address waited for a stalled peer or counted it as a failure");
    var remainder=single.Invoke(quickState,new object[]{waveVerifier((uri,_)=>answer(uri==largeCatalog[0],
     uri==largeCatalog[0]?null:"нет ответа")),null,limit.Token});
    Assert(count(remainder,"SelectedNumber")==1&&count(remainder,"Checked")==3&&
     !((IEnumerable<int>)scan.GetMethod("OtherPassedNumbers",members).Invoke(remainder,null)).Any(),
     "An interrupted public probe was lost or a completed proxy was selected twice");
   }
   var first=next.Invoke(state,new object[]{checkLarge,null,CancellationToken.None});
   int selected=count(first,"SelectedNumber");
   var backup=(IEnumerable<int>)scan.GetMethod("OtherPassedNumbers",members).Invoke(first,null);
   Assert(count(first,"Total")==120&&count(first,"Checked")==80&&overlap==1&&
    backup.Concat(new[]{selected}).OrderBy(i=>i).SequenceEqual(new[]{73,79}),
    "Automatic search did not check beyond the first 12 in parallel or stop at a usable group");
   var resumed=next.Invoke(state,new object[]{checkLarge,null,CancellationToken.None});
   Assert(count(resumed,"SelectedNumber")==115&&count(resumed,"Checked")==120&&visits.All(value=>value==1),
    "Automatic search did not resume from the next untested proxy after a failed application");
   Assert(!((IEnumerable<int>)scan.GetMethod("OtherPassedNumbers",members).Invoke(resumed,null)).Any(),
    "Previously rejected alternatives were queued again");
   var responding=(IEnumerable<int>)scan.GetMethod("RespondedNumbers",members).Invoke(resumed,null);
   Assert(responding.SequenceEqual(new[]{1,73,79,115}),"Public DNS combinations lost the responding upstreams");
   Assert((int)scan.GetMethod("NumberOf",members).Invoke(resumed,new object[]{"http://192.0.2.1:8080"})==1,
    "A proxy usable with DNS lost its public list number");
   var routeType=assembly.GetType("DevProxyApp.AiRoute");
   var configured=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(routeType));
   configured.Add(Activator.CreateInstance(routeType,members,null,new object[]{"DNS",null,"dns.dagami.ru",false},null));
   configured.Add(Activator.CreateInstance(routeType,members,null,new object[]{"Known combination","http://192.0.2.73:8080","dns.dagami.ru",true},null));
   var combinations=(IEnumerable)assembly.GetType("DevProxyApp.AutomaticAiRoute").GetMethod("PublicProxyCombinations",
    BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{resumed,configured,false});
   Assert(combinations.Cast<object>().Select(route=>(string)routeType.GetField("Proxy",members).GetValue(route))
    .SequenceEqual(new[]{"http://192.0.2.1:8080","http://192.0.2.79:8080","http://192.0.2.115:8080"}),
    "Combined search retried an existing route or missed a responding proxy");
  }
  var canceled=Activator.CreateInstance(automatic,members,null,new object[]{largeCatalog},null);
  bool stopped=false;
  try {next.Invoke(canceled,new object[]{waveVerifier((_,attempt)=>{throw new Exception("Unexpected probe after cancellation");}),null,new CancellationToken(true)});}
  catch(TargetInvocationException error) {stopped=error.InnerException is OperationCanceledException;}
  Assert(stopped,"Cancel did not stop dispatching new proxy checks");
  var server=new TcpListener(IPAddress.Loopback,0);
  server.Start();
  var worker=new Thread(()=>{
   try {
    using(var peer=server.AcceptTcpClient()) {
     var stream=peer.GetStream();
     stream.ReadTimeout=3000;
     Header(stream);
     byte[] reply=Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n");
     stream.Write(reply,0,reply.Length);
    }
   } catch(IOException) {}
   catch(SocketException) {}
  }){IsBackground=true};
  worker.Start();
  try {
   var upstream=new Uri("http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port);
   var check=assembly.GetType("DevProxyApp.AutomaticAiRoute").GetMethod("ProbePublic",BindingFlags.Static|BindingFlags.NonPublic);
   var refusal=check.Invoke(null,new object[]{upstream,"Codex",CancellationToken.None,false});
   Assert((bool)probeType.GetField("Responded",members).GetValue(refusal)&&probeType.GetField("Failure",members).GetValue(refusal)!=null,
    "The bridge reported an actual upstream 403 as no response or a usable route");
  } finally {server.Stop();worker.Join(1000);}
 }

 static void CheckAntigravityModelFeedback() {
  var assembly=typeof(LocalProxyBridge).Assembly;
  var parser=assembly.GetType("DevProxyApp.AntigravityModelLog");
  var flags=BindingFlags.Instance|BindingFlags.NonPublic;
  string root=Path.Combine(Path.GetTempPath(),"antigravity-feedback-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(root);
  string first=Path.Combine(root,"first.log"),second=Path.Combine(root,"second.log");
  string rotated=Path.Combine(root,"rotated.log");
  string stale=Path.Combine(root,"stale.log");
  DateTime since=DateTime.Now.AddSeconds(-10);
  var stamp=since;
  Func<string,string> line=message=>{
   stamp=stamp.AddMilliseconds(10);
   return "I"+stamp.ToString("MMdd HH:mm:ss.ffffff",System.Globalization.CultureInfo.InvariantCulture)+
    "   3 executor.go:41] "+message+"\n";
  };
  const string region="FAILED_PRECONDITION (code 400): User location is not supported for the API use.";
  const string reply="URL: https://daily-cloudcode-pa.googleapis.com/v1internal:streamGenerateContent?alt=sse Trace: test ResponseID: fixture";
  try {
   File.WriteAllText(first,line(region)+line(reply).TrimEnd('\n'));
   var reader=parser.GetConstructor(flags,null,new[]{typeof(Func<IEnumerable<string>>),typeof(DateTime)},null)
    .Invoke(new object[]{new Func<IEnumerable<string>>(()=>Directory.EnumerateFiles(root)),since});
   var poll=parser.GetMethod("ReadNew",flags);
   Func<string> outcome=()=>poll.Invoke(reader,null).ToString();
   Assert(outcome()=="None","Pre-launch model events were replayed");
   File.AppendAllText(first,"\n"+line("FAILED_PRECONDITION (code 400): invalid request")+line(
     "URL: https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist Trace: test ResponseID: fixture"));
   Assert(outcome()=="None","Partial pre-launch event or non-generation endpoint became evidence");
   File.AppendAllText(first,line(region).TrimEnd('\n'));
   Assert(outcome()=="None","A partial new line triggered recovery");
   File.AppendAllText(first,"\n");
   Assert(outcome()=="RegionRejected","An explicit regional API rejection was missed");
   Assert(outcome()=="None","Rereading an unchanged file repeated a rejection");
   File.WriteAllText(second,line(reply));
   Assert(outcome()=="Streaming","A genuine generation start in a new log was missed");
   File.AppendAllText(second,line("Your current account is not eligible for Antigravity, because it is not currently available in your location."));
   Assert(outcome()=="AccountRejected","Account eligibility was treated as a regional route outcome");
   File.WriteAllText(first,line(reply));
   Assert(outcome()=="Streaming","A truncated log lost the new model result");
   File.AppendAllText(first,line("403 PERMISSION_DENIED {\"reason\": \"UNSUPPORTED_LOCATION\"}"));
   Assert(outcome()=="RegionRejected","An explicit 403 region rejection was missed");
   File.AppendAllText(first,line("403 PERMISSION_DENIED {\"reason\": \"PERMISSION_DENIED\"}"));
   Assert(outcome()=="None","Generic permissions error triggered route recovery");
   File.AppendAllText(first,line("Your location is not eligible for this service at this time. Detected location: RU"));
   Assert(outcome()=="RegionRejected","Current Google regional denial was not recognized");
   var lastStamp=stamp;
   stamp=since.AddSeconds(-1);
   File.WriteAllText(stale,line(region));
   File.SetCreationTimeUtc(stale,since.ToUniversalTime().AddDays(-1));
   Assert(outcome()=="None","An older rotated log replayed a pre-session region error");
   stamp=lastStamp;
   File.WriteAllText(rotated,line(reply));
   File.SetCreationTimeUtc(rotated,since.ToUniversalTime().AddDays(-1));
   Assert(outcome()=="Streaming","A newly discovered log with an older creation time lost a current model response");
   File.AppendAllText(rotated,line(region));
   Assert(outcome()=="RegionRejected","The rotated log was not followed after discovery");
  } finally {Directory.Delete(root,true);}
  using(var bridge=new LocalProxyBridge()) {
   var note=typeof(LocalProxyBridge).GetMethod("NoteAntigravityApiConnection",flags);
   var peers=typeof(LocalProxyBridge).GetMethod("AntigravityApiPeers",flags);
   var relay=IPAddress.Parse("192.0.2.12");
   var source=new DnsEndpoint("dagami","192.0.2.53","dns.dagami.ru");
   note.Invoke(bridge,new object[]{new Uri("https://daily-cloudcode-pa.googleapis.com"),101,null,null});
   note.Invoke(bridge,new object[]{new Uri("https://accounts.google.com"),202,relay,source});
   note.Invoke(bridge,new object[]{new Uri("https://cloudcode-pa.googleapis.com:8443"),202,relay,source});
   note.Invoke(bridge,new object[]{new Uri("https://cloudcode-pa.googleapis.com.fixture.invalid"),202,relay,source});
   note.Invoke(bridge,new object[]{new Uri("https://CLOUDCODE-PA.GOOGLEAPIS.COM.:443"),303,relay,source});
   Assert(((IList)peers.Invoke(bridge,new object[]{1L,new HashSet<int>{101,202}})).Count==0,
    "Unrelated or pre-launch connections were attributed to the active session");
   var owned=(IList)peers.Invoke(bridge,new object[]{1L,new HashSet<int>{303}});
   Assert(owned.Count==1&&relay.Equals(owned[0].GetType().GetField("SmartDnsAddress",flags).GetValue(owned[0])),
    "The session's own model relay address was not attributed to it");
   Assert(ReferenceEquals(source,owned[0].GetType().GetField("DnsSource",flags).GetValue(owned[0])),
    "Provider provenance was lost after CONNECT");
  }
 }

 static void CheckAutomaticAiRoutes() {
  var assembly=typeof(LocalProxyBridge).Assembly;
  var route=assembly.GetType("DevProxyApp.AiRoute");
  var chooser=assembly.GetType("DevProxyApp.AutomaticAiRoute");
  var flags=BindingFlags.Static|BindingFlags.NonPublic;
  var fields=BindingFlags.Instance|BindingFlags.NonPublic;
  var candidates=chooser.GetMethod("Candidates",flags);
  var select=chooser.GetMethod("Select",flags);
  var gate=chooser.GetMethod("UnexpectedDnsProvider",flags);
  var actual=new[]{new DnsEndpoint("dagami","192.0.2.53","dns.dagami.ru")};
  Assert((string)gate.Invoke(null,new object[]{"dagami",actual})==null,"Selected DNS provider was rejected");
  Assert(((string)gate.Invoke(null,new object[]{"geohide",actual})).Contains("Dagami"),"Backup DNS was credited to the selected provider");
  Assert(gate.Invoke(null,new object[]{"geohide",new DnsEndpoint[]{null}})!=null,"Upstream fallback was credited to selected Smart DNS");
  var name=route.GetField("Name",fields);
  var dns=route.GetField("Dns",fields);
  var proxy=route.GetField("Proxy",fields);
  var publicFlag=route.GetField("PublicProxy",fields);
  var parameter=Expression.Parameter(route);
  var attemptToken=Expression.Parameter(typeof(CancellationToken));
  Func<Func<object,string>,Delegate> probe=behavior=>Expression.Lambda(
   typeof(Func<,,>).MakeGenericType(route,typeof(CancellationToken),typeof(string)),
   Expression.Invoke(Expression.Constant(behavior),Expression.Convert(parameter,typeof(object))),parameter,attemptToken).Compile();
  Func<IList,Func<object,string>,Func<string>,Delegate,object> choose=(routes,verifyRoute,publicSearch,combinations)=>
   select.Invoke(null,new object[]{routes,probe(verifyRoute),publicSearch,null,combinations,CancellationToken.None,null,null,null,false,null});
  var plan=(IList)candidates.Invoke(null,new object[]{"Antigravity",null,true,"http://127.0.0.1:1234","dns.dagami.ru",true,null});
  const string reserve="https://reserve.example:443";
  var withReserve=(IList)candidates.Invoke(null,new object[]{"Antigravity",null,false,"http://127.0.0.1:1234","dns.dagami.ru",true,reserve});
  var configuredReserve=withReserve.Cast<object>().First(candidate=>(string)proxy.GetValue(candidate)==reserve&&dns.GetValue(candidate)==null);
  var remembered=withReserve.Cast<object>().First(candidate=>(string)proxy.GetValue(candidate)=="direct");
  var priorities=Array.CreateInstance(route,2);
  priorities.SetValue(remembered,0);priorities.SetValue(configuredReserve,1);
  var selectedField=assembly.GetType("DevProxyApp.AiRouteSelection").GetField("Route",fields);
  var attempted=new List<object>();
  var preferredResult=select.Invoke(null,new object[]{withReserve,probe(item=>{lock(attempted)attempted.Add(item);return null;}),null,null,null,CancellationToken.None,priorities,null,null,false,null});
  Assert(ReferenceEquals(selectedField.GetValue(preferredResult),remembered)&&attempted.Contains(configuredReserve)&&attempted.Count<=4,
   "The prior route should win while the same wave also checks a different upstream");
  attempted.Clear();
  var reserveResult=select.Invoke(null,new object[]{withReserve,probe(item=>{lock(attempted)attempted.Add(item);return ReferenceEquals(item,remembered)?"timed out":null;}),null,null,null,CancellationToken.None,priorities,null,null,false,null});
  Assert(ReferenceEquals(selectedField.GetValue(reserveResult),configuredReserve)&&attempted.Contains(remembered)&&attempted.Count<=4,
   "A configured HTTPS reserve was skipped after the previous route failed");
  var stage=chooser.GetMethod("Stage",flags);
  var stages=plan.Cast<object>().Select(item=>(int)stage.Invoke(null,new[]{item})).ToArray();
  Assert(stages[0]==0&&stages.Contains(1)&&stages.Contains(2)&&stages.SequenceEqual(stages.OrderBy(value=>value)),
   "Automatic selection must try DNS, then proxy, then both");
  Assert(!plan.Cast<object>().Any(item=>ManagedAccess.IsProfile((string)proxy.GetValue(item))),
   "A stored key implicitly opted the user into a managed proxy");
  var paid=Activator.CreateInstance(route,BindingFlags.Instance|BindingFlags.NonPublic,null,
   new object[]{"Private",ManagedAccess.PaidProfile,null,false},null);
  int dnsDefaults=0;
  object combo=null;
  foreach(object item in plan) {
   if((string)dns.GetValue(item)=="dns.dagami.ru"&&proxy.GetValue(item)==null)dnsDefaults++;
   if(proxy.GetValue(item)!=null&&dns.GetValue(item)!=null)combo=item;
  }
  Assert(dnsDefaults==1&&combo!=null,"DNS deduplication or combined route is missing");
  var resolvers=plan.Cast<object>().Where(item=>(int)stage.Invoke(null,new[]{item})==0).Select(item=>dns.GetValue(item)).ToArray();
  Assert(resolvers.Length>3&&plan.Cast<object>().Where(item=>(int)stage.Invoke(null,new[]{item})==2)
    .Select(item=>dns.GetValue(item)).SequenceEqual(resolvers),"The custom proxy was not paired with every available DNS");
  var background=chooser.GetMethod("BackgroundAntigravityCandidates",flags);
  var proxyRecovery=(IList)background.Invoke(null,new object[]{plan,plan[0],true,false,"dns.dagami.ru"});
  Assert(proxyRecovery.Count==1&&(string)proxy.GetValue(proxyRecovery[0])=="http://127.0.0.1:1234",
   "Background recovery reused a refused route or enabled an unselected DNS or paid pool");
  var dnsRecovery=(IList)background.Invoke(null,new object[]{plan,null,false,true,"dns.geohide.ru"});
  Assert(dnsRecovery.Count==3&&dnsRecovery.Cast<object>().All(item=>proxy.GetValue(item)==null)&&
   dnsRecovery.Cast<object>().Any(item=>(string)dns.GetValue(item)=="dns.geohide.ru"),
   "Background recovery ignored the saved DNS or tried an unselected provider");
  Assert(((IList)background.Invoke(null,new object[]{plan,paid,true,true,"dns.dagami.ru"})).Count==0,
   "Background recovery escaped the selected paid pool");
  var routeHistoryType=assembly.GetType("DevProxyApp.AntigravityRouteHistory");
  var modelOutcome=assembly.GetType("DevProxyApp.AntigravityModelOutcome");
  using(var session=new NativeSession()) {
   var sessionType=session.GetType();
   sessionType.GetField("ModelRoute",fields).SetValue(session,combo);
   sessionType.GetField("ModelRouteObserved",fields).SetValue(session,true);
   sessionType.GetField("ModelOutcome",fields).SetValue(session,Enum.Parse(modelOutcome,"RegionRejected"));
   var summary=(string)routeHistoryType.GetMethod("DiagnosticSummary",flags).Invoke(null,new object[]{session,false});
   Assert(summary.Contains("Подготовка клиента")&&summary.Contains("Маршрут API: свой прокси")&&
    summary.Contains("региональный отказ")&&!summary.Contains("127.0.0.1:1234"),"Diagnostic summary conflated the outcome and route or leaked the proxy address");
  }
  var history=Activator.CreateInstance(routeHistoryType,true);
  var record=routeHistoryType.GetMethod("Record",fields);
  var prioritize=routeHistoryType.GetMethod("Prioritize",fields);
  var refusedAddresses=routeHistoryType.GetMethod("RefusedSmartDnsAddresses",fields);
  DateTime now=DateTime.UtcNow;
  var sameRelay=IPAddress.Parse("192.0.2.85");
  var newRelay=IPAddress.Parse("198.51.100.9");
  record.Invoke(history,new[]{plan[0],Enum.Parse(modelOutcome,"RegionRejected"),now,new[]{sameRelay}});
  record.Invoke(history,new[]{combo,Enum.Parse(modelOutcome,"Streaming"),now,new[]{newRelay}});
  record.Invoke(history,new[]{combo,Enum.Parse(modelOutcome,"AccountRejected"),now,new[]{newRelay}});
  var refused=(HashSet<IPAddress>)refusedAddresses.Invoke(history,new object[]{now});
  Assert(refused.SetEquals(new[]{sameRelay}),"Recovery did not remember the actual rejected Smart DNS relay");
  var refusal=chooser.GetMethod("RefusedSmartDnsAddress",flags);
  Assert(((string)refusal.Invoke(null,new object[]{new[]{sameRelay},refused})).Contains(sameRelay.ToString()),
   "A differently named DNS profile on the same relay passed recovery");
  Assert(refusal.Invoke(null,new object[]{new[]{newRelay,null},refused})==null,"A distinct relay or direct connection was rejected");
  Assert(((HashSet<IPAddress>)refusedAddresses.Invoke(history,new object[]{now.AddMinutes(6)})).Count==0,
   "A relay remained banned after the cooldown");
  var excluded=new List<string>();
  var recovery=(IList)prioritize.Invoke(history,new object[]{plan,null,now,excluded});
  Assert(recovery[0]==combo&&!recovery.Contains(plan[0])&&excluded.Count==1,
   "Successful model route was not preferred or recent rejection was retried");
  recovery=(IList)prioritize.Invoke(history,new object[]{plan,null,now.AddMinutes(6),new List<string>()});
  Assert(recovery.Contains(plan[0]),"A regional rejection permanently disabled the route");
  recovery=(IList)prioritize.Invoke(history,new object[]{plan,plan[0],now.AddMinutes(6),new List<string>()});
  Assert(!recovery.Contains(plan[0]),"Explicit retry returned to the reported route");
  Assert(plan.Cast<object>().Count(item=>(string)dns.GetValue(item)=="https://test-dns.dagami.ru/dns-query"&&proxy.GetValue(item)==null)==1,
   "Antigravity needs an independent Dagami DoH candidate");
  var nonGoogle=(IList)candidates.Invoke(null,new object[]{"Codex",null,false,"http://127.0.0.1:1234","dns.dagami.ru",false,null});
  Assert(nonGoogle.Cast<object>().Any(item=>proxy.GetValue(item)==null&&dns.GetValue(item)!=null),"Codex skipped DNS selection");
  var gemini=(IList)candidates.Invoke(null,new object[]{"Gemini",null,false,"http://127.0.0.1:1234","dns.dagami.ru",false,null});
  Assert(gemini.Cast<object>().Any(item=>(int)stage.Invoke(null,new[]{item})==2),"Gemini skipped the combined stage");
  int publicBeforeCombined=0;
  var chosen=choose(plan,candidate=>{
    if(ReferenceEquals(candidate,combo)) {
     Assert(publicBeforeCombined==1,"Combined route was checked before the public proxy stage");
     return null;
    }
    return "HTTP 403";
  },()=>{publicBeforeCombined++;return null;},null);
  var winner=chosen.GetType().GetField("Route",fields);
  Assert(Object.ReferenceEquals(winner.GetValue(chosen),combo),"Failed route was chosen before verified alternative");
   var none=choose(plan,candidate=>"HTTP 429",null,null);
  Assert(winner.GetValue(none)==null,"A throttled route was chosen with public fallback disabled");
  int fetches=0, slowRoutes=0;
   var fallback=choose(plan,candidate=>{Interlocked.Increment(ref slowRoutes);return "HTTP 502";},()=>{
    fetches++;
    Assert(slowRoutes>0&&slowRoutes<=4,"The public fallback waited behind every configured DNS route");
    return "http://192.0.2.4:8080";
   },null);
  Assert(fetches==1&&(bool)publicFlag.GetValue(winner.GetValue(fallback)),"Public fallback failed or ran more than once");
   var ready=choose(plan,candidate=>ReferenceEquals(candidate,plan[0])?"HTTP 403":null,null,null);
   var alternates=(IList)ready.GetType().GetField("Alternatives",fields).GetValue(ready);
   var own=plan.Cast<object>().First(item=>(string)proxy.GetValue(item)=="http://127.0.0.1:1234"&&dns.GetValue(item)==null);
   Assert(ReferenceEquals(winner.GetValue(ready),own)&&alternates.Cast<object>().SequenceEqual(plan.Cast<object>().Skip(1).Take(2)),
    "A different upstream was left behind equivalent DNS variations, or alternatives were lost");
   var interrupted=choose(plan,candidate=>{
    if(ReferenceEquals(candidate,plan[0]))throw new IOException();
    return null;
   },null,null);
   Assert(ReferenceEquals(winner.GetValue(interrupted),own),"One transient I/O failure stopped route selection");
   var firstWave=new HashSet<object>();
   var fast=choose(plan,candidate=>{lock(firstWave)firstWave.Add(candidate);return null;},null,null);
   var fastProgress=fast.GetType().GetField("Progress",fields).GetValue(fast);
   Assert((int)fastProgress.GetType().GetField("Checked",fields).GetValue(fastProgress)==4,
    "A healthy first wave checked more candidates than necessary");
   var remaining=(IList)fast.GetType().GetField("Remaining",fields).GetValue(fast);
   Assert(firstWave.Contains(own)&&remaining.Cast<object>().SequenceEqual(plan.Cast<object>().Where(item=>!firstWave.Contains(item))),
    "Selection left a configured proxy behind DNS variants or discarded untested routes");
   var publicCombo=Activator.CreateInstance(route,fields,null,new object[]{"Combined public","http://192.0.2.115:8080","dns.dagami.ru",true},null);
   var combinationFactory=Expression.Lambda(typeof(Func<>).MakeGenericType(typeof(IEnumerable<>).MakeGenericType(route)),
    Expression.NewArrayInit(route,Expression.Constant(publicCombo,route))).Compile();
   var combined=choose(plan,candidate=>ReferenceEquals(candidate,publicCombo)?null:"HTTP 403",()=>null,combinationFactory);
   Assert(ReferenceEquals(winner.GetValue(combined),publicCombo)&&
    ((IList)combined.GetType().GetField("Remaining",fields).GetValue(combined)).Cast<object>().Any(item=>(int)stage.Invoke(null,new[]{item})==3),
    "A responsive public proxy plus DNS was skipped before the system fallback");
  var antigravityChecks=(Array)chooser.GetMethod("Checks",flags).Invoke(null,new object[]{"Antigravity"});
  var check=antigravityChecks.GetType().GetElementType();
  var byHost=antigravityChecks.Cast<object>().ToDictionary(item=>(string)check.GetField("Host",fields).GetValue(item));
  object login,token;
  Assert(byHost.TryGetValue("accounts.google.com",out login)&&
   ((string)check.GetField("Path",fields).GetValue(login)).StartsWith("/o/oauth2/v2/auth?"),"The browser OAuth endpoint is missing from preflight");
  Assert(byHost.TryGetValue("oauth2.googleapis.com",out token)&&
   (string)check.GetField("Path",fields).GetValue(token)=="/token"&&
   (string)check.GetField("ContentType",fields).GetValue(token)=="application/x-www-form-urlencoded"&&
   ((string)check.GetField("Body",fields).GetValue(token)).Contains("code=devproxy-invalid-diagnostic"),"The token endpoint must receive a synthetic form POST");
  var tokenStatus=(Func<int,bool>)check.GetField("Accept",fields).GetValue(token);
  Assert(tokenStatus(400)&&tokenStatus(401)&&!tokenStatus(403)&&!tokenStatus(502),"Unexpected OAuth token responses passed preflight");
  foreach(var endpoint in new[]{
   Tuple.Create("cloudcode-pa.googleapis.com","/v1internal:streamGenerateContent?alt=sse"),
   Tuple.Create("daily-cloudcode-pa.googleapis.com","/v1internal:loadCodeAssist")
  }) {
   var model=byHost[endpoint.Item1];
   var modelStatus=(Func<int,bool>)check.GetField("Accept",fields).GetValue(model);
   Assert((string)check.GetField("Path",fields).GetValue(model)==endpoint.Item2&&
    !(bool)check.GetField("Supplemental",fields).GetValue(model)&&
    (string)check.GetField("Body",fields).GetValue(model)=="{}"&&modelStatus(401)&&!modelStatus(400)&&!modelStatus(403)&&!modelStatus(502),
    "Antigravity preflight skipped a required API check or accepted an unexpected status");
  }
  object aiCode;
  Assert(byHost.TryGetValue("aicode.googleapis.com",out aiCode)&&(string)check.GetField("Path",fields).GetValue(aiCode)=="/",
   "The current CLI API host is missing from the transport preflight");
  var apiCodeStatus=(Func<int,bool>)check.GetField("Accept",fields).GetValue(aiCode);
  Assert(apiCodeStatus(404)&&!apiCodeStatus(400)&&!apiCodeStatus(429)&&!apiCodeStatus(502),"The aicode transport check accepted an API rejection");
  var redirect=chooser.GetMethod("IsGoogleLoginRedirect",flags);
  Assert((bool)redirect.Invoke(null,new object[]{302,"https://accounts.google.com/ServiceLogin"})&&
   !(bool)redirect.Invoke(null,new object[]{302,"https://accounts.google.com.example.test/"})&&
   !(bool)redirect.Invoke(null,new object[]{403,"https://accounts.google.com/ServiceLogin"}),"Region/error responses were accepted as Google login");
  var activate=chooser.GetMethod("StartAndVerify",flags);
  var steps=new List<string>();
  Func<int> start=()=>{steps.Add("start");return 53125;};
  Action save=()=>steps.Add("save");
  Func<int,Task<string>> verify=port=>{
   Assert(port==53125,"Activation tested a different bridge from the one it started");
   steps.Add("verify");
   return Task.FromResult<string>(null);
  };
  ((Task)activate.Invoke(null,new object[]{start,verify,save})).GetAwaiter().GetResult();
  Assert(string.Join(",",steps)=="start,verify,save","Automatic setup did not save only after starting and verifying the active bridge");
  steps.Clear();
  bool rejected=false;
  try {((Task)activate.Invoke(null,new object[]{start,new Func<int,Task<string>>(_=>Task.FromResult("HTTP 403")),save})).GetAwaiter().GetResult();}
  catch(IOException){rejected=true;}
  Assert(rejected&&!steps.Contains("save"),"A provisional bridge with an HTTP error was persisted");
  rejected=false;
  try {((Task)activate.Invoke(null,new object[]{new Func<int>(()=>0),verify,save})).GetAwaiter().GetResult();}
  catch(IOException){rejected=true;}
  Assert(rejected&&!steps.Contains("verify")&&!steps.Contains("save"),"A failed local bind was treated as an activated route");
 }
 static string Header(Stream stream){var result=new MemoryStream();int state=0;while(state<4){int b=stream.ReadByte();if(b<0)throw new EndOfStreamException();result.WriteByte((byte)b);state=(state==0||state==2)?(b==13?state+1:0):(b==10?state+1:0);if(result.Length>16384)throw new IOException("Header overflow");}return Encoding.ASCII.GetString(result.ToArray());}
 static void Probe(int status) {
  var server=new TcpListener(IPAddress.Loopback,0);server.Start();Exception error=null;string request=null;int after=-2;
  var worker=new Thread(()=>{try{using(var peer=server.AcceptTcpClient()){peer.GetStream().ReadTimeout=4000;request=Header(peer.GetStream());byte[] reply=Encoding.ASCII.GetBytes("HTTP/1.1 "+status+" Fixture\r\nContent-Length: 0\r\n\r\n");peer.GetStream().Write(reply,0,reply.Length);after=peer.GetStream().ReadByte();}}catch(Exception e){error=e;}});worker.IsBackground=true;worker.Start();
  try {
   var result=UpstreamProxyDiagnostics.Check("http://fixture%40user:fixture%23password@127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port,3000);
   Assert(result.Status==status&&result.Available==(status==200),"TCP-only false positive or wrong CONNECT status");
   Assert(worker.Join(5000)&&error==null,"Proxy fixture failed");
   Assert(request.StartsWith("CONNECT www.googleapis.com:443 HTTP/1.1"),"Probe bypassed upstream");
   Assert(request.Contains("Proxy-Authorization: Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture@user:fixture#password"))),"Escaped credentials encoded incorrectly");
   Assert(after==-1,"Probe sent account/application bytes after CONNECT");
   Assert(!result.Message.Contains("fixture#password")&&!result.Message.Contains("fixture@user"),"Credentials exposed by diagnostics");
   if(status==407)Assert(result.Message.Contains("407")&&result.Message.Contains("пароль"),"407 has no recovery guidance");
   if(status==403||status==503)Assert(result.Message.Contains("CONNECT")&&result.Message.Contains(status.ToString()),"Upstream refusal confused with model/account response");
  }finally{server.Stop();worker.Join(1000);}
 }
 static void MetadataHostIsExact(){
  var server=new TcpListener(IPAddress.Loopback,0);server.Start();string received=null;Exception failure=null;
  var worker=new Thread(()=>{try{using(var peer=server.AcceptTcpClient()){peer.GetStream().ReadTimeout=5000;received=Header(peer.GetStream());byte[] response=Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");peer.GetStream().Write(response,0,response.Length);}}catch(Exception e){failure=e;}});worker.IsBackground=true;worker.Start();
  try{using(var bridge=new LocalProxyBridge()){
   Assert(bridge.Start(0,"http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port),"Metadata fixture bridge failed");
   using(var client=new TcpClient("127.0.0.1",bridge.BoundPort)){
    var stream=client.GetStream();stream.ReadTimeout=5000;
    byte[] request=Encoding.ASCII.GetBytes("GET "+SelectiveProxyRules.Path+" HTTP/1.1\r\nHost: 127.0.0.1:"+bridge.BoundPort+"\r\n\r\n");
    stream.Write(request,0,request.Length);
    Assert(Header(stream).Contains(" 200 "),"PAC unavailable for a user-selected direct/custom route");
   }
   using(var c=new TcpClient("127.0.0.1",bridge.BoundPort)){c.GetStream().ReadTimeout=5000;byte[] b=Encoding.ASCII.GetBytes("GET http://metadata.google.internal/computeMetadata/v1/ HTTP/1.1\r\nHost: metadata.google.internal\r\n\r\n");c.GetStream().Write(b,0,b.Length);Assert(Header(c.GetStream()).Contains(" 404 "),"Metadata endpoint not intercepted");}
   using(var c=new TcpClient("127.0.0.1",bridge.BoundPort)){c.GetStream().ReadTimeout=5000;var stream=c.GetStream();byte[] b=Encoding.ASCII.GetBytes("CONNECT metadata.google.internal:80 HTTP/1.1\r\nHost: metadata.google.internal:80\r\n\r\n");stream.Write(b,0,b.Length);Assert(Header(stream).Contains(" 200 "),"Metadata CONNECT tunnel not established");b=Encoding.ASCII.GetBytes("GET /computeMetadata/v1/ HTTP/1.1\r\nHost: metadata.google.internal\r\nMetadata-Flavor: Google\r\n\r\n");stream.Write(b,0,b.Length);Assert(Header(stream).Contains(" 404 "),"Metadata CONNECT request did not receive 404");}
   using(var c=new TcpClient("127.0.0.1",bridge.BoundPort)){c.GetStream().ReadTimeout=5000;var stream=c.GetStream();byte[] b=Encoding.ASCII.GetBytes("CONNECT metadata.google.internal:80 HTTP/1.1\r\nHost: metadata.google.internal:80\r\n\r\nGET / HTTP/1.1\r\nHost: metadata.google.internal\r\n\r\n");stream.Write(b,0,b.Length);Assert(Header(stream).Contains(" 200 ")&&Header(stream).Contains(" 404 "),"Pipelined metadata CONNECT request lost bytes");}
   using(var c=new TcpClient("127.0.0.1",bridge.BoundPort)){c.GetStream().ReadTimeout=5000;byte[] b=Encoding.ASCII.GetBytes("GET http://example.test/metadata.google.internal HTTP/1.1\r\nHost: example.test\r\n\r\n");c.GetStream().Write(b,0,b.Length);Assert(Header(c.GetStream()).Contains(" 204 "),"Metadata substring intercepted unrelated request");}
   Assert(worker.Join(5000)&&failure==null&&received.StartsWith("GET http://example.test/"),"Unrelated request did not reach configured proxy");
  }}finally{server.Stop();worker.Join(1000);}
 }
 static void SocksBridge(bool rejectAuth) {
  var server=new TcpListener(IPAddress.Loopback,0);server.Start();Exception failure=null;string observedHost=null;
  var worker=new Thread(()=>{try{using(var peer=server.AcceptTcpClient()){var stream=peer.GetStream();stream.ReadTimeout=4000;
   byte[] greeting=new byte[3];for(int i=0;i<greeting.Length;i++)greeting[i]=(byte)stream.ReadByte();if(greeting[0]!=5||greeting[1]!=1||greeting[2]!=2)throw new Exception("SOCKS auth was not mandatory");
   stream.Write(new byte[]{5,2},0,2);int version=stream.ReadByte(),ulen=stream.ReadByte();byte[] u=new byte[ulen];for(int i=0;i<ulen;i++)u[i]=(byte)stream.ReadByte();int plen=stream.ReadByte();byte[] pass=new byte[plen];for(int i=0;i<plen;i++)pass[i]=(byte)stream.ReadByte();
   if(version!=1||Encoding.UTF8.GetString(u)!="fixture@user"||Encoding.UTF8.GetString(pass)!="fixture#password")throw new Exception("SOCKS credentials incorrect");
   stream.Write(new byte[]{1,(byte)(rejectAuth?1:0)},0,2);if(rejectAuth)return;
   byte[] h=new byte[4];for(int i=0;i<4;i++)h[i]=(byte)stream.ReadByte();if(h[0]!=5||h[1]!=1||h[3]!=3)throw new Exception("SOCKS request invalid");
   int n=stream.ReadByte();byte[] host=new byte[n];for(int i=0;i<n;i++)host[i]=(byte)stream.ReadByte();observedHost=Encoding.ASCII.GetString(host);int hi=stream.ReadByte(),lo=stream.ReadByte();if(hi*256+lo!=443)throw new Exception("Wrong SOCKS port");
   byte[] answer={5,0,0,1,127,0,0,1,0,1};stream.Write(answer,0,answer.Length);byte[] data=new byte[4];for(int i=0;i<4;i++)data[i]=(byte)stream.ReadByte();stream.Write(data,0,data.Length);
  }}catch(Exception e){failure=e;}});worker.IsBackground=true;worker.Start();
  try{using(var bridge=new LocalProxyBridge()){Assert(bridge.Start(0,"socks5://fixture%40user:fixture%23password@127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port),"SOCKS bridge failed to start");
   using(var client=new TcpClient("127.0.0.1",bridge.BoundPort)){client.GetStream().ReadTimeout=5000;var stream=client.GetStream();byte[] req=Encoding.ASCII.GetBytes("CONNECT example.test:443 HTTP/1.1\r\nHost: example.test:443\r\n\r\n");stream.Write(req,0,req.Length);string header=Header(stream);
    Assert(header.Contains(rejectAuth?" 502 ":" 200 "),"Unexpected SOCKS bridge response");if(!rejectAuth){byte[] ping=Encoding.ASCII.GetBytes("PING");stream.Write(ping,0,ping.Length);for(int i=0;i<4;i++)Assert(stream.ReadByte()==ping[i],"SOCKS relay lost data");}
   }
   Assert(worker.Join(5000)&&failure==null,"SOCKS fixture failed: "+failure);if(!rejectAuth)Assert(observedHost=="example.test","SOCKS hostname was resolved locally");
  }}finally{server.Stop();worker.Join(1000);}
 }
 sealed class SocksFixtureStream:Stream {
  readonly MemoryStream input;public readonly MemoryStream output=new MemoryStream();public SocksFixtureStream(byte[] response){input=new MemoryStream(response);}
  public override bool CanRead{get{return true;}}public override bool CanWrite{get{return true;}}public override bool CanSeek{get{return false;}}
  public override long Length{get{throw new NotSupportedException();}}public override long Position{get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
  public override int Read(byte[] b,int o,int n){return input.Read(b,o,Math.Min(n,1));}public override void Write(byte[] b,int o,int n){output.Write(b,o,n);}public override void Flush(){}
  public override long Seek(long o,SeekOrigin p){throw new NotSupportedException();}public override void SetLength(long n){throw new NotSupportedException();}
 }
 static void SocksProtocolFixtures(){
  var proxy=new Uri("socks5://127.0.0.1:1080");
  Uri parsed;
  Assert(UpstreamProxyDiagnostics.TryParse("socks4a://id@proxy.example",out parsed)&&parsed.Port==1080,"SOCKS4a default port not accepted");
  var socks4a=new SocksFixtureStream(new byte[]{0,90,0,0,0,0,0,0});
  var methods=BindingFlags.Static|BindingFlags.NonPublic;
  typeof(UpstreamProxyDiagnostics).GetMethod("ConnectSocks",methods).Invoke(null,new object[]{socks4a,parsed,"example.test",443});
  Assert(socks4a.output.ToArray().SequenceEqual(new byte[]{4,1,1,187,0,0,0,1}.Concat(Encoding.ASCII.GetBytes("id\0example.test\0"))),"SOCKS4a hostname or user ID not relayed correctly");
  Assert(!UpstreamProxyDiagnostics.TryParse("socks4://u:pass@proxy.example:1080",out parsed),"SOCKS4 accepted unsupported password");
  Assert(!UpstreamProxyDiagnostics.TryParse("socks5s://proxy.example:/",out parsed),"SOCKS5 accepted empty port");
  Assert(UpstreamProxyDiagnostics.TryParse("socks5s://proxy.example",out parsed)&&parsed.Port==1080&&
   (bool)typeof(UpstreamProxyDiagnostics).GetMethod("UsesTls",methods).Invoke(null,new object[]{parsed}),"SOCKS5 over TLS requires TLS and a valid default port");
  foreach(byte[] response in new[]{new byte[]{4,0},new byte[]{5,255},new byte[]{5,0,5,1,0,1},new byte[]{5,0,5,0,1,1},new byte[]{5,0,5,0,0,99},new byte[]{5,0,5,0,0,1,127}}){
   bool rejected=false;try{Socks5Transport.Connect(new SocksFixtureStream(response),proxy,"example.test",443);}catch(IOException){rejected=true;}Assert(rejected,"Malformed or failed SOCKS response accepted");
  }
  var ipv6=new SocksFixtureStream(new byte[]{5,0,5,0,0,1,127,0,0,1,0,1});Socks5Transport.Connect(ipv6,proxy,"2001:db8::1",443);byte[] sent=ipv6.output.ToArray();
  Assert(sent.Length==25&&sent[6]==4&&sent[7]==0x20&&sent[8]==0x01&&sent[23]==1&&sent[24]==0xbb,"IPv6 SOCKS address encoded incorrectly");
  var downgrade=new SocksFixtureStream(new byte[]{5,0});bool denied=false;try{Socks5Transport.Connect(downgrade,new Uri("socks5://user:pass@127.0.0.1:1080"),"example.test",443);}catch(IOException){denied=true;}Assert(denied,"SOCKS authentication downgrade accepted");
 }
 static void SocksHttp() {
  var server=new TcpListener(IPAddress.Loopback,0);server.Start();Exception failure=null;string received=null;
  var worker=new Thread(()=>{try{using(var peer=server.AcceptTcpClient()){var stream=peer.GetStream();stream.ReadTimeout=4000;
   byte[] greeting=new byte[3];for(int i=0;i<3;i++)greeting[i]=(byte)stream.ReadByte();if(greeting[0]!=5||greeting[1]!=1||greeting[2]!=0)throw new Exception("Unexpected no-auth greeting");
   stream.Write(new byte[]{5,0},0,2);byte[] h=new byte[4];for(int i=0;i<4;i++)h[i]=(byte)stream.ReadByte();if(h[0]!=5||h[1]!=1||h[3]!=3)throw new Exception("Bad request");
   int n=stream.ReadByte();byte[] host=new byte[n];for(int i=0;i<n;i++)host[i]=(byte)stream.ReadByte();int high=stream.ReadByte(),low=stream.ReadByte();if(Encoding.ASCII.GetString(host)!="example.test"||high*256+low!=8080)throw new Exception("Wrong destination");
   byte[] response={5,0,0,1,127,0,0,1,0,1};stream.Write(response,0,response.Length);received=Header(stream);byte[] ok=Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");stream.Write(ok,0,ok.Length);
  }}catch(Exception e){failure=e;}});worker.IsBackground=true;worker.Start();
  try {using(var bridge=new LocalProxyBridge()){Assert(bridge.Start(0,"socks5://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port),"SOCKS HTTP bridge failed");
   using(var client=new TcpClient("127.0.0.1",bridge.BoundPort)){client.GetStream().ReadTimeout=5000;byte[] req=Encoding.ASCII.GetBytes("GET http://example.test:8080/hello?q=1 HTTP/1.1\r\nHost: example.test:8080\r\nProxy-Authorization: Basic should-not-leak\r\nConnection: close\r\n\r\n");client.GetStream().Write(req,0,req.Length);Assert(Header(client.GetStream()).Contains(" 204 "),"SOCKS HTTP request failed");}
   Assert(worker.Join(5000)&&failure==null,"SOCKS HTTP fixture failed: "+failure);Assert(received.StartsWith("GET /hello?q=1 HTTP/1.1")&&!received.Contains("should-not-leak")&&!received.Contains("Proxy-Authorization"),"SOCKS HTTP sent wrong request or leaked credentials");
  }}finally{server.Stop();worker.Join(1000);}
 }
 static void CheckManualRouteRetries() {
  const BindingFlags hidden=BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic;
  var assembly=typeof(LocalProxyBridge).Assembly;
  var routeType=assembly.GetType("DevProxyApp.AiRoute");
  var rules=assembly.GetType("DevProxyApp.AiRouteExclusions");
  Func<string,string,object> route=(proxy,dns)=>Activator.CreateInstance(routeType,hidden,null,new object[]{"fixture",proxy,dns,false},null);
  var original=route("http://user:old@proxy.fixture.invalid:8080","dns.dagami.ru");
  var alternateDns=route("http://user:old@proxy.fixture.invalid:8080","dns.geohide.ru");
  var otherProxy=route("http://other.fixture.invalid:8080","DAGAMI.RU.");
  var disguised=route("socks5://PROXY.fixture.invalid:8080","dns.geohide.ru");
  var matches=rules.GetMethod("MatchesRetry",hidden);
  Assert((bool)matches.Invoke(null,new[]{alternateDns,original,(object)true})&&
   !(bool)matches.Invoke(null,new[]{otherProxy,original,(object)true}),"DNS retry switched upstream");
  Assert((bool)matches.Invoke(null,new[]{otherProxy,original,(object)false})&&
   !(bool)matches.Invoke(null,new[]{disguised,original,(object)false}),"Proxy retry lost DNS or reused the same endpoint");
  Assert((bool)matches.Invoke(null,new[]{original,null,(object)false}),"A targeted retry affected a subsequent full search");
  var chooser=assembly.GetType("DevProxyApp.AutomaticAiRoute");
  var selection=chooser.GetMethod("Select",hidden);
  var list=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(routeType));
  list.Add(disguised);
  var probeType=typeof(Func<,,>).MakeGenericType(routeType,typeof(CancellationToken),typeof(string));
  var arguments=new[]{Expression.Parameter(routeType),Expression.Parameter(typeof(CancellationToken))};
  var probe=Expression.Lambda(probeType,Expression.Constant(null,typeof(string)),arguments).Compile();
  var predicate=Expression.Lambda(typeof(Predicate<>).MakeGenericType(routeType),
   Expression.Call(matches,arguments[0],Expression.Constant(original,routeType),Expression.Constant(false)),arguments[0]).Compile();
  var pick=(Func<string>)(()=> "http://proxy.fixture.invalid:8080");
  var result=selection.Invoke(null,new object[]{list,probe,pick,null,null,CancellationToken.None,null,null,null,false,predicate});
  Assert(result.GetType().GetField("Route",hidden).GetValue(result)==null,"Public or configured route bypassed the targeted retry");

  var runtime=assembly.GetType("DevProxyApp.ApplicationRuntime");
  var discovery=(Array)runtime.GetMethod("LocalProxyCandidates",hidden).Invoke(null,
   new object[]{new ConfigManager(),new HashSet<int>{10808}});
  Assert(discovery.Length>0,"No preset ports remained for local discovery");
  foreach(var candidate in discovery) {
   var selected=candidate.GetType().GetField("Route",hidden).GetValue(candidate);
   var endpoint=new Uri((string)routeType.GetField("Proxy",hidden).GetValue(selected));
   Assert(endpoint.IsLoopback&&endpoint.Port!=10808,"Discovery included a remote endpoint or Dagami's own port");
  }

  var openCandidates=runtime.GetMethod("OpenLocalProxyCandidates",hidden);
  var localType=discovery.GetType().GetElementType();
  var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);
  listener.Start();
  try {
   int localPort=((IPEndPoint)listener.LocalEndpoint).Port;
   var reachable=Activator.CreateInstance(localType,hidden,null,new[]{null,route("http://127.0.0.1:"+localPort,null)},null);
   var nonLoopback=Activator.CreateInstance(localType,hidden,null,new[]{null,route("http://192.0.2.1:8080",null)},null);
   var listToProbe=Array.CreateInstance(localType,2);
   listToProbe.SetValue(nonLoopback,0);
   listToProbe.SetValue(reachable,1);
   var open=(Array)openCandidates.Invoke(null,new object[]{listToProbe,CancellationToken.None});
   Assert(open.Length==1&&ReferenceEquals(open.GetValue(0),reachable),
    "Local discovery did not keep a reachable loopback proxy or tried a remote address");
  } finally {listener.Stop();}

  var request=new SystemDnsRequest{JobId=Guid.NewGuid().ToString("N"),Operation="SwitchUpstream",
   ExpectedDnsState=Guid.NewGuid().ToString("N"),ExpectedUpstreamSpec="dns.dagami.ru",CustomUpstreamSpec="dns.geohide.ru"};
  SystemDnsManager.Validate(request);
  var state=new Dictionary<string,object>{{"Id",request.ExpectedDnsState},{"Status","Applied"},{"EncryptedStub",true},
   {"ChangeAdapters",false},{"UseNrpt",true}};
  var settings=new Dictionary<string,object>{{"Spec",request.ExpectedUpstreamSpec}};
  var canSwitch=typeof(SystemDnsManager).GetMethod("CanSwitchOwnedUpstream",hidden);
  Assert((bool)canSwitch.Invoke(null,new object[]{request,state,settings}),"Owned scoped DNS could not be switched");
  settings["Spec"]="dns.fixture.invalid";
  Assert(!(bool)canSwitch.Invoke(null,new object[]{request,state,settings}),"Changed DNS was accepted for replacement");
  settings["Spec"]=request.ExpectedUpstreamSpec;
  state["ChangeAdapters"]=true;
  Assert(!(bool)canSwitch.Invoke(null,new object[]{request,state,settings}),"Network-wide DNS was accepted for replacement");
 }

 static void CheckClosedClientHalfClose() {
  using(var client=new TcpClient())
  using(var stream=new MemoryStream()) {
   client.Close();
   LocalProxyBridge.CompleteWrite(stream,client);
   Assert(true,"Completing a write after disposal must not throw");
  }
 }

 static void CheckLiveRouteHandoff() {
  var origin=new TcpListener(IPAddress.Loopback,0);
  origin.Start();
  using(var first=new LocalProxyBridge())
  using(var next=new LocalProxyBridge()) {
   try {
    Assert(first.Start(0,"direct")&&next.Start(0,"direct"),"Fixture bridges failed to start");
    int port=first.BoundPort;
    string target="127.0.0.1:"+((IPEndPoint)origin.LocalEndpoint).Port;
    using(var oldClient=new TcpClient("127.0.0.1",port)) {
     var oldStream=oldClient.GetStream();
     oldStream.ReadTimeout=3000;
     WriteFixture(oldStream,"CONNECT "+target+" HTTP/1.1\r\nHost: "+target+"\r\n\r\n");
     Assert(Header(oldStream).StartsWith("HTTP/1.1 200"),"Initial tunnel could not be established");
     using(var oldPeer=origin.AcceptTcpClient()) {
      var method=typeof(LocalProxyBridge).GetMethod("SwitchConnectionsTo",BindingFlags.NonPublic|BindingFlags.Instance);
      bool persisted=false;
      var save=(Action)(()=>persisted=true);
      Assert((bool)method.Invoke(first,new object[]{next,save})&&persisted&&first.BoundPort==port,
       "Swapping the route changed the published port or skipped persistence");
      WriteFixture(oldPeer.GetStream(),"A");
      Assert(oldStream.ReadByte()=='A',"An already established tunnel was closed by the swap");
      using(var newClient=new TcpClient("127.0.0.1",port)) {
       var stream=newClient.GetStream();
       stream.ReadTimeout=3000;
       WriteFixture(stream,"CONNECT "+target+" HTTP/1.1\r\nHost: "+target+"\r\n\r\n");
       Assert(Header(stream).StartsWith("HTTP/1.1 200")&&next.EstablishedTunnels==1,
        "A new tunnel did not reach the replacement bridge through the existing port");
      }
      const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
      var type=typeof(LocalProxyBridge);
      using(var rejected=new LocalProxyBridge()) {
       Assert(rejected.Start(0,"direct")&&(bool)method.Invoke(first,new object[]{rejected,(Action)(()=>{})}),
        "The next system route could not be staged");
       type.GetMethod("RestoreConnectionsAfterFailedSwitch",hidden).Invoke(first,new object[]{rejected,next});
       Assert(type.GetProperty("CurrentRoute",hidden).GetValue(first,null)==next&&first.BoundPort==port,
        "Rollback did not restore the prior worker on the published port");
       using(var reverted=new TcpClient("127.0.0.1",port)) {
        var stream=reverted.GetStream();
        stream.ReadTimeout=3000;
        WriteFixture(stream,"CONNECT "+target+" HTTP/1.1\r\nHost: "+target+"\r\n\r\n");
        Assert(Header(stream).StartsWith("HTTP/1.1 200")&&next.EstablishedTunnels==2&&rejected.EstablishedTunnels==0,
         "A connection after rollback did not use the previous route");
       }
      }
      type.GetMethod("TrackConnection",hidden).Invoke(first,new object[]{oldClient});
      type.GetMethod("TrackModelTunnel",hidden).Invoke(first,
       new object[]{new Uri("https://daily-cloudcode-pa.googleapis.com"),42,oldClient,oldPeer});
      var close=type.GetMethod("CloseRejectedModelTunnels",hidden);
      close.Invoke(first,new object[]{new HashSet<int>{91}});
      WriteFixture(oldPeer.GetStream(),"B");
      Assert(oldStream.ReadByte()=='B',"A model tunnel was closed for the wrong process");
      close.Invoke(first,new object[]{new HashSet<int>{42}});
      bool closed=false;
      try{oldStream.WriteByte((byte)'C');}
      catch(ObjectDisposedException){closed=true;}
      catch(IOException){closed=true;}
      Assert(closed,"The rejected model tunnel was not closed");
     }
    }
   } finally {origin.Stop();}
  }
 }

 static void CheckIndependentRouteSelection() {
  const BindingFlags hidden=BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic;
  var assembly=typeof(LocalProxyBridge).Assembly;
  var chooser=assembly.GetType("DevProxyApp.AutomaticAiRoute");
  var duration=chooser.GetMethod("SearchDuration",hidden);
  Assert((int)duration.Invoke(null,new object[]{0,false})==60000&&
   (int)duration.Invoke(null,new object[]{1,false})==120000&&
   (int)duration.Invoke(null,new object[]{2,false})==Timeout.Infinite&&
   (int)duration.Invoke(null,new object[]{2,true})>0,"Search presets lost their timeout policy");
  var routeType=assembly.GetType("DevProxyApp.AiRoute");
  var combined=Activator.CreateInstance(routeType,hidden,null,
   new object[]{"fixture","http://127.0.0.1:8080","dns.fixture.invalid",false},null);
  var plan=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(routeType));
  plan.Add(combined);
  chooser.GetMethod("IncludeIndependentRoutes",hidden).Invoke(null,new object[]{plan,combined});
  Assert(plan.Count==3,"Combined route is missing an independent candidate");
  var select=chooser.GetMethod("Select",hidden);
  var probeType=typeof(Func<,,>).MakeGenericType(routeType,typeof(CancellationToken),typeof(string));
  var arguments=new[]{Expression.Parameter(routeType),Expression.Parameter(typeof(CancellationToken))};
  foreach(int winner in new[]{1,2}) {
   var find=(Func<object,string>)(item=>ReferenceEquals(item,plan[winner])?null:"fixture route failed");
   var probe=Expression.Lambda(probeType,Expression.Invoke(Expression.Constant(find),Expression.Convert(arguments[0],typeof(object))),arguments).Compile();
   var result=select.Invoke(null,new object[]{plan,probe,null,null,null,CancellationToken.None,null,null,null,false,null});
   Assert(ReferenceEquals(result.GetType().GetField("Route",hidden).GetValue(result),plan[winner]),
    "Failure of one component prevented selection of the other");
  }
 }

 static void CheckPublicCatalogueRecovery() {
  const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
  var type=typeof(LocalProxyBridge).Assembly.GetType("DevProxyApp.PublicCandidateCache");
  var cache=Activator.CreateInstance(type,true);
  var load=type.GetMethod("Load",hidden);
  Func<IList<Uri>> available=()=>new[]{new Uri("http://192.0.2.1:8080")};
  Func<IList<Uri>> offline=()=>{throw new IOException("fixture DNS unavailable");};
  load.Invoke(cache,new object[]{available,CancellationToken.None});
  var reused=(IList<Uri>)load.Invoke(cache,new object[]{offline,CancellationToken.None});
  Assert(reused.Count==1&&reused[0].Host=="192.0.2.1","A temporary catalogue failure lost the previous candidates");
  using(var cancel=new CancellationTokenSource()) {
   cancel.Cancel();
   try {
    load.Invoke(cache,new object[]{offline,cancel.Token});
    throw new Exception("Cancellation was ignored when the catalogue was unavailable");
   } catch(TargetInvocationException error) {
    Assert(error.InnerException is OperationCanceledException,"Cache fallback swallowed cancellation");
   }
  }
 }

 static void CheckSplitAiBridge() {
  var assembly=typeof(LocalProxyBridge).Assembly;
  const BindingFlags members=BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic;
  var planType=assembly.GetType("DevProxyApp.AiRoutePlan");
  var routeType=assembly.GetType("DevProxyApp.AiRoute");
  var coverageType=assembly.GetType("DevProxyApp.AiServiceCoverage");
  var candidateType=coverageType.GetNestedType("Candidate",BindingFlags.NonPublic);
  var listeners=Enumerable.Range(0,3).Select(_=>new TcpListener(IPAddress.Loopback,0)).ToArray();
  foreach(var listener in listeners)listener.Start();
  try {
   Func<int,object> route=index=>Activator.CreateInstance(routeType,members,null,new object[]{
    "loopback fixture "+index,"http://127.0.0.1:"+((IPEndPoint)listeners[index].LocalEndpoint).Port,null,false},null);
   Func<string[],object> coverage=failures=>Activator.CreateInstance(coverageType,members,null,new object[]{failures},null);
   var baseline=coverage(new[]{"fixture","fixture","fixture","fixture",null,"fixture"});
   var candidates=Array.CreateInstance(candidateType,2);
   candidates.SetValue(Activator.CreateInstance(candidateType,members,null,new[]{route(1),
    coverage(new[]{"fixture","fixture",null,"fixture","fixture",null})},null),0);
   candidates.SetValue(Activator.CreateInstance(candidateType,members,null,new[]{route(2),
    coverage(new[]{"fixture","fixture","fixture",null,"fixture","fixture"})},null),1);
   var plan=planType.GetMethod("Improve",members).Invoke(null,new[]{route(0),null,baseline,candidates});
   Assert(plan!=null,"Complementary partial candidates did not produce one route plan");
   var expected=planType.GetField("Expected",members).GetValue(plan);
   Assert((int)coverageType.GetProperty("Count",members).GetValue(expected,null)==4,
    "The plan lost a working service or incorrectly counted partial coverage");
   var group=planType.GetMethod("GroupForHost",members);
   Assert(Equals(group.Invoke(null,new object[]{"accounts.google.com"}),group.Invoke(null,new object[]{"gemini.google.com"}))&&
          Equals(group.Invoke(null,new object[]{"auth.openai.com"}),group.Invoke(null,new object[]{"chatgpt.com"})),
          "Shared login and service hosts were assigned different groups");
   using(var bridge=(LocalProxyBridge)planType.GetMethod("Start",members).Invoke(plan,new object[]{CancellationToken.None})) {
    foreach(var item in new[]{Tuple.Create("api.openai.com",1),Tuple.Create("chatgpt.com",1),
     Tuple.Create("api.anthropic.com",2),Tuple.Create("api2.cursor.sh",0),Tuple.Create("api.openai.com.invalid",0)}) {
     var listener=listeners[item.Item2];
     var pending=listener.BeginAcceptTcpClient(null,null);
     using(var client=new TcpClient()) {
      client.Connect(IPAddress.Loopback,bridge.BoundPort);
      var stream=client.GetStream();
      byte[] request=Encoding.ASCII.GetBytes("CONNECT "+item.Item1+":443 HTTP/1.1\r\nHost: "+item.Item1+":443\r\n\r\n");
      stream.Write(request,0,request.Length);
      using(var ready=pending.AsyncWaitHandle) {
       Assert(ready.WaitOne(4000),"The bridge did not choose the expected worker for "+item.Item1);
       using(var server=listener.EndAcceptTcpClient(pending)) {
        server.ReceiveTimeout=3000;
        var upstream=server.GetStream();
        var reader=new StreamReader(upstream,Encoding.ASCII);
        Assert(reader.ReadLine()=="CONNECT "+item.Item1+":443 HTTP/1.1","Forwarded target changed after dispatch");
        while(!string.IsNullOrEmpty(reader.ReadLine())) {}
        byte[] response=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");
        upstream.Write(response,0,response.Length);
        client.ReceiveTimeout=3000;
        var reply=new StreamReader(stream,Encoding.ASCII);
        Assert(reply.ReadLine().Contains("200"),"The worker did not relay the CONNECT response");
       }
      }
     }
    }
   }
  } finally {foreach(var listener in listeners)listener.Stop();}
 }

 static int Main(string[] args){try {
  CheckSplitAiBridge();
  CheckPublicCatalogueRecovery();
  CheckIndependentRouteSelection();
  CheckClosedClientHalfClose();
  if(args.Contains("--auto-recovery")){
   CheckLiveRouteHandoff();
   Console.WriteLine("PASS "+checks+" live route handoff checks");
   return 0;
  }
  CheckManualRouteRetries();
  if(args.Contains("--route-retries")){Console.WriteLine("PASS "+checks+" route retry, discovery and DNS ownership checks");return 0;}
  CheckAntigravityModelFeedback();
  CheckAutomaticAiRoutes();
  CheckPublicProxyScan();
  CheckProbeCancellation();
  CheckSearchBudgetAndSources();
  CheckFairSearchAcrossWaves();
  CheckRuntimeHttpsReserve();
  string builtInPac=SelectiveProxyRules.BuiltInPac(53200);
  Assert(builtInPac.Contains("gemini.google.com")&&builtInPac.Contains("ttvnw.net")&&!builtInPac.Contains("test-dns.dagami.ru"),"Packaged PAC rules are missing or route the gateway");
  Assert(!builtInPac.Contains("PROXY 127.0.0.1:53200; DIRECT"),"Browser fallback leaked into Windows PAC");
  string extension=Path.Combine(Path.GetTempPath(),"dagami-extension-"+Guid.NewGuid().ToString("N"));
  try {
   var export=typeof(SelectiveProxyRules).GetMethod("ExportBrowserExtension",BindingFlags.Static|BindingFlags.NonPublic);
   export.Invoke(null,new object[]{extension,54321});
   foreach(string name in new[]{"manifest.json","popup.html","popup.js","config.js","route.js","background.js"})
    Assert(File.Exists(Path.Combine(extension,name)),"Missing extension file: "+name);
   string config=File.ReadAllText(Path.Combine(extension,"config.js"));
   Assert(config.Contains("\"port\":54321")&&config.Contains("PROXY 127.0.0.1:54321; DIRECT")&&config.Contains("gemini.google.com"),
    "Exported extension lacks the selected port, rules or direct fallback");
   export.Invoke(null,new object[]{extension,54322});
   string updated=File.ReadAllText(Path.Combine(extension,"config.js"));
   Assert(updated.Contains("PROXY 127.0.0.1:54322; DIRECT")&&!updated.Contains("54321; DIRECT"),
    "Updating the exported extension retained the old bridge port");
  } finally { if(Directory.Exists(extension))Directory.Delete(extension,true); }
  string pac=SelectiveProxyRules.GeneratePac(new[]{"exact.example",".sub.example"},53200);
  Assert(pac.Contains("host === \"exact.example\"")&&pac.Contains("dnsDomainIs(host, \".sub.example\")")&&pac.Contains("PROXY 127.0.0.1:53200")&&pac.Contains("return \"DIRECT\""),"Selective PAC rules invalid");
  foreach(string bad in new[]{"evil.example\";alert(1)",".com/other","localhost\nreturn DIRECT"}){bool denied=false;try{SelectiveProxyRules.GeneratePac(new[]{bad},53200);}catch(InvalidDataException){denied=true;}Assert(denied,"Unsafe PAC input accepted");}
  FailedProxyMustNotConnectDirectly();
  SocksBridge(false);SocksBridge(true);SocksHttp();SocksProtocolFixtures();
  foreach(int status in new[]{200,407,403,503})Probe(status);
  MetadataHostIsExact();
  Assert(UpstreamProxyDiagnostics.IsDnsEndpointMistakenForProxy("http://dns.dagami.ru:50128"),"Known DNS endpoint not identified");
  Assert(!UpstreamProxyDiagnostics.IsDnsEndpointMistakenForProxy("http://dns.dagami.ru:pw@proxy.example:8080"),"Username mistaken for DNS proxy host");
  Assert(!UpstreamProxyDiagnostics.IsDnsEndpointMistakenForProxy("http://dns.dagami.ru.evil.example:8080"),"DNS hostname substring matched");
  var destination=(Uri)typeof(LocalProxyBridge).GetMethod("HttpDestination",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{"GET","http://example.test:8080/a?q=1","GET http://example.test:8080/a?q=1 HTTP/1.1\r\nHost: example.test\r\nProxy-Authorization: Basic secret\r\n\r\n"});
  string direct=HttpWire.RequestHeaders("GET http://example.test:8080/a?q=1 HTTP/1.1\r\nHost: example.test\r\nProxy-Authorization: Basic secret\r\n\r\n",destination,false,null);
  Assert(destination.Host=="example.test"&&destination.Port==8080&&direct.StartsWith("GET /a?q=1 HTTP/1.1")&&!direct.Contains("secret")&&!direct.Contains("Proxy-Authorization"),"Direct request leaked proxy credentials or used wrong target");
  foreach(string bad in new[]{"http://user:bad#password@127.0.0.1:1","http://127.0.0.1:1/path","http://127.0.0.1:1/?token=fixture"}) {
   var result=UpstreamProxyDiagnostics.Check(bad);Assert(!result.Available&&result.Status==0,"Malformed proxy URL accepted");
  }
  var occupied=new List<TcpListener>();int preferred=0;
  for(int candidate=54000;candidate<55500;candidate+=10) {
   try{for(int port=candidate;port<candidate+10;port++){var listener=new TcpListener(IPAddress.Loopback,port);listener.ExclusiveAddressUse=true;listener.Start();occupied.Add(listener);}preferred=candidate;break;}
   catch(SocketException){foreach(var listener in occupied)listener.Stop();occupied.Clear();}
  }
  Assert(preferred>0,"Cannot reserve fixture port range");
  try{using(var bridge=new LocalProxyBridge()){
   Assert(bridge.Start(preferred,"http://127.0.0.1:1"),"Ten occupied ports prevent bridge startup");
   Assert(bridge.BoundPort>0&&(bridge.BoundPort<preferred||bridge.BoundPort>=preferred+10),"Ephemeral fallback not used");
  }}finally{foreach(var listener in occupied)listener.Stop();}
  using(var bridge=new LocalProxyBridge()){
   Assert(bridge.Start(preferred,"http://127.0.0.1:"+preferred),"Self-upstream fixture startup failed");
   Assert(bridge.BoundPort!=preferred,"Bridge selected itself as its upstream");
  }
  int calls=0;
  string report=AntigravityDiagnostics.TokenRouteReport(12345,true,null,"http://127.0.0.1:1",port=>{calls++;if(port==12345)throw new TimeoutException("fixture");return "synthetic POST expected 401";});
  Assert(calls==2&&report.Contains("upstream без Smart DNS")&&report.Contains("expected 401"),"OAuth timeout did not compare synthetic routes");
  calls=0;report=AntigravityDiagnostics.TokenRouteReport(12345,true,null,"",port=>{calls++;throw new TimeoutException("fixture");});
  Assert(calls==1&&report.Contains("Сравнение недоступно"),"Missing comparison settings not handled");
  Console.WriteLine("PASS "+checks+" CONNECT auth/status, URL validation, port fallback, self-upstream and synthetic OAuth comparison checks");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}

 sealed class NoDirectBridge:LocalProxyBridge {
  public int DirectCalls;
  protected override TcpClient ConnectDirect(string host,int port,out Stream stream){
   Interlocked.Increment(ref DirectCalls);stream=null;throw new IOException("Fixture intercepted forbidden direct route before DNS/network");
  }
 }
 static void FailedProxyMustNotConnectDirectly(){
  using(var unavailable=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)){
   unavailable.Bind(new IPEndPoint(IPAddress.Loopback,0));
   using(var bridge=new NoDirectBridge()){
    Assert(bridge.Start(0,"http://127.0.0.1:"+((IPEndPoint)unavailable.LocalEndPoint).Port),"Failure fixture bridge did not start");
    // Resolver is enabled, but the unscoped host must never be resolved/dialled.
    typeof(LocalProxyBridge).GetField("_scopedDns",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bridge,new ScopedDnsResolver("192.0.2.53"));
    foreach(string method in new[]{"CONNECT","GET"})using(var client=new TcpClient("127.0.0.1",bridge.BoundPort)){
     client.GetStream().ReadTimeout=5000;string authority="outside.fixture.invalid:443";
     string request=method+" "+(method=="CONNECT"?authority:"http://outside.fixture.invalid/fixture")+" HTTP/1.1\r\nHost: "+authority+"\r\n\r\n";
     byte[] bytes=Encoding.ASCII.GetBytes(request);client.GetStream().Write(bytes,0,bytes.Length);
     string reply=Header(client.GetStream());
     Assert(reply.Contains(" 502 ")&&reply.Contains("X-Dagami-Failure-Phase: upstream-connect"),"Proxy failure was not reported at the selected route");
     Assert(bridge.DirectCalls==0,"Failed configured proxy silently attempted direct "+method);
    }
   }
  }
 }
}
