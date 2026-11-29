using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace DevProxyApp {
 public partial class MainForm {
  Label _dnsOverview,_dnsCheckStatus,_dnsScopeStatus;
  TextBox _dnsReport,_dnsCustomSource;
  Label _connectionRouteStatus;
  TextBox _connectionFeedback;
  Func<int,int> _measureConnectionCard;
  FluentButton _managedRouteAction, _windowsProxyAction;
  FluentButton _autoAiRouteButton;
  CancellationTokenSource _autoAiSearchCancellation;
  ComboBox _autoAiService;
  CheckBox _autoAiPublic;
  LinkLabel _autoAiStatus;
  string _autoAiDetails;
  int _publicRouteNumber;
  string _numberedPublicRoute;
  FluentButton _encryptedDnsAction;
  DateTime _nextDnsUiRead;
  bool _encryptedDnsActive,_encryptedDnsRunning,_changingDnsPreference,_probingDnsAddresses,_dnsDraftDirty;
  CheckBox _wholeNetworkDns;
  CheckBox _dnsObfuscation;
  ComboBox _dpiModeBox,_dnsQuickPresetBox,_probeService;
  CheckBox _dnsDraftEnabled;
  FluentButton _checkDnsButton;
  CheckedListBox _dnsNetworkAdapters;
  string _windowsDnsStatus;

  static readonly string[][] BuiltInDnsPresets=new string[][]{
   new[]{"Dagami (резерв MagicDNS)","dns.dagami.ru"},
   new[]{"MagicDNS",DnsProviders.MagicDnsHost},
   new[]{"Comss.one","dns.comss.one"},
   new[]{"GeoHide","dns.geohide.ru"},
   new[]{"Malw.link","dns.malw.link"},
   new[]{"Xbox DNS","dns.xbox-dns.ru"},
   new[]{"Свой DNS",""}
  };

  static int DnsPresetIndex(string host){
   string clean=(host??"").Trim().TrimEnd('.').ToLowerInvariant();
   if(clean=="dns.dagami.ru"||clean=="doh.dagami.ru"||clean=="dagami.ru"||clean=="dagami"||clean=="auto")return 0;
   if(string.IsNullOrEmpty(clean)||clean==DnsProviders.MagicDnsHost||clean=="dns.magicdns.ru"||clean=="magicdns.ru"||clean=="magicdns")return 1;
   if(clean=="dns.comss.one"||clean=="router.comss.one"||clean=="comss.one")return 2;
   if(clean=="dns.geohide.ru"||clean=="geohide.ru")return 3;
   if(clean=="dns.malw.link"||clean=="malw.link")return 4;
   if(clean=="dns.xbox-dns.ru"||clean=="xbox-dns.ru")return 5;
   return 6;
  }

  static int DpiModeIndex(string mode) {
   switch(DpiDesyncStream.ParseMode(mode)) {
    case DpiDesyncMode.TlsRecordSplit: return 1;
    case DpiDesyncMode.TcpMultiSplit: return 2;
    case DpiDesyncMode.ExternalEngine: return 3;
    case DpiDesyncMode.Off: return 4;
    default: return 0;
   }
  }
  static string DpiModeValue(int index) {
   switch(index) {
    case 1: return "TlsRecordSplit";
    case 2: return "TcpMultiSplit";
    case 3: return "ExternalEngine";
    case 4: return "Off";
    default: return "AutoSplit";
   }
  }

  static void PreventAccidentalScroll(ComboBox cb) { if (cb == null) return; cb.MouseWheel += (s, e) => { var box = s as ComboBox; if (box != null && !box.DroppedDown) ((HandledMouseEventArgs)e).Handled = true; }; }
  Panel BuildConnectionSettings(){
   var card=new FluentCard{Dock=DockStyle.Fill,Padding=new Padding(16,12,16,12),Margin=new Padding(12)};
   var rows=new FluentLayout{Dock=DockStyle.Fill,ColumnCount=2,RowCount=9};
   rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));
   foreach(int height in new[]{32,25,37,42,24,34,27,40})rows.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
   rows.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
   rows.Controls.Add(FluentLabel("Общий маршрут",15,true),0,0);
   _connectionRouteStatus=new Label{Name="SharedRouteStatus",Dock=DockStyle.Fill,ForeColor=FluentTheme.Text};
   rows.Controls.Add(_connectionRouteStatus,0,1);rows.SetColumnSpan(_connectionRouteStatus,2);
   var routeHint=new Label{Dock=DockStyle.Fill,ForeColor=FluentTheme.Muted,Text="Для всех приложений, запущенных из Dagami или через настроенные ярлыки. Приложение должно поддерживать прокси."};
   rows.Controls.Add(routeHint,0,2);rows.SetColumnSpan(routeHint,2);
   var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true};
   AddNativeButton(actions,"Добавить ключ прокси",()=>OpenManagedKey(false));
   _managedRouteAction=(FluentButton)_nativeButtons[_nativeButtons.Count-1];_managedRouteAction.Name="ManagedPairLink";
   AddNativeButton(actions,"Проверить доступ",()=>OpenManagedPair(true));
   _nativeButtons[_nativeButtons.Count-1].Name="CheckManagedPairLink";
   rows.Controls.Add(actions,0,6);rows.SetColumnSpan(actions,2);

   var proxyCaption=FluentLabel("Свой прокси · HTTP, HTTPS, SOCKS",10,true);
   rows.Controls.Add(proxyCaption,0,4);rows.SetColumnSpan(proxyCaption,2);
   _proxyBox=new TextBox{Name="CustomProxyAddress",Dock=DockStyle.Fill,Text=ConfigManager.Instance.SelectedProxyAddress,MaxLength=2048,
    BorderStyle=BorderStyle.FixedSingle,AccessibleName="Адрес своего прокси",
    AccessibleDescription="HTTP, HTTPS, SOCKS4/4a, SOCKS5 и SOCKS5 поверх TLS (socks5s). Введите direct для системного VPN."};
   rows.Controls.Add(_proxyBox,0,5);
   var reveal=new CheckBox{Name="ShowCustomProxy",Text="Показать адрес",AutoSize=true,Margin=new Padding(8,3,0,0)};
   Action maskAddress=()=>_proxyBox.UseSystemPasswordChar=!reveal.Checked&&_proxyBox.Text.Contains("@");
   reveal.CheckedChanged+=(s,e)=>maskAddress();
   _proxyBox.TextChanged+=(s,e)=>maskAddress();maskAddress();
   rows.Controls.Add(reveal,1,5);

   var manualActions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true,Margin=Padding.Empty};
   AddNativeButton(manualActions,"Сохранить выбор",ApplySelectedProxy);
   var useCustom=_nativeButtons[_nativeButtons.Count-1];useCustom.Name="UseCustomProxyButton";
   _proxyBox.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;useCustom.PerformClick();}};
   AddNativeButton(manualActions,"Включить прокси Windows",ToggleWindowsProxy);
   _windowsProxyAction=(FluentButton)_nativeButtons[_nativeButtons.Count-1];
   _windowsProxyAction.Name="WindowsProxyToggle";
   AddNativeButton(manualActions,"Установить расширение",PrepareBrowserExtension);
   var modes=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true,Margin=Padding.Empty};
   _ownProxyMode=new RadioButton{Text="Свой / прямой",AutoSize=true,ForeColor=FluentTheme.Text};
   _keyProxyMode=new RadioButton{Text="По ключу Dagami",AutoSize=true,ForeColor=FluentTheme.Text};
   _paidProxyMode=new RadioButton{Name="PaidProxyMode",Text="Приватные Dagami (ключ)",AutoSize=true,ForeColor=FluentTheme.Text};
   _publicProxyMode=new RadioButton{Text="Публичный прокси",AutoSize=true,ForeColor=FluentTheme.Text};
   _requireGemini=new CheckBox{Text="Требовать Gemini",AutoSize=true,ForeColor=FluentTheme.Text};
   modes.Controls.AddRange(new Control[]{_ownProxyMode,_keyProxyMode,_paidProxyMode,_publicProxyMode,_requireGemini});
   rows.Controls.Add(modes,0,3);rows.SetColumnSpan(modes,2);
   Action showInputs=()=>{
    bool own=_ownProxyMode.Checked;
    proxyCaption.Visible=_proxyBox.Visible=reveal.Visible=own;
    actions.Visible=_keyProxyMode.Checked||_paidProxyMode.Checked;
    _requireGemini.Visible=_publicProxyMode.Checked;
    _requireGemini.Enabled=_publicProxyMode.Checked&&!_findingPublicProxy;
    rows.RowStyles[4].Height=own?24:0;
    rows.RowStyles[5].Height=own?34:0;
    rows.RowStyles[6].Height=_keyProxyMode.Checked||_paidProxyMode.Checked?actions.GetPreferredSize(new Size(rows.Width,0)).Height:0;
    card.PerformLayout();
   };
   foreach(var option in new[]{_ownProxyMode,_keyProxyMode,_paidProxyMode,_publicProxyMode})
    option.CheckedChanged+=(s,e)=>{if(option.Checked)showInputs();};
   SyncProxyModeSelection();
   showInputs();
   rows.Controls.Add(manualActions,0,7);rows.SetColumnSpan(manualActions,2);
   _connectionFeedback=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,WordWrap=true,
    ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=FluentTheme.Surface,ForeColor=FluentTheme.Muted,
    AccessibleName="Результат настройки подключения",
    Text="Ключ нужен только для двух режимов Dagami."};
   rows.Controls.Add(_connectionFeedback,0,8);rows.SetColumnSpan(_connectionFeedback,2);card.Controls.Add(rows);
   var measured=new Control[]{_connectionRouteStatus,routeHint,actions,modes,manualActions,_connectionFeedback};
   var indexes=new[]{1,2,6,3,7,8};
   _measureConnectionCard=width=>{
    int contentWidth=Math.Max(1,width-card.Margin.Horizontal-card.Padding.Horizontal);
    bool changed=false;
    rows.SuspendLayout();
    try {
     for(int i=0;i<measured.Length;i++) {
      var control=measured[i];
      int available=Math.Max(1,contentWidth-control.Margin.Horizontal);
      var proposed=new Size(available,0);
      int height;
      if(control==actions&&!_keyProxyMode.Checked&&!_paidProxyMode.Checked) {
       height=0;
      } else if(control==_connectionFeedback) {
       var textArea=new Size(Math.Max(1,available-SystemInformation.VerticalScrollBarWidth),0);
       int textHeight=TextRenderer.MeasureText(control.Text,control.Font,textArea,TextFormatFlags.WordBreak).Height;
       height=Math.Max(3*control.Font.Height,Math.Min(6*control.Font.Height,textHeight+control.Font.Height));
      } else if(control is Label) {
       height=TextRenderer.MeasureText(control.Text,control.Font,proposed,TextFormatFlags.WordBreak).Height;
      } else {
       height=control.GetPreferredSize(proposed).Height;
      }
      height+=control.Margin.Vertical;
      var row=rows.RowStyles[indexes[i]];
      if(row.Height!=height){row.Height=height;changed=true;}
     }
    } finally {rows.ResumeLayout(changed);}
    int total=card.Margin.Vertical+card.Padding.Vertical;
    foreach(RowStyle row in rows.RowStyles)total+=(int)row.Height;
    return total;
   };
   _dnsEnabled=new CheckBox{Text="Шифрованный DNS для входа и приложений",AutoSize=true,Checked=ConfigManager.Instance.UseDagamiDns};
   _dnsObfuscation=new CheckBox{Text="Экспериментальное разделение TLS и DNS",AutoSize=true,Checked=ConfigManager.Instance.DnsObfuscation};
   _dnsBox=new TextBox{Text=ConfigManager.Instance.DnsHost,Width=450,BorderStyle=BorderStyle.FixedSingle,AccessibleName="Любой DNS: домен, IP:порт, https://.../dns-query или tls://..."};
   return card;
  }

  Control BuildAutomaticAiControls() {
   var row=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,BackColor=Color.Transparent,Margin=Padding.Empty};
   var action=_autoAiRouteButton=AddNativeButton(row,"Подобрать подключение",FindAutomaticAiRoute);
   action.Name="AutomaticAiRouteButton";
   action.Primary=true;
   var bold=new Font(Font,FontStyle.Bold);
   action.Font=bold;
   action.Disposed+=(sender,e)=>bold.Dispose();
   _autoAiService=new ComboBox{Name="AutomaticAiService",DropDownStyle=ComboBoxStyle.DropDownList,Width=108,
    Margin=new Padding(0,5,8,0),AccessibleName="ИИ-сервис для автоматического подбора"};
   _autoAiService.Items.AddRange(AutomaticAiRoute.Services);
   _autoAiService.SelectedIndex=0;
   PreventAccidentalScroll(_autoAiService);
   row.Controls.Add(_autoAiService);
   _autoAiPublic=new CheckBox{Name="AutomaticAiAllowPublic",Text="Публичные прокси",AutoSize=true,Checked=true,
    ForeColor=Color.FromArgb(233,240,255),BackColor=Color.Transparent,Margin=new Padding(0,8,0,0),
    AccessibleDescription="Если другие маршруты не подходят, проверить сторонние прокси из открытого списка."};
   row.Controls.Add(_autoAiPublic);
   return row;
  }

  void AutomaticAiFeedback(string brief,string details=null) {
   _autoAiDetails=details;
   _connectionFeedback.Text=details??brief;
   SetAppStatusLink(_autoAiStatus,brief,details!=null);
  }
  void ShowAutomaticAiDetails() {
   if(_autoAiDetails!=null)_connectionFeedback.Text=_autoAiDetails;
   ShowFluentPage(1);
  }
  void PrepareBrowserExtension() {
   try {
    string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DagamiAgentProxy","browser-extension");
    int port = _bridgePort > 0 ? _bridgePort : 53200;
    SelectiveProxyRules.ExportBrowserExtension(directory,port);
    string instructions =
     "1. Откройте страницу расширений. Для Chrome, Edge и Brave её можно открыть кнопкой ниже.\r\n"+
     "2. Включите «Режим разработчика». При первой установке нажмите «Загрузить распакованное расширение» и вставьте путь к папке. Если расширение уже установлено, перезагрузите его кнопкой ↻ на карточке.\r\n"+
     "3. Откройте «Прокси Dagami» и включите переключатель. Локальный порт подставлен автоматически.\r\n\r\n"+
     "Папка расширения\r\n"+directory;
    using(var dialog=new Form{Text="Установка расширения Dagami",ClientSize=new Size(640,275),
        StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,
        FormBorderStyle=FormBorderStyle.FixedDialog,ShowInTaskbar=false,Padding=new Padding(12)}) {
     var text=new TextBox{Text=instructions,Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,
        ScrollBars=ScrollBars.Vertical,AccessibleName="Инструкция по установке расширения"};
     var browsers=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=145,AccessibleName="Браузер для установки расширения"};
     var browserTargets=new List<Tuple<string,string>>();
     foreach(string path in NativeLogin.InstalledBrowsers()) {
      string exe=Path.GetFileName(path).ToLowerInvariant();
      if(exe=="chrome.exe"){browsers.Items.Add("Google Chrome");browserTargets.Add(Tuple.Create(path,"chrome://extensions/"));}
      else if(exe=="msedge.exe"){browsers.Items.Add("Microsoft Edge");browserTargets.Add(Tuple.Create(path,"edge://extensions/"));}
      else if(exe=="brave.exe"){browsers.Items.Add("Brave");browserTargets.Add(Tuple.Create(path,"brave://extensions/"));}
     }
     var open=new FluentButton{Text="Открыть расширения и скопировать путь",AutoSize=true,Enabled=browserTargets.Count>0};
     if(browserTargets.Count>0)browsers.SelectedIndex=0;
     open.Click+=(sender,args)=>{
      if(browsers.SelectedIndex<0)return;
      var browser=browserTargets[browsers.SelectedIndex];
      try {
       System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(browser.Item1,browser.Item2){UseShellExecute=false});
       Clipboard.SetText(directory);
      } catch(Exception error) { MessageBox.Show(dialog,error.Message,"Открыть расширения",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
     };
     var shortcuts=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=40,WrapContents=false};
     shortcuts.Controls.Add(browsers);
     shortcuts.Controls.Add(open);
     shortcuts.Visible=browserTargets.Count>0;
     var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=44,FlowDirection=FlowDirection.RightToLeft,
        WrapContents=false,Padding=new Padding(0,8,0,0)};
     var close=new Button{Text="Закрыть",AutoSize=true,DialogResult=DialogResult.Cancel};
     buttons.Controls.Add(close);
     Action<string,string> addCopy=(label,value)=>{
      var button=new Button{Text=label,AutoSize=true};
      button.Click+=(sender,args)=>{
       try {Clipboard.SetText(value);}
       catch(System.Runtime.InteropServices.ExternalException) {
        MessageBox.Show(dialog,"Буфер обмена занят. Попробуйте ещё раз.","Копирование",MessageBoxButtons.OK,MessageBoxIcon.Information);
       }
      };
      buttons.Controls.Add(button);
     };
     addCopy("Копировать инструкцию",instructions);
     addCopy("Копировать путь",directory);
     dialog.Controls.Add(text);
     dialog.Controls.Add(shortcuts);
     dialog.Controls.Add(buttons);
     dialog.CancelButton=close;
     ShowThemedDialog(dialog);
    }
   } catch(Exception error) {
    _connectionFeedback.Text = "Не удалось подготовить расширение. "+error.Message;
   }
  }

  void OpenRecovery(bool uninstall) {
   if(_preview)return;
    if(_patchInProgress||_routeChangeInProgress||_updatePreparing||_nativeBusy||_findingPublicProxy){_connectionFeedback.Text="Дождитесь завершения текущей операции.";return;}
   string folder=Path.GetDirectoryName(typeof(MainForm).Assembly.Location);
   string helper=Path.Combine(folder,uninstall?"DagamiUninstall.exe":"DagamiRecovery.exe");
   if(!File.Exists(helper))helper=typeof(MainForm).Assembly.Location;
   System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(helper,uninstall?"--uninstall":"--recover") {UseShellExecute=false});
  }
  void RefreshWindowsProxyStatus(string routeState) {
   if (_windowsProxyAction == null || _connectionRouteStatus == null) return;
   string status;
   bool enabled = false;
   try {
    string url = _preview ? null : WindowsSelectiveProxy.ActiveUrl();
    enabled = url != null;
    bool ready = enabled && _rescueBridge != null && _rescueBridge.ServesSelectivePac &&
        url == "http://127.0.0.1:" + _bridgePort + SelectiveProxyRules.Path;
    status = ready ? "Прокси Windows: включён" :
        enabled ? "Прокси Windows: настроен, мост недоступен" : "Прокси Windows: выключен";
   } catch {
    status = "Прокси Windows: статус недоступен";
   }
   _windowsProxyAction.Text = enabled ? "Выключить прокси Windows" : "Включить прокси Windows";
   _connectionRouteStatus.Text = routeState + "  ·  " + status;
  }

  bool _findingPublicProxy;
  bool _managedBridgeRefreshNeeded;
  CheckBox _requireGemini;
  RadioButton _ownProxyMode,_keyProxyMode,_paidProxyMode,_publicProxyMode;

  void SyncProxyModeSelection() {
   if(_keyProxyMode==null)return;
   var config=ConfigManager.Instance;
   switch(config.SelectedProxyMode) {
    case "key":_keyProxyMode.Checked=true;break;
    case "paid":_paidProxyMode.Checked=true;break;
    case "public":_publicProxyMode.Checked=true;break;
    default:_ownProxyMode.Checked=true;break;
   }
   _proxyBox.Text=config.SelectedProxyAddress;
   _requireGemini.Checked=config.SavedProxyRequireGemini;
   _requireGemini.Enabled=_publicProxyMode.Checked&&!_findingPublicProxy;
  }

  string ProxyModeFromControls() {
   return _paidProxyMode.Checked?"paid":_keyProxyMode.Checked?"key":_publicProxyMode.Checked?"public":"custom";
  }

  void ApplySelectedProxy() {
   if(_preview||_findingPublicProxy)return;
   try {
    string mode=ProxyModeFromControls();
    string address=mode=="custom"?ManualProxyAddress():ConfigManager.Instance.SelectedProxyAddress;
    ConfigManager.Instance.SaveProxySelection(mode,address,_requireGemini.Checked);
    if(mode=="custom")_proxyBox.Text=address;
    _connectionFeedback.Text="Выбор сохранён. Нажмите «Включить прокси Windows», чтобы подключиться.";
   } catch(ArgumentException error) {
    _connectionFeedback.Text=error.Message;_proxyBox.Focus();
   } catch(IOException error) {
    _connectionFeedback.Text=error.Message;
   }
  }

  string ManualProxyAddress() {
   return string.IsNullOrWhiteSpace(_proxyBox.Text)?"direct":ApplicationRuntime.NormalizeCustomProxy(_proxyBox.Text,_bridgePort);
  }

  async void ToggleWindowsProxy() {
   if(_preview||_findingPublicProxy||_routeChangeInProgress||_nativeBusy||_updatePreparing)return;
   PublicProxyScan publicScan=null;
   bool showPublicProgress=false;
   try {
    if(WindowsSelectiveProxy.Disable()) {
     _connectionFeedback.Text="Прокси Windows выключен. Запущенные через Dagami приложения сохраняют свой маршрут.";
     return;
    }
    var config=ConfigManager.Instance;
    string mode=ProxyModeFromControls();
    string proxy=mode=="paid"?ManagedAccess.PaidProfile:mode=="key"?ManagedAccess.Profile:null;
    if(mode=="key"||mode=="paid") {
     if(!ManagedAccess.HasActiveDevice()&&OpenManagedKey(false)!=DialogResult.OK)return;
    } else if(mode=="public") {
     _findingPublicProxy=true;
     SetNativeButtonsEnabled(false);
     _requireGemini.Enabled=false;
     bool gemini=_requireGemini.Checked;
     _connectionFeedback.Text="Загружаем список публичных прокси…";
     showPublicProgress=true;
     var progress=new Progress<PublicProxyScan>(scan=>{
      if(showPublicProgress&&!IsDisposed&&!Disposing&&!_exitRequested)
       _connectionFeedback.Text=scan.Details();
     });
     publicScan=await System.Threading.Tasks.Task.Run(()=>PublicProxyCandidates.Find(gemini,progress));
     showPublicProgress=false;
     if(IsDisposed||Disposing||_exitRequested||_nativeBusy||_routeChangeInProgress)return;
     if(!_publicProxyMode.Checked||gemini!=_requireGemini.Checked) {
      _connectionFeedback.Text="Выбор прокси изменился. Сохраните его и повторите поиск.\r\n"+publicScan.Details();
      return;
     }
     proxy=publicScan.Proxy;
     if(proxy==null){_connectionFeedback.Text="Подходящий прокси не найден.\r\n"+publicScan.Details();return;}
    } else {
     proxy=ManualProxyAddress();
    }
    bool enabled=EnableSelectedWindowsRoute(config,proxy,mode);
    if(publicScan!=null) {
     if(enabled)RememberPublicRoute(proxy,publicScan.SelectedNumber);
     _connectionFeedback.Text=(enabled?_connectionFeedback.Text:"Подключение отменено.")+
      "\r\n"+publicScan.Details(enabled?publicScan.SelectedNumber:0);
    }
   } catch(Exception error) {
    if(!IsDisposed&&!Disposing)_connectionFeedback.Text=BugReports.Clean(error.Message)+(publicScan==null?"":"\r\n"+publicScan.Details());
   } finally {
    showPublicProgress=false;
    bool searching=_findingPublicProxy;
    _findingPublicProxy=false;
    if(!IsDisposed&&!Disposing) {
     if(searching&&!_nativeBusy)SetNativeButtonsEnabled(true);
     _requireGemini.Enabled=_publicProxyMode.Checked;
     UpdateNativeStatus();
    }
   }
  }

  void RememberPublicRoute(string proxy,int number) {
   _numberedPublicRoute=proxy;
   _publicRouteNumber=number;
  }

  bool EnableSelectedWindowsRoute(ConfigManager config,string proxy,string mode) {
   bool useWindowsProxy=!ApplicationRuntime.IsDirectProxyValue(proxy);
   bool changed=!config.UseProxy||proxy!=config.LastProxy||config.UseDagamiDns||
       config.PublicProxySelected!=(mode=="public")||((mode=="key"||mode=="paid")&&_managedBridgeRefreshNeeded);
   if(!changed&&_rescueBridge!=null&&_rescueBridge.ServesSelectivePac) {
    if(useWindowsProxy)WindowsSelectiveProxy.Enable(_bridgePort);
   } else {
    if(!EnsureSessionsStoppedForRouteChange())return false;
    LocalProxyBridge candidate=new LocalProxyBridge();
    try {
     if(!candidate.Start(0,proxy,null))throw new IOException("Не удалось запустить локальный мост для выбранного прокси.");
     if(useWindowsProxy)WindowsSelectiveProxy.Enable(candidate.BoundPort);
     try {
      config.ChangeConnection(settings=>{
       settings.CustomProxy=mode=="custom"?proxy:config.SelectedProxyAddress;
       settings.LastProxy=proxy;
       settings.PublicProxySelected=mode=="public";
       settings.UseProxy=true;
       settings.UseDagamiDns=false;
       settings.SetProxySelectionDraft(mode,settings.CustomProxy,_requireGemini.Checked);
      });
     } catch {if(useWindowsProxy)WindowsSelectiveProxy.Disable();throw;}
     var previous=_rescueBridge;
     _rescueBridge=candidate;
     _bridgePort=candidate.BoundPort;
     candidate=null;
     if(mode=="key"||mode=="paid")_managedBridgeRefreshNeeded=false;
     if(previous!=null)previous.Dispose();
    } finally {if(candidate!=null)candidate.Dispose();}
   }
   SyncProxyModeSelection();
   _connectionFeedback.Text=useWindowsProxy
    ?"Выбранный прокси включён для запуска через Dagami и поддерживаемых приложений Windows. Оставьте Dagami запущенным."
    :"Выбран системный маршрут. Прокси Windows выключен.";
    return true;
  }

  void FindAutomaticAiRoute() {
   if(_autoAiSearchCancellation!=null) {
    _autoAiSearchCancellation.Cancel();
    _autoAiRouteButton.Enabled=false;
    AutomaticAiFeedback("Отменяем подбор подключения…");
    return;
   }
   FindAutomaticAiRoute((string)_autoAiService.SelectedItem,null,null,explicitSearch:true);
  }

  void FindAntigravityRecoveryRoute(NativeSession session) {
   FindAutomaticAiRoute("Antigravity",session.ModelDnsFallback?null:session.ModelRoute,
    session.ModelSmartDnsAddresses,preferred:session.ModelRecoveryRoute);
  }

  async void FindAutomaticAiRoute(string service,AiRoute refused,IEnumerable<IPAddress> refusedAddresses,
   NativeSession backgroundSession=null,AiRoute preferred=null,bool explicitSearch=false) {
   bool background=backgroundSession!=null;
   if(_preview||_nativeBusy||_routeChangeInProgress||_updatePreparing)return;
   if(_findingPublicProxy) {
    AutomaticAiFeedback("Дождитесь окончания текущей проверки публичных прокси.");
    return;
   }
   var cfg=ConfigManager.Instance;
   if(!string.IsNullOrEmpty(cfg.LastLoadError)) {
    AutomaticAiFeedback("Настройки подключения не прочитаны.","Сохраните подключение вручную и повторите проверку.");
    return;
   }
   var snapshot=new AiRoute("Текущий маршрут",cfg.LastProxy,cfg.DnsHost,cfg.PublicProxySelected);
   string savedCustom=cfg.CustomProxy, dpiMode=cfg.DpiDesyncMode;
   bool useProxy=cfg.UseProxy, useDns=cfg.UseDagamiDns, obfuscation=cfg.DnsObfuscation;
   bool antigravity=service=="Antigravity";
   DateTime now=DateTime.UtcNow;
   bool recovering=antigravity&&(refused!=null||refusedAddresses!=null||_antigravityRoutes.HasRecentRejection(now));
   var avoided=antigravity?_antigravityRoutes.RefusedSmartDnsAddresses(now):null;
   if(antigravity&&refusedAddresses!=null)avoided.UnionWith(refusedAddresses);
   bool allowPublic=!background&&(!recovering||explicitSearch)&&_autoAiPublic.Checked;
   string manualInput=_proxyBox.Text, dnsInput=_dnsBox.Text;
   int oldPort=_bridgePort;
   bool hasKey=ManagedAccess.HasActiveDevice();
   string custom=null;
   bool invalidCustom=false;
   string customInput=background||(recovering&&string.IsNullOrWhiteSpace(manualInput))?savedCustom:manualInput;
   if(!string.IsNullOrWhiteSpace(customInput)) {
    try {custom=ApplicationRuntime.NormalizeCustomProxy(customInput,oldPort);}
    catch(ArgumentException) {invalidCustom=true;}
   }
   string configuredProxy=null;
   bool currentValid=true;
   if(useProxy) {
    try {
     configuredProxy=cfg.EffectiveProxy;
     if(!ManagedAccess.IsProfile(configuredProxy))configuredProxy=ApplicationRuntime.NormalizeCustomProxy(configuredProxy,oldPort);
     else currentValid=hasKey;
    } catch(ArgumentException) {currentValid=false;}
    catch(IOException) {currentValid=false;}
   }
   var current=currentValid?new AiRoute("Текущий маршрут",configuredProxy,useDns?snapshot.Dns:null,snapshot.PublicProxy&&useProxy):null;
   string requestedDns=background?snapshot.Dns:dnsInput;
   string explicitMode=cfg.SelectedProxyMode;
   var decisions=new List<string>();
   var searchCancellation=background?null:new CancellationTokenSource();
   var token=searchCancellation==null?CancellationToken.None:searchCancellation.Token;
   if(background) {
    _antigravityRecoveryPending=true;
    backgroundSession.ModelRecoveryAttempted=true;
    backgroundSession.ModelRecoveryPending=true;
    backgroundSession.ModelRecoveryProgress=null;
    UpdateAppActionState();
   } else {
    _nativeBusy=true;
    SetNativeButtonsEnabled(false);
    _autoAiSearchCancellation=searchCancellation;
    _autoAiRouteButton.Text="Отменить подбор";
    _autoAiRouteButton.Enabled=true;
    _autoAiService.Enabled=_autoAiPublic.Enabled=false;
    AutomaticAiFeedback(recovering?"Antigravity · проверяем другие маршруты…":"Подбираем подключение для "+service+"…");
   }
   var currentBridge=_rescueBridge;

   PublicProxyScan publicScan=null;
   var publicRoutes=allowPublic?new AutomaticPublicRoutes():null;
   bool publicCombinationsAdded=false;
   bool showProbeProgress=true;
   var routeProgress=new Progress<AiRouteProgress>(progress=>{
    if(!showProbeProgress||token.IsCancellationRequested||IsDisposed||Disposing||_exitRequested)return;
    if(background) {
     backgroundSession.ModelRecoveryProgress=progress;
     UpdateAppActionState();
    } else AutomaticAiFeedback(progress.Summary);
   });
   IProgress<string> publicProgress=new Progress<string>(message=>{
    if(showProbeProgress&&!token.IsCancellationRequested&&!IsDisposed&&!Disposing&&!_exitRequested)
     AutomaticAiFeedback(message);
   });
   Func<string> findPublic=allowPublic?(Func<string>)(()=>{
    string proxy=publicRoutes.Next(service,publicProgress,token);
    publicScan=publicRoutes.Latest;
    return proxy;
   }):null;
   Func<bool> canSearchPublic=()=>publicRoutes!=null&&publicRoutes.HasRemaining;
   try {
    if(!background) {
     AutomaticAiFeedback("Обновляем каталог DNS…");
     await System.Threading.Tasks.Task.Run((Action)DnsProviders.EnsureSharedCatalogue);
     if(IsDisposed||Disposing||_exitRequested)return;
     token.ThrowIfCancellationRequested();
    }
    string dns=await System.Threading.Tasks.Task.Run(()=>DnsProviders.IsValidSpec(requestedDns)?requestedDns.Trim():null);
    if(IsDisposed||Disposing||_exitRequested)return;
    var candidates=AutomaticAiRoute.Candidates(service,current,hasKey,custom,dns,allowPublic);
    if(!background&&hasKey&&(explicitMode=="key"||explicitMode=="paid")) {
     string selected=explicitMode=="key"?ManagedAccess.Profile:ManagedAccess.PaidProfile;
     if(!candidates.Exists(route=>route.Proxy==selected))
      candidates.Add(new AiRoute(explicitMode=="key"?"Прокси Dagami":"Приватные прокси Dagami",selected,null));
    }
    if(background)candidates=AutomaticAiRoute.BackgroundAntigravityCandidates(candidates,current,useProxy,useDns,dns);
    if(antigravity)candidates=_antigravityRoutes.Prioritize(candidates,refused,now,decisions);
    if(preferred!=null) {
     int index=candidates.FindIndex(preferred.SameRoute);
     if(index>0){var route=candidates[index];candidates.RemoveAt(index);candidates.Insert(0,route);}
    }
    candidates=System.Linq.Enumerable.ToList(System.Linq.Enumerable.OrderBy(candidates,AutomaticAiRoute.Stage));
    Logger.Log("[Auto AI route] "+service+" · вариантов для проверки: "+candidates.Count);
    Func<IEnumerable<AiRoute>> publicCombinations=allowPublic?(Func<IEnumerable<AiRoute>>)(()=>{
     publicCombinationsAdded=true;
     return AutomaticAiRoute.PublicProxyCombinations(publicScan,candidates);
    }):null;
    var result=await System.Threading.Tasks.Task.Run(()=>AutomaticAiRoute.Select(candidates,route=>{
      bool reuse=route.SameRoute(current)&&oldPort>0;
      if(antigravity)return reuse?AutomaticAiRoute.VerifyAntigravity(currentBridge,avoided):AutomaticAiRoute.ProbeAntigravity(route,avoided);
      return reuse?AutomaticAiRoute.VerifyRunning(oldPort,service,ManagedAccess.IsProfile(route.Proxy)):AutomaticAiRoute.Probe(route,service);
     },findPublic,routeProgress,publicCombinations,token));
    showProbeProgress=false;
    if(IsDisposed||Disposing||_exitRequested)return;
    token.ThrowIfCancellationRequested();
    if(cfg.LastProxy!=snapshot.Proxy||cfg.CustomProxy!=savedCustom||cfg.DnsHost!=snapshot.Dns||
       cfg.PublicProxySelected!=snapshot.PublicProxy||cfg.UseProxy!=useProxy||cfg.UseDagamiDns!=useDns||
       cfg.DnsObfuscation!=obfuscation||cfg.DpiDesyncMode!=dpiMode||_proxyBox.Text!=manualInput||_dnsBox.Text!=dnsInput||
       cfg.SelectedProxyMode!=explicitMode||ManagedAccess.HasActiveDevice()!=hasKey||_bridgePort!=oldPort||_rescueBridge!=currentBridge) {
     if(!background)AutomaticAiFeedback("Подключение изменилось. Запустите подбор ещё раз.");
     return;
    }
    if(background) {
     if(backgroundSession.RunningProcess==null||backgroundSession.ModelOutcome!=AntigravityModelOutcome.RegionRejected||
        !backgroundSession.ModelRouteObserved||!_nativeSessions.ContainsValue(backgroundSession))return;
     backgroundSession.ModelRecoveryProgress=result.Progress;
     backgroundSession.ModelRecoveryRoute=result.Route;
     Logger.Log(result.Route==null?"[Antigravity recovery] Допустимый резервный маршрут не найден.":
      "[Antigravity recovery] Подобран маршрут: "+result.Route.Name+". Проверено соединение; нужен ответ модели.");
     return;
    }
    result.Report.InsertRange(0,decisions);
    if(invalidCustom)result.Report.Insert(0,"Свой прокси — проверьте адрес и порт");
    string failures=result.Report.Count>0?"\r\n\r\n"+string.Join("\r\n",result.Report):"";
    if(result.Route==null) {
     Logger.Log("[Auto AI route] "+service+" · подходящий маршрут не найден");
     AutomaticAiFeedback(publicScan==null?"Для "+service+" маршрут не найден · Подробности":publicScan.Summary(),
      "Подходящий маршрут не найден. Текущее подключение сохранено."+
      (publicScan==null?"":"\r\n"+publicScan.Details())+failures);
     return;
    }
    bool unchanged=false;
    var remaining=result.Remaining;
    var ready=new Queue<AiRoute>();
    Action<AiRouteSelection> collectAlternatives=selection=>{
     foreach(var alternate in selection.Alternatives)ready.Enqueue(alternate);
     if(selection.Route!=null&&selection.Route.PublicProxy&&selection.Route.Dns==null&&publicScan!=null&&
        selection.Route.Proxy==publicScan.Proxy)
      foreach(int number in publicScan.OtherPassedNumbers())
       ready.Enqueue(new AiRoute("Публичный прокси №"+number,publicScan.Address(number),null,true));
    };
    collectAlternatives(result);
    while(result.Route!=null) {
     _autoAiRouteButton.Enabled=false;
     unchanged=result.Route.SameRoute(current);
     if(!unchanged&&!EnsureSessionsStoppedForRouteChange()){
      const string canceled="Смена отменена. Текущее подключение сохранено.";
      AutomaticAiFeedback(canceled,publicScan==null?null:canceled+"\r\n"+publicScan.Details());return;
     }
     IOException applyFailure=null;
     try {
      AutomaticAiFeedback("Включаем "+result.Route.Name+" в Windows…");
      await ApplyVerifiedAiRoute(result.Route,service,oldPort,avoided,unchanged&&oldPort>0);
      break;
     }catch(IOException error) {applyFailure=error;}
     {
      var error=applyFailure;
      bool dnsDeclined=false;
      for(Exception cause=error;cause!=null;cause=cause.InnerException) {
       if(cause is AutomaticRouteRollbackException)throw error;
       var windowsError=cause as System.ComponentModel.Win32Exception;
       if(windowsError!=null&&windowsError.NativeErrorCode==1223)dnsDeclined=true;
      }
      if(dnsDeclined) {
       remaining.RemoveAll(route=>route.Dns!=null);
       ready=new Queue<AiRoute>(System.Linq.Enumerable.Where(ready,route=>route.Dns==null));
       publicCombinations=null;
      }
      failures+="\r\n"+result.Route.Name+" — "+BugReports.Clean(error.Message);
      if(ready.Count>0){result.Route=ready.Dequeue();continue;}
      if(remaining.Count==0&&!canSearchPublic()&&(publicCombinations==null||publicCombinationsAdded))
       throw new IOException("Не удалось применить рабочий маршрут в Windows. "+failures,error);
      AutomaticAiFeedback("Этот вариант не применился. Проверяем следующий маршрут…");
      _autoAiRouteButton.Enabled=true;
      showProbeProgress=true;
      result=await System.Threading.Tasks.Task.Run(()=>AutomaticAiRoute.Select(remaining,
       route=>antigravity?AutomaticAiRoute.ProbeAntigravity(route,avoided):AutomaticAiRoute.Probe(route,service),
       canSearchPublic()?findPublic:null,routeProgress,publicCombinationsAdded?null:publicCombinations,token));
      showProbeProgress=false;
      if(IsDisposed||Disposing||_exitRequested)return;
      token.ThrowIfCancellationRequested();
      remaining=result.Remaining;
      collectAlternatives(result);
      if(result.Report.Count>0)failures+="\r\n"+string.Join("\r\n",result.Report);
      if(result.Route==null)throw new IOException("Остальные маршруты не прошли проверку. "+failures,error);
     }
    }
    string outcome=unchanged?"Подключение активно":result.Route.Name+" включён";
    int connectedNumber=publicScan!=null&&result.Route.PublicProxy?publicScan.NumberOf(result.Route.Proxy):0;
    if(connectedNumber!=0) {
     RememberPublicRoute(result.Route.Proxy,connectedNumber);
     outcome=result.Route.Dns==null?"Подключён публичный прокси №"+connectedNumber:"Подключён "+result.Route.Name;
    }
    int connectedWithoutDns=result.Route.Dns==null?connectedNumber:0;
    string next=!recovering?"Вход и ответ модели проверяются в самом приложении."
     :"Снова запустите Antigravity через Dagami и отправьте новый запрос.";
    Logger.Log("[Auto AI route] "+service+" · "+outcome+" · HTTPS-проверка прошла");
    AutomaticAiFeedback(connectedWithoutDns!=0?publicScan.Summary(connectedWithoutDns):service+(antigravity?" · сеть доступна, ответ модели не проверен":" · "+outcome)+" · Подробности",
     outcome+". "+_automaticSystemSummary+" Проверка подключения прошла. "+next+
     (publicScan==null?"":"\r\n\r\n"+(result.Route.Dns==null?"":"Проверка публичных прокси без DNS\r\n")+
      publicScan.Details(connectedWithoutDns))+failures);
   } catch(Exception error) {
    if(!IsDisposed&&!Disposing&&!_exitRequested) {
     Logger.Log("[Auto AI route] "+error.GetType().Name);
     if(!background&&token.IsCancellationRequested)AutomaticAiFeedback("Подбор подключения отменён.");
     else if(!background)AutomaticAiFeedback("Не удалось настроить "+service+" · Подробности",
       (error is IOException?BugReports.Clean(error.Message):"Не удалось завершить подбор. Подробности в журнале.")+
       (publicScan==null?"":"\r\n\r\n"+publicScan.Details()));
    }
   } finally {
    showProbeProgress=false;
    if(background) {
     _antigravityRecoveryPending=false;
     backgroundSession.ModelRecoveryPending=false;
     if(!IsDisposed&&!Disposing&&!_exitRequested)UpdateAppActionState();
    } else {
     _nativeBusy=false;
     _autoAiSearchCancellation=null;
     searchCancellation.Dispose();
     if(!IsDisposed&&!Disposing) {
     _autoAiRouteButton.Text="Подобрать подключение";
     _autoAiService.Enabled=_autoAiPublic.Enabled=true;
     SetNativeButtonsEnabled(true);
     UpdateNativeStatus();
     }
    }
   }
  }

  async System.Threading.Tasks.Task ApplyVerifiedAiRoute(AiRoute route,string service,int oldPort,
   HashSet<IPAddress> refusedAddresses,bool reuse=false) {
   var cfg=ConfigManager.Instance;
   int port=oldPort>0?oldPort:53200;
   _pageControls[1].Enabled=_pageControls[2].Enabled=false;
   _routeChangeInProgress=true;
   try {
    await AutomaticAiRoute.StartAndVerify(
     ()=>{if(!reuse)RestartRescueBridge(port,true,route);return _bridgePort;},
     candidatePort=>{
      var bridge=_rescueBridge;
      return System.Threading.Tasks.Task.Run(()=>service=="Antigravity"?AutomaticAiRoute.VerifyAntigravity(bridge,refusedAddresses):
       AutomaticAiRoute.VerifyRunning(candidatePort,service,ManagedAccess.IsProfile(route.Proxy)));
     },
     ()=>{});
    bool wantProxy=route.Proxy!=null&&!ApplicationRuntime.IsDirectProxyValue(route.Proxy);
    bool installedDns=false;
    string previousPac=WindowsSelectiveProxy.ActiveUrl();
    await AutomaticSystemRoute.Apply(
     async ()=>{
      if(route.Dns==null)return false;
      if(SystemDnsManager.NeedsRestore()) {
       string path=Path.Combine(DnsServiceHost.DirectoryPath,"dns-custom.json");
       var value=File.Exists(path)?new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,object>>(SystemDnsManager.ReadStoredText(path)):null;
       if(SystemDnsManager.EncryptedDnsActive()&&DnsServiceHost.IsRunning()&&value!=null&&value.ContainsKey("Spec")&&DnsCatalogue.SameServiceSpec(route.Dns,Convert.ToString(value["Spec"])))return false;
       throw new IOException("В Windows уже действует другая настройка DNS. Она сохранена; для этого варианта нужен другой маршрут или восстановление прежнего DNS.");
      }
      AutomaticAiFeedback("Записываем проверенный DNS в Windows. Подтвердите запрос UAC…");
      var request=new SystemDnsRequest{JobId=Guid.NewGuid().ToString("N"),Operation="Apply",Server="127.0.0.1",EncryptedStub=true,CustomUpstreamSpec=DnsCatalogue.ServiceSpec(route.Dns),Preset="Development",UseNrpt=true,ChangeAdapters=false,ReplaceExisting=false,KeepExternalChanges=true,ReplaceActiveSetup=false,Adapters=new SystemDnsAdapter[0]};
      await System.Threading.Tasks.Task.Run(()=>SystemDnsManager.Execute(request));installedDns=true;return true;
     },
     ()=>{
      if(wantProxy){WindowsSelectiveProxy.Enable(_bridgePort);return previousPac!=WindowsSelectiveProxy.ActiveUrl();}
      return WindowsSelectiveProxy.Disable();
     },
     ()=>System.Threading.Tasks.Task.Run(()=>wantProxy
      ?(_rescueBridge!=null&&_rescueBridge.ServesSelectivePac&&
        WindowsSelectiveProxy.ActiveUrl()=="http://127.0.0.1:"+_bridgePort+SelectiveProxyRules.Path
         ?null:"Windows не сохранила прокси Dagami")
      :AutomaticAiRoute.VerifySystem(service,false)),
     ()=>System.Threading.Tasks.Task.Run(()=>{SystemDnsManager.Execute(new SystemDnsRequest{JobId=Guid.NewGuid().ToString("N"),Operation="Restore",KeepExternalChanges=true});}),
     ()=>{WindowsSelectiveProxy.Disable();if(previousPac!=null&&oldPort>0)WindowsSelectiveProxy.Enable(oldPort);},
     ()=>{
      if(IsDisposed||Disposing||_exitRequested)throw new OperationCanceledException();
      AutomaticAiRoute.SaveProfile(cfg,route);
     });
    _automaticSystemSummary=(installedDns?"DNS Windows: включён для ИИ. ":"DNS Windows: прежние настройки сохранены. ")+(wantProxy?"Прокси Windows: включён.":"Прокси Windows Dagami: выключен.");
   } catch(Exception error) {
    if(IsDisposed||Disposing||_exitRequested)throw;
    if(!reuse)RestartRescueBridge(port,true);
    ReconcileAutomaticWindowsProxy();
    string state=_bridgePort>0?"Прежнее подключение восстановлено.":"Прежние настройки сохранены. Локальный мост недоступен.";
    throw new IOException(BugReports.Clean(error.Message)+" "+state,error);
   } finally {
    _routeChangeInProgress=false;
    if(!IsDisposed&&!Disposing)_pageControls[1].Enabled=_pageControls[2].Enabled=true;
   }
   ReconcileAutomaticWindowsProxy();
   _dnsBox.Text=cfg.DnsHost;
   SyncProxyModeSelection();
   SyncRouteCheckboxes();
  }

  string _automaticSystemSummary;

  void ReconcileAutomaticWindowsProxy() {
   try {
    string owned=WindowsSelectiveProxy.ActiveUrl();
    if(owned==null)return;
    bool managed=_rescueBridge!=null&&_rescueBridge.ServesSelectivePac;
    if(managed&&owned=="http://127.0.0.1:"+_bridgePort+SelectiveProxyRules.Path)return;
    if(WindowsSelectiveProxy.Disable()&&managed)WindowsSelectiveProxy.Enable(_bridgePort);
   } catch(Exception error) {Logger.Log("[Windows proxy] Automatic route: "+error.GetType().Name);}
  }

  DialogResult OpenManagedKey(bool activateRoute = true) {
   if(_preview)return DialogResult.Cancel;
   using(var dialog=new ProxyKeyForm(activateRoute?new Func<bool>(()=>EnsureSessionsStoppedForRouteChange()):null,activateRoute)) {
    ShowThemedDialog(dialog);
    if(dialog.DialogResult==DialogResult.Retry) {
     _activationKeySaved=true;
     UpdateNativeStatus();
     _connectionFeedback.Text=ManagedAccess.HasActiveDevice()
      ? "Новый ключ сохранён. Когда шлюз станет доступен, нажмите «Заменить ключ»."
      : "Когда шлюз станет доступен, нажмите «Активировать ключ».";
     return DialogResult.Retry;
    }
    if(dialog.DialogResult!=DialogResult.OK)return dialog.DialogResult;
   }
   _activationKeySaved=false;
   if(activateRoute)RefreshManagedRoute();
   else {
    _managedBridgeRefreshNeeded=true;
    SyncProxyModeSelection();
    UpdateNativeStatus();
    _connectionFeedback.Text="Ключ прокси добавлен. Нажмите «Включить прокси Windows», чтобы использовать его.";
   }
   return DialogResult.OK;
  }
  void OpenManagedPair(bool check) {
   if(_preview)return;
   using(var dialog=new ManagedPairDialog(check)) {
    ShowThemedDialog(dialog);
    if(dialog.Device==null)return;
    if(dialog.Device.IsCurrentDevice()) {
     _connectionFeedback.Text="Привязка к Dagami подтверждена.";
     return;
    }
    var config=ConfigManager.Instance;
    dialog.Device.Commit(()=>config.SaveProxySelection("key",config.SelectedProxyAddress,config.SavedProxyRequireGemini));
   }
   _managedBridgeRefreshNeeded=true;
   SyncProxyModeSelection();
   UpdateNativeStatus();
   _connectionFeedback.Text="Устройство привязано. Нажмите «Включить прокси Windows», чтобы использовать его.";
  }
  void RefreshManagedRoute() {
   _managedBridgeRefreshNeeded=false;
   SyncProxyModeSelection();
   SyncRouteCheckboxes();
   RestartRescueBridge();
   UpdateNativeStatus();
   _connectionFeedback.Text=_bridgePort>0?"Устройство привязано. Общий маршрут Dagami включён.":"Устройство привязано. Не удалось запустить локальный мост. Откройте журнал.";
  }
  Panel BuildAdvancedSettings(){
   var page=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(16)};
   var rows=new FlowLayoutPanel{Location=new Point(16,16),AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.TopDown,WrapContents=false};
   rows.Controls.Add(FluentLabel("Параметры запуска",14,true));
   _useProxyCheckBox=new CheckBox{Name="UseProxyCheckBox",Text="Использовать выбранный прокси",AutoSize=true,Checked=ConfigManager.Instance.UseProxy};
   _useProxyCheckBox.CheckedChanged+=(s,e)=>ApplyRouteFlagsChange(_useProxyCheckBox.Checked,ConfigManager.Instance.UseDagamiDns);
   rows.Controls.Add(_useProxyCheckBox);
   AddNativeButton(rows,"Записать переменные прокси Windows",ApplyWindowsProxyEnvironment);
   AddNativeButton(rows,"Восстановить обычный интернет",()=>OpenRecovery(false));
   AddNativeButton(rows,"Удалить Dagami",()=>OpenRecovery(true));
   _startWithWindows=new CheckBox{Text="Запускать Dagami Agent Proxy вместе с Windows",AutoSize=true,Enabled=false};_startupStatus=FluentLabel("",9,false);rows.Controls.Add(_startWithWindows);rows.Controls.Add(_startupStatus);
   _startWithWindows.CheckedChanged+=(s,e)=>ApplyStartupCheckboxChange(_startWithWindows.Checked);
   rows.Controls.Add(_prepareAntigravity);
   rows.Controls.Add(FluentLabel("Экспериментальный режим соединения",13,true));
   _dpiModeBox=new ComboBox{Width=450,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Режим десинхронизации DPI"};
   _dpiModeBox.Items.AddRange(new object[]{
    "TLS Record Split + разделение TCP-записи",
    "Разделение TLS-записи по SNI",
    "Разделение TCP-записи по SNI",
    "Внешний движок (запускается отдельно)",
    "Выключено (только EDNS0 Padding без фрагментации)"
   });
   _dpiModeBox.SelectedIndex=DpiModeIndex(ConfigManager.Instance.DpiDesyncMode); PreventAccidentalScroll(_dpiModeBox);
   rows.Controls.Add(_dpiModeBox);
   rows.Controls.Add(_dnsObfuscation);
   var save=new FlowLayoutPanel{Width=520,Height=44,WrapContents=false};AddNativeButton(save,"Сохранить параметры",()=>{if(!SaveNativeSettings())return;_appFeedback.Text="Параметры сохранены.";});rows.Controls.Add(save);
   _wholeNetworkDns=new CheckBox{Text="Шифровать DNS всей сети на выбранных адаптерах",AutoSize=true};rows.Controls.Add(_wholeNetworkDns);
   _dnsNetworkAdapters=new CheckedListBox{Width=520,Height=100,Visible=false,CheckOnClick=true,AccessibleName="Адаптеры для шифрованного DNS всей сети"};
   rows.Controls.Add(_dnsNetworkAdapters);_wholeNetworkDns.CheckedChanged+=(s,e)=>{
    _dnsNetworkAdapters.Visible=_wholeNetworkDns.Checked;
    if(_wholeNetworkDns.Checked&&!_preview)try{var selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(SystemDnsAdapter item in _dnsNetworkAdapters.CheckedItems)selected.Add(item.Guid);_dnsNetworkAdapters.Items.Clear();foreach(var item in SystemDnsManager.Adapters())_dnsNetworkAdapters.Items.Add(item,selected.Contains(item.Guid));}
    catch(Exception error){MessageBox.Show(this,"Не удалось обновить список подключений: "+error.GetType().Name,"DNS",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
   };
   rows.Controls.Add(new Label{Size=new Size(520,52),ForeColor=FluentTheme.Muted,Text="Выбор адаптеров вступает в силу при включении DNS в Windows. Виртуальные адаптеры отмечены [VPN/TUN]."});
   page.Controls.Add(rows);return page;
  }

  void ApplyWindowsProxyEnvironment() {
   if(_preview)return;
   if(MessageBox.Show(this,"Записать адрес локального моста в переменные прокси вашей учётной записи Windows? Программы, использующие эти переменные, будут зависеть от запущенного Dagami.",
     "Переменные прокси Windows",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
   if(!SaveNativeSettings())return;
   string address=GetIdeProxyUrl();
   try { ProxyEngine.ApplySystemEnvironment(address); }
   catch(Exception error) {_connectionFeedback.Text=error.Message;return;}
   _connectionFeedback.Text=Environment.GetEnvironmentVariable("HTTP_PROXY",EnvironmentVariableTarget.User)==address
    &&Environment.GetEnvironmentVariable("HTTPS_PROXY",EnvironmentVariableTarget.User)==address
     ?"Переменные прокси Windows обновлены. Перезапустите терминал, чтобы он их прочитал."
     :"Не удалось подтвердить запись переменных прокси Windows.";
  }

  void RunLiveDnsProbe(){
   if(_probingDnsAddresses||_preview)return;
   string selected=DnsDraftSpec();
   if(string.IsNullOrWhiteSpace(selected)){_dnsCheckStatus.Text="Введите адрес DNS или выберите провайдера.";return;}
   _probingDnsAddresses=true;
   _checkDnsButton.Enabled=false;
   _dnsReport.Clear();
   _dnsCheckStatus.Text="Обновляем адреса и отправляем DNS-запрос…";
   System.Threading.ThreadPool.QueueUserWorkItem(state=>{
    string summary,report;
    try{
     DnsProviders.Initialize(null,false);
     DnsProviders.Refresh();
     summary=DnsProviders.ProbeConfigured(selected,out report);
    }catch(Exception ex){
     summary="Проверку DNS не удалось завершить. Проверьте адрес и повторите.";
     report=ex.GetType().Name;
    }
    try{BeginInvoke(new Action(()=>{
     _probingDnsAddresses=false;
     _checkDnsButton.Enabled=!_nativeBusy;
     if(string.Equals(selected,DnsDraftSpec(),StringComparison.OrdinalIgnoreCase)){
      _dnsCheckStatus.Text=summary;
      _dnsReport.Text=report;
     }else _dnsCheckStatus.Text="Источник изменился. Проверьте новый выбор.";
     Logger.Log("[DNS Probe] "+summary);
    }));}catch(InvalidOperationException){}
   });
  }

  void ImportDnsMobileConfig(){
   using(var picker=new OpenFileDialog{Title="Выберите профиль DNS (.mobileconfig)",Filter="Профили Apple DNS (*.mobileconfig;*.plist;*.xml)|*.mobileconfig;*.plist;*.xml|Все файлы (*.*)|*.*",CheckFileExists=true}){
    if(picker.ShowDialog(this)!=DialogResult.OK)return;
    byte[] bytes=File.ReadAllBytes(picker.FileName);
    var endpoints=DnsProviders.ParseCustomProfile(bytes);
    if(endpoints==null||endpoints.Length==0)throw new InvalidOperationException("В профиле не найдено публичных адресов DNS.");
    var first=endpoints[0];
    var addrs=new List<string>();
    foreach(var ep in endpoints)if(!addrs.Contains(ep.Address))addrs.Add(ep.Address);
    string spec=first.Protocol=="TLS"?"tls://"+first.Host+(first.Port!=853?":"+first.Port:"")+"#"+string.Join(",",addrs.ToArray()):
     "https://"+first.Host+(first.Port!=443?":"+first.Port:"")+(string.IsNullOrEmpty(first.Path)?"/dns-query":first.Path)+"#"+string.Join(",",addrs.ToArray());
    _dnsQuickPresetBox.SelectedIndex=BuiltInDnsPresets.Length-1;
    _dnsCustomSource.Text=spec;
    _dnsScopeStatus.Text="Профиль загружен. Нажмите «Применить для приложений», чтобы сохранить.";
   }
  }
  Panel BuildFlatConnectionPage(Panel connection, Panel advanced){
   var host=new FluentPageHost{Dock=DockStyle.Fill,AutoScroll=true,BackColor=FluentTheme.Background};
   var rows=new FluentLayout{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=3,Margin=Padding.Empty};
   rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
   var advancedHeight=new RowStyle(SizeType.Absolute,0);
   var connectionHeight=new RowStyle(SizeType.Absolute,318);
   rows.RowStyles.Add(connectionHeight);
   rows.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
   rows.RowStyles.Add(advancedHeight);
   var options=new FluentButton{Name="AdvancedConnectionButton",Text="Дополнительные настройки ▾",AutoSize=true,Margin=new Padding(12,0,0,0),Anchor=AnchorStyles.Left};
   bool expanded=false;
   var content=advanced.Controls[0];advanced.AutoScroll=false;
   Action fit=()=>{
    if(host.ClientSize.Width>0) {
     int required=_measureConnectionCard(host.ClientSize.Width);
     if(connectionHeight.Height!=required)connectionHeight.Height=required;
    }
    int height=expanded?content.Height+36:0;
    if(advancedHeight.Height!=height)advancedHeight.Height=height;
   };
   host.ClientSizeChanged+=(s,e)=>fit();
   _connectionRouteStatus.TextChanged+=(s,e)=>fit();
   foreach(var option in new[]{_ownProxyMode,_keyProxyMode,_paidProxyMode,_publicProxyMode})
    option.CheckedChanged+=(s,e)=>{if(option.Checked)fit();};
   _connectionFeedback.TextChanged+=(s,e)=>fit();
   content.SizeChanged+=(s,e)=>fit();
   options.Click+=(s,e)=>{
    expanded=!expanded;
    rows.SuspendLayout();
    try {
     advanced.Visible=expanded;
     options.Text=expanded?"Скрыть дополнительные настройки ▴":"Дополнительные настройки ▾";
     fit();
    } finally {rows.ResumeLayout(true);}
    if(expanded&&!_startupStatusLoaded){_startupStatusLoaded=true;ReadStartupState();}
   };
   advanced.Visible=false;
   rows.Controls.Add(connection,0,0);rows.Controls.Add(options,0,1);rows.Controls.Add(advanced,0,2);host.Controls.Add(rows);fit();return host;
  }
  Panel BuildDnsPage(){
   var host=new FluentPageHost{Dock=DockStyle.Fill,AutoScroll=true,BackColor=FluentTheme.Background};
   var page=new FluentLayout{Dock=DockStyle.Top,Height=634,ColumnCount=1,RowCount=3,Padding=new Padding(4,4,8,4)};
   page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
   foreach(int height in new[]{220,246,160})page.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
   var appRows=DnsCard(page,0,30,31,30,32,37,34);
   appRows.Controls.Add(FluentLabel("DNS для запуска через Dagami",15,true),0,0);
   _dnsDraftEnabled=new CheckBox{Name="DnsForAppsEnabled",Text="Использовать DNS для поддерживаемых доменов",AutoSize=true};
   appRows.Controls.Add(_dnsDraftEnabled,0,1);
   _dnsQuickPresetBox=new ComboBox{Name="DnsProviderChoice",Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Провайдер DNS для приложений"};
   foreach(var preset in BuiltInDnsPresets)_dnsQuickPresetBox.Items.Add(preset[0]);
   PreventAccidentalScroll(_dnsQuickPresetBox);
   appRows.Controls.Add(_dnsQuickPresetBox,0,2);
   _dnsCustomSource=new TextBox{Name="DnsSourceField",Dock=DockStyle.Fill,AccessibleName="Адрес DNS или URL DoH/DoT"};
   appRows.Controls.Add(_dnsCustomSource,0,3);
   var appActions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty};
   var apply=AddNativeButton(appActions,"Применить для приложений",SaveDnsPreference);apply.Name="ApplyAppDnsButton";apply.Primary=true;
   AddNativeButton(appActions,"Импорт профиля…",ImportDnsMobileConfig);
    AddNativeButton(appActions,"Каталог DNS…",OpenDnsCatalogue).Name="OpenDnsCatalogueButton";
   appRows.Controls.Add(appActions,0,4);
   _dnsScopeStatus=new Label{Name="AppDnsScopeStatus",Dock=DockStyle.Fill,ForeColor=FluentTheme.Muted};
   appRows.Controls.Add(_dnsScopeStatus,0,5);
   _dnsQuickPresetBox.SelectedIndexChanged+=(s,e)=>{
    if(_changingDnsPreference)return;
    int index=_dnsQuickPresetBox.SelectedIndex;
    if(index>=0&&index<BuiltInDnsPresets.Length-1)_dnsCustomSource.Text=DnsDraftSpecForDisplay(index,ConfigManager.Instance.DnsHost);
    else _dnsCustomSource.Text=DnsPresetIndex(ConfigManager.Instance.DnsHost)==index?ConfigManager.Instance.DnsHost:"";
    _dnsCustomSource.ReadOnly=index!=BuiltInDnsPresets.Length-1;
    MarkDnsDraftChanged();
   };
   _dnsDraftEnabled.CheckedChanged+=(s,e)=>MarkDnsDraftChanged();
   _dnsCustomSource.TextChanged+=(s,e)=>MarkDnsDraftChanged();
   SyncDnsDraft();

   var checkRows=DnsCard(page,1,31,31,38,27,91);
   checkRows.Controls.Add(FluentLabel("Проверка DNS",15,true),0,0);
   checkRows.Controls.Add(new Label{Dock=DockStyle.Fill,ForeColor=FluentTheme.Muted,Text="Запрос IPv4 для "+DnsProviders.ProbeDomain+". Результат показывает, отвечает ли DNS."},0,1);
   var reportActions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty};
   _checkDnsButton=AddNativeButton(reportActions,"Обновить и проверить DNS",RunLiveDnsProbe);
   _checkDnsButton.Name="CheckDnsButton";_checkDnsButton.Primary=true;
   AddNativeButton(reportActions,"Сравнить DNS",()=>ShowFluentPage(5));
   AddNativeButton(reportActions,"Где сохраняется…",ShowDnsStorage);
   checkRows.Controls.Add(reportActions,0,2);
   _dnsCheckStatus=new Label{Name="DnsCheckStatus",Dock=DockStyle.Fill,ForeColor=FluentTheme.Muted,Text="Выберите источник выше и нажмите «Обновить и проверить DNS»."};
   checkRows.Controls.Add(_dnsCheckStatus,0,3);
   _dnsReport=new TextBox{Name="DnsProbeReport",Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,AccessibleName="Результаты проверки DNS по адресам"};
   checkRows.Controls.Add(_dnsReport,0,4);

   var systemRows=DnsCard(page,2,29,34,38,33);
   systemRows.Controls.Add(FluentLabel("DNS в Windows",15,true),0,0);
   systemRows.Controls.Add(new Label{Dock=DockStyle.Fill,ForeColor=FluentTheme.Muted,Text="Включает локальную службу DNS для ИИ-доменов в Windows. Требуются права администратора."},0,1);
   var windowsActions=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty};
   _encryptedDnsAction=AddNativeButton(windowsActions,"Включить DNS в Windows",ToggleEncryptedDns);
   AddNativeButton(windowsActions,"Ручная настройка…",()=>OpenSystemDns(false)).Name="ManualDnsButton";
   AddNativeButton(windowsActions,"Сброс DNS и правил…",()=>OpenSystemDns(true)).Name="ResetDnsNrptButton";
   systemRows.Controls.Add(windowsActions,0,2);
   _dnsOverview=new Label{Name="WindowsDnsStatus",Dock=DockStyle.Fill,ForeColor=FluentTheme.Muted};
   systemRows.Controls.Add(_dnsOverview,0,3);
   host.Controls.Add(page);return host;
  }

  FluentLayout DnsCard(FluentLayout page,int row,params int[] heights){
   var card=new FluentCard{Dock=DockStyle.Fill,Padding=new Padding(12,9,12,9),Margin=new Padding(0,0,0,8)};
   var rows=new FluentLayout{Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,Margin=Padding.Empty};
   rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
   foreach(int height in heights)rows.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
   card.Controls.Add(rows);page.Controls.Add(card,0,row);return rows;
  }

  void ShowDnsStorage(){
   MessageBox.Show(this,
    "Выбранный DNS для приложений\r\n"+ConfigManager.Instance.SettingsPath+
     "\r\n\r\nПроверенные адреса провайдеров\r\n"+DnsProviders.CataloguePath+
     "\r\n\r\nОбщий каталог DNS\r\n"+Path.Combine(Path.GetDirectoryName(DnsProviders.CataloguePath),"dns-shared-catalogue.json")+
    "\r\n\r\nЖурнал проверки\r\n"+Logger.LogFilePath+
    "\r\n\r\nНастройки службы DNS Windows\r\n"+Path.Combine(DnsServiceHost.DirectoryPath,"dns-custom.json")+
    "\r\n\r\nКопия настроек Windows для восстановления\r\n"+Path.Combine(SystemDnsManager.StoreRoot,"state.json"),
    "Где Dagami сохраняет данные",MessageBoxButtons.OK,MessageBoxIcon.Information);
  }

  string DnsDraftSpec(){
   int index=_dnsQuickPresetBox.SelectedIndex;
   return index>=0&&index<BuiltInDnsPresets.Length-1?BuiltInDnsPresets[index][1]:_dnsCustomSource.Text.Trim();
  }

  void MarkDnsDraftChanged(){
   if(_changingDnsPreference)return;
   _dnsDraftDirty=true;
   _dnsScopeStatus.Text="Нажмите «Применить для приложений», чтобы сохранить выбор.";
   if(_dnsReport!=null&&!_probingDnsAddresses){
    _dnsReport.Clear();
    _dnsCheckStatus.Text="Нажмите «Обновить и проверить DNS» для этого источника.";
   }
   }

  void OpenDnsCatalogue(){
    if(_preview)return;
    using(var dialog=new Form{Text="Каталог DNS",ClientSize=new Size(520,296),Padding=new Padding(12),
        StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false}) {
     var rows=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3};
     rows.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
     rows.RowStyles.Add(new RowStyle(SizeType.Percent,100));
     rows.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
     var status=new Label{Dock=DockStyle.Fill};
     var list=new ListBox{Dock=DockStyle.Fill,AccessibleName="DNS-провайдеры с проверенными адресами"};
     var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
     var select=new Button{Text="Выбрать",AutoSize=true,DialogResult=DialogResult.OK,Enabled=false};
     var refresh=new Button{Text="Обновить каталог",AutoSize=true};
     var close=new Button{Text="Закрыть",AutoSize=true,DialogResult=DialogResult.Cancel};
     Action show=()=>{
      var previous=list.SelectedItem as CatalogueProvider;
      var options=DnsCatalogue.Options();
      list.Items.Clear();list.Items.AddRange(options);
      int index=previous==null?-1:Array.FindIndex(options,provider=>provider.Id==previous.Id);
      list.SelectedIndex=index;
      status.Text=DnsCatalogue.Status;
     };
     list.SelectedIndexChanged+=(sender,e)=>select.Enabled=list.SelectedIndex>=0;
     refresh.Click+=async (sender,e)=>{
      refresh.Enabled=false;
      status.Text="Загружаем каталог и проверяем DNS…";
      await System.Threading.Tasks.Task.Run((Action)DnsProviders.RefreshSharedCatalogue);
      if(dialog.IsDisposed||dialog.Disposing)return;
      show();
      refresh.Enabled=true;
     };
     buttons.Controls.AddRange(new Control[]{select,refresh,close});
     rows.Controls.Add(status,0,0);rows.Controls.Add(list,0,1);rows.Controls.Add(buttons,0,2);
     dialog.Controls.Add(rows);dialog.AcceptButton=select;dialog.CancelButton=close;
     show();
     ShowThemedDialog(dialog);
     if(dialog.DialogResult!=DialogResult.OK)return;
     var choice=list.SelectedItem as CatalogueProvider;
     if(choice==null)return;
     _dnsQuickPresetBox.SelectedIndex=BuiltInDnsPresets.Length-1;
     _dnsCustomSource.Text=choice.Url;
     _dnsDraftEnabled.Checked=true;
    }
  }

  void SyncDnsDraft(){
   var config=ConfigManager.Instance;
   _changingDnsPreference=true;
   try{
    int index=DnsPresetIndex(config.DnsHost);
    _dnsQuickPresetBox.SelectedIndex=index;
    _dnsDraftEnabled.Checked=config.UseDagamiDns;
    _dnsCustomSource.ReadOnly=index!=BuiltInDnsPresets.Length-1;
    _dnsCustomSource.Text=DnsDraftSpecForDisplay(index,config.DnsHost);
   }finally{_changingDnsPreference=false;}
  }

  static string DnsDraftSpecForDisplay(int index,string saved){
   if(index==1)return DnsProviders.MagicDnsAuthority;
   return index<BuiltInDnsPresets.Length-1?BuiltInDnsPresets[index][1]:saved;
  }
  void OpenSystemDns(bool reset){
   if(_preview)return;
   using(var dialog=new SystemDnsForm(_dnsBox.Text.Trim(),reset,false))ShowThemedDialog(dialog);
   _nextDnsUiRead=DateTime.MinValue;UpdateNativeStatus();
  }
  void SaveDnsPreference(){
   if(_preview)return;
   string dns=DnsDraftSpec();
   if(!DnsProviders.IsValidSpec(dns)){_dnsScopeStatus.Text="Введите корректный DNS или выберите провайдера.";return;}
   bool enabled=_dnsDraftEnabled.Checked;
   var config=ConfigManager.Instance;
   bool routeChanged=dns!=config.DnsHost||enabled!=config.UseDagamiDns;
   if(routeChanged&&!EnsureSessionsStoppedForRouteChange())return;
   if(routeChanged){
    config.ChangeConnection(cfg=>{cfg.DnsHost=dns;cfg.UseDagamiDns=enabled;});
    _dnsBox.Text=dns;
    SyncRouteCheckboxes();
    if(HasConfiguredConnection(config.LastProxy,enabled,config.UseProxy)||_bridgePort>0){
     RestartRescueBridge(_bridgePort>0?_bridgePort:53200,true);
     ReconcileAutomaticWindowsProxy();
    }
   }
   _dnsDraftDirty=false;
   UpdateNativeStatus();
  }
  void UpdateDnsPage(){
   if(_dnsOverview==null)return;
   var config=ConfigManager.Instance;
   if(!_dnsDraftDirty&&!_dnsQuickPresetBox.DroppedDown){
    SyncDnsDraft();
    _dnsScopeStatus.Text=!config.UseDagamiDns?"DNS для приложений выключен.":
     config.UseProxy&&ManagedAccess.IsProfile(config.LastProxy)?"DNS сохранён. При прокси по ключу адреса разрешает шлюз.":
     !_preview&&_bridgePort<=0?"DNS сохранён. Локальный мост сейчас остановлен.":
     "DNS включён для поддерживаемых доменов при запуске через Dagami.";
   }
   if(!_preview&&DateTime.UtcNow>=_nextDnsUiRead){
    _encryptedDnsActive=SystemDnsManager.EncryptedDnsActive();
    _encryptedDnsRunning=_encryptedDnsActive&&DnsServiceHost.IsRunning();
    _windowsDnsStatus=SystemDnsManager.BriefStatus();
    _nextDnsUiRead=DateTime.UtcNow.AddSeconds(3);
   }
   string nextActionText=_encryptedDnsActive?"Восстановить прежний DNS":
    _wholeNetworkDns.Checked?"Включить на адаптерах":"Включить DNS для ИИ";
   if(_encryptedDnsAction.Text!=nextActionText)_encryptedDnsAction.Text=nextActionText;
   _dnsOverview.Text=_encryptedDnsActive?
    (_encryptedDnsRunning?"Windows использует локальную службу Dagami на 127.0.0.1.":"Служба DNS остановлена. Восстановите прежние параметры и включите DNS снова."):
    "DNS Windows — "+(_windowsDnsStatus??"режим выключен")+".";
  }
  void ToggleEncryptedDns(){
   if(_preview)return;
   if(_dnsDraftDirty&&!_encryptedDnsActive){_dnsOverview.Text="Сначала примените выбранный DNS в верхнем блоке.";return;}
   string configuredDns=ConfigManager.Instance.DnsHost;
   var request=new SystemDnsRequest{JobId=Guid.NewGuid().ToString("N"),Operation=_encryptedDnsActive?"Restore":"Apply",Server="127.0.0.1",EncryptedStub=true,CustomUpstreamSpec=_encryptedDnsActive?null:DnsCatalogue.ServiceSpec(configuredDns),Preset="Development",UseNrpt=true,ChangeAdapters=false,ReplaceExisting=false,KeepExternalChanges=true,ReplaceActiveSetup=true,Adapters=new SystemDnsAdapter[0]};
   if(!_encryptedDnsActive&&_wholeNetworkDns.Checked){var selected=new List<SystemDnsAdapter>();foreach(SystemDnsAdapter adapter in _dnsNetworkAdapters.CheckedItems)selected.Add(adapter);if(selected.Count==0){MessageBox.Show(this,"Выберите адаптеры в «Настройки → Дополнительно».","DNS",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}request.ChangeAdapters=true;request.Adapters=selected.ToArray();}
   _nativeBusy=true;SetNativeButtonsEnabled(false);_dnsOverview.Text="Проверяем службу и сеть. Для записи может потребоваться UAC…";
   System.Threading.ThreadPool.QueueUserWorkItem(state=>{string message;try{message=SystemDnsManager.Execute(request);}catch(Exception error){message=error.Message;}try{BeginInvoke(new Action(()=>{_nativeBusy=false;SetNativeButtonsEnabled(true);_nextDnsUiRead=DateTime.MinValue;UpdateDnsPage();_dnsOverview.Text=message;Logger.Log("[Encrypted DNS] "+message);}));}catch(InvalidOperationException){}});
  }
 }
}
