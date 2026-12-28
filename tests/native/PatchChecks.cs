using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DevProxyApp;
class PatchChecks {
 sealed class FakePathEnv : ICliPathEnvironment {
  public string UserPath { get; set; }
  public string ProcessPath { get; set; }
  public string MachinePath { get; set; }
  public void Notify() { }
 }
 static int checks;
 static object shell;
 static void Assert(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 static string Hash(string path){return AntigravityIntegration.Hash(File.ReadAllBytes(path));}
 static string Reject(Action action){try{action();}catch(InvalidOperationException ex){checks++;return ex.Message;}throw new Exception("Expected patch failure");}
 static void Link(string path,string exe){
  var link=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});
  try{
   link.GetType().InvokeMember("TargetPath",BindingFlags.SetProperty,null,link,new object[]{exe});
   link.GetType().InvokeMember("Arguments",BindingFlags.SetProperty,null,link,new object[]{"--user-argument"});
   link.GetType().InvokeMember("Save",BindingFlags.InvokeMethod,null,link,null);
  }finally{Marshal.FinalReleaseComObject(link);}
 }
 [STAThread]static int Main(){
  string root=Path.Combine(Path.GetTempPath(),"DevProxy-patch-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try{
   Assert(ProxyEngine.ScanAllTargets().Exists(x=>!x.IsCustom&&x.Id=="git"&&x.ConfigPath==null),"Git needs a separate alias without a global config patch");
   shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
   string links=Path.Combine(root,"Links");Directory.CreateDirectory(links);
   string exe=Path.Combine(root,"Antigravity.exe");File.Copy(typeof(MainForm).Assembly.Location,exe);
   var target=new AppTarget{Id="patch-fixture",DisplayName="Fixture",ExePath=exe};
   var store=new NativeShortcuts(Path.Combine(root,"state"));string manager=typeof(MainForm).Assembly.Location;
   Assert(Reject(()=>NativeAppPatcher.Apply(target,manager,new[]{links},store)).Contains("ярлыки"),"Missing shortcut has no useful instruction");
   Assert(!Directory.Exists(Path.Combine(root,"resources")),"Missing links changed client");
   Assert(new ConfigManager().PrepareAntigravityClient == false, "Default mode must be external-only (legacy binary patch off)");
   Assert(NativeCliApps.Current.BinDirectory.EndsWith(@"DagamiAgentProxy\shims", StringComparison.OrdinalIgnoreCase), "CLI shims directory must be DagamiAgentProxy\\shims");
   // Verify FormatPatchStatus output for external and legacy modes.
   var fmtMethod = typeof(AntigravityIntegration).GetMethod("FormatPatchStatus", BindingFlags.Static | BindingFlags.NonPublic);
   Assert(((string)fmtMethod.Invoke(null, new object[] { "Патч: не применён", false, false })).StartsWith("Патч: внешний режим"), "External status formatting mismatch");
   Assert(((string)fmtMethod.Invoke(null, new object[] { "Патч: применён, копия проверена", false, true })).Contains("сейчас включён внешний режим") && ((string)fmtMethod.Invoke(null, new object[] { "Патч: применён, копия проверена", false, true })).Contains("блокируются"), "Leftover legacy patch warning missing");
   Assert(((string)fmtMethod.Invoke(null, new object[] { "Патч: не применён", true, false })).StartsWith("Патч: не применён"), "Legacy status should stay unchanged");
   // Verify legacy cli\bin -> shims migration.
   string cliStateDir = Path.Combine(root, "cli-migrate");
   string shimsDir = Path.Combine(root, "cli-shims");
   string cliOrigDir = Path.Combine(root, "cli-orig"); Directory.CreateDirectory(cliOrigDir);
   string cliOrig = Path.Combine(cliOrigDir, "agy.exe"); File.Copy(typeof(MainForm).Assembly.Location, cliOrig);
   var cliEnv = new FakePathEnv { UserPath = @"C:\ExistingTools", ProcessPath = @"C:\ExistingTools", MachinePath = "" };
   var cliTarget = new AppTarget { Id = "agy-migrate", DisplayName = "Agy", ExePath = cliOrig };
   var oldStore = new NativeCliApps(cliStateDir, cliEnv);
   string oldShim = oldStore.Enable(cliTarget, manager);
   Assert(File.Exists(oldShim) && oldShim.Contains(@"\bin\"), "Legacy CLI shim not created in bin");
   var newStore = new NativeCliApps(cliStateDir, cliEnv, shimsDir);
   string migIssue;
   Assert(newStore.VerifiedCount(cliTarget.Id, out migIssue) == 1 && migIssue == null, "Legacy bin shim failed verification: " + migIssue);
   string newShim = newStore.Enable(cliTarget, manager);
   Assert(File.Exists(newShim) && !File.Exists(oldShim), "Migration did not move shim cleanly to shims dir");
   Assert(cliEnv.UserPath.Contains(shimsDir) && !cliEnv.UserPath.Contains(Path.Combine(cliStateDir, "bin")), "Migration did not update PATH cleanly");
   newStore.Restore(cliTarget.Id);
   Assert(!File.Exists(newShim) && cliEnv.UserPath == @"C:\ExistingTools", "Restore after migration left shim or PATH entry behind");
   // Verify legacy config migration: prepare_antigravity_client=true without patch_policy_version=2 flips to false.
   string cfgDir = Path.Combine(root, "cfg-migrate"); Directory.CreateDirectory(cfgDir);
   var cfg = new ConfigManager();
   typeof(ConfigManager).GetField("configDir", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cfg, cfgDir);
   typeof(ConfigManager).GetField("configFile", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cfg, Path.Combine(cfgDir, "config.json"));
   File.WriteAllText(Path.Combine(cfgDir, "config.json"), "{\"prepare_antigravity_client\": true}");
   cfg.Load();
   Assert(cfg.PrepareAntigravityClient == false, "Legacy config without patch_policy_version=2 did not migrate to external mode");
   File.WriteAllText(Path.Combine(cfgDir, "config.json"), "{\"prepare_antigravity_client\": true, \"patch_policy_version\": 2}");
   cfg.Load();
   Assert(cfg.PrepareAntigravityClient == true, "Explicit patch_policy_version=2 opt-in to legacy mode was not preserved");

   // Verify stale AntigravityLaunchRoute clear helper & FriendlyProbeError (no raw WSACancelBlockingCall).
   var routeType = typeof(MainForm).Assembly.GetType("DevProxyApp.AiRoute");
   var routeCtor = routeType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string), typeof(string), typeof(bool) }, null);
   var fakeRoute = routeCtor.Invoke(new object[] { "Auto", "direct", "dns.dagami.ru", false });
   typeof(ConfigManager).GetMethod("SaveAntigravityLaunchRoute", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cfg, new[] { fakeRoute });
   Assert((bool)typeof(ConfigManager).GetProperty("HasAntigravityLaunchRoute", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cfg, null), "Saved Antigravity route not present");
   bool cleared = (bool)typeof(ConfigManager).GetMethod("ClearAntigravityLaunchRouteInPlace", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cfg, null);
   Assert(cleared && !(bool)typeof(ConfigManager).GetProperty("HasAntigravityLaunchRoute", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cfg, null), "ClearAntigravityLaunchRouteInPlace did not remove saved route");
   Assert(!(bool)typeof(ConfigManager).GetMethod("ClearAntigravityLaunchRouteInPlace", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cfg, null), "Second clear should return false");
   var friendlyMethod = typeof(MainForm).Assembly.GetType("DevProxyApp.AutomaticAiRoute").GetMethod("FriendlyProbeError", BindingFlags.Static | BindingFlags.NonPublic);
   var wsaErr = new IOException("WSACancelBlockingCall", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.Interrupted));
   string friendly = (string)friendlyMethod.Invoke(null, new object[] { wsaErr });
   Assert(!friendly.Contains("WSACancelBlockingCall") && friendly.Contains("тайм-аут"), "Raw WSACancelBlockingCall leaked: " + friendly);
   Assert(((string)friendlyMethod.Invoke(null, new object[] { new ObjectDisposedException("tcp") })).Contains("тайм-аут"), "ObjectDisposedException not mapped to timeout");
   Assert((string)friendlyMethod.Invoke(null, new object[] { new InvalidOperationException("custom boom") }) == "custom boom", "Normal error message altered");
   // Verify PrivateDagamiAccess.Mask hides short path/query tokens & ApplyToConfig resets stale proxy + launchRoute on DoH-only profile.
   Assert(!PrivateDagamiAccess.Mask("https://private.dagami.best/q/short99").Contains("short99"), "PrivateDagamiAccess.Mask leaked short path token");
   Assert(!PrivateDagamiAccess.Mask("https://private.dagami.best/dns-query?token=sec99").Contains("sec99"), "PrivateDagamiAccess.Mask leaked query token");
   Assert(PrivateDagamiAccess.Mask("https://dns.dagami.ru/dns-query") == "https://dns.dagami.ru/dns-query", "PrivateDagamiAccess.Mask altered public /dns-query");
   string paidTok43 = new string('z', 43);
   string paidPrimary = "https://dgmp_15:" + paidTok43 + "@private.dagami.best:443";
   string paidBackup = "https://dgmp_15:" + paidTok43 + "@48.102.164.96:443";
   Assert(PrivateDagamiAccess.IsDirectPaidProxyUrl(paidPrimary) && !PrivateDagamiAccess.IsDirectDohUrl(paidPrimary), "Paid proxy URL misclassified");
   Assert(!PrivateDagamiAccess.Mask(paidPrimary).Contains(paidTok43) && PrivateDagamiAccess.Mask(paidPrimary).Contains("dgmp_15:•••@"), "Paid proxy password leaked in Mask");
   var paidCabinet = PrivateDagamiAccess.ParseCabinetHtml("<div class='device'><code>" + paidPrimary + "</code> <code>" + paidBackup + "</code> <code>https://private.dagami.best/dns/" + paidTok43 + "</code></div>");
   Assert(paidCabinet.ProxyUrl == paidPrimary && paidCabinet.FallbackProxyUrl == paidBackup && paidCabinet.DohUrl == "https://private.dagami.best/dns/" + paidTok43, "ParseCabinetHtml missed paid proxy or fallback");
   var prevInstance = typeof(ConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
   try {
    typeof(ConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, cfg);
    cfg.LastProxy = ManagedAccess.Profile; cfg.UseProxy = true; cfg.CustomProxy = "http://127.0.0.1:19999";
    typeof(ConfigManager).GetMethod("SaveAntigravityLaunchRoute", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cfg, new[] { fakeRoute });
    PrivateDagamiAccess.ApplyToConfig("https://private.dagami.best/dns/fixturetoken12345", "");
    Assert(cfg.UseDagamiDns && !cfg.UseProxy && cfg.LastProxy == "direct", "DoH-only private.dagami.best profile left stale upstream proxy active");
    Assert(!(bool)typeof(ConfigManager).GetProperty("HasAntigravityLaunchRoute", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cfg, null), "PrivateDagamiAccess.ApplyToConfig did not clear stale Antigravity launch route");
    PrivateDagamiAccess.ApplyToConfig("https://private.dagami.best/dns/" + paidTok43, paidPrimary, paidBackup);
    Assert(cfg.UseProxy && !cfg.UseDagamiDns && cfg.LastProxy == paidPrimary && cfg.DnsHost == "https://private.dagami.best/dns/" + paidTok43, "Paid proxy ApplyToConfig did not disable UseDagamiDns or enable UseProxy");
    string savedReserve = (string)typeof(ConfigManager).GetProperty("AutomaticHttpsReserve", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cfg, null);
    bool savedFailover = (bool)typeof(ConfigManager).GetProperty("AutomaticHttpsFailover", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cfg, null);
    Assert(savedReserve == paidBackup && savedFailover, "Paid proxy ApplyToConfig did not persist fallback HTTPS reserve");
   } finally {
    typeof(ConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, prevInstance);
   }

   // Verify external-only default mode first (with links created below).
   string one=Path.Combine(links,"One.lnk"),two=Path.Combine(links,"Two.lnk");Link(one,exe);Link(two,exe);
   string originalOne=Hash(one),originalTwo=Hash(two);
   string backend=Path.Combine(root,"resources","bin","language_server.exe");Directory.CreateDirectory(Path.GetDirectoryName(backend));
   string[] patterns=(string[])typeof(AntigravityIntegration).GetField("Patterns",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
   ConfigManager.Instance.PrepareAntigravityClient = false;
   File.WriteAllBytes(backend,Encoding.ASCII.GetBytes(string.Join("\0fixture\0",patterns)));
   string externalBackendHash=Hash(backend);
   string extSettings=Path.Combine(root,"external-settings.json");
   var extTarget=new AppTarget{Id="patch-fixture",DisplayName="Fixture",ExePath=exe,ConfigPath=extSettings};
   string externalSummary;
   Assert(NativeAppPatcher.Apply(extTarget,manager,new[]{links},store,"http://127.0.0.1:53200",out externalSummary,false).Count==2,"External mode failed to configure shortcuts");
   Assert(externalSummary.Contains("Внешний метод")&&externalSummary.Contains("не изменялись"),"External mode summary unclear: "+externalSummary);
   Assert(Hash(backend)==externalBackendHash&&!File.Exists(backend+".devproxy-region.bak")&&!File.Exists(backend+".devproxy-region.json"),"External mode modified the binary backend!");
   Assert(File.Exists(extSettings)&&File.ReadAllText(extSettings).Contains("127.0.0.1:53200"),"External mode did not write settings.json");
   NativeAppPatcher.RestoreWithLauncher(extTarget,()=>store.Restore(extTarget.Id));
   Assert(Hash(one)==originalOne&&Hash(two)==originalTwo&&store.Count(extTarget.Id)==0,"External mode rollback did not restore shortcuts");
   Assert(Hash(backend)==externalBackendHash,"External mode rollback modified backend");
   Directory.Delete(Path.Combine(root,"resources"),true);

   // Now test explicit opt-in legacy binary patch mode ("Использовать старый метод").
   ConfigManager.Instance.PrepareAntigravityClient = true;
   string unsupportedSummary;
   Assert(NativeAppPatcher.Apply(target,manager,new[]{links},store,null,out unsupportedSummary,false).Count==2,"Unsupported layout blocked proxy shortcuts");
   Assert(unsupportedSummary.Contains("пропущена")&&!unsupportedSummary.Contains("клиент подготовлен"),"Skipped preparation reported as successful binary patch");
   Assert(!Directory.Exists(Path.Combine(root,"resources")),"Unsupported layout created a fake backend");
   store.Restore(target.Id);
   Assert(Hash(one)==originalOne&&Hash(two)==originalTwo&&store.Count(target.Id)==0,"Unsupported-layout shortcut rollback was not exact");
   Directory.CreateDirectory(Path.GetDirectoryName(backend));
   File.WriteAllBytes(backend,Encoding.ASCII.GetBytes("unknown-new-version-with-zero-supported-signatures"));string unknownHash=Hash(backend);
   using(var heldBinaryLock=new FileStream(backend+".devproxy.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
    var unsupported=AntigravityIntegration.PrepareForProxy(exe);
    Assert(!unsupported.Prepared&&unsupported.Message.Contains("пропущена"),"Zero signatures required a writable/unlocked backend");
   }
   Assert(NativeAppPatcher.Apply(target,manager,new[]{links},store,null,out unsupportedSummary,false).Count==2,"Zero signatures blocked ordinary shortcuts");
   Assert(Hash(backend)==unknownHash&&!File.Exists(backend+".devproxy-region.bak")&&!File.Exists(backend+".devproxy-region.json"),"Unsupported backend or recovery data was changed");
   store.Restore(target.Id);
   byte[] known=Encoding.ASCII.GetBytes(string.Join("\0fixture\0",patterns));int count;
   File.WriteAllBytes(backend,AntigravityIntegration.PatchData(known,out count));string foreignPrepared=Hash(backend);
   Assert(NativeAppPatcher.Apply(target,manager,new[]{links},store,null,out unsupportedSummary,false).Count==2,"Pre-modified backend without manifest blocked proxy setup");
   Assert(Hash(backend)==foreignPrepared&&!File.Exists(backend+".devproxy-region.json"),"Foreign preparation was overwritten or assigned a false manifest");
   store.Restore(target.Id);
   File.WriteAllBytes(backend,Encoding.ASCII.GetBytes(string.Join("\0fixture\0",patterns)));string originalBackend=Hash(backend);
   // The second shell link can be read but not replaced. The first link must roll back.
   using(var held=new FileStream(two,FileMode.Open,FileAccess.Read,FileShare.Read)){
    string failure=Reject(()=>NativeAppPatcher.Apply(target,manager,new[]{links},store));
    Assert(failure.Contains("отменены"),"Failed installation has no rollback outcome");
    Assert(Hash(one)==originalOne&&Hash(two)==originalTwo,"Partial shortcut installation was not rolled back");
    Assert(store.Count(target.Id)==0,"Rollback left new active records");
    Assert(Hash(backend)==originalBackend,"New binary preparation not rolled back");
   }
   Assert(NativeAppPatcher.Apply(target,manager,new[]{links},store).Count==2,"One-click patch missed ordinary shortcuts");
   string patchedBackend=Hash(backend),patchedOne=Hash(one),patchedTwo=Hash(two),issue;
   Assert(patchedBackend!=originalBackend,"Antigravity was not prepared");
   Assert(store.VerifiedCount(target.Id,out issue)==2&&issue==null,"Ready shortcuts did not pass verification");
   Assert(NativeAppPatcher.Apply(target,manager,new[]{links},store).Count==2&&Hash(one)==patchedOne&&Hash(two)==patchedTwo&&Hash(backend)==patchedBackend,"Repeated patch is not idempotent");
   string three=Path.Combine(links,"Three.lnk");Link(three,exe);string originalThree=Hash(three);
   using(var held=new FileStream(three,FileMode.Open,FileAccess.Read,FileShare.Read)){
    Reject(()=>NativeAppPatcher.Apply(target,manager,new[]{links},store));
    Assert(Hash(one)==patchedOne&&Hash(two)==patchedTwo&&store.Count(target.Id)==2,"Rollback removed previously configured shortcuts");
    Assert(Hash(backend)==patchedBackend&&Hash(three)==originalThree,"Rollback undid prior client preparation or new original link");
   }
   File.AppendAllText(one,"external-change");string edited=Hash(one);
   Reject(()=>NativeAppPatcher.Apply(target,manager,new[]{links},store));
   Assert(Hash(one)==edited&&Hash(backend)==patchedBackend,"Foreign shortcut modification overwritten");
   // The remaining fixture files are deliberately left inside the temporary tree for cleanup.
   string autoLinks=Path.Combine(root,"AutoLinks");Directory.CreateDirectory(autoLinks);
   string autoConfig=Path.Combine(root,"settings.json");
   var autoTarget=new AppTarget{Id="auto-fixture",DisplayName="AutoFixture",ExePath=exe,ConfigPath=autoConfig};
   string autoSummary;
   var autoPaths=NativeAppPatcher.Apply(autoTarget,manager,new[]{autoLinks},store,"http://127.0.0.1:53200",out autoSummary,true);
   Assert(autoPaths.Count==1,"Auto-create shortcut failed");
   Assert(File.Exists(Path.Combine(autoLinks,"AutoFixture.lnk")),"Auto-created link missing on disk");
   Assert(autoSummary.Contains("ярлыков: 1")&&autoSummary.Contains("settings.json"),"Summary did not report auto-created shortcut and config");
   Assert(File.Exists(autoConfig)&&File.ReadAllText(autoConfig).Contains("127.0.0.1:53200"),"Proxy settings not written to config file");
   Console.WriteLine("PASS "+checks+" patch preparation, real links, idempotency, partial failure rollback, existing-state protection and Git discovery checks");return 0;
  }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
  finally{if(shell!=null)Marshal.FinalReleaseComObject(shell);if(Directory.Exists(root)){
   string resolved=Path.GetFullPath(root),temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
   if(!resolved.StartsWith(temp,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(resolved).StartsWith("DevProxy-patch-",StringComparison.Ordinal))throw new IOException("Unsafe fixture cleanup");
   Directory.Delete(resolved,true);
  }}
 }
}
