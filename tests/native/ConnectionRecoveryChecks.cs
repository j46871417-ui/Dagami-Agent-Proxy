using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using DevProxyApp;

class ConnectionRecoveryChecks {
 static int checks;
 static void Assert(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
 static void Parse(ConfigManager config,string json){typeof(ConfigManager).GetMethod("ParseJsonConfig",Private).Invoke(config,new object[]{json});}
 static ConfigManager Config(string folder){
  var config=new ConfigManager();Directory.CreateDirectory(folder);
  foreach(var item in new[]{new[]{"configDir",folder},new[]{"configFile",Path.Combine(folder,"config.json")},new[]{"localConfigDir",Path.Combine(folder,"fallback")},new[]{"localConfigFile",Path.Combine(folder,"fallback","config.json")}})
   typeof(ConfigManager).GetField(item[0],Private).SetValue(config,item[1]);
  return config;
 }
 static void CheckAntigravityLaunch(string root,ConfigManager config,object route){
  typeof(ConfigManager).GetMethod("SaveAntigravityLaunchRoute",Private).Invoke(config,new[]{route});
  config.UseProxy=true;config.LastProxy="";config.UseDagamiDns=false;config.PrepareAntigravityClient=false;
  string fixture=Path.Combine(root,"launch-fixture");Directory.CreateDirectory(fixture);
  string executable=Path.Combine(fixture,"Antigravity.exe"), output=Path.Combine(fixture,"launch.txt");
  File.Copy(typeof(ConnectionRecoveryChecks).Assembly.Location,executable);
  File.Copy(typeof(MainForm).Assembly.Location,Path.Combine(fixture,"DagamiAgentProxy.exe"));
  string settings=Path.Combine(fixture,"settings.json");
  const string original="{\"http.proxy\":\"http://127.0.0.1:53200\"}";
  File.WriteAllText(settings,original);File.WriteAllText(settings+".devproxy.bak","{}");
  var instance=typeof(ConfigManager).GetField("instance",BindingFlags.Static|BindingFlags.NonPublic);
  var log=typeof(Logger).GetField("_logFilePath",BindingFlags.Static|BindingFlags.NonPublic);
  object previous=instance.GetValue(null);
  log.SetValue(null,Path.Combine(root,"fixture.log"));
  instance.SetValue(null,config);
  try {
   using(var form=new MainForm(preview:true)){
    var sessions=(Dictionary<string,NativeSession>)typeof(MainForm).GetField("_nativeSessions",Private).GetValue(form);
    try {
     var launch=typeof(MainForm).GetMethod("LaunchTarget",Private,null,
      new[]{typeof(AppTarget),typeof(string),typeof(string),typeof(string).MakeByRefType()},null);
     var target=new AppTarget{Id="fixture-antigravity",DisplayName="Antigravity",ExePath=executable,ConfigPath=settings};
     object[] arguments={target,"--fixture-antigravity-route \""+output+"\"",fixture,null};
     Assert((bool)launch.Invoke(form,arguments),"Managed Antigravity launch failed: "+arguments[3]);
     Assert(SpinWait.SpinUntil(()=>File.Exists(output),9000),"The launched Antigravity fixture did not report its proxy");
     var session=sessions[target.Id];
     var endpoint="http://127.0.0.1:"+session.PrivateBridge.BoundPort;
     string[] details=File.ReadAllLines(output);
     Assert(details[0]==endpoint&&details[1]==endpoint,"The launched process received a different bridge");
     Assert(File.ReadAllText(settings)==original,"An isolated launch modified persistent application settings");
     Assert(ReferenceEquals(typeof(NativeSession).GetField("ModelBridge",Private).GetValue(session),session.PrivateBridge),
      "Model diagnostics do not observe the isolated bridge");
    } finally {
     foreach(var session in sessions.Values)session.Dispose();
     sessions.Clear();
    }
   }
  } finally {instance.SetValue(null,previous);}
 }
 static void CheckNetworkRoutes(string root) {
  var assembly=typeof(ConfigManager).Assembly;
  var keyFn=assembly.GetType("DevProxyApp.WindowsNetworkProfile").GetMethod("Key",BindingFlags.Static|BindingFlags.NonPublic);
  var a=Guid.NewGuid();
  var b=Guid.NewGuid();
  Func<Guid[],string> key=ids=>(string)keyFn.Invoke(null,new object[]{ids});
  Assert(key(new[]{a,b})==key(new[]{b,a,b})&&key(new[]{a})!=key(new[]{b})&&key(new Guid[0])==null,
   "Network keys depend on enumeration order or mix separate networks");
  var route=assembly.GetType("DevProxyApp.AiRoute");
  Func<string,object> make=proxy=>Activator.CreateInstance(route,Private,null,new object[]{"Fixture",proxy,null,false},null);
  var remember=typeof(ConfigManager).GetMethod("RememberNetworkRoute",Private);
  var read=typeof(ConfigManager).GetMethod("VerifiedNetworkRoute",Private);
  var folder=Path.Combine(root,"network-memory");
  var config=Config(folder);
  var vpn=Guid.NewGuid();
  string home=key(new[]{a,vpn}),mobile=key(new[]{b,vpn});
  const string homeProxy="http://fixture:private-test-password@127.0.0.1:8101";
  const string mobileProxy="http://127.0.0.1:8102";
  remember.Invoke(config,new[]{home,"Codex",(object)false,make(homeProxy)});
  remember.Invoke(config,new[]{mobile,"Codex",(object)false,make(mobileProxy)});
  Assert(!File.ReadAllText(Path.Combine(folder,"config.json")).Contains("private-test-password"),
   "Network route credentials were stored in plaintext");
  var copy=Config(folder);copy.Load();
  Func<string,string,bool,object> saved=(network,service,windows)=>read.Invoke(copy,new object[]{network,service,windows});
  var proxyField=route.GetField("Proxy",Private);
  foreach(var phase in new[]{Tuple.Create(home,homeProxy),Tuple.Create(mobile,mobileProxy),Tuple.Create(home,homeProxy)})
   Assert((string)proxyField.GetValue(saved(phase.Item1,"Codex",false))==phase.Item2,
    "Home → mobile → home selected the wrong saved route with the same VPN active");
  Assert(saved(home,"Codex",true)==null&&saved(home,"Gemini",false)==null&&saved(null,"Codex",false)==null,
   "Network memory leaked into another service or scope");
 }

 [STAThread]
 static int Main(string[] args){
  if(args.Length>=2&&args[0]=="--fixture-antigravity-route"){
   File.WriteAllLines(args[1]+".tmp",new[]{Environment.GetEnvironmentVariable("HTTPS_PROXY"),
    Environment.GetEnvironmentVariable("AG_LS_PROXY")});
   File.Move(args[1]+".tmp",args[1]);Thread.Sleep(15000);return 0;
  }
  string root=Path.Combine(Path.GetTempPath(),"Dagami-recovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try {
   CheckNetworkRoutes(root);
   var invalidConfig=Config(Path.Combine(root,"invalidConfig"));
   File.WriteAllText(Path.Combine(root,"invalidConfig","config.json"),"{\"last_proxy_protected\":\"invalidConfig-base64\",\"use_proxy\":true,\"use_dagami_dns\":false}");
   invalidConfig.Load();bool refused=false;try{string invalidRoute=invalidConfig.EffectiveProxy;}catch(IOException){refused=true;}
   Assert(refused&&!string.IsNullOrEmpty(invalidConfig.LastLoadError),"Corrupt config silently selected a direct/auto-detected route");
   invalidConfig.LastProxy="http://fixture.invalidConfig:8080";Assert(invalidConfig.Save(),invalidConfig.LastSaveError);
   Assert(invalidConfig.LastLoadError==null&&invalidConfig.EffectiveProxy==invalidConfig.LastProxy,"Explicit save did not recover connection settings");
   invalidConfig.LastProxy="";refused=false;try{string invalidRoute=invalidConfig.EffectiveProxy;}catch(IOException){refused=true;}
   Assert(refused,"Enabled empty proxy silently selected direct");invalidConfig.UseProxy=false;Assert(invalidConfig.EffectiveProxy=="direct","Explicit DNS-only mode rejected");
   Assert(!UpdateInstaller.ShouldRestart(new UpdatePlan{Restart=true,GuiPath="missing-or-untrusted.exe"},false),"Rejected update can restart an unvalidated target");
   foreach(var mode in new[]{new[]{true,true},new[]{false,false}}){refused=false;try{UpdateInstaller.RequireUserUpdate(mode[0],mode[1]);}catch(IOException){refused=true;}Assert(refused,"Elevated/protected update was allowed");}
   UpdateInstaller.RequireUserUpdate(false,true);
   var defaults=new ConfigManager();
   Assert(defaults.EffectiveProxy=="direct"&&!defaults.UseDagamiDns,"A new install must open without a key or network changes");
   var selection=Config(Path.Combine(root,"selection"));
   selection.UseProxy=true;selection.LastProxy="http://127.0.0.1:8131";selection.UseDagamiDns=true;
   foreach(string mode in new[]{"custom","key","public"}) {
    typeof(ConfigManager).GetMethod("SaveProxySelection",Private).Invoke(selection,new object[]{mode,"socks5://user:fixture-password@127.0.0.1:9131",true});
    Assert(selection.EffectiveProxy=="http://127.0.0.1:8131"&&selection.UseDagamiDns&&!selection.PublicProxySelected,"Saving selection changed live route");
    var copy=Config(Path.Combine(root,"selection"));copy.Load();
    Assert(copy.SelectedProxyMode==mode&&copy.SelectedProxyAddress==selection.SelectedProxyAddress&&copy.SavedProxyRequireGemini,"Selected mode and options were not persisted");
    Assert(!File.ReadAllText(Path.Combine(root,"selection","config.json")).Contains("fixture-password"),"Selected proxy credentials were stored in plaintext");
   }
   var reserveConfig=Config(Path.Combine(root,"reserve"));
   const string primaryProxy="https://primary.example:443",reserveProxy="https://user:secret-reserve-password@reserve.example:443";
   var configureReserve=typeof(ConfigManager).GetMethod("SaveAutomaticHttpsReserve",Private);
   typeof(ConfigManager).GetMethod("SelectCustomRoute",Private).Invoke(reserveConfig,new object[]{primaryProxy});
   bool invalidReserve=false;
   try{configureReserve.Invoke(reserveConfig,new object[]{"http://reserve.example:80",true});}
   catch(TargetInvocationException error){invalidReserve=error.InnerException is ArgumentException;}
   Assert(invalidReserve,"An unencrypted reserve was accepted");
   configureReserve.Invoke(reserveConfig,new object[]{reserveProxy,true});
   var assembly=typeof(ConfigManager).Assembly;
   var aiRoute=assembly.GetType("DevProxyApp.AiRoute");
   var record=Activator.CreateInstance(aiRoute,Private,null,new object[]{"Reserve",reserveProxy,null,false},null);
   assembly.GetType("DevProxyApp.AutomaticAiRoute").GetMethod("SaveProfile",BindingFlags.Static|BindingFlags.NonPublic)
    .Invoke(null,new object[]{reserveConfig,record,"Codex"});
   var reserveCopy=Config(Path.Combine(root,"reserve"));reserveCopy.Load();
   Assert((bool)typeof(ConfigManager).GetProperty("AutomaticHttpsFailover",Private).GetValue(reserveCopy,null),
    "Opt-in for HTTPS failover did not persist");
   var verified=typeof(ConfigManager).GetMethod("VerifiedAiRoute",Private);
   var codex=verified.Invoke(reserveCopy,new object[]{"Codex"});
   Assert(codex!=null&&(string)aiRoute.GetField("Proxy",Private).GetValue(codex)==reserveProxy&&
    verified.Invoke(reserveCopy,new object[]{"Gemini"})==null,"Verified route history was lost or shared across services");
   Assert(reserveCopy.EffectiveProxy==reserveProxy&&reserveCopy.SelectedProxyAddress==primaryProxy&&
    reserveCopy.SavedCustomProxy==primaryProxy,"Activating the HTTPS reserve overwrote the primary proxy");
   Assert(!File.ReadAllText(Path.Combine(root,"reserve","config.json")).Contains("secret-reserve-password"),
    "HTTPS reserve credentials leaked to the settings file");
   var appSettings=Config(Path.Combine(root,"app-route"));
   appSettings.UseProxy=true;
   appSettings.LastProxy=primaryProxy;
   appSettings.UseDagamiDns=true;
   appSettings.DnsHost="dns.dagami.ru";
   var isolated=Activator.CreateInstance(aiRoute,Private,null,new object[]{"App",reserveProxy,null,false},null);
   var profileFlag=aiRoute.GetProperty("ProfileDns",Private);
   typeof(ConfigManager).GetMethod("SaveAntigravityLaunchRoute",Private).Invoke(appSettings,new[]{isolated});
   var appCopy=Config(Path.Combine(root,"app-route"));appCopy.Load();
   var appRouteGetter=typeof(ConfigManager).GetMethod("AntigravityLaunchRoute",Private);
   var savedApp=appRouteGetter.Invoke(appCopy,null);
   Assert(savedApp!=null&&(string)aiRoute.GetField("Proxy",Private).GetValue(savedApp)==reserveProxy&&
    (bool)profileFlag.GetValue(savedApp,null)==false&&appCopy.EffectiveProxy==primaryProxy&&
    appCopy.UseDagamiDns&&appCopy.DnsHost=="dns.dagami.ru","Saving an Antigravity route changed or failed to preserve the shared connection");
   Assert(!File.ReadAllText(Path.Combine(root,"app-route","config.json")).Contains("secret-reserve-password"),
    "Antigravity proxy credentials were stored in plaintext");
   appCopy.LastProxy="";appCopy.UseDagamiDns=false;
   var launchReady=typeof(MainForm).GetMethod("HasLaunchConnection",BindingFlags.Static|BindingFlags.NonPublic);
   Assert((bool)launchReady.Invoke(null,new object[]{new AppTarget{ExePath="Antigravity.exe"},appCopy})&&
    !(bool)launchReady.Invoke(null,new object[]{new AppTarget{ExePath="another.exe"},appCopy}),
    "An isolated route still depended on a shared proxy or appeared available for another app");
   appCopy.LastProxy=primaryProxy;appCopy.UseDagamiDns=true;
   typeof(ConfigManager).GetMethod("ClearAntigravityLaunchRoute",Private).Invoke(appCopy,null);
   appCopy.Load();
   Assert(appRouteGetter.Invoke(appCopy,null)==null&&appCopy.EffectiveProxy==primaryProxy&&appCopy.UseDagamiDns,
    "Resetting the app route changed the shared connection or left a persisted override");
   var direct=Activator.CreateInstance(aiRoute,Private,null,new object[]{"Direct",null,null,false},null);
   profileFlag.SetValue(direct,false,null);
   var startAppBridge=assembly.GetType("DevProxyApp.AutomaticAiRoute")
    .GetMethod("StartAntigravityBridge",BindingFlags.Static|BindingFlags.NonPublic);
   using(var sharedBridge=new LocalProxyBridge())
   using(var appBridge=(LocalProxyBridge)startAppBridge.Invoke(null,new object[]{direct,CancellationToken.None})) {
    Assert(sharedBridge.Start(0,"direct",null)&&appBridge!=null&&appBridge.BoundPort>0&&appBridge.BoundPort!=sharedBridge.BoundPort,
     "The Antigravity route reused the port of the shared proxy");
    using(var client=new System.Net.Sockets.TcpClient())client.Connect(System.Net.IPAddress.Loopback,appBridge.BoundPort);
   }
   CheckAntigravityLaunch(root,appCopy,direct);
   configureReserve.Invoke(reserveCopy,new object[]{null,false});
   reserveCopy.Load();
   Assert(reserveCopy.EffectiveProxy==reserveProxy&&reserveCopy.SavedCustomProxy==primaryProxy,
    "Removing the configured reserve altered the active connection or primary address");
   var external=Config(Path.Combine(root,"external"));
   var selectExternal=typeof(ConfigManager).GetMethod("SaveExternalProfile",Private);
   var savedExternal=typeof(ConfigManager).GetMethod("SavedExternalProfile",Private);
   foreach(var client in new[]{
    new[]{"happ","socks5://127.0.0.1:10808"},new[]{"v2rayn","http://127.0.0.1:10808"},
    new[]{"hiddify","socks5://127.0.0.1:12334"},new[]{"singbox","http://127.0.0.1:2080"},
    new[]{"xray","socks5://127.0.0.1:1081"}
   }) {
    selectExternal.Invoke(external,new object[]{client[0],client[1],null,53200});
    var savedClient=savedExternal.Invoke(external,new object[]{client[0]});
    Assert((string)savedClient.GetType().GetField("Proxy",Private).GetValue(savedClient)==client[1],
     "An external client lost its selected local endpoint");
   }
   var profileDns=typeof(ConfigManager).GetMethod("UsesProfileDns",Private);
   const string local="socks5://fixture-user:external-secret@127.0.0.1:1080";
   const string doh="https://dns.example.invalid/dns-query",dot="tls://resolver.example.invalid:853";
   selectExternal.Invoke(external,new object[]{"shadowsocks",local,doh,53200});
   selectExternal.Invoke(external,new object[]{"hysteria",local,dot,53200});
   var externalCopy=Config(Path.Combine(root,"external"));externalCopy.Load();
   var shadowsocks=savedExternal.Invoke(externalCopy,new object[]{"shadowsocks"});
   var hysteria=savedExternal.Invoke(externalCopy,new object[]{"hysteria"});
   var dnsField=shadowsocks.GetType().GetField("Dns",Private);
   Assert((string)dnsField.GetValue(shadowsocks)==doh&&(string)dnsField.GetValue(hysteria)==dot,
    "Profiles using the same port did not keep separate DNS settings");
   Assert((bool)profileDns.Invoke(externalCopy,new object[]{local,dot})&&
    !(bool)profileDns.Invoke(externalCopy,new object[]{local,doh}),"The selected client's DNS policy was not restored");
   Assert(!File.ReadAllText(Path.Combine(root,"external","config.json")).Contains("external-secret"),
    "External proxy credentials were stored in plaintext");
   foreach(string address in new[]{"http://remote.example.invalid:8080","http://127.0.0.1:53200"}) {
    bool rejected=false;
    try{selectExternal.Invoke(externalCopy,new object[]{"http",address,null,53200});}
    catch(TargetInvocationException error){rejected=error.InnerException is ArgumentException;}
    Assert(rejected,"External port probe accepted a remote endpoint or the Dagami bridge");
   }
   var portCheck=typeof(ConfigManager).Assembly.GetType("DevProxyApp.ApplicationRuntime")
    .GetMethod("ExternalPortOpen",BindingFlags.Static|BindingFlags.NonPublic);
   var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
   listener.Start();
   string localEndpoint="http://127.0.0.1:"+((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
   try{Assert((bool)portCheck.Invoke(null,new object[]{localEndpoint}),"A listening external port was reported closed");}
   finally{listener.Stop();}
   Assert(!(bool)portCheck.Invoke(null,new object[]{localEndpoint}),"A closed external port was reported open");
   int probeCalls=0;
   var route=ConnectionDiagnostics.Check(12345,port=>{probeCalls++;Assert(port==12345,"Probe did not use selected bridge");return "HTTP 401 expected without token";});
   Assert(route.Available&&route.Status==401&&probeCalls==1,"Effective Smart DNS/VPN route rejected because no upstream was tested");
   Assert(!ConnectionDiagnostics.Check(12345,port=>{throw new IOException("fixture");}).Available,"Broken route reported available");
   Assert(!ConnectionDiagnostics.Check(0,port=>{throw new Exception("Must not call");}).Available,"Unstarted bridge probed");
   var legacy=Config(Path.Combine(root,"legacy"));
   var normalize=typeof(MainForm).GetMethod("NormalizeSavedProxy",BindingFlags.NonPublic|BindingFlags.Static);
   string savedProxy="http://fixture-user:fixture-password@proxy.invalid:8080";
   var runtime=typeof(MainForm).Assembly.GetType("DevProxyApp.ApplicationRuntime");
   var custom=runtime.GetMethod("NormalizeCustomProxy",BindingFlags.NonPublic|BindingFlags.Static);
   Assert((string)custom.Invoke(null,new object[]{"127.0.0.1:7897",53200})=="http://127.0.0.1:7897","Bare host and port did not select HTTP");
   Assert((string)custom.Invoke(null,new object[]{"https://user:p%40ss@[::1]:8443",53200})=="https://user:p%40ss@[::1]:8443","Escaped credentials or IPv6 were changed");
   Assert((string)custom.Invoke(null,new object[]{"direct",53200})=="direct","System route was rejected");
   foreach(string invalid in new[]{"",ManagedAccess.Profile,"http://127.0.0.1:53200","https://dns.dagami.ru/dns-query","http://proxy.invalid/path"}){
    bool rejected=false;
    try {custom.Invoke(null,new object[]{invalid,53200});}
    catch(TargetInvocationException error){rejected=error.InnerException is ArgumentException;}
    Assert(rejected,"Invalid custom proxy was accepted: "+invalid);
   }
   Assert((string)normalize.Invoke(null,new object[]{savedProxy,false,true})==savedProxy,"Saving DNS-only settings erased disabled proxy credentials");
    Assert((string)normalize.Invoke(null,new object[]{ManagedAccess.PaidProfile,true,false})==ManagedAccess.PaidProfile,
     "Restoring the private pool silently selected the ordinary keyed proxy");
   foreach(bool proxyEnabled in new[]{false,true})foreach(bool dnsEnabled in new[]{false,true}){
    legacy.LastProxy=savedProxy;legacy.UseProxy=proxyEnabled;legacy.UseDagamiDns=dnsEnabled;
    Assert(legacy.EffectiveProxy==(proxyEnabled?savedProxy:"direct"),"Route flags did not control effective upstream");
    Assert(legacy.Save(),legacy.LastSaveError);
    var loaded=Config(Path.Combine(root,"legacy"));
    Parse(loaded,File.ReadAllText(Path.Combine(root,"legacy","config.json")));
    Assert(loaded.LastProxy==savedProxy&&loaded.UseProxy==proxyEnabled&&loaded.UseDagamiDns==dnsEnabled,"Saved flags lost the original proxy");
   }
   var select=typeof(ManagedAccess).GetMethod("ApplyProfileSettings",BindingFlags.NonPublic|BindingFlags.Static);
   legacy.ChangeConnection(cfg=>select.Invoke(null,new object[]{cfg}));
   Assert(legacy.EffectiveProxy==ManagedAccess.Profile&&legacy.SavedCustomProxy==savedProxy,"Selecting Dagami erased the manual proxy");
   var reloaded=Config(Path.Combine(root,"legacy"));
   string serialized=File.ReadAllText(Path.Combine(root,"legacy","config.json"));
   Assert(!serialized.Contains("fixture-password"),"Manual proxy credentials were written in plaintext");
   Parse(reloaded,serialized);
   Assert(reloaded.EffectiveProxy==ManagedAccess.Profile&&reloaded.SavedCustomProxy==savedProxy,"Manual proxy was lost after restarting on Dagami");
   reloaded.UseProxy=false;reloaded.UseDagamiDns=true;
   var useCustom=typeof(ConfigManager).GetMethod("SelectCustomRoute",Private);
   useCustom.Invoke(reloaded,new object[]{reloaded.SavedCustomProxy});
   Assert(reloaded.EffectiveProxy==savedProxy&&reloaded.UseProxy&&!reloaded.UseDagamiDns,"Selecting custom kept a disabled proxy or a Smart DNS bypass");
   const string publicProxy="http://198.51.100.7:3128";
   typeof(ConfigManager).GetMethod("SelectPublicRoute",Private).Invoke(reloaded,new object[]{publicProxy});
   Parse(legacy,File.ReadAllText(Path.Combine(root,"legacy","config.json")));
   Assert(legacy.PublicProxySelected&&legacy.EffectiveProxy==publicProxy&&legacy.SavedCustomProxy==savedProxy,"Public route did not preserve the manual proxy across restart");
   useCustom.Invoke(legacy,new object[]{legacy.SavedCustomProxy});
   Assert(!legacy.PublicProxySelected&&legacy.EffectiveProxy==savedProxy,"Switching back to manual did not clear the public route");
   Parse(legacy,"{\"use_dagami_dns\":true,\"dns_host\":\"dns.dagami.ru\",\"dns_obfuscation\":true,\"block_antigravity_updates\":true}");
   Assert(!legacy.DnsObfuscation&&!legacy.BlockAntigravityUpdates&&legacy.UseDagamiDns,"Unsafe legacy flags survived migration or DNS was disabled");
   Parse(legacy,"{\"connection_policy_version\":1,\"dns_obfuscation\":true,\"block_antigravity_updates\":true}");
   Assert(legacy.DnsObfuscation&&legacy.BlockAntigravityUpdates,"Explicit opt-in was discarded");
   Assert(legacy.Save(),legacy.LastSaveError);
   string file=Path.Combine(root,"legacy","config.json"),before=File.ReadAllText(file);
   Assert(Convert.ToInt32(new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(before)["connection_policy_version"])==1,"Policy choice not persisted");
   legacy.LastProxy="direct";
   using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)) {
    Assert(!legacy.Save()&&!string.IsNullOrEmpty(legacy.LastSaveError),"Atomic replacement failure was reported as saved");
    Assert(File.ReadAllText(file)==before,"Failed save truncated/overwrote the active configuration");
    Assert(!File.Exists(Path.Combine(root,"legacy","fallback","config.json")),"Failed save created a stale fallback");
    bool failed=false;string oldDns=legacy.DnsHost,oldCustom=legacy.CustomProxy;bool oldFlag=legacy.UseDagamiDns;
    try{legacy.ChangeConnection(cfg=>{cfg.DnsHost="fixture.invalid";cfg.UseDagamiDns=false;cfg.LastProxy=cfg.CustomProxy="http://fixture.invalid:8080";});}catch(IOException){failed=true;}
    Assert(failed&&legacy.DnsHost==oldDns&&legacy.UseDagamiDns==oldFlag&&legacy.LastProxy=="direct"&&legacy.CustomProxy==oldCustom,"Failed save changed effective connection settings");
   }
   Assert(Directory.GetFiles(Path.GetDirectoryName(file),"*.tmp").Length==0,"Failed config save leaked temp files");
   string folder=Path.Combine(root,"editor");Directory.CreateDirectory(folder);
   string exe=Path.Combine(folder,"Code.exe");File.Copy(typeof(MainForm).Assembly.Location,exe);
   var register=runtime.GetMethod("Register",BindingFlags.NonPublic|BindingFlags.Static);
   var registration=Config(Path.Combine(root,"registration"));
   var added=(AppTarget)register.Invoke(null,new object[]{registration,exe,""});
   string legacyId="custom-"+AntigravityIntegration.Hash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToLowerInvariant())).Substring(0,16);
   Assert(added.Id==legacyId&&added.DisplayName=="Code","Shared CLI and GUI registration changed existing application IDs");
   var renamed=(AppTarget)register.Invoke(null,new object[]{registration,exe,"Редактор"});
   Assert(renamed.Id==legacyId&&registration.CustomTargets.Count==1&&renamed.DisplayName=="Редактор","Registering the same path duplicated the target");
   var app=new AppTarget{Id="recovery-editor",ExePath=exe,ConfigPath=Path.Combine(folder,"settings.json")};
   File.WriteAllText(app.ConfigPath,"{\"http.proxy\":\"http://original.invalid:80\",\"update.mode\":\"manual\",\"extensions.autoUpdate\":false}");
   string message;
   Assert(ProxyEngine.ApplyProxyToTarget(app,"http://127.0.0.1:12345",out message),message);
   string identicalSettings=File.ReadAllText(app.ConfigPath);
   File.WriteAllText(app.ConfigPath,identicalSettings,new System.Text.UTF8Encoding(true));
   Assert(ProxyEngine.ApplyProxyToTarget(app,"http://127.0.0.1:12345",out message),message);
   byte[] normalized=File.ReadAllBytes(app.ConfigPath);
   Assert(!(normalized.Length>=3&&normalized[0]==239&&normalized[1]==187&&normalized[2]==191)&&File.ReadAllText(app.ConfigPath)==identicalSettings,"Identical legacy settings retained BOM rejected by IDE JSON.parse");
   var serializer=new JavaScriptSerializer();var settings=serializer.Deserialize<Dictionary<string,object>>(File.ReadAllText(app.ConfigPath));
   settings["update.mode"]="default";settings["extensions.autoUpdate"]=true;settings["http.proxy"]="http://manual.invalid:80";
   File.WriteAllText(app.ConfigPath,serializer.Serialize(settings));
   Assert(ProxyEngine.RestoreTarget(app,out message),message);
   settings=serializer.Deserialize<Dictionary<string,object>>(File.ReadAllText(app.ConfigPath));
   Assert((string)settings["http.proxy"]=="http://original.invalid:80"&&(string)settings["update.mode"]=="default"&&(bool)settings["extensions.autoUpdate"],"Rollback changed unrelated update preferences or kept manual proxy");
   Assert(ProxyEngine.RestoreTarget(app,out message),message);
   settings=serializer.Deserialize<Dictionary<string,object>>(File.ReadAllText(app.ConfigPath));
   Assert(!settings.ContainsKey("http.proxy")&&settings.ContainsKey("update.mode")&&(bool)settings["extensions.autoUpdate"],"Backup-free restore removed unrelated preferences");
   string original=File.ReadAllText(app.ConfigPath);
   using(var locked=new FileStream(app.ConfigPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
    Assert(!ProxyEngine.ApplyProxyToTarget(app,"http://127.0.0.1:12346",out message)&&File.ReadAllText(app.ConfigPath)==original,"Settings replacement failure fell back to destructive in-place write");
   Assert(Directory.GetFiles(folder,"*.tmp").Length==0,"Settings temp file not cleaned");
   Console.WriteLine("PASS "+checks+" migration, explicit opt-in, transactional config save, locked-file preservation and rollback ownership checks");return 0;
  }catch(Exception error){Console.Error.WriteLine(error);return 1;}
  finally {
   string parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
   if(!Path.GetFullPath(root).StartsWith(parent,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(root).StartsWith("Dagami-recovery-"))throw new IOException("Unsafe cleanup");
   Directory.Delete(root,true);
  }
 }
}
