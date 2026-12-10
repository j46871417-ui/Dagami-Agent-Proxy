using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DevProxyApp;

class UpdateRouteChecks {
 static int checks;
 static void Assert(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void CheckSystemServices(Type chooser) {
  var flags=BindingFlags.Static|BindingFlags.NonPublic;
  var checksFor=chooser.GetMethod("Checks",flags);
  string pac=SelectiveProxyRules.BuiltInPac(53200);
  foreach(string service in new[]{"Codex","Gemini","Antigravity","Claude","Cursor","ChatGPT"}) {
   var checks=(Array)checksFor.Invoke(null,new object[]{service});
   var hosts=new List<string>();
   foreach(var check in checks) {
    string host=(string)check.GetType().GetField("Host",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(check);
    hosts.Add(host);
    bool routed=false;
    for(string domain=host;domain.Contains(".");domain=domain.Substring(domain.IndexOf('.')+1))
     if(pac.Contains("dnsDomainIs(host, \"."+domain+"\")")) {routed=true;break;}
    Assert(routed||pac.Contains("host === \""+host+"\""),"Windows PAC omits "+host+" for "+service);
   }
   Assert(hosts.Count>0&&(service!="Codex"||hosts.Contains("api.openai.com")&&!hosts.Contains("chatgpt.com")),
    "System mode lost the probes for "+service);
  }
 }

 static void CheckAllServiceCoverage(Assembly assembly) {
  const BindingFlags methods=BindingFlags.Static|BindingFlags.NonPublic;
  const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
  var coverage=assembly.GetType("DevProxyApp.AiServiceCoverage");
  var check=coverage.GetMethod("Check",methods);
  Func<string[],object> result=services=>check.Invoke(null,new object[]{
   new Func<string,CancellationToken,string>((name,token)=>Array.IndexOf(services,name)>=0?null:"fixture rejected"),CancellationToken.None});
  var baseline=result(new[]{"Gemini","Codex"});
  var worse=result(new[]{"Codex","Claude","ChatGPT"});
  var better=result(new[]{"Gemini","Codex","Claude"});
  var preserves=coverage.GetMethod("Preserves",instance);
  Assert(!(bool)preserves.Invoke(worse,new[]{baseline})&&(bool)preserves.Invoke(better,new[]{baseline}),
   "Higher coverage was allowed to drop an already working service");
  var routeType=assembly.GetType("DevProxyApp.AiRoute");
  var routes=Array.CreateInstance(routeType,2);
  for(int i=0;i<routes.Length;i++)routes.SetValue(Activator.CreateInstance(routeType,instance,null,
   new object[]{"fixture","http://127.0.0.1:"+(53241+i),null,false},null),i);
  var route=Expression.Parameter(routeType);
  var tokenParameter=Expression.Parameter(typeof(CancellationToken));
  var callback=Expression.Lambda(typeof(Func<,,>).MakeGenericType(routeType,typeof(CancellationToken),coverage),
   Expression.Condition(Expression.ReferenceEqual(route,Expression.Constant(routes.GetValue(0),routeType)),
    Expression.Constant(worse,coverage),Expression.Constant(better,coverage)),route,tokenParameter).Compile();
  var found=(Array)coverage.GetMethod("Find",methods).Invoke(null,new object[]{routes,baseline,callback,CancellationToken.None});
  Assert(found.Length==1&&ReferenceEquals(found.GetValue(0).GetType().GetField("Route",instance).GetValue(found.GetValue(0)),routes.GetValue(1)),
   "Coverage selection did not preserve existing access and retain the partial improvement");
 }

 static void CheckWindowsProxyVerification(Type chooser) {
  var flags=BindingFlags.Static|BindingFlags.NonPublic;
  var check=chooser.GetMethod("VerifySystem",flags);
  Func<int,Func<IWebProxy>,int,Task<string>> verify=(port,proxy,budget)=>
   (Task<string>)check.Invoke(null,new object[]{"Codex",port,proxy,budget,CancellationToken.None});
  string direct=verify(53200,()=>new WebProxy(),3000).GetAwaiter().GetResult();
  Assert(direct.Contains("PAC")&&direct.Contains("прямой маршрут"),"A direct PAC decision was falsely confirmed as using the local bridge");
  string wrongProxy=verify(53200,()=>new WebProxy("http://127.0.0.1:53201"),3000).GetAwaiter().GetResult();
  Assert(wrongProxy.Contains("другой прокси"),"A PAC decision for a different proxy was falsely confirmed");

  var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);
  listener.Start();
  try {
   int port=((IPEndPoint)listener.LocalEndpoint).Port;
   var pending=listener.BeginAcceptTcpClient(null,null);
   var verification=verify(port,()=>new WebProxy("http://127.0.0.1:"+port),3500);
   using(var accepted=pending.AsyncWaitHandle) {
    Assert(accepted.WaitOne(2500),"Proxy verification read settings without sending traffic to the selected bridge");
    using(var socket=listener.EndAcceptTcpClient(pending)) {
     socket.ReceiveTimeout=1500;
     var reader=new StreamReader(socket.GetStream());
     Assert(reader.ReadLine()=="CONNECT api.openai.com:443 HTTP/1.1","Verification did not send HTTPS via CONNECT through the selected bridge");
     string failure=verification.GetAwaiter().GetResult();
     Assert(failure.Contains("лимит"),"A stalled request was accepted or ignored the system-check deadline");
    }
   }
  } finally {listener.Stop();}

  using(var started=new System.Threading.ManualResetEventSlim())
  using(var release=new System.Threading.ManualResetEventSlim())
  using(var finished=new System.Threading.ManualResetEventSlim()) {
   var slow=verify(53200,()=>{
    started.Set();
    try {release.Wait(3000);return new WebProxy();}
    finally {finished.Set();}
   },750);
   try {
    Assert(started.Wait(2000),"The PAC timeout fixture never reached the resolver");
    Assert(slow.Wait(2100)&&slow.Result.Contains("лимит"),"A stalled PAC resolver blocked the route transaction");
   } finally {
    release.Set();
    finished.Wait(2000);
   }
  }

  using(var cancellation=new CancellationTokenSource())
  using(var started=new ManualResetEventSlim())
  using(var release=new ManualResetEventSlim())
  using(var finished=new ManualResetEventSlim()) {
   Func<IWebProxy> slowProxy=()=>{
    started.Set();
    try {release.Wait(5000);return new WebProxy();}
    finally {finished.Set();}
   };
   var slow=(Task<string>)check.Invoke(null,new object[]{"Codex",53200,slowProxy,10000,cancellation.Token});
   try {
    Assert(started.Wait(2000),"The PAC cancellation fixture never reached the resolver");
    cancellation.Cancel();
    Assert(Task.WhenAny(slow,Task.Delay(2000)).GetAwaiter().GetResult()==slow&&slow.IsCanceled,
     "The search deadline did not interrupt Windows verification");
   } finally {
    release.Set();
    finished.Wait(2000);
   }
  }

  var describe=chooser.GetMethod("SystemProbeError",flags);
  foreach(var pair in new[]{Tuple.Create(WebExceptionStatus.NameResolutionFailure,"DNS"),
    Tuple.Create(WebExceptionStatus.ConnectFailure,"TCP"),Tuple.Create(WebExceptionStatus.TrustFailure,"TLS")})
   Assert(((string)describe.Invoke(null,new object[]{pair.Item1})).StartsWith(pair.Item2),"Verification lost the network failure stage");
 }
 static void Main(){try{
  var assembly=typeof(ManagedAccess).Assembly;
  CheckSystemServices(assembly.GetType("DevProxyApp.AutomaticAiRoute"));
  CheckAllServiceCoverage(assembly);
  var owned=assembly.GetType("DevProxyApp.WindowsSelectiveProxy").GetMethod("IsOwned",BindingFlags.Static|BindingFlags.NonPublic);
  Func<string,string,string,bool> matches=(current,previous,pending)=>(bool)owned.Invoke(null,new object[]{current,previous,pending});
  Assert(!matches("fixture",null,null),"Foreign PAC claimed without ownership record");
  Assert(matches("old","old","new")&&matches("new","old","new"),"Interrupted PAC switch lost ownership");
  Assert(!matches("external","old","new")&&!matches("",null,""),"External or empty PAC marked as owned");
  var coordinator=assembly.GetType("DevProxyApp.AutomaticSystemRoute").GetMethod("Apply",BindingFlags.Static|BindingFlags.NonPublic);
  var steps=new List<string>();
  Func<Task<bool>> dns=()=>{steps.Add("dns");return Task.FromResult(true);};
  Func<bool> proxy=()=>{steps.Add("proxy");return true;};
  Func<Task> restoreDns=()=>{steps.Add("restore-dns");return Task.FromResult(0);};
  Action restoreProxy=()=>steps.Add("restore-proxy"),persist=()=>steps.Add("save");
  Action<Func<Task<string>>,Action> run=(verify,save)=>((Task)coordinator.Invoke(null,new object[]{dns,proxy,verify,restoreDns,restoreProxy,save})).GetAwaiter().GetResult();
  run(()=>{steps.Add("verify-system");return Task.FromResult<string>(null);},persist);
  Assert(string.Join(",",steps)=="dns,proxy,verify-system,save","Settings saved before system verification");
  steps.Clear();bool rejected=false;
  try{run(()=>Task.FromResult("HTTP 503"),persist);}catch(IOException){rejected=true;}
  Assert(rejected&&string.Join(",",steps)=="dns,proxy,restore-proxy,restore-dns","Failed route did not restore DNS and proxy");
  steps.Clear();rejected=false;
  try{run(()=>{throw new OperationCanceledException();},persist);}catch(OperationCanceledException){rejected=true;}
  Assert(rejected&&string.Join(",",steps)=="dns,proxy,restore-proxy,restore-dns",
   "A deadline during system verification committed the new route or skipped rollback");
  steps.Clear();rejected=false;
  var guard=assembly.GetType("DevProxyApp.WindowsNetworkProfile").GetMethod("RequireCurrent",BindingFlags.Static|BindingFlags.NonPublic);
  string activeNetwork="home";
  var validate=(Action<string,Func<string>>)Delegate.CreateDelegate(typeof(Action<string,Func<string>>),guard);
  validate("home",()=>activeNetwork);
  try {
   run(()=>{steps.Add("verify-system");activeNetwork="mobile";return Task.FromResult<string>(null);},
    ()=>{validate("home",()=>activeNetwork);persist();});
  } catch(IOException error){rejected=error.GetType().Name=="AutomaticNetworkChangedException";}
  Assert(rejected&&string.Join(",",steps)=="dns,proxy,verify-system,restore-proxy,restore-dns",
   "A Wi-Fi to mobile switch before commit persisted the staged route or skipped rollback");
  validate("mobile",()=>activeNetwork);
  steps.Clear();rejected=false;
  try{run(()=>Task.FromResult<string>(null),()=>{throw new IOException("disk locked");});}catch(IOException){rejected=true;}
  Assert(rejected&&steps.Contains("restore-dns")&&!steps.Contains("save"),"Save failure left system settings behind");
  steps.Clear();rejected=false;
  try{((Task)coordinator.Invoke(null,new object[]{dns,proxy,new Func<Task<string>>(()=>Task.FromResult("failure")),restoreDns,new Action(()=>{throw new IOException("restore blocked");}),persist})).GetAwaiter().GetResult();}
  catch(IOException error){rejected=error.GetType().Name=="AutomaticRouteRollbackException";}
  Assert(rejected&&steps.Contains("restore-dns"),"Proxy rollback failure skipped DNS rollback or was hidden");
  steps.Clear();
  var uncertain=(IOException)Activator.CreateInstance(assembly.GetType("DevProxyApp.SystemDnsOperationUnconfirmedException"),
   BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"DNS helper still running",null},null);
  Func<Task<bool>> pendingDns=()=>{steps.Add("dns-pending");throw uncertain;};
  rejected=false;
  try{((Task)coordinator.Invoke(null,new object[]{pendingDns,proxy,new Func<Task<string>>(()=>null),restoreDns,restoreProxy,persist})).GetAwaiter().GetResult();}
  catch(IOException error){rejected=error.GetType().Name=="AutomaticRouteRollbackException"&&error.InnerException==uncertain;}
  Assert(rejected&&string.Join(",",steps)=="dns-pending","Unconfirmed DNS helper permitted the next route or a concurrent restore");

  Assert(ManagedAccess.IsProfile(ManagedAccess.PaidProfile)&&ManagedAccess.IsPaidProfile(ManagedAccess.PaidProfile),"Paid pool not a keyed managed route");
  var config=new ConfigManager{UseProxy=true,LastProxy=ManagedAccess.PaidProfile};
  Assert(config.EffectiveProxy==ManagedAccess.PaidProfile&&config.SelectedProxyMode=="paid","Paid mode collapsed to the ordinary keyed route");
  var chooser=assembly.GetType("DevProxyApp.AutomaticAiRoute");
  CheckWindowsProxyVerification(chooser);
  var candidates=(System.Collections.IList)chooser.GetMethod("Candidates",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{"Codex",null,false,null,null,true,null});
  Assert(candidates.Count>0,"DNS options were unavailable without a key");
  var proxyField=assembly.GetType("DevProxyApp.AiRoute").GetField("Proxy",BindingFlags.Instance|BindingFlags.NonPublic);
  foreach(object candidate in candidates)
   Assert(!ManagedAccess.IsProfile((string)proxyField.GetValue(candidate)),"Keyed private pool was offered without consent");
  var available=typeof(MainForm).GetMethod("HasConfiguredConnection",BindingFlags.Static|BindingFlags.NonPublic);
  Assert((bool)available.Invoke(null,new object[]{null,false,false}),"System route is locked behind proxy or DNS setup");
  var packagedVersion=UpdateVersion.Parse(System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion);
  foreach(string oldVersion in new[]{"v0.8.2","v0.8.2-beta","v0.8.1-beta","v0.8.0-beta","v0.7.4-beta","v0.7.0-beta"})
   Assert(packagedVersion.CompareTo(UpdateVersion.Parse(oldVersion))>0,"Previous release cannot recognise the new version");
  var device=(ManagedAccess)Activator.CreateInstance(typeof(ManagedAccess),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{new Uri(ManagedAccess.Bootstrap),Convert.FromBase64String(ManagedAccess.CreateKey())},null);
  typeof(ManagedAccess).GetProperty("PaidPool").GetSetMethod(true).Invoke(device,new object[]{true});
  string request=device.ConnectRequest("api.openai.com:443");
  Assert(request.Contains("Proxy-Authorization: Dagami-Paid v1.")&&!request.Contains("password@"),"Paid route did not use a device signature");

  var benchmark=assembly.GetType("DevProxyApp.DnsBenchmarkEngine");
  var valid=benchmark.GetMethod("ValidAddresses",BindingFlags.Static|BindingFlags.NonPublic);
  byte[] question=DnsHttpsTransport.Question("example.com");
  foreach(int rcode in new[]{0,2,3}){
   byte[] answer=(byte[])question.Clone();answer[2]=128;answer[3]=(byte)rcode;
   bool refused=false;try{valid.Invoke(null,new object[]{question,answer,"example.com"});}catch(TargetInvocationException error){refused=error.InnerException is InvalidDataException;}
   Assert(refused,"Empty/NXDOMAIN/SERVFAIL answer accepted by benchmark");
  }
  byte[] good=new byte[question.Length+16];Buffer.BlockCopy(question,0,good,0,question.Length);good[2]=128;good[3]=128;good[7]=1;
  byte[] record={192,12,0,1,0,1,0,0,0,30,0,4,8,8,8,8};Buffer.BlockCopy(record,0,good,question.Length,16);
  var addresses=(System.Collections.IList)valid.Invoke(null,new object[]{question,good,"example.com"});Assert(addresses.Count==1,"Valid public response rejected");
  good[good.Length-4]=127;good[good.Length-3]=0;good[good.Length-2]=0;good[good.Length-1]=1;
  bool privateRefused=false;try{valid.Invoke(null,new object[]{question,good,"example.com"});}catch(TargetInvocationException error){privateRefused=error.InnerException is InvalidDataException;}
  Assert(privateRefused,"Private address accepted by DNS benchmark");
  var sanity=assembly.GetType("DevProxyApp.AnswerSanity").GetMethod("IsBogus",new[]{typeof(IPAddress)});
  Assert((bool)sanity.Invoke(null,new object[]{IPAddress.Parse("::ffff:127.0.0.1")}),"Mapped private IPv4 accepted");
  Assert(!(bool)sanity.Invoke(null,new object[]{IPAddress.Parse("8.8.8.8")}),"Public IPv4 rejected");
  var browser=assembly.GetType("DevProxyApp.BrowserItem");
  var item=Activator.CreateInstance(browser);
  assembly.GetType("DevProxyApp.BrowserDiagnostics").GetMethod("ClassifyChromium",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{item,"automatic",null,false});
  Assert(browser.GetProperty("Status").GetValue(item,null).ToString()=="Unknown","Automatic browser DoH falsely certified as system DNS");
  Console.WriteLine("PASS "+checks+" automatic system transaction, rollback, keyed paid pool, invalid DNS and unknown browser state checks");
 }catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}}
}
