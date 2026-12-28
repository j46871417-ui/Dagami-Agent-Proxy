using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using DevProxyApp;
class LocalUiChecks {
 static int checks; const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
 static void Assert(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
 static object Get(MainForm form, string field) { return typeof(MainForm).GetField(field, Private).GetValue(form); }
 static void Call(MainForm form, string name, params object[] args) { typeof(MainForm).GetMethod(name, Private).Invoke(form, args); Application.DoEvents(); }
 static void Bounds(Control parent) { foreach (Control child in parent.Controls) if (child.Visible) { var scroll=parent as ScrollableControl;int height=scroll!=null&&scroll.AutoScroll?Math.Max(parent.ClientSize.Height,parent.DisplayRectangle.Bottom):parent.ClientSize.Height;Assert(child.Left >= 0 && child.Top >= 0 && child.Right <= parent.ClientSize.Width + 2 && child.Bottom <= height + 2, "Clipped control: " + child.GetType().Name+" "+child.Text+" bounds="+child.Bounds+" parent="+parent.GetType().Name+" "+parent.ClientSize+" display="+parent.DisplayRectangle+" scroll="+(scroll==null?"none":scroll.AutoScroll+" min="+scroll.AutoScrollMinSize)); Bounds(child); } }
 static void Picture(MainForm form, string name) { using (var bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)); bitmap.Save(name); } }
 static int Buttons(Control parent,string text){int count=0;foreach(Control child in parent.Controls){if(child is Button&&child.Text==text)count++;count+=Buttons(child,text);}return count;}
 static int VisibleButtons(Control parent){int count=0;foreach(Control child in parent.Controls)if(child.Visible){if(child is Button)count++;count+=VisibleButtons(child);}return count;}
 static void CheckBenchCatalogue(MainForm form) {
    var table=(BenchTable)Get(form,"_benchTable");
    var scrollbar=(VScrollBar)table.Controls[0];
    var catalogue=typeof(DnsProviders).Assembly.GetType("DevProxyApp.DnsCatalogue");
    const BindingFlags methods=BindingFlags.Static|BindingFlags.NonPublic;
    string cache=Path.Combine(Path.GetTempPath(),"dagami-ui-catalogue-"+Guid.NewGuid().ToString("N")+".json");
    catalogue.GetMethod("Initialize",methods).Invoke(null,new object[]{cache});
    var refresh=catalogue.GetMethod("Refresh",methods);
    Action<string> publish=json=>{
     refresh.Invoke(null,new object[]{new Func<byte[]>(()=>Encoding.UTF8.GetBytes(json)),new Func<DnsEndpoint,bool>(ep=>ep.Provider!="catalogue/dns-15")});
     Application.DoEvents();
    };
    try {
     int original=table.DisplayRows.Length;
     var profiles=new List<string>();
     for(int i=0;i<16;i++) profiles.Add("{\"Id\":\"dns-"+i+"\",\"Name\":\"DNS fixture "+i+
         "\",\"Url\":\"tls://dns"+i+".fixture.net:853\",\"Addresses\":[\"1.1.1.1\"]}");
     publish("{\"Version\":1,\"Providers\":["+string.Join(",",profiles)+"]}");
     var rows=table.DisplayRows;
     Assert(rows.Length==original+16&&scrollbar.Visible,"The open benchmark did not show newly published profiles");
     Bounds(form);
     var key=typeof(BenchTable).GetMethod("OnKeyDown",Private);
     key.Invoke(table,new object[]{new KeyEventArgs(Keys.End)});
     Assert(scrollbar.Value==scrollbar.Maximum-scrollbar.LargeChange+1&&rows[rows.Length-1].Selected,
         "End did not reveal the last DNS row");
     int pending=Array.FindIndex(rows,row=>row.Id=="catalogue/dns-15");
     Assert(pending>=0,"A published DNS profile without verified addresses is missing");
     for(int i=rows.Length-1;i>pending;i--)key.Invoke(table,new object[]{new KeyEventArgs(Keys.Up)});
     Assert(rows[pending].Selected&&table.AccessibleDescription.Contains("Нет проверенных адресов"),
         "The published DNS profile should explain why it was skipped");
     var apply=(Control)Get(form,"_benchApplyButton");
     Assert(!apply.Enabled,"A catalogue row without verified addresses can be applied");
     int usable=Array.FindIndex(rows,row=>row.Id=="catalogue/dns-0");
     Call(form,"OnBenchRowClicked",rows[usable]);
     Assert(apply.Enabled&&apply.Text=="Применить выбранный","No one-click action for the selected DNS row");
     Picture(form,"local-bench-catalogue-end.png");
     key.Invoke(table,new object[]{new KeyEventArgs(Keys.Home)});
     Assert(scrollbar.Value==0,"Home did not return to the first DNS row");
     if(SystemInformation.MouseWheelScrollLines!=0) {
      typeof(BenchTable).GetMethod("OnMouseWheel",Private).Invoke(table,new object[]{new MouseEventArgs(MouseButtons.None,0,100,100,-120)});
      Assert(scrollbar.Value>0,"The benchmark table does not scroll with the mouse wheel");
     }
     int first=scrollbar.Value;
     typeof(BenchTable).GetMethod("OnMouseClick",Private).Invoke(table,new object[]{new MouseEventArgs(MouseButtons.Left,1,100,scrollbar.Top+1,0)});
     Assert(rows[first].Selected,"Clicking a DNS row after scrolling selected a different row");
     publish("{\"Version\":1,\"Providers\":[]}");
     Assert(table.DisplayRows.Length==original&&scrollbar.Value<=Math.Max(0,scrollbar.Maximum-scrollbar.LargeChange+1),
         "Deleted providers left stale DNS rows or a stale scroll position");
    } finally {
     if(File.Exists(cache))File.Delete(cache);
    }
 }
 static void DismissThemeMenu(MainForm form, ContextMenuStrip menu) {
    Assert(menu.Visible,"Theme menu did not open");
    var outside=Message.Create(form.Handle,0x0201,new IntPtr(1),new IntPtr((80<<16)|600));
    Application.FilterMessage(ref outside);
    Application.DoEvents();
    Assert(!menu.Visible&&!menu.IsDisposed,"An outside click must dismiss the reusable theme menu");
 }
 [STAThread] static int Main(string[] args) {
  try {
   Application.EnableVisualStyles();
   Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
   Assert(typeof(MainForm).Assembly.GetType("DevProxyApp.LicenseManager")==null,"Application licensing must not return");
   Console.WriteLine("UI fixture: constructing preview");Console.Out.Flush();
   ContextMenuStrip themeMenu;
   using (var form = new MainForm(null, false, true)) {
    Console.WriteLine("UI fixture: rendering pages");Console.Out.Flush();
    Assert(((ListView)Get(form,"_targetList")).Items.Count==0,"App discovery delayed construction of the first window");
    Assert(typeof(MainForm).GetMethod("AntigravitySession",Private).Invoke(form,null)==null,"Login lookup crashes on missing application paths without a session");
    form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-30000, -30000); form.Opacity = 1; form.Show(); Application.DoEvents();
    if(Array.IndexOf(args,"--route-readiness")>=0) {
     var durationPicker=(ComboBox)form.Controls.Find("AutomaticAiSearchDuration",true)[0];
     Assert(durationPicker.Items.Count==3&&(string)durationPicker.Items[2]=="Без ограничений","Unlimited search is missing from the dashboard");
     durationPicker.SelectedIndex=2;
     var readiness=(Label)form.Controls.Find("RouteReadinessStatus",true)[0];
     var readinessLaunch=(Button)form.Controls.Find("LaunchVerifiedRouteTarget",true)[0];
     Assert(readiness.Visible&&!readinessLaunch.Visible,"Idle dashboard exposed a launch without a verified route");
     ((ComboBox)form.Controls.Find("AutomaticAiService",true)[0]).SelectedItem="Antigravity";
     Call(form,"RouteReadiness","Antigravity","подбор · проверено 2 из 5",false,false);
     Assert(readiness.Text.Contains("2 из 5")&&!readinessLaunch.Visible,"Route progress did not suppress the launch action");
     Call(form,"RouteReady","Antigravity",null);
     Assert(readiness.Text.Contains("маршрут проверен")&&readinessLaunch.Visible&&readinessLaunch.Text=="Запустить через Dagami",
      "A saved Antigravity route did not offer a managed launch");
     var scope=(CheckBox)form.Controls.Find("AutomaticAiSystemProxy",true)[0];
     var recovery=(CheckBox)form.Controls.Find("AutomaticRouteRecovery",true)[0];
     Assert(!scope.Checked&&scope.Visible&&scope.Text=="Для всей Windows","System recovery is missing or active by default");
     scope.Checked=true;
     Assert(readiness.Text.Contains("в Windows")&&!readinessLaunch.Visible,"Windows scope advertised a managed launch");
     var service=(ComboBox)form.Controls.Find("AutomaticAiService",true)[0];
     foreach(string name in service.Items) {
      service.SelectedItem=name;
      Call(form,"SystemRouteReady",name);
      Assert(readiness.Text.StartsWith(name+" · прокси Windows проверен")&&!readinessLaunch.Visible,
       "Windows readiness is missing for "+name);
     }
     service.SelectedItem="Antigravity";
     scope.Checked=false;
     form.Size=form.MinimumSize;
     Application.DoEvents();
     Assert(scope.Parent.ClientRectangle.Contains(scope.Bounds)&&scope.Left>=recovery.Right&&
            scope.Width>=scope.PreferredSize.Width&&scope.Height>=scope.PreferredSize.Height,
      "Windows scope is clipped at minimum window size: "+scope.Bounds+" in "+scope.Parent.ClientRectangle+
      ", recovery "+recovery.Bounds+", preferred "+scope.PreferredSize);
     foreach(bool restart in new[]{false,true}) {
      Call(form,"RouteReadiness","Antigravity","маршрут проверен",true,restart);
      var buttonArea=readinessLaunch.Parent.ClientRectangle;
      int textWidth=TextRenderer.MeasureText(readinessLaunch.Text,readinessLaunch.Font).Width;
      Assert(buttonArea.Contains(readinessLaunch.Bounds)&&readinessLaunch.Height>=readinessLaunch.MinimumSize.Height,
       "Route action is clipped at minimum window size: "+readinessLaunch.Bounds+" in "+buttonArea);
      Assert(readinessLaunch.Width>=textWidth+24,"Route action text is clipped");
      Assert(readiness.Right<=readinessLaunch.Left,"Route status overlaps the action");
     }
     Picture(form,"route-readiness-minimum.png");
     var uses=typeof(AntigravityIntegration).GetMethod("UsesLaunchRoute",BindingFlags.Static|BindingFlags.NonPublic);
     Assert((bool)uses.Invoke(null,new object[]{"agy.exe"})&&
      !(bool)uses.Invoke(null,new object[]{"language_server.exe"}),"Saved route eligibility did not cover the Antigravity CLI");
     Console.WriteLine("PASS "+checks+" route readiness UI checks");
     return 0;
    }
    var menu = (ContextMenuStrip)Get(form, "_appActions");
    var list = (ListView)Get(form, "_targetList");
    Assert(list.ContextMenuStrip==menu&&menu.Items.Count==3&&menu.Items[0].Text=="Остановить"&&
     menu.Items[1].Text=="Сбросить маршрут Antigravity"&&!menu.Items[1].Available&&menu.Items[2].Text=="Удалить из списка",
     "Row menu contains duplicated patch actions or lost a unique action");
    var actionRow=form.Controls.Find("AppActionRow",true)[0];
    var repair=(Button)Get(form,"_checkAppAction");
    var patch=(Button)Get(form,"_patchAppAction");
    var launch=(Button)Get(form,"_primaryAppAction");
    var launchCancelField=typeof(MainForm).GetField("_launchProbeCancellation",Private);
    var launchBusyField=typeof(MainForm).GetField("_nativeBusy",Private);
    using(var launchCancel=new System.Threading.CancellationTokenSource()){
     launchCancelField.SetValue(form,launchCancel);
     launchBusyField.SetValue(form,true);
     launch.Enabled=true;
     try {
      launch.PerformClick();
      Assert(launchCancel.IsCancellationRequested&&!launch.Enabled,"Launch probe cannot be cancelled while the UI is busy");
     } finally {
      launchCancelField.SetValue(form,null);
      launchBusyField.SetValue(form,false);
      Call(form,"UpdateAppActionState");
     }
    }
    var unpatch=(Button)Get(form,"_unpatchAppAction");
    Assert(actionRow.Controls.Count==4&&actionRow.Controls[0]==launch&&patch.Text=="Настроить запуск"&&launch.Text=="Запустить через Dagami"&&unpatch.Text=="Вернуть запуск"&&repair.Text=="Проверить и восстановить","Application actions are not flat");
    Call(form,"RenderNativeTargets",new List<AppTarget>(),new HashSet<string>(),new Dictionary<string,Bitmap>());
    Assert(VisibleButtons(actionRow)==3&&!patch.Enabled&&!launch.Enabled&&!unpatch.Enabled,"Empty selection exposes invalid actions");
    string installedPath=typeof(MainForm).Assembly.Location;
    var fixtures=new List<AppTarget>{
     new AppTarget{Id="icon-fixture",DisplayName="Dagami · тестовый EXE",ExePath=installedPath},
     new AppTarget{Id="missing-icon-fixture",DisplayName="Приложение без файла",ExePath=Path.Combine(Path.GetTempPath(),"missing-"+Guid.NewGuid()+".exe")}
    };
    for(int i=0;i<8;i++)fixtures.Add(new AppTarget{Id="scroll-fixture-"+i,DisplayName="Строка прокрутки "+(i+1)});
    var iconLoader=typeof(MainForm).GetMethod("LoadNativeAppIcons",BindingFlags.Static|BindingFlags.NonPublic);
    var icons=(Dictionary<string,Bitmap>)iconLoader.Invoke(null,new object[]{fixtures});
    Assert(icons.Count==1&&icons.ContainsKey(installedPath),"Installed executable did not supply a cached icon");
    Call(form,"RenderNativeTargets",fixtures,new HashSet<string>(),icons);
    Assert(VisibleButtons(actionRow)==3&&patch.Enabled&&launch.Enabled&&!unpatch.Enabled,"Fresh application offers invalid recovery actions");
    typeof(MainForm).GetField("_shortcutRecords", Private).SetValue(form, 1);
    Call(form,"UpdateAppActionState");
    Assert(VisibleButtons(actionRow)==3&&unpatch.Enabled,"Patched application has no single undo action");
    typeof(MainForm).GetField("_shortcutRecords", Private).SetValue(form, 0);
    list.Items[1].Selected=true;Application.DoEvents();
    Assert(repair.Visible&&repair.Enabled&&!patch.Enabled&&!launch.Enabled,"Missing application cannot be recovered");
    list.Items[0].Selected=true;Application.DoEvents();
    typeof(MainForm).GetField("_shortcutIssue", Private).SetValue(form, "Ярлык удалён");
    if(list.SelectedItems.Count>0&&((AppTarget)list.SelectedItems[0].Tag).IsInstalled){var cfg=ConfigManager.Instance;string oldProxy=cfg.LastProxy;bool oldFlag=cfg.UseProxy;try{cfg.LastProxy="http://127.0.0.1:1234";cfg.UseProxy=true;Call(form,"UpdateAppActionState");Assert(((Button)Get(form,"_primaryAppAction")).Text=="Запустить через Dagami","Direct launch incorrectly requires shortcut setup");}finally{cfg.LastProxy=oldProxy;cfg.UseProxy=oldFlag;}}
    Assert(repair.Visible&&repair.Enabled&&unpatch.Enabled&&VisibleButtons(actionRow)==4,"Damaged launch lacks a recovery action");
    Assert(form.Controls.Find("ShortcutStateLabel",true).Length==1,"Shortcut state missing");
    if(list.SelectedItems.Count>0&&AntigravityIntegration.Supports(((AppTarget)list.SelectedItems[0].Tag).ExePath))Assert(form.Controls.Find("ClientPatchStatusLabel",true)[0].Text.Contains("Патч:"),"Binary patch status absent from selected application");
    Assert(typeof(MainForm).GetField("_shortcutToggle",Private)==null,"Duplicate partial-patch checkbox remains");
    Bounds(form); Picture(form, "local-apps.png");
    Assert(form.Controls.Find("BugReportNavigationButton",true).Length==1,"Global report button missing");
    Assert(form.Controls.Find("SaveJournalButton",true).Length==1,"Journal export button missing");
    var previousLogger=Logger.OnLog;
    try {
     Call(form,"InitLogging");
     Logger.OnLog(new DateTime(2026,11,21,18,40,12),"first journal event");
     Logger.OnLog(new DateTime(2026,11,21,18,42,34),"second journal event");
     var journal=(TextBox)Get(form,"_nativeLog");
     Assert(journal.TextLength==0,"Hidden journal was drawn before opening");
     Call(form,"ShowFluentPage",3);
     Assert(journal.Lines.Length>=2&&journal.Lines[0]=="18:40:12 first journal event"&&
      journal.Lines[1]=="18:42:34 second journal event","Journal replaced event times with the time the page opened");
     Call(form,"ShowFluentPage",0);
    } finally { Logger.OnLog=previousLogger; }
    Assert(form.Controls.Find("BlockUpdatesCheckBox",true).Length==1,"Antigravity update blocker checkbox missing");
    Assert(form.Controls.Find("MainStartWithWindowsCheckBox",true).Length==0,"Autostart still duplicated on main screen");
    Assert(form.Controls.Find("MainUseProxyCheckBox",true).Length==0,"Proxy switch still duplicated on main screen");
    Assert(form.Controls.Find("MainUseDnsCheckBox",true).Length==0,"DNS switch still duplicated on main screen");
    Assert(form.Controls.Find("ManualDnsButton",true).Length==1,"Manual DNS is not on its own page");
    Assert(form.Controls.Find("ResetDnsNrptButton",true).Length==1,"Reset is not on the DNS page");
    Assert(form.Controls.Find("UseProxyCheckBox",true).Length==1,"Settings UseProxy checkbox missing");
    Assert(Get(form,"_dnsObfuscation")!=null,"Pre-DNS obfuscation checkbox missing");
    Assert(VpnDiagnostics.IsFakeIpAddress(System.Net.IPAddress.Parse("198.18.0.25"))&&!VpnDiagnostics.IsFakeIpAddress(System.Net.IPAddress.Parse("8.8.8.8")),"Fake-IP detection failed");
    Assert(VpnDiagnostics.IsVirtualVpnAdapter("Nekoray Tun","WireGuard Tunnel",System.Net.NetworkInformation.NetworkInterfaceType.Ethernet),"Virtual VPN TUN detection failed");
    Assert(Buttons(form,"Сообщить о сбое")==1&&Buttons(form,"Баг-репорт")==0,"Duplicate report action remains");
    Assert(Buttons(form,"Действия")==0&&Buttons(form,"Проверить и восстановить")==1,"Duplicate application action remains");
    var appRoute=(LinkLabel)form.Controls.Find("AppRouteStatus",true)[0];
    var appModel=(LinkLabel)form.Controls.Find("AppModelStatus",true)[0];
    Assert(form.Controls.Find("AppProcessStatus",true).Length==1,"Application process status missing");
    var routeCheck=typeof(MainForm).GetNestedType("AppRouteCheck",BindingFlags.NonPublic);
    var probe=Activator.CreateInstance(routeCheck,true);
    var checkedTarget=new AppTarget{Id="codex-gui",ExePath=installedPath};
    var bridgeField=typeof(MainForm).GetField("_rescueBridge",Private);
    var checkField=typeof(MainForm).GetField("_appRouteCheck",Private);
    using(var testedBridge=new LocalProxyBridge())
    using(var replacementBridge=new LocalProxyBridge()) {
     typeof(LocalProxyBridge).GetProperty("BoundPort").SetValue(testedBridge,53200,null);
     typeof(LocalProxyBridge).GetProperty("BoundPort").SetValue(replacementBridge,53200,null);
     routeCheck.GetField("Target").SetValue(probe,checkedTarget);
     routeCheck.GetField("Bridge").SetValue(probe,testedBridge);
     routeCheck.GetField("Result").SetValue(probe,new ProxyProbeResult{Available=true,Message="Fixture HTTP response"});
     bridgeField.SetValue(form,testedBridge);checkField.SetValue(form,probe);
     Call(form,"UpdateAppRunStatus",checkedTarget,null);
     Assert(appRoute.Text.Contains("адрес ответил")&&appModel.Text.Contains("не проверен"),"A network response was reported as model success");
     bridgeField.SetValue(form,replacementBridge);
     Call(form,"UpdateAppRunStatus",checkedTarget,null);
     Assert(appRoute.Text=="Маршрут: проверить","A restarted bridge retained a stale probe result");
     bridgeField.SetValue(form,null);checkField.SetValue(form,null);
    }
    Call(form,"UpdateAppActionState");
    var pages=(Panel[])Get(form,"_pageControls");
    Assert(pages.Length==6,"Flat pages are missing");
    var auto=pages[0].Controls.Find("AutomaticAiRouteButton",true);
    Assert(auto.Length==1&&auto[0].Visible&&auto[0].Text=="Подключить все ИИ‑сервисы"&&
     (bool)auto[0].GetType().GetProperty("Primary").GetValue(auto[0],null),"Home automatic setup is missing or is not primary");
    Assert(pages[1].Controls.Find("AutomaticAiRouteButton",true).Length==0,"Automatic setup is duplicated in Connection");
    var autoService=(ComboBox)pages[0].Controls.Find("AutomaticAiService",true)[0];
    var autoPublic=(CheckBox)pages[0].Controls.Find("AutomaticAiAllowPublic",true)[0];
    var pin=(CheckBox)pages[0].Controls.Find("PinAutomaticAiRoute",true)[0];
    Assert(pin.Visible&&!pin.Checked,"Route pin is missing or enabled by default");
    pin.Checked=true;
    var pinned=typeof(MainForm).GetProperty("AiRoutePinned",Private);
    Assert((bool)pinned.GetValue(form,null),"Pin state did not reach the routing guard");
    pin.Checked=false;
    Assert(!(bool)pinned.GetValue(form,null),"Unpin did not clear the routing guard");
    var duration=(ComboBox)pages[0].Controls.Find("AutomaticAiSearchDuration",true)[0];
    Assert(duration.Visible&&duration.SelectedIndex==0&&duration.Items.Count==3&&
     (string)duration.Items[0]=="60 с"&&(string)duration.Items[1]=="120 с"&&
     (string)duration.Items[2]=="Без ограничений","The search budget chooser is missing an option or has the wrong default");
    Assert(autoService.Visible&&autoService.Items.Count==7&&(string)autoService.SelectedItem=="Все сервисы"&&autoService.Items.Contains("ChatGPT")&&autoPublic.Visible&&!autoPublic.Checked,"Automatic setup options are missing or public fallback is enabled by default");
    var cancelField=typeof(MainForm).GetField("_autoAiSearchCancellation",Private);
    var busyField=typeof(MainForm).GetField("_nativeBusy",Private);
    using(var cancellation=new System.Threading.CancellationTokenSource()){
     cancelField.SetValue(form,cancellation);
     busyField.SetValue(form,true);
     auto[0].Text="Отменить подбор";
     try {
      ((Button)auto[0]).PerformClick();
      Assert(cancellation.IsCancellationRequested&&!auto[0].Enabled&&
       ((LinkLabel)pages[0].Controls.Find("AutomaticAiStatus",true)[0]).Text.Contains("Отменяем"),
       "Busy UI discarded the click on the active cancellation button");
     } finally {
      cancelField.SetValue(form,null);
      busyField.SetValue(form,false);
      auto[0].Enabled=true;Call(form,"UpdateAutomaticAiScope");
     }
    }
    var coverageType=typeof(MainForm).Assembly.GetType("DevProxyApp.AiServiceCoverage");
    var partial=Activator.CreateInstance(coverageType,Private,null,new object[]{new[]{null,"сбой",null,"сбой","сбой","сбой"}},null);
    Call(form,"ShowAllAiCoverage",partial,"fixture");
    Call(form,"UpdateAutomaticAiScope");
    Assert(auto[0].Text=="Повторить для оставшихся"&&
     pages[0].Controls.Find("RouteReadinessStatus",true)[0].Text.Contains("Gemini ✓ · Antigravity — · Codex ✓")&&
     ((TextBox)Get(form,"_connectionFeedback")).Text.Contains("Antigravity · сбой"),"Shared-route result lost per-service coverage");
    autoService.SelectedItem="Gemini";
    Assert(auto[0].Text=="Подобрать подключение","Single-service actions cannot be selected");
    autoService.SelectedItem="Все сервисы";
    var logo=(PictureBox)pages[0].Controls.Find("DagamiHomeMark",true)[0];
    Assert(logo.Visible&&logo.Width>=56&&logo.Image!=null,"The Dagami D mark is missing from the home preview");
    var homePaidKey=pages[0].Controls.Find("HomePaidKeyButton",true);
    Assert(homePaidKey.Length==1&&homePaidKey[0].Visible&&(homePaidKey[0].Text=="Подключить по ключу"||homePaidKey[0].Text=="Сменить платный ключ"),"Home paid key button is missing, hidden, or has unexpected text: "+(homePaidKey.Length>0?homePaidKey[0].Text:"<none>"));
    Call(form,"AutomaticAiFeedback","Gemini · Подключение активно · Подробности","Настройки сохранены.");
    var autoStatus=(LinkLabel)pages[0].Controls.Find("AutomaticAiStatus",true)[0];
    Assert(autoStatus.Visible&&autoStatus.LinkArea.Length>0&&((TextBox)Get(form,"_connectionFeedback")).Text=="Настройки сохранены.",
     "Automatic setup outcome is hidden on the home screen");
    Call(form,"AutomaticAiFeedback","Подберёт и включит подключение для выбранного сервиса",null);
    Assert(Get(form,"_sessionRefreshTimer")==null,"Static preview starts background polling");
    Assert(form.Controls.Find("AppearanceMenuLink",true).Length==1,"Appearance menu missing");
    Assert(form.Controls.Find("ManagedPairLink",true).Length==1,"Managed pairing entry missing");
    var appearance=(LinkLabel)Get(form,"_themeLink");
    themeMenu=appearance.ContextMenuStrip;
    themeMenu.Show(appearance,0,appearance.Height);
    DismissThemeMenu(form,themeMenu);
    Color light=form.BackColor;
    themeMenu.Show(appearance,0,appearance.Height);
    themeMenu.Items[2].PerformClick();
    Application.DoEvents();
    Assert(form.BackColor.GetBrightness()<0.2f&&form.ForeColor.GetBrightness()>0.8f,"Dark theme colors missing");
    themeMenu.Show(appearance,0,appearance.Height);
    Assert(((ToolStripMenuItem)themeMenu.Items[2]).Checked,"Theme menu lost the active theme");
    DismissThemeMenu(form,themeMenu);
    Bounds(form);Picture(form,"dark-apps.png");
    ((Button)Get(form,"_connectionAction")).PerformClick();Application.DoEvents();
    Assert(pages[1].Visible,"Hero settings button did not open Connection");
    Bounds(form);Picture(form,"dark-connection.png");
    var managedKey=pages[1].Controls.Find("ManagedPairLink",true)[0];
    var checkKey=pages[1].Controls.Find("CheckManagedPairLink",true)[0];
    ((RadioButton)Get(form,"_ownProxyMode")).Checked=true;Application.DoEvents();
    Assert(!managedKey.Visible&&!checkKey.Visible,"Direct or custom route advertised the key as a required step");
    ((RadioButton)Get(form,"_paidProxyMode")).Checked=true;Application.DoEvents();
    Assert(managedKey.Visible&&checkKey.Visible&&
     !pages[1].Controls.Find("CustomProxyAddress",true)[0].Visible,"Managed route does not show its dedicated actions");
    ((RadioButton)Get(form,"_publicProxyMode")).Checked=true;Application.DoEvents();
    Assert(!managedKey.Visible&&((CheckBox)Get(form,"_requireGemini")).Visible,"Public route does not expose its own settings");
    ((RadioButton)Get(form,"_ownProxyMode")).Checked=true;Application.DoEvents();
    Assert(pages[1].Controls.Find("ProbeServicePicker",true).Length==0,"Selecting a diagnostic service still looks like a connection setting");
    Call(form,"ShowFluentPage",2);
    var dnsPicker=(ComboBox)pages[2].Controls.Find("DnsProviderChoice",true)[0];
    var dnsSource=(TextBox)pages[2].Controls.Find("DnsSourceField",true)[0];
    var dnsReport=(TextBox)pages[2].Controls.Find("DnsProbeReport",true)[0];
    string savedDns=ConfigManager.Instance.DnsHost;
    dnsPicker.SelectedIndex=1;
    Assert(dnsSource.ReadOnly&&dnsSource.Text=="https://api.magicinfo.art/rpc","MagicDNS field does not show the official DoH URL");
    Assert(dnsReport.ReadOnly&&dnsReport.Multiline&&dnsReport.TabStop&&dnsReport.ScrollBars==ScrollBars.Vertical,"DNS test results cannot be copied or scrolled");
    Assert(pages[2].Controls.Find("ApplyAppDnsButton",true)[0].Visible&&pages[2].Controls.Find("CheckDnsButton",true)[0].Visible,"DNS apply or test action is missing");
    Assert(ConfigManager.Instance.DnsHost==savedDns,"Changing the DNS draft wrote to the app profile");
    Bounds(form);Picture(form,"dark-dns.png");
    Call(form,"ShowFluentPage",4);
    Assert(pages[4].Controls.Find("ProbeServicePicker",true)[0].Visible,"Route diagnostics are missing from their own page");
    Call(form,"ShowFluentPage",2);
    Assert(dnsPicker.SelectedIndex==1&&dnsSource.Text=="https://api.magicinfo.art/rpc","Leaving the DNS page discarded the draft");
    Call(form,"ShowFluentPage",1);
    Call(form,"ApplyThemeChoice","light");
    Assert(form.BackColor.ToArgb()==light.ToArgb(),"Switching back did not restore the light theme");
    for(int index=0;index<6;index++){Call(form,"ShowFluentPage",index);Bounds(form);Picture(form,"local-page-"+index+".png");}
    Call(form,"ShowFluentPage",1);
    var advanced=(Button)form.Controls.Find("AdvancedConnectionButton",true)[0];
    var wholeNetwork=(CheckBox)Get(form,"_wholeNetworkDns");
    Assert(!wholeNetwork.Visible,"Advanced connection settings must start collapsed");
    advanced.PerformClick();Application.DoEvents();
    Assert(wholeNetwork.Visible,"Advanced connection settings did not open");
    wholeNetwork.Checked=true;Application.DoEvents();Bounds(form);wholeNetwork.Checked=false;
    advanced.PerformClick();Application.DoEvents();
    form.Size = form.MinimumSize; Application.DoEvents();
    Call(form,"ShowFluentPage",0);
    if(list.SelectedItems.Count>0 && ((AppTarget)list.SelectedItems[0].Tag).IsInstalled) {
     var shortcutIssue=typeof(MainForm).GetField("_shortcutIssue",Private);
     var clientStatus=typeof(MainForm).GetField("_clientStatusText",Private);
     var explanation=(Label)Get(form,"_shortcutExplanation");
     string originalStatus=(string)clientStatus.GetValue(form);
     string originalIssue=(string)shortcutIssue.GetValue(form);
     shortcutIssue.SetValue(form,"Ярлык удалён или перемещён.");
     Call(form,"UpdateAppActionState");
     Assert(explanation.Text.Contains("Ярлык удалён")&&explanation.Text.Contains("Проверить и восстановить")&&repair.Visible,"Shortcut status lacks recovery steps");
     shortcutIssue.SetValue(form,null);
     clientStatus.SetValue(form,"Патч: требуется повторная подготовка CLI / IDE");
     Call(form,"UpdateAppActionState");
     Assert(explanation.Text.Contains("Проверить и восстановить")&&explanation.Text.Contains("Настроить запуск")&&repair.Visible,"Antigravity status lacks recovery steps");
     Assert(explanation.Height>=TextRenderer.MeasureText(explanation.Text,explanation.Font,new Size(explanation.Width,0),TextFormatFlags.WordBreak).Height,
      "Antigravity recovery steps clipped at minimum window size");
     Picture(form,"local-antigravity-recovery-min.png");
     shortcutIssue.SetValue(form,originalIssue);
     clientStatus.SetValue(form,originalStatus);
     Call(form,"UpdateAppActionState");
    }
    Call(form,"ShowFluentPage",1);
    var feedback=(TextBox)Get(form,"_connectionFeedback");
    Assert(feedback.ReadOnly&&feedback.Multiline&&feedback.TabStop&&feedback.ScrollBars==ScrollBars.Vertical,"Connection feedback cannot be selected and scrolled");
    string originalFeedback=feedback.Text;
    feedback.Text="Ключ сохранён. Когда шлюз станет доступен, вернитесь на этот экран и нажмите «Подключить по ключу».\r\nПроверить состояние соединения можно на вкладке «Диагностика».";
    Application.DoEvents();
    int feedbackHeight=TextRenderer.MeasureText(feedback.Text,feedback.Font,new Size(feedback.ClientSize.Width,0),TextFormatFlags.WordBreak).Height;
    Assert(feedback.ClientSize.Height>=feedbackHeight,"Connection feedback clipped at minimum window size");
    Bounds(form);
    feedback.Text=originalFeedback;Application.DoEvents();
    var custom=(TextBox)form.Controls.Find("CustomProxyAddress",true)[0];
    var reveal=(CheckBox)form.Controls.Find("ShowCustomProxy",true)[0];
    Assert(custom.Visible&&!ManagedAccess.IsProfile(custom.Text),"Custom proxy input is unavailable or displays the managed profile");
    Assert(form.Controls.Find("UseCustomProxyButton",true)[0].Visible,"Custom route action is buried");
    custom.Text="https://fixture-user:fixture-password@127.0.0.1:7897";
    Assert(custom.UseSystemPasswordChar,"Pasting proxy credentials exposed them");
    reveal.Checked=true;
    Assert(!custom.UseSystemPasswordChar,"Cannot show proxy credentials explicitly");
    reveal.Checked=false;
    for(int attempt=0;attempt<3;attempt++) {
     Call(form,"ShowFluentPage",4);Call(form,"ShowFluentPage",1);
     Assert(custom.Visible&&custom.Text.Contains("fixture-user")&&custom.UseSystemPasswordChar,"Custom proxy draft or masking was lost during navigation");
     Bounds(form);
    }
    custom.Clear();
    for(int index=0;index<6;index++){Call(form,"ShowFluentPage",index);Bounds(form);Picture(form,"local-page-"+index+"-min.png");}
    CheckBenchCatalogue(form);

   }
   Assert(themeMenu.IsDisposed,"Theme menu must be disposed when the form is disposed");
   var buildAppCheck=typeof(MainForm).GetMethod("BuildAppCheckDialog",BindingFlags.Static|BindingFlags.NonPublic);
   using(var dialog=(Form)buildAppCheck.Invoke(null,new object[]{"Codex Desktop",
    "Ярлыки · Ярлык удалён или перемещён.\r\nЛокальный мост запущен.", "Исправить ярлык"})) {
    dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new Point(-30000,-30000);
    dialog.Show();dialog.Size=dialog.MinimumSize;Application.DoEvents();Bounds(dialog);
    var details=(TextBox)dialog.Controls.Find("AppCheckDetails",true)[0];
    Assert(details.ReadOnly&&details.Text.Contains("Ярлык удалён"),"Application check report cannot be read");
    Assert(Buttons(dialog,"Исправить ярлык")==1&&dialog.CancelButton!=null,"Application check actions are missing");
    using(var bitmap=new Bitmap(dialog.Width,dialog.Height)){dialog.DrawToBitmap(bitmap,new Rectangle(Point.Empty,dialog.Size));bitmap.Save("local-app-check-min.png");}
   }
   string reportLog=Path.Combine(Environment.CurrentDirectory,"report-fixture.log");File.WriteAllText(reportLog,"[TEST] Interactive console regression fixture\nAuthorization: Bearer fixture-secret\n[TEST] HTTP bridge ready on loopback\n");
   using(var report=new BugReportDialog(reportLog)){
    report.StartPosition=FormStartPosition.Manual;report.Location=new Point(-30000,-30000);report.Show();Application.DoEvents();
    using(var bitmap=new Bitmap(report.Width,report.Height)){report.DrawToBitmap(bitmap,new Rectangle(Point.Empty,report.Size));bitmap.Save("local-report.png");}
    report.Size=report.MinimumSize;Application.DoEvents();
    using(var bitmap=new Bitmap(report.Width,report.Height)){report.DrawToBitmap(bitmap,new Rectangle(Point.Empty,report.Size));bitmap.Save("local-report-min.png");}
   }
   Console.WriteLine("PASS " + checks + " flat application actions, conditional recovery, connection navigation and default/minimum UI bounds"); return 0;
  } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
 }
}
