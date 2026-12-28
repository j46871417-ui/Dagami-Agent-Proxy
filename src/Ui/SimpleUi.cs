using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DevProxyApp {
 public partial class MainForm {
  Label _dnsOverview,_dnsCheckStatus,_dnsScopeStatus;
  TextBox _dnsReport,_dnsCustomSource;
  Label _connectionRouteStatus;
  TextBox _connectionFeedback;
  Func<int,int> _measureConnectionCard;
  FluentButton _managedRouteAction, _windowsProxyAction;
  FluentButton _autoAiRouteButton,_replaceAutoProxy,_replaceAutoDns;
  AiRoute[] _verifiedReserves=new AiRoute[0];
  string _verifiedReserveScope;
  DateTime _verifiedReserveUntil;
  AiRoute _lastAutomaticRoute;
  string _lastAutomaticService,_lastAutomaticDnsState;
  CheckBox _automaticRecovery,_pinAiRoute;
  TableLayoutPanel _routeReadinessRow;
  Label _routeReadiness;
  FluentButton _routeLaunch;
  string _readinessService;
  bool _restartReadyTarget;
  System.Windows.Forms.Timer _recoveryTimer;
  CancellationTokenSource _recoveryProbe;
  readonly Dictionary<string,DateTime> _recoveryRejectedRoutes=new Dictionary<string,DateTime>();
  LocalProxyBridge _observedRecoveryRoute;
  string _observedRecoveryService;
  int _recoveryFailures;
  DateTime _nextRecoveryCheck;
  int _failedRecoverySearches;
  string _recoveryWaitingService;
  bool _automaticSearchRunning;
  CancellationTokenSource _autoAiSearchCancellation,_publicProxySearchCancellation;
  bool _stopPublicProxySearch;
  ComboBox _autoAiService,_autoAiDuration;
  CheckBox _autoAiPublic,_autoAiSystemProxy;
  bool _lastAutomaticUsedSystemProxy,_allAiPartial;
  static int _allPublicOffset;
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
   AddNativeButton(manualActions,"Внешний VPN / прокси",ConfigureExternalClient).Name="ExternalClientProfileButton";
   AddNativeButton(manualActions,"Резервный HTTPS-прокси",ConfigureAutomaticHttpsReserve);
   AddNativeButton(manualActions,"Найти локальный прокси",FindLocalProxy).Name="FindLocalProxyButton";
   _replaceAutoProxy=AddNativeButton(manualActions,"Сменить прокси",()=>RetryAutomaticRoute(false));
   _replaceAutoProxy.Name="ReplaceAutomaticProxyButton";
   _replaceAutoProxy.Visible=false;
   _replaceAutoDns=AddNativeButton(manualActions,"Сменить DNS",()=>RetryAutomaticRoute(true));
   _replaceAutoDns.Name="ReplaceAutomaticDnsButton";
   _replaceAutoDns.Visible=false;
   AddNativeButton(manualActions,"Подключить private.dagami.best",ConnectPrivateDagamiDirect).Name="PrivateDagamiDirectButton";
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
   var action=_autoAiRouteButton=AddNativeButton(row,"Подключить все ИИ‑сервисы",FindAutomaticAiRoute,
    ()=>_autoAiSearchCancellation!=null);
   action.Name="AutomaticAiRouteButton";
   action.Primary=true;
   var bold=new Font(Font,FontStyle.Bold);
   action.Font=bold;
   action.Disposed+=(sender,e)=>bold.Dispose();
   _autoAiService=new ComboBox{Name="AutomaticAiService",DropDownStyle=ComboBoxStyle.DropDownList,Width=112,
    Margin=new Padding(0,5,8,0),AccessibleName="ИИ-сервисы для автоматического подбора"};
   _autoAiService.Items.Add(AutomaticAiRoute.AllServices);
   _autoAiService.Items.AddRange(AutomaticAiRoute.Services);
   _autoAiService.SelectedIndex=0;
   _autoAiService.SelectedIndexChanged+=(s,e)=>{
    if(_recoveryProbe!=null)_recoveryProbe.Cancel();
    UpdateAutomaticAiScope();
    RouteReadiness(null,AllAiSelected?"Общий маршрут через прокси Windows":"Маршрут выбранного сервиса ещё не проверен");
   };
   PreventAccidentalScroll(_autoAiService);
   row.Controls.Add(_autoAiService);
   _autoAiPublic=new CheckBox{Name="AutomaticAiAllowPublic",Text="Публичные прокси",AutoSize=true,
    ForeColor=Color.FromArgb(233,240,255),BackColor=Color.Transparent,Margin=new Padding(0,8,0,0),
    AccessibleDescription="Если другие маршруты не подходят, проверить сторонние прокси из открытого списка."};
   row.Controls.Add(_autoAiPublic);
   _autoAiDuration=new ComboBox{Name="AutomaticAiSearchDuration",DropDownStyle=ComboBoxStyle.DropDownList,Width=118,
    Margin=new Padding(8,0,0,0),AccessibleName="Лимит времени подбора",
    AccessibleDescription="60 секунд, 120 секунд или перебор доступных маршрутов без общего лимита времени."};
   _autoAiDuration.Items.AddRange(new object[]{
    (AutomaticAiRoute.SearchTimeout/1000)+" с",
    (AutomaticAiRoute.ExtendedSearchTimeout/1000)+" с",
    "Без ограничений"
   });
   _autoAiDuration.SelectedIndex=0;
   PreventAccidentalScroll(_autoAiDuration);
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
    int port = _bridgePort > 0 ? _bridgePort : 53200;
    BrowserExtensionManager.ExtractFiles(BrowserExtensionManager.ExtensionDir, port, true);
    try { BrowserExtensionManager.ExtractFiles(BrowserExtensionManager.LegacyExtensionDir, port, false); } catch (IOException) { }
    string directory = BrowserExtensionManager.ExtensionDir;

    var detected = BrowserExtensionManager.DetectBrowsers();
    string baseInstructions =
     "Расширение Dagami Proxy v" + BrowserExtensionManager.Version + " готово.\r\n" +
     "1. Выберите нужный браузер в списке ниже.\r\n" +
     "2. Нажмите «Установить / обновить в выбранный» — изменение коснётся ТОЛЬКО этого браузера (без перезаписи остальных).\r\n" +
     "3. Полностью перезапустите выбранный браузер.\r\n" +
     "Для Opera / Opera GX или ручной установки откройте страницу расширений, включите «Режим разработчика», нажмите «Загрузить распакованное» и выберите папку ниже.\r\n\r\n" +
     "Папка расширения:\r\n" + directory;

    using (var dialog = new Form {
     Text = "Расширение Dagami Proxy " + BrowserExtensionManager.Version,
     ClientSize = new Size(680, 360),
     StartPosition = FormStartPosition.CenterParent,
     MinimizeBox = false,
     MaximizeBox = false,
     FormBorderStyle = FormBorderStyle.FixedDialog,
     ShowInTaskbar = false,
     Padding = new Padding(12)
    }) {
     var text = new TextBox {
      Text = baseInstructions,
      Multiline = true,
      ReadOnly = true,
      Dock = DockStyle.Fill,
      ScrollBars = ScrollBars.Vertical,
      AccessibleName = "Статус и инструкция по установке расширения"
     };
     var browsers = new ComboBox {
      DropDownStyle = ComboBoxStyle.DropDownList,
      Width = 320,
      AccessibleName = "Браузер для установки или обновления расширения"
     };
     Action refreshList = () => {
      int prev = browsers.SelectedIndex;
      browsers.Items.Clear();
      foreach (var b in detected) browsers.Items.Add(b);
      if (detected.Count > 0) browsers.SelectedIndex = prev >= 0 && prev < detected.Count ? prev : 0;
     };
     refreshList();

     var autoUpdateChk = new CheckBox {
      Text = "Автоматически обновлять уже установленное расширение при запуске Dagami",
      AutoSize = true,
      Checked = BrowserExtensionManager.AutoUpdateEnabled,
      Dock = DockStyle.Bottom,
      Padding = new Padding(0, 6, 0, 4)
     };
     autoUpdateChk.CheckedChanged += (s, a) => { BrowserExtensionManager.AutoUpdateEnabled = autoUpdateChk.Checked; };

     var browserRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
     var installBtn = new FluentButton { Text = "Установить / обновить в выбранный", AutoSize = true, Primary = true, Enabled = detected.Count > 0 };
     var uninstallBtn = new Button { Text = "Удалить из выбранного", AutoSize = true, Enabled = detected.Count > 0 };
     var updateAllBtn = new Button { Text = "Обновить установленные", AutoSize = true, Enabled = detected.Count > 0 };
     installBtn.Click += (s, a) => {
      if (browsers.SelectedIndex < 0) return;
      var target = detected[browsers.SelectedIndex];
      try {
       string msg = BrowserExtensionManager.InstallOrUpdateBrowser(target, port);
       try { Clipboard.SetText(directory); } catch (System.Runtime.InteropServices.ExternalException) { }
       refreshList();
       text.Text = msg + "\r\n\r\n" + baseInstructions;
       _connectionFeedback.Text = msg;
      } catch (Exception ex) {
       MessageBox.Show(dialog, ex.Message, "Установка расширения", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
     };
     uninstallBtn.Click += (s, a) => {
      if (browsers.SelectedIndex < 0) return;
      var target = detected[browsers.SelectedIndex];
      try {
       string msg = BrowserExtensionManager.UninstallFromBrowser(target);
       refreshList();
       text.Text = msg + "\r\n\r\n" + baseInstructions;
       _connectionFeedback.Text = msg;
      } catch (Exception ex) {
       MessageBox.Show(dialog, ex.Message, "Удаление расширения", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
     };
     updateAllBtn.Click += (s, a) => {
      var notes = BrowserExtensionManager.AutoUpdateInstalled(port, true);
      detected = BrowserExtensionManager.DetectBrowsers();
      refreshList();
      string msg = notes.Count > 0
       ? string.Join("\r\n", notes)
       : "Все браузеры, где расширение уже зарегистрировано, уже на версии " + BrowserExtensionManager.Version + ".";
      text.Text = msg + "\r\n\r\n" + baseInstructions;
      _connectionFeedback.Text = msg;
     };
     browserRow.Controls.Add(browsers);
     browserRow.Controls.Add(installBtn);

     var actionRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, WrapContents = false };
     var openBtn = new Button { Text = "Открыть страницу расширений", AutoSize = true, Enabled = detected.Count > 0 };
     openBtn.Click += (s, a) => {
      if (browsers.SelectedIndex < 0) return;
      var target = detected[browsers.SelectedIndex];
      try {
       System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target.ExePath, target.ExtensionsPage) { UseShellExecute = false });
       try { Clipboard.SetText(directory); } catch (System.Runtime.InteropServices.ExternalException) { }
      } catch (Exception ex) {
       MessageBox.Show(dialog, ex.Message, "Открыть расширения", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
     };
     actionRow.Controls.Add(openBtn);
     actionRow.Controls.Add(uninstallBtn);
     actionRow.Controls.Add(updateAllBtn);

     var buttons = new FlowLayoutPanel {
      Dock = DockStyle.Bottom, Height = 44,
      FlowDirection = FlowDirection.RightToLeft,
      WrapContents = false, Padding = new Padding(0, 8, 0, 0)
     };
     var close = new Button { Text = "Закрыть", AutoSize = true, DialogResult = DialogResult.Cancel };
     buttons.Controls.Add(close);
     Action<string, string> addCopy = (label, value) => {
      var button = new Button { Text = label, AutoSize = true };
      button.Click += (s, a) => {
       try { Clipboard.SetText(value); }
       catch (System.Runtime.InteropServices.ExternalException) {
        MessageBox.Show(dialog, "Буфер обмена занят. Попробуйте ещё раз.", "Копирование", MessageBoxButtons.OK, MessageBoxIcon.Information);
       }
      };
      buttons.Controls.Add(button);
     };
     addCopy("Копировать инструкцию", baseInstructions);
     addCopy("Копировать путь", directory);

     dialog.Controls.Add(text);
     dialog.Controls.Add(browserRow);
     dialog.Controls.Add(actionRow);
     dialog.Controls.Add(autoUpdateChk);
     dialog.Controls.Add(buttons);
     dialog.CancelButton = close;
     ShowThemedDialog(dialog);
    }
   } catch (Exception error) {
    _connectionFeedback.Text = "Не удалось подготовить расширение. " + error.Message;
   }
  }

  void ConnectPrivateDagamiDirect() {
   if (_preview || _nativeBusy || _routeChangeInProgress || _updatePreparing) return;
   var saved = PrivateDagamiAccess.Load();
   using (var dialog = new Form {
    Text = "Подключение private.dagami.best",
    ClientSize = new Size(560, 290),
    StartPosition = FormStartPosition.CenterParent,
    MinimizeBox = false, MaximizeBox = false,
    FormBorderStyle = FormBorderStyle.FixedDialog,
    ShowInTaskbar = false, Padding = new Padding(16)
   }) {
    var info = new Label {
     Dock = DockStyle.Top, Height = 48,
     Text = "Вставьте код доступа (кабинет private.dagami.best), персональный HTTPS-прокси или DoH-ссылку.\r\nОтдельный прокси подписки и DNS будут получены автоматически и подключены напрямую."
    };
    var input = new TextBox {
     Dock = DockStyle.Top, MaxLength = 2048,
     UseSystemPasswordChar = true,
     AccessibleName = "Код, прокси или DoH-ссылка private.dagami.best",
     Text = saved != null ? (!string.IsNullOrEmpty(saved.CabinetCode) ? saved.CabinetCode : (!string.IsNullOrEmpty(saved.ProxyUrl) ? saved.ProxyUrl : (saved.DohUrl ?? ""))) : ""
    };
    var showChk = new CheckBox {
     Text = "Показать введённое значение", AutoSize = true, Dock = DockStyle.Top
    };
    showChk.CheckedChanged += (s, a) => { input.UseSystemPasswordChar = !showChk.Checked; };

    var status = new TextBox {
     Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
     ScrollBars = ScrollBars.Vertical,
     Text = saved != null
      ? "Сохранено ранее:\r\nDNS: " + PrivateDagamiAccess.Mask(saved.DohUrl) +
        (string.IsNullOrEmpty(saved.ProxyUrl) ? "\r\nПрокси: не задан (работа через Smart DNS)" : "\r\nПрокси: " + PrivateDagamiAccess.Mask(saved.ProxyUrl))
      : "Адрес ещё не сохранён."
    };

    var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
    var connectBtn = new FluentButton { Text = "Получить и подключить", AutoSize = true, Primary = true };
    var openSiteBtn = new Button { Text = "Открыть кабинет", AutoSize = true };
    var clearBtn = new Button { Text = "Очистить", AutoSize = true, Enabled = saved != null };
    var closeBtn = new Button { Text = "Закрыть", AutoSize = true, DialogResult = DialogResult.Cancel };
    row.Controls.AddRange(new Control[] { connectBtn, openSiteBtn, clearBtn, closeBtn });

    openSiteBtn.Click += (s, a) => {
     try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PrivateDagamiAccess.BaseUrl) { UseShellExecute = true }); }
     catch (Exception ex) { status.Text = "Не удалось открыть браузер: " + ex.Message; }
    };
    clearBtn.Click += (s, a) => {
     PrivateDagamiAccess.Clear();
     input.Text = "";
     clearBtn.Enabled = false;
     status.Text = "Сохранённые данные private.dagami.best удалены.";
    };
    connectBtn.Click += async (s, a) => {
     string val = input.Text.Trim();
     if (val.Length == 0) {
      status.Text = "Введите код или DoH-ссылку с https://private.dagami.best/.";
      input.Focus();
      return;
     }
     connectBtn.Enabled = input.Enabled = clearBtn.Enabled = false;
     status.Text = "Запрашиваем настройки с private.dagami.best…";
     try {
      var res = await System.Threading.Tasks.Task.Run(() => PrivateDagamiAccess.Connect(val, false));
      if (dialog.IsDisposed || dialog.Disposing) return;
      if (!res.Ok) {
       status.Text = res.Status;
       return;
      }
      if (!EnsureSessionsStoppedForRouteChange()) {
       status.Text = "Остановите активные сессии и повторите подключение.";
       return;
      }
      PrivateDagamiAccess.ApplyToConfig(res.DohUrl, res.ProxyUrl, res.FallbackProxyUrl);
      if (_dnsBox != null && !string.IsNullOrEmpty(res.DohUrl)) _dnsBox.Text = res.DohUrl;
      if (_dnsEnabled != null) _dnsEnabled.Checked = string.IsNullOrEmpty(res.ProxyUrl) && !string.IsNullOrEmpty(res.DohUrl);
      if (_proxyBox != null && !string.IsNullOrEmpty(res.ProxyUrl)) _proxyBox.Text = res.ProxyUrl;
      SyncProxyModeSelection();
      UpdateNativeStatus();
      string appliedMsg = res.Status +
       (string.IsNullOrEmpty(res.DohUrl) ? "" : "\r\nDNS: " + PrivateDagamiAccess.Mask(res.DohUrl)) +
       (string.IsNullOrEmpty(res.ProxyUrl) ? "" : "\r\nПрокси: " + PrivateDagamiAccess.Mask(res.ProxyUrl)) +
       (string.IsNullOrEmpty(res.FallbackProxyUrl) ? "" : "\r\nРезерв: " + PrivateDagamiAccess.Mask(res.FallbackProxyUrl));
      _connectionFeedback.Text = appliedMsg;
      status.Text = appliedMsg;
      StartPrivateDagamiBridge(res, appliedMsg);
      dialog.DialogResult = DialogResult.OK;
      dialog.Close();
     } finally {
      if (!dialog.IsDisposed && !dialog.Disposing) {
       connectBtn.Enabled = input.Enabled = true;
       clearBtn.Enabled = PrivateDagamiAccess.HasSaved();
      }
     }
    };

    dialog.Controls.Add(status);
    dialog.Controls.Add(showChk);
    dialog.Controls.Add(input);
    dialog.Controls.Add(info);
    dialog.Controls.Add(row);
    dialog.AcceptButton = connectBtn;
    dialog.CancelButton = closeBtn;
    ShowThemedDialog(dialog);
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
   _windowsProxyAction.Text = _publicProxySearchCancellation!=null ? "Отменить поиск" :
     enabled ? "Выключить прокси Windows" : "Включить прокси Windows";
   _connectionRouteStatus.Text = routeState + "  ·  " + status+
    (_rescueBridge!=null&&_rescueBridge.IsHttpsReserveInUse?"  ·  Новые туннели через резерв":"");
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

  void ConfigureExternalClient() {
   if(_preview||_nativeBusy||_findingPublicProxy||_routeChangeInProgress)return;
   var config=ConfigManager.Instance;
   using(var dialog=new Form{Text="Внешний VPN или прокси",StartPosition=FormStartPosition.CenterParent,
    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,
    AutoScaleMode=AutoScaleMode.Font,ClientSize=new Size(490,315)}) {
    var client=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Location=new Point(12,12),Width=466,AccessibleName="Внешний клиент"};
    client.Items.AddRange(ApplicationRuntime.ExternalClients);
    var addressLabel=new Label{AutoSize=true,Text="Локальный адрес внешнего клиента",Location=new Point(12,48)};
    var address=new TextBox{MaxLength=2048,Location=new Point(12,72),Width=466,AccessibleName=addressLabel.Text};
    var customDns=new CheckBox{Text="DoH / DoT для этого профиля",AutoSize=true,Location=new Point(12,106)};
    var dns=new TextBox{MaxLength=1024,Location=new Point(12,132),Width=466,AccessibleName="Адрес DoH или DoT"};
    var scope=new Label{Location=new Point(12,164),Size=new Size(466,50)};
    var status=new Label{Location=new Point(12,219),Size=new Size(466,52)};
    var test=new Button{Text="Проверить порт",AutoSize=true,Location=new Point(12,279)};
    var https=new Button{Text="Проверить HTTPS",AutoSize=true,Location=new Point(122,279)};
    var save=new Button{Text="Сохранить и выбрать",AutoSize=true,Location=new Point(249,279)};
    var cancel=new Button{Text="Отмена",DialogResult=DialogResult.Cancel,Location=new Point(401,279)};
    bool testing=false;
    CancellationTokenSource checkLifetime=null;
    dialog.FormClosed+=(sender,args)=>{if(checkLifetime!=null)checkLifetime.Cancel();};
    Func<ExternalClientPreset> selected=()=> (ExternalClientPreset)client.SelectedItem;
    Action refresh=()=>{
     bool local=selected().Id!="vpn";
     addressLabel.Enabled=address.Enabled=local&&!testing;
     dns.Enabled=customDns.Checked&&!testing;
     test.Enabled=local&&!testing;
     https.Enabled=!testing;
     scope.Text=customDns.Checked
      ?(local?"Dagami запрашивает DNS через сеть Windows. HTTPS к выбранным сервисам идёт через внешний прокси по полученному IP.":
       "Dagami отправляет DoH / DoT через сеть Windows для выбранных сервисов.")
      :(local?"Имена для туннелей HTTPS разрешает внешний прокси.":"Подключение и DNS используют текущую сеть Windows / VPN.");
    };
    client.SelectedIndexChanged+=(s,e)=>{
     var preset=selected();
     var profile=config.SavedExternalProfile(preset.Id);
     address.Text=profile==null?preset.Address:profile.Proxy;
     address.UseSystemPasswordChar=address.Text.Contains("@");
     dns.Text=profile==null?"":profile.Dns??"";
     customDns.Checked=dns.Text.Length>0;
     status.Text=preset.Id=="vpn"?"Подключите VPN или TUN во внешнем клиенте.":
      "Сверьте протокол и порт с настройками выбранного клиента.";
     refresh();
    };
    address.TextChanged+=(s,e)=>address.UseSystemPasswordChar=address.Text.Contains("@");
    customDns.CheckedChanged+=(s,e)=>refresh();
    Func<bool,System.Threading.Tasks.Task> check=async checkHttps=>{
     ExternalConnectionProfile profile;
     try {
      if(checkHttps&&customDns.Checked&&string.IsNullOrWhiteSpace(dns.Text))throw new ArgumentException("Укажите адрес DoH или DoT.");
      profile=ApplicationRuntime.ExternalProfile(selected().Id,address.Text,checkHttps&&customDns.Checked?dns.Text:null,_bridgePort);
     } catch(ArgumentException error) {status.Text=error.Message;return;}
     string service=AllAiSelected?"Gemini":_autoAiService.SelectedItem as string??"Gemini";
     testing=true;client.Enabled=save.Enabled=customDns.Enabled=false;refresh();
     status.Text=checkHttps?"Проверяем HTTPS для "+service+"…":"Проверяем локальный порт…";
     try {
      string result;
      if(checkHttps)using(checkLifetime=new CancellationTokenSource(15000)) {
       var token=checkLifetime.Token;
       var elapsed=System.Diagnostics.Stopwatch.StartNew();
       bool resolve=profile.Dns!=null;
       var route=new AiRoute("Профиль внешнего клиента",profile.Proxy,profile.Dns);
       string failure=await System.Threading.Tasks.Task.Run(()=>AutomaticAiRoute.Probe(route,service,token,resolve),token);
       result=failure==null?service+" · HTTPS доступен · "+elapsed.ElapsedMilliseconds+" мс":BugReports.Clean(failure);
      } else {
       bool open=await System.Threading.Tasks.Task.Run(()=>ApplicationRuntime.ExternalPortOpen(profile.Proxy));
       result=open?"Порт открыт. Нажмите «Проверить HTTPS», чтобы проверить сам прокси.":
        "Порт недоступен. Запустите клиент и сверьте его локальный адрес.";
      }
      if(!dialog.IsDisposed)status.Text=result;
     } catch(OperationCanceledException) {
      if(!dialog.IsDisposed)status.Text="Истёк лимит проверки HTTPS.";
     } catch(Exception error) {
      if(!dialog.IsDisposed)status.Text=BugReports.Clean(error.Message);
     } finally {
      checkLifetime=null;
      if(!dialog.IsDisposed){testing=false;client.Enabled=save.Enabled=customDns.Enabled=true;refresh();}
     }
    };
    test.Click+=async (s,e)=>await check(false);
    https.Click+=async (s,e)=>await check(true);
    save.Click+=(s,e)=>{
     try {
      if(customDns.Checked&&string.IsNullOrWhiteSpace(dns.Text))throw new ArgumentException("Укажите адрес DoH или DoT.");
      config.SaveExternalProfile(selected().Id,address.Text,customDns.Checked?dns.Text:null,_bridgePort);
      dialog.DialogResult=DialogResult.OK;
     } catch(ArgumentException error) {status.Text=error.Message;}
     catch(IOException error) {status.Text=error.Message;}
    };
    dialog.Controls.AddRange(new Control[]{client,addressLabel,address,customDns,dns,scope,status,test,https,save,cancel});
    dialog.AcceptButton=save;dialog.CancelButton=cancel;
    int index=Array.FindIndex(ApplicationRuntime.ExternalClients,preset=>preset.Id==config.SelectedExternalClient);
    client.SelectedIndex=Math.Max(index,0);
    if(dialog.ShowDialog(this)==DialogResult.OK) {
     SyncProxyModeSelection();
     _connectionFeedback.Text="Профиль выбран. Для Antigravity запустите автоподбор. Для системного подключения нажмите «Включить прокси Windows».";
    }
   }
  }

  string SessionHttpsReserve(ConfigManager config,string proxy,bool publicProxy) {
   return AiRoutePinned?null:config.HttpsReserveFor(proxy,publicProxy);
  }

  bool AiRoutePinned {get {return _pinAiRoute!=null&&_pinAiRoute.Checked;}}

  void RefreshRuntimeReserve(bool includePrivate=false) {
   var config=ConfigManager.Instance;
   if(_rescueBridge!=null&&_rescueAiRoute!=null)
    _rescueBridge.CurrentRoute.ConfigureHttpsReserve(_rescueBridge.CurrentRoute.RoutingPlan!=null?null:
     SessionHttpsReserve(config,_rescueAiRoute.Proxy,_rescueAiRoute.PublicProxy));
   if(!includePrivate)return;
   foreach(var active in _nativeSessions.Values) {
    if(!active.PrivateSupportsHttpsReserve||active.PrivateBridge==null||active.PrivateRoute==null)continue;
    var route=active.PrivateRoute;
    active.PrivateBridge.CurrentRoute.ConfigureHttpsReserve(SessionHttpsReserve(config,route.Proxy,route.PublicProxy));
   }
  }

  void ConfigureAutomaticHttpsReserve() {
   if(_preview||_nativeBusy||_findingPublicProxy||_routeChangeInProgress)return;
   var config=ConfigManager.Instance;
   using(var dialog=new Form{Text="Резервный HTTPS-прокси",StartPosition=FormStartPosition.CenterParent,
    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,
    AutoScaleMode=AutoScaleMode.Font,ClientSize=new Size(460,162)}) {
    var label=new Label{AutoSize=true,Text="Адрес HTTPS-прокси для автоподбора",Location=new Point(12,12)};
    var address=new TextBox{Text=config.AutomaticHttpsReserve??"",UseSystemPasswordChar=true,MaxLength=2048,
     Location=new Point(12,37),Width=436,AccessibleName=label.Text};
    var show=new CheckBox{Text="Показать адрес",AutoSize=true,Location=new Point(12,66)};
    show.CheckedChanged+=(s,e)=>address.UseSystemPasswordChar=!show.Checked;
    var failover=new CheckBox{Text="Переключать новые HTTPS-соединения при сбоях",AutoSize=true,
     Checked=config.AutomaticHttpsFailover,Location=new Point(12,95)};
    var hint=new Label{AutoSize=true,Text="Пустое поле удаляет резерв.",Location=new Point(12,134)};
    var save=new Button{Text="Сохранить",AutoSize=true,Location=new Point(274,126)};
    var cancel=new Button{Text="Отмена",DialogResult=DialogResult.Cancel,Location=new Point(371,126)};
    save.Click+=(s,e)=>{
     try {
      string proxy=string.IsNullOrWhiteSpace(address.Text)?null:
       ApplicationRuntime.NormalizeCustomProxy(address.Text,_bridgePort);
      config.SaveAutomaticHttpsReserve(proxy,failover.Checked);
      dialog.DialogResult=DialogResult.OK;
     } catch(ArgumentException error) {
      MessageBox.Show(dialog,error.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
     } catch(IOException error) {
      MessageBox.Show(dialog,error.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
     }
    };
    dialog.Controls.AddRange(new Control[]{label,address,show,failover,hint,save,cancel});
    dialog.AcceptButton=save;dialog.CancelButton=cancel;dialog.ActiveControl=address;
    if(dialog.ShowDialog(this)==DialogResult.OK) {
     RefreshRuntimeReserve();
     _connectionFeedback.Text=config.AutomaticHttpsReserve==null?"Резервный HTTPS-прокси удалён.":
      config.AutomaticHttpsFailover?"HTTPS-резерв включён для новых туннелей при сетевых сбоях.":
      "Резервный HTTPS-прокси сохранён для автоподбора.";
    }
   }
  }

  string ManualProxyAddress() {
   return string.IsNullOrWhiteSpace(_proxyBox.Text)?"direct":ApplicationRuntime.NormalizeCustomProxy(_proxyBox.Text,_bridgePort);
  }

  async void ToggleWindowsProxy() {
   if(_publicProxySearchCancellation!=null){
    _stopPublicProxySearch=true;
    _windowsProxyAction.Enabled=false;
    _publicProxySearchCancellation.Cancel();
    _connectionFeedback.Text="Отменяем поиск публичного прокси…";
    return;
   }
   if(_preview||_findingPublicProxy||_routeChangeInProgress||_nativeBusy||_updatePreparing)return;
   PublicProxyScan publicScan=null;
   CancellationTokenSource publicSearch=null;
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
     if(!ManagedAccess.HasActiveDevice()) {
      string savedPaid = mode=="paid" ? PrivateDagamiAccess.SavedPaidProxyReserve() : null;
      if(!string.IsNullOrEmpty(savedPaid)) {
       proxy = savedPaid;
       mode = "custom";
      } else {
       var keyResult=OpenManagedKey(false);
       if(keyResult!=DialogResult.OK)return;
       if(_lastKeyActivatedPrivateBest)return;
      }
     }
    } else if(mode=="public") {
     _findingPublicProxy=true;
     SetNativeButtonsEnabled(false);
     publicSearch=_publicProxySearchCancellation=new CancellationTokenSource(AutomaticAiRoute.SearchTimeout);
     _stopPublicProxySearch=false;
     _windowsProxyAction.Text="Отменить поиск";
     _windowsProxyAction.Enabled=true;
     _requireGemini.Enabled=false;
     bool gemini=_requireGemini.Checked;
     _connectionFeedback.Text="Загружаем список публичных прокси…";
     showPublicProgress=true;
     var progress=new Progress<PublicProxyScan>(scan=>{
      if(showPublicProgress&&!publicSearch.IsCancellationRequested&&!IsDisposed&&!Disposing&&!_exitRequested)
       _connectionFeedback.Text=scan.Details();
     });
     publicScan=await System.Threading.Tasks.Task.Run(()=>PublicProxyCandidates.Find(gemini,progress,publicSearch.Token),publicSearch.Token);
     showPublicProgress=false;
     publicSearch.Token.ThrowIfCancellationRequested();
     _publicProxySearchCancellation=null;
     _windowsProxyAction.Enabled=false;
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
    if(!IsDisposed&&!Disposing){
     _connectionFeedback.Text=error is OperationCanceledException&&publicSearch!=null
      ?(_stopPublicProxySearch?"Поиск публичного прокси отменён.":"Поиск публичного прокси завершён по лимиту времени.")
      :BugReports.Clean(error.Message)+(publicScan==null?"":"\r\n"+publicScan.Details());
    }
   } finally {
    showPublicProgress=false;
    _publicProxySearchCancellation=null;
    if(publicSearch!=null)publicSearch.Dispose();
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
   var profile=config.SelectedExternalProfile(mode,proxy);
    string dns=profile==null?null:profile.Dns;
    bool scopedDns=dns!=null;
    bool changed=!config.UseProxy||proxy!=config.LastProxy||config.UseDagamiDns!=scopedDns||
        (scopedDns&&(!config.ActiveExternalDns||config.DnsHost!=dns))||
       config.PublicProxySelected!=(mode=="public")||((mode=="key"||mode=="paid")&&_managedBridgeRefreshNeeded);
   if(!changed&&_rescueBridge!=null&&_rescueBridge.ServesSelectivePac) {
    if(useWindowsProxy)WindowsSelectiveProxy.Enable(_bridgePort);
   } else {
    if(!EnsureSessionsStoppedForRouteChange())return false;
    LocalProxyBridge candidate=new LocalProxyBridge();
    try {
     if(!candidate.StartProfile(0,proxy,dns,scopedDns))throw new IOException("Не удалось запустить локальный мост для выбранного прокси.");
     if(useWindowsProxy)WindowsSelectiveProxy.Enable(candidate.BoundPort);
     try {
       bool clearedLaunchRoute = false;
       config.ChangeConnection(settings=>{
        settings.CustomProxy=mode=="custom"?proxy:config.SelectedProxyAddress;
        settings.LastProxy=proxy;
        settings.ActiveAutomaticHttpsReserve=false;
        settings.PublicProxySelected=mode=="public";
        settings.UseProxy=true;
        settings.UseDagamiDns=scopedDns;
        settings.ActiveExternalDns=scopedDns;
        if(scopedDns)settings.DnsHost=dns;
        settings.SetProxySelectionDraft(mode,settings.CustomProxy,_requireGemini.Checked);
        clearedLaunchRoute = settings.ClearAntigravityLaunchRouteInPlace();
       });
       if(clearedLaunchRoute)Logger.Log("[Antigravity] Сохранённый автоподбором маршрут сброшен после ручной смены подключения.");
     } catch {if(useWindowsProxy)WindowsSelectiveProxy.Disable();throw;}
     var previous=_rescueBridge;
     _rescueBridge=candidate;
     _bridgePort=candidate.BoundPort;
      _rescueAiRoute=new AiRoute("Текущий маршрут",proxy,dns,mode=="public");
      candidate=null;
     if(mode=="key"||mode=="paid")_managedBridgeRefreshNeeded=false;
     if(previous!=null)previous.Dispose();
    } finally {if(candidate!=null)candidate.Dispose();}
   }
   RefreshRuntimeReserve();
    SyncProxyModeSelection();
    _dnsBox.Text=config.DnsHost;
    SyncRouteCheckboxes();
    _connectionFeedback.Text=useWindowsProxy
    ?"Выбранный прокси включён для запуска через Dagami и поддерживаемых приложений Windows. Оставьте Dagami запущенным."
    :"Выбран системный маршрут. Прокси Windows выключен.";
    return true;
  }

  async void FindLocalProxy() {
   if(_preview||_nativeBusy||_routeChangeInProgress||_findingPublicProxy||_updatePreparing)return;
   var cfg=ConfigManager.Instance;
   string service=AllAiSelected?"Antigravity":_autoAiService.SelectedItem as string??"Antigravity";
   var ports=new HashSet<int>{_bridgePort};
   foreach(var session in _nativeSessions.Values)
    if(session.PrivateBridge!=null)ports.Add(session.PrivateBridge.BoundPort);
   var candidates=ApplicationRuntime.LocalProxyCandidates(cfg,ports)
    .ToArray();
   _nativeBusy=true;
   SetNativeButtonsEnabled(false);
   AutomaticAiFeedback("Проверяем сохранённые адреса и известные порты на этом компьютере…");
   try {
    using(var deadline=new CancellationTokenSource(60000)) {
     var token=deadline.Token;
     var found=await Task.Run(()=>ApplicationRuntime.OpenLocalProxyCandidates(candidates,token),token);
     if(IsDisposed||Disposing||_exitRequested)return;
     if(found.Length==0) {
      AutomaticAiFeedback("На проверенных локальных портах прокси не найден. Проверьте, что внешний клиент запущен.");
      return;
     }
     var routes=new[]{new AiRoute("Системный маршрут / VPN","direct",null)}.Concat(found.Select(candidate=>candidate.Route)).ToArray();
     var reports=await Task.Run(()=>AutomaticAiRoute.CompareCandidates(routes,service,token),token);
     if(IsDisposed||Disposing||_exitRequested)return;
     var usable=found.Where((candidate,index)=>reports[index+1].Failure==null).ToArray();
     string details=string.Join("\r\n\r\n",reports.Select(report=>report.Report));
     AutomaticAiFeedback(usable.Length==0?"Локальные прокси не прошли HTTPS-проверку":"Найдено рабочих локальных прокси: "+usable.Length,details);
     if(usable.Length>0)ChooseLocalProxy(cfg,usable);
    }
   } catch(OperationCanceledException) {
    if(!IsDisposed&&!Disposing)AutomaticAiFeedback("Истёк лимит поиска локального прокси.");
   } catch(Exception error) {
    if(!IsDisposed&&!Disposing)AutomaticAiFeedback(BugReports.Clean(error.Message));
   } finally {
    _nativeBusy=false;
    if(!IsDisposed&&!Disposing)SetNativeButtonsEnabled(true);
   }
  }

  void ChooseLocalProxy(ConfigManager cfg,LocalProxyCandidate[] candidates) {
   using(var dialog=new Form{Text="Рабочие локальные прокси",StartPosition=FormStartPosition.CenterParent,
    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,
    AutoScaleMode=AutoScaleMode.Font,ClientSize=new Size(510,112),Padding=new Padding(12)}) {
    var choices=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Локальный прокси"};
    choices.Items.AddRange(candidates.Select(candidate=>candidate.Route.Name).ToArray());
    choices.SelectedIndex=0;
    var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,FlowDirection=FlowDirection.RightToLeft,Height=34};
    var cancel=new Button{Text="Закрыть",AutoSize=true,DialogResult=DialogResult.Cancel};
    var save=new Button{Text="Сохранить профиль",AutoSize=true,DialogResult=DialogResult.OK};
    buttons.Controls.AddRange(new Control[]{cancel,save});
    dialog.Controls.Add(choices);dialog.Controls.Add(buttons);dialog.AcceptButton=save;dialog.CancelButton=cancel;
    FluentTheme.Apply(dialog,FluentTheme.IsDark);
    if(dialog.ShowDialog(this)!=DialogResult.OK)return;
    var selected=candidates[choices.SelectedIndex];
    cfg.SaveExternalProfile(selected.Preset.Id,selected.Route.Proxy,selected.Route.Dns,_bridgePort);
    SyncProxyModeSelection();
    _connectionFeedback.Text="Локальный прокси сохранён. Запустите автоподбор или включите прокси Windows.";
   }
  }

  void RememberAutomaticResult(AiRoute route,string service,bool systemProxy=false) {
   _lastAutomaticRoute=route;
   _lastAutomaticService=service;
   _lastAutomaticUsedSystemProxy=systemProxy;
   _replaceAutoProxy.Visible=true;
   _replaceAutoDns.Visible=!ManagedAccess.IsProfile(route.Proxy);
   _replaceAutoDns.Enabled=_replaceAutoProxy.Enabled=!_nativeBusy;
  }

  void RetryAutomaticRoute(bool changeDns) {
   var route=_lastAutomaticRoute;
   if(route==null||_preview||_nativeBusy||_routeChangeInProgress||_findingPublicProxy||_updatePreparing)return;
   if(changeDns&&ManagedAccess.IsProfile(route.Proxy))return;
   var cfg=ConfigManager.Instance;
   var current=_lastAutomaticUsedSystemProxy?_rescueAiRoute:
    _lastAutomaticService=="Antigravity"?cfg.AntigravityLaunchRoute():
    new AiRoute("Текущий маршрут",cfg.UseProxy?cfg.EffectiveProxy:null,cfg.UseDagamiDns?cfg.DnsHost:null);
   if(current==null||current.SearchKey!=route.SearchKey) {
    AutomaticAiFeedback("Профиль уже изменён. Запустите новый подбор.");
    _replaceAutoDns.Visible=_replaceAutoProxy.Visible=false;
    return;
   }
   FindAutomaticAiRoute(_lastAutomaticService,null,null,explicitSearch:true,retry:route,changeDns:changeDns,
    useSystemProxy:_lastAutomaticUsedSystemProxy);
  }

  Control BuildRouteReadiness() {
   var row=_routeReadinessRow=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,BackColor=Color.Transparent};
   row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
   row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
   _routeReadiness=new Label{Name="RouteReadinessStatus",Text=AllAiSelected?"Общий маршрут через прокси Windows":"Маршрут ещё не проверен",Dock=DockStyle.Fill,
    ForeColor=Color.White,BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Margin=Padding.Empty};
   var hint=new ToolTip();
   _routeReadiness.TextChanged+=(s,e)=>hint.SetToolTip(_routeReadiness,_routeReadiness.Text);
   _routeReadiness.Disposed+=(s,e)=>hint.Dispose();
   row.Controls.Add(_routeReadiness,0,0);
   _routeLaunch=AddNativeButton(row,"Запустить через Dagami",LaunchRouteTarget);
   _routeLaunch.Name="LaunchVerifiedRouteTarget";
   _routeLaunch.Margin=new Padding(8,0,0,0);
   _routeLaunch.Anchor=AnchorStyles.Right;
   row.SetColumn(_routeLaunch,1);
   row.SetRow(_routeLaunch,0);
   _routeLaunch.Visible=false;
   return row;
  }

  void RouteReadiness(string service,string status,bool offerLaunch=false,bool restart=false) {
   if(_routeReadiness==null||IsDisposed||Disposing)return;
   if(service!=null&&_autoAiService!=null&&!string.Equals(_autoAiService.SelectedItem as string,service,StringComparison.Ordinal))return;
   _readinessService=service;
   _restartReadyTarget=restart;
   _routeReadiness.Text=service==null?status:service+" · "+status;
   _routeLaunch.Text=restart?"Перезапустить через Dagami":"Запустить через Dagami";
   _routeLaunch.Visible=offerLaunch;

  }

  NativeSession RouteTargetSession(string service) {
   return _cachedTargets.Where(target=>AppDiagnosticService(target)==service)
    .Select(target=>{NativeSession active;return _nativeSessions.TryGetValue(target.Id,out active)?active:null;})
    .FirstOrDefault(item=>item!=null&&item.RunningProcess!=null);
  }

  void RouteReady(string service,NativeSession session) {
   if(session==null) {
    RouteReadiness(service,"маршрут проверен. Запустите приложение через Dagami",true);
   } else if(service=="Antigravity"&&session.ModelOutcome==AntigravityModelOutcome.Streaming&&session.ModelRouteObserved) {
    RouteReadiness(service,"получен ответ модели через Dagami");
   } else if(service=="Antigravity"&&session.ModelOutcome==AntigravityModelOutcome.RegionRejected&&!session.ModelRouteObserved) {
    RouteReadiness(service,"региональный отказ. Путь приложения через Dagami не подтверждён",true,true);
   } else {
    RouteReadiness(service,"можно повторить запрос. Ответ модели ещё не подтверждён");
   }
  }

  void LaunchRouteTarget() {
   if(_nativeBusy||_preview||_readinessService==null)return;
   var installed=_cachedTargets.Where(item=>item.IsInstalled&&AppDiagnosticService(item)==_readinessService).ToArray();
   if(installed.Length==0) {
    RouteReadiness(_readinessService,"добавьте установленное приложение в список");
    ShowFluentPage(0);
    return;
   }
   var selected=_targetList.SelectedItems.Count>0?(AppTarget)_targetList.SelectedItems[0].Tag:null;
   if(selected==null||!installed.Any(item=>item.Id==selected.Id)) {
    if(installed.Length!=1) {
     RouteReadiness(_readinessService,"выберите нужное приложение в списке и запустите через Dagami");
     ShowFluentPage(0);
     return;
    }
    selected=installed[0];
   }
   if(_restartReadyTarget&&_nativeSessions.ContainsKey(selected.Id)) {
    if(MessageBox.Show(this,"Сохраните работу. Перезапустить приложение, чтобы оно получило маршрут Dagami?",
      "Перезапуск приложения",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
    StopNativeSession(selected.Id);
   }
   RunNativeTarget(selected);
  }

  void SystemRouteReady(string service) {
   RouteReadiness(service,"прокси Windows проверен · можно пользоваться сервисом");
  }

  Control BuildAutomaticRecoveryControls() {
   var row=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,BackColor=Color.Transparent,Margin=Padding.Empty};
   row.Controls.Add(BuildAutomaticRecoveryToggle());
   var systemProxy=_autoAiSystemProxy=new CheckBox {
    Name="AutomaticAiSystemProxy",Text="Для всей Windows",AutoSize=true,BackColor=Color.Transparent,
    ForeColor=Color.White,Enabled=!_preview,Margin=new Padding(16,0,0,0),
    AccessibleDescription="Применять найденный маршрут через системный прокси Windows для поддерживаемых сервисов."
   };
   var tip=new ToolTip();
   tip.SetToolTip(systemProxy,systemProxy.AccessibleDescription);
   systemProxy.Disposed+=(s,e)=>tip.Dispose();
   systemProxy.CheckedChanged+=(s,e)=>{
    if(_recoveryProbe!=null)_recoveryProbe.Cancel();
    ResetAutomaticRecovery();
    if(_lastAutomaticRoute!=null&&_lastAutomaticUsedSystemProxy!=systemProxy.Checked)
     _replaceAutoDns.Visible=_replaceAutoProxy.Visible=false;
    RouteReadiness(null,systemProxy.Checked?"Следующий подбор применит маршрут в Windows":
     "Область действия изменена. Прокси Windows можно отключить в разделе «Подключение».");
    CheckAutomaticRecovery();
   };
   row.Controls.Add(systemProxy);
   _pinAiRoute=new CheckBox{Name="PinAutomaticAiRoute",Text="Закрепить",AccessibleName="Закрепить маршрут",AutoSize=true,
    BackColor=Color.Transparent,ForeColor=Color.White,Enabled=!_preview,Margin=new Padding(16,0,0,0),
    AccessibleDescription="До закрытия Dagami отключает автоматическую смену маршрута и HTTPS-резерв."};
   tip.SetToolTip(_pinAiRoute,_pinAiRoute.AccessibleDescription);
   _pinAiRoute.CheckedChanged+=(s,e)=>{
    if(_recoveryProbe!=null)_recoveryProbe.Cancel();
    ResetAutomaticRecovery();
    RefreshRuntimeReserve(includePrivate:true);
    AutomaticAiFeedback(AiRoutePinned?"Маршрут закреплён · автосмена выключена":"Закрепление снято");
    RouteReadiness(null,AiRoutePinned?"Автопроверка может обнаружить сбой, маршрут останется прежним":
     "Маршрут можно подобрать заново");
   };
   row.Controls.Add(_pinAiRoute);
   row.Controls.Add(_autoAiDuration);
   UpdateAutomaticAiScope();
   return row;
  }

  void ResetAutomaticRecovery() {
   _observedRecoveryRoute=null;
   _recoveryFailures=0;
   _failedRecoverySearches=0;
   _nextRecoveryCheck=DateTime.MinValue;
   _recoveryWaitingService=null;
  }

  CheckBox BuildAutomaticRecoveryToggle() {
   var toggle=_automaticRecovery=new CheckBox {
    Name="AutomaticRouteRecovery",Text="Автовосстановление",AccessibleName="Автоматически восстанавливать подключение",
    AutoSize=true,BackColor=Color.Transparent,ForeColor=Color.White,Enabled=!_preview,Margin=Padding.Empty
   };
   _recoveryTimer=new System.Windows.Forms.Timer{Interval=10000};
   _recoveryTimer.Tick+=(s,e)=>CheckAutomaticRecovery();
   toggle.Disposed+=(s,e)=>{_recoveryTimer.Dispose();if(_recoveryProbe!=null)_recoveryProbe.Cancel();};
   toggle.CheckedChanged+=(s,e)=>{
    _recoveryTimer.Enabled=toggle.Checked;
    _recoveryWaitingService=null;
    if(!toggle.Checked) {
     if(_recoveryProbe!=null)_recoveryProbe.Cancel();
     if(_automaticSearchRunning&&_autoAiSearchCancellation!=null)_autoAiSearchCancellation.Cancel();
     else if(_recoveryProbe!=null)RouteReadiness(null,"Автопроверка выключена");
     return;
    }
    ResetAutomaticRecovery();
    CheckAutomaticRecovery();
   };
   return toggle;
  }

  async void CheckAutomaticRecovery() {
   if(_preview||_automaticRecovery==null||!_automaticRecovery.Checked||_recoveryProbe!=null||
      _nativeBusy||_routeChangeInProgress||_findingPublicProxy||_updatePreparing||_exitRequested)return;
   var service=_autoAiService.SelectedItem as string;
   if(service==null||AllAiSelected)return;
   var wait=_nextRecoveryCheck-DateTime.UtcNow;
   if(wait>TimeSpan.Zero&&service==_observedRecoveryService) {
    if(service==_recoveryWaitingService)
     RouteReadiness(service,"рабочий маршрут не найден · повтор через "+Math.Ceiling(wait.TotalSeconds)+" с");
    return;
   }
   _recoveryWaitingService=null;
   bool systemProxy=_autoAiSystemProxy.Checked;
   var session=systemProxy?null:RouteTargetSession(service);
   if(session!=null&&service=="Antigravity") {
    var entry=_nativeSessions.FirstOrDefault(item=>item.Value==session);
    if(entry.Key!=null)PollAntigravityModel(entry.Key,session);
   }
   var owner=session!=null&&session.PrivateBridge!=null?session.PrivateBridge:_rescueBridge;
   var worker=owner==null?null:owner.CurrentRoute;
   var route=session==null||session.PrivateBridge==null?_rescueAiRoute:session.PrivateRoute??session.ModelRoute;
   if(worker!=_observedRecoveryRoute||service!=_observedRecoveryService) {
    _observedRecoveryRoute=worker;
    _observedRecoveryService=service;
    _recoveryFailures=0;
    _failedRecoverySearches=0;
   }
   var storedRoute=!systemProxy&&service=="Antigravity"&&session==null?ConfigManager.Instance.AntigravityLaunchRoute():null;
   if(storedRoute!=null)route=storedRoute;
   bool region=session!=null&&session.ModelRouteObserved&&session.ModelOutcome==AntigravityModelOutcome.RegionRejected;
   if(session!=null&&!session.ModelRouteObserved&&session.ModelOutcome==AntigravityModelOutcome.RegionRejected) {
    RouteReady(service,session);
    _nextRecoveryCheck=DateTime.UtcNow.AddSeconds(20);
    return;
   }
   if(session!=null&&session.ModelOutcome==AntigravityModelOutcome.AccountRejected) {
    AutomaticAiFeedback("Требуется проверить аккаунт Antigravity.");
    RouteReadiness(service,"проверьте вход и доступ аккаунта");
    _nextRecoveryCheck=DateTime.UtcNow.AddSeconds(30);
    return;
   }
   using(var check=new CancellationTokenSource()) {
    _recoveryProbe=check;
    try {
     RouteReadiness(service,"проверка маршрута — подождите");
     string failure=null;
     if(region)failure="подтверждён региональный отказ";
     else if(storedRoute!=null)
      failure=await Task.Run(()=>AutomaticAiRoute.ProbeWithinBudget(token=>
       AutomaticAiRoute.ProbeAntigravity(storedRoute,new HashSet<IPAddress>(),token),check.Token,false));
     else if(systemProxy) {
      if(worker==null||worker.BoundPort<=0||WindowsSelectiveProxy.ActiveUrl()!=SystemProxyUrl(worker.BoundPort))
       failure="системный прокси Dagami не действует";
      else failure=await AutomaticAiRoute.VerifySystem(service,worker.BoundPort,cancellation:check.Token);
     } else if(worker==null||worker.BoundPort<=0)failure="локальный мост недоступен";
     else failure=await Task.Run(()=>AutomaticAiRoute.ProbeWithinBudget(token=>service=="Antigravity"
      ?AutomaticAiRoute.VerifyAntigravity(worker,new HashSet<IPAddress>(),token)
      :AutomaticAiRoute.VerifyRunning(worker.BoundPort,service,worker.IsManagedRoute,token),check.Token,false));
     if(check.IsCancellationRequested||IsDisposed||Disposing||_exitRequested||!_automaticRecovery.Checked||_nativeBusy||
        systemProxy!=_autoAiSystemProxy.Checked||
        (owner!=null&&worker!=owner.CurrentRoute)||
        !string.Equals(_autoAiService.SelectedItem as string,service,StringComparison.Ordinal))return;
     if(failure==null) {
      _recoveryFailures=0;
      _failedRecoverySearches=0;
      if(systemProxy)SystemRouteReady(service);
      else {
       if(service=="Antigravity"&&session==null&&storedRoute==null&&route!=null)
        ConfigManager.Instance.SaveAntigravityLaunchRoute(route);
       RouteReady(service,session);
      }
      return;
     }
     if(!region&&worker!=null&&++_recoveryFailures<2) {
      AutomaticAiFeedback("Маршрут не прошёл проверку. Проверим его повторно.");
      RouteReadiness(service,"сбой маршрута — ждём повторной проверки");
      return;
     }
     Logger.Log("[Auto recovery] "+service+" · "+BugReports.Clean(failure));
     _nextRecoveryCheck=DateTime.UtcNow.AddSeconds(20);
     if(AiRoutePinned) {
      RouteReadiness(service,"сбой · маршрут закреплён");
      AutomaticAiFeedback("Маршрут закреплён · "+ShortRouteFailure(failure),BugReports.Clean(failure));
      return;
     }
     if(route!=null&&(!systemProxy||WindowsSelectiveProxy.ActiveUrl()==SystemProxyUrl(worker==null?0:worker.BoundPort)))
      _recoveryRejectedRoutes[RecoveryRouteKey(service,route,systemProxy)]=DateTime.UtcNow.AddMinutes(2);
     FindAutomaticAiRoute(service,region?route:null,region?session.ModelSmartDnsAddresses:null,
      explicitSearch:true,automatic:true,recoverySession:session,recoveryOwner:owner);
    } catch(OperationCanceledException) {
    } catch(Exception error) {
     if(!IsDisposed&&!Disposing) {
      AutomaticAiFeedback("Проверка маршрута прервана: "+error.GetType().Name);
      RouteReadiness(service,"ошибка проверки — будет повтор");
     }
     _nextRecoveryCheck=DateTime.UtcNow.AddSeconds(20);
    } finally {_recoveryProbe=null;}
   }
  }

  void FindAutomaticAiRoute() {
   if(_autoAiSearchCancellation!=null) {
    _autoAiRouteButton.Enabled=false;
    AutomaticAiFeedback("Отменяем подбор подключения…");
    _autoAiSearchCancellation.Cancel();
    return;
   }
   if(AllAiSelected)ConnectAllAiServices();
   else FindAutomaticAiRoute((string)_autoAiService.SelectedItem,null,null,explicitSearch:true);
  }

  bool AllAiSelected {get {return (string)_autoAiService.SelectedItem==AutomaticAiRoute.AllServices;}}

  void UpdateAutomaticAiScope() {
   _autoAiRouteButton.Text=AllAiSelected?
    (_allAiPartial?"Повторить для оставшихся":"Подключить все ИИ‑сервисы"):"Подобрать подключение";
   if(_autoAiSystemProxy!=null) {
    _autoAiSystemProxy.Visible=!AllAiSelected;
    _autoAiSystemProxy.Enabled=!_preview&&!_nativeBusy&&!AllAiSelected;
   }
   if(_automaticRecovery!=null)_automaticRecovery.Enabled=!_preview&&!_nativeBusy&&!AllAiSelected;
  }

  void ShowAllAiCoverage(AiServiceCoverage coverage,string note) {
   _allAiPartial=coverage.Count>0&&!coverage.AllPassed;
   string statuses=string.Join(" · ",AutomaticAiRoute.Services.Select((service,index)=>
    service+(coverage.Failures[index]==null?" ✓":" —")));
   RouteReadiness(null,statuses);
   Logger.Log("[All AI] Итог: "+coverage.Summary+" · "+BugReports.Clean(note));
   AutomaticAiFeedback(coverage.Summary+" · Подробности",note+"\r\n\r\n"+coverage.Details+
    "\r\n\r\nВход и ответы моделей проверьте в нужном сервисе.");
  }

  IEnumerable<AiRoute> AllAiCandidates(IEnumerable<AiRoute> configured,bool allowPublic,CancellationToken token) {
   var local=configured.ToArray();
   var seen=new HashSet<string>(StringComparer.Ordinal);
   foreach(var route in local.Take(5).Concat(PublicAiCandidates(local.Skip(5),allowPublic,token)))
    if(seen.Add(route.SearchKey))yield return route;
  }

  IEnumerable<AiRoute> PublicAiCandidates(IEnumerable<AiRoute> configured,bool allowPublic,CancellationToken token) {
   var remaining=configured.ToArray();
   IList<Uri> candidates=null;
   if(allowPublic&&!token.IsCancellationRequested) {
    try {candidates=PublicProxyCandidates.LoadCandidates(token);}
    catch(OperationCanceledException) {if(!token.IsCancellationRequested)throw;}
    catch(IOException error) {Logger.Trace("[All AI] "+error.GetType().Name);}
   }
   if(candidates==null||candidates.Count==0) {
    foreach(var route in remaining)yield return route;
    yield break;
   }
   int offset=Interlocked.Add(ref _allPublicOffset,16)-16;
   var window=AutomaticPublicRoutes.CandidateWindow(candidates,16,unchecked((uint)offset));
   for(int index=0;index<Math.Max(remaining.Length,window.Length);index++) {
    if(index<remaining.Length)yield return remaining[index];
    if(index<window.Length)yield return new AiRoute("Публичный прокси",window[index].GetLeftPart(UriPartial.Authority),null,true);
   }
  }

  async void ConnectAllAiServices() {
   if(_preview||_nativeBusy||_routeChangeInProgress||_findingPublicProxy||_updatePreparing)return;
   if(AiRoutePinned) {
    AutomaticAiFeedback("Снимите закрепление, чтобы подобрать другой маршрут.");
    return;
   }
   if(_recoveryProbe!=null)_recoveryProbe.Cancel();
   using(var cancel=new CancellationTokenSource()) {
    var token=cancel.Token;
    _nativeBusy=true;
    SetNativeButtonsEnabled(false);
    _autoAiSearchCancellation=cancel;
    _autoAiRouteButton.Text="Отменить подбор";
    _autoAiRouteButton.Enabled=true;
    _autoAiService.Enabled=_autoAiPublic.Enabled=_autoAiDuration.Enabled=_autoAiSystemProxy.Enabled=
     _pinAiRoute.Enabled=_automaticRecovery.Enabled=false;
    var history=new AiRouteSearchHistory();
    var config=ConfigManager.Instance;
    bool allowPublic=_autoAiPublic.Checked;
    try {
     if(!string.IsNullOrEmpty(config.LastLoadError))throw new IOException(config.LastLoadError);
     RouteReadiness(AutomaticAiRoute.AllServices,"Проверяем текущее подключение Windows");
     AutomaticAiFeedback("Проверяем HTTPS для всех сервисов…");
     var network=await Task.Run((Func<string>)WindowsNetworkProfile.CurrentKey,token);
     string pac=WindowsSelectiveProxy.ActiveUrl();
     var owner=_rescueBridge;
     var worker=owner==null?null:owner.CurrentRoute;
     int port=owner!=null&&pac==SystemProxyUrl(owner.BoundPort)?owner.BoundPort:0;
     var baseline=await AiServiceCoverage.VerifyWindows(port,token);
     Logger.Log("[All AI] До подбора: "+baseline.Summary+" · прошли: "+
      (baseline.Count==0?"—":baseline.PassedServices)+" · PAC Dagami: "+(port>0?"активен":"выключен"));
     Action requireNetwork=()=>WindowsNetworkProfile.RequireCurrent(network,WindowsNetworkProfile.CurrentKey);
     requireNetwork();
     if(baseline.AllPassed) {
      ShowAllAiCoverage(baseline,"Все сервисы уже доступны через текущее подключение Windows.");
      return;
     }
     bool hasKey=ManagedAccess.HasActiveDevice();
     var current=_rescueAiRoute;
     string custom=null;
     try {custom=ApplicationRuntime.NormalizeCustomProxy(_proxyBox.Text,_bridgePort);}
     catch(ArgumentException) {}
     string requestedDns=_dnsBox.Text;
     string dns=await Task.Run(()=>DnsProviders.IsValidSpec(requestedDns,token)?requestedDns.Trim():null,token);
     var external=config.ExternalProfileForDraft();
     var reserve=config.AutomaticHttpsReserve;
     var routes=AutomaticAiRoute.Candidates(AutomaticAiRoute.AllServices,current,hasKey,custom,dns,allowPublic,reserve);
     AutomaticAiRoute.IncludeSelectedManagedProfile(routes,config.SelectedProxyMode,hasKey);
     AutomaticAiRoute.IncludeExternalProfile(routes,external);
     var preferred=config.VerifiedNetworkRoute(network,AutomaticAiRoute.AllServices,true);
     if(preferred!=null&&(!preferred.PublicProxy||allowPublic)&&
        (preferred.PublicProxy||routes.Any(route=>route.SameRoute(preferred))))routes.Add(preferred);
     var ownPorts=new HashSet<int>{_bridgePort};
     foreach(var session in _nativeSessions.Values)
      if(session.PrivateBridge!=null)ownPorts.Add(session.PrivateBridge.BoundPort);
     AutomaticAiFeedback("Ищем запущенные локальные прокси…");
     var local=await Task.Run(()=>ApplicationRuntime.OpenLocalProxyCandidates(
      ApplicationRuntime.LocalProxyCandidates(config,ownPorts),token),token);
     if(IsDisposed||Disposing||_exitRequested)return;
     var preferredRoutes=AutomaticAiRoute.PreferredRoutes(preferred,current,custom,reserve,external,config.SelectedProxyMode)
      .Where(route=>routes.Any(candidate=>candidate.SameRoute(route)));
     var configured=preferredRoutes.Concat(local.Select(candidate=>candidate.Route))
      .Concat(routes.OrderBy(route=>route.UpstreamKey!="direct"?0:route.Dns==null?1:2))
      .Where(route=>(allowPublic||!route.PublicProxy)&&(hasKey||!ManagedAccess.IsProfile(route.Proxy)))
      .GroupBy(route=>route.SearchKey).Select(group=>group.First()).ToArray();
     RouteReadiness(AutomaticAiRoute.AllServices,baseline.Summary+" · ищем общий маршрут");
     Logger.Log("[All AI] Локальных прокси ответило: "+local.Length+" · вариантов: "+configured.Length+
      " · публичные прокси: "+(allowPublic?"включены":"выключены"));
     int checkedRoutes=0;
     var tested=new System.Collections.Concurrent.ConcurrentQueue<AiServiceCoverage.Candidate>();
     bool showProgress=true;
     IProgress<string> progress=new Progress<string>(message=>{
      if(showProgress&&!token.IsCancellationRequested&&!IsDisposed&&!Disposing&&!_exitRequested)
       AutomaticAiFeedback(message);
     });
     AiServiceCoverage.Candidate[] alternatives;
     using(var search=CancellationTokenSource.CreateLinkedTokenSource(token)) {
      search.CancelAfter(AutomaticAiRoute.SearchDuration(_autoAiDuration.SelectedIndex,false));
      alternatives=await Task.Run(()=>AiServiceCoverage.Find(AllAiCandidates(configured,allowPublic,search.Token),
       baseline,(route,attempt)=>{
        var coverage=AiServiceCoverage.Probe(route,attempt);
        tested.Enqueue(new AiServiceCoverage.Candidate(route,coverage));
        int checkedCount=Interlocked.Increment(ref checkedRoutes);
        progress.Report("Проверено маршрутов: "+checkedCount+" · последний: "+coverage.Count+
         " из "+AutomaticAiRoute.Services.Length+" сервисов");
        return coverage;
       },search.Token),token);
     }
     showProgress=false;
     token.ThrowIfCancellationRequested();
     if(IsDisposed||Disposing||_exitRequested)return;
     if(owner!=_rescueBridge||(owner!=null&&worker!=owner.CurrentRoute)||pac!=WindowsSelectiveProxy.ActiveUrl())
      throw new IOException("Подключение Windows изменилось. Запустите подбор заново.");
     string rejection=null;
     var previousPlan=port==0||worker==null?null:worker.RoutingPlan;
     var fallback=previousPlan!=null?previousPlan.Fallback:port>0&&current!=null?current:
      new AiRoute("Системный маршрут / VPN","direct",null);
     var plan=AiRoutePlan.Improve(fallback,previousPlan,baseline,tested);
     int commonCount=alternatives.Length==0?baseline.Count:alternatives[0].Coverage.Count;
     if(plan!=null&&(previousPlan!=null?plan.Expected.Count>=commonCount:plan.Expected.Count>commonCount)) {
      requireNetwork();
      AiServiceCoverage applied=null;
      try {
       Logger.Log("[All AI] Применяем маршруты по сервисам · "+plan.Expected.Summary);
       await ApplyAutomaticSystemProxy(plan.Fallback,AutomaticAiRoute.AllServices,history,token,requireNetwork,async candidatePort=>{
        applied=await AiServiceCoverage.VerifyWindows(candidatePort,token);
        return applied.Preserves(plan.Expected)?null:"После применения схемы часть сервисов потеряла доступ.";
       },plan);
       _verifiedReserves=new AiRoute[0];
       ShowAllAiCoverage(applied,"Прокси Windows включён. Сервисы могут использовать разные маршруты через один мост. "+
        "DNS применяется в соответствующем маршруте.\r\n\r\n"+plan.Describe());
       return;
      } catch(IOException error) {
       if(error is AutomaticNetworkChangedException||error is AutomaticRouteRollbackException)throw;
       rejection=BugReports.Clean(error.Message);
       Logger.Log("[All AI] Схема по сервисам не применена · "+rejection);
      }
     }
     foreach(var candidate in alternatives) {
      requireNetwork();
      AiServiceCoverage applied=null;
      try {
       Logger.Log("[All AI] Применяем: "+BugReports.Clean(candidate.Route.Name)+" · "+candidate.Coverage.Summary);
       await ApplyAutomaticSystemProxy(candidate.Route,AutomaticAiRoute.AllServices,history,token,requireNetwork,async candidatePort=>{
        applied=await AiServiceCoverage.VerifyWindows(candidatePort,token);
        return applied.Preserves(candidate.Coverage)?null:"После применения часть сервисов потеряла доступ.";
       });
      } catch(IOException error) {
       if(error is AutomaticNetworkChangedException||error is AutomaticRouteRollbackException)throw;
       rejection=BugReports.Clean(error.Message);
       Logger.Log("[All AI] Кандидат не применился · "+rejection);
       continue;
      }
      _verifiedReserves=new AiRoute[0];
      if(network!=null)try {
       config.RememberNetworkRoute(network,AutomaticAiRoute.AllServices,true,candidate.Route);
      } catch(IOException error) {Logger.Trace("[All AI] "+error.GetType().Name);}
      ShowAllAiCoverage(applied,"Применён общий маршрут. "+_automaticSystemSummary+
       " Системный DNS Windows не менялся.");
      return;
     }
     requireNetwork();
     ShowAllAiCoverage(baseline,rejection==null?
      "Проверено маршрутов: "+checkedRoutes+". Общий маршрут с лучшим покрытием не найден. Прокси и DNS Windows оставлены как были.":
      "Кандидат не применился. Подключение Windows восстановлено. "+rejection);
    } catch(OperationCanceledException) {
     if(!IsDisposed&&!Disposing&&!_exitRequested) {
      RouteReadiness(AutomaticAiRoute.AllServices,"Подбор отменён");
      AutomaticAiFeedback("Подбор для всех сервисов отменён.");
     }
    } catch(Exception error) {
     if(!IsDisposed&&!Disposing&&!_exitRequested) {
      RouteReadiness(AutomaticAiRoute.AllServices,error is AutomaticRouteRollbackException?
       "Откат требует внимания":"Подбор не завершён");
      AutomaticAiFeedback("Подбор не завершён · Подробности",BugReports.Clean(error.Message));
     }
    } finally {
     _nativeBusy=false;
     _autoAiSearchCancellation=null;
     if(!IsDisposed&&!Disposing&&!_exitRequested) {
      _autoAiService.Enabled=_autoAiPublic.Enabled=_autoAiDuration.Enabled=_pinAiRoute.Enabled=true;
      UpdateAutomaticAiScope();
      SetNativeButtonsEnabled(true);
      UpdateNativeStatus();
     }
    }
   }
  }

  void FindAntigravityRecoveryRoute(NativeSession session) {
   FindAutomaticAiRoute("Antigravity",session.ModelDnsFallback?null:session.ModelRoute,
    session.ModelSmartDnsAddresses,preferred:session.ModelRecoveryRoute);
  }

  async void FindAutomaticAiRoute(string service,AiRoute refused,IEnumerable<IPAddress> refusedAddresses,
   NativeSession backgroundSession=null,AiRoute preferred=null,bool explicitSearch=false,AiRoute retry=null,bool changeDns=false,
   bool automatic=false,NativeSession recoverySession=null,LocalProxyBridge recoveryOwner=null,bool? useSystemProxy=null) {
   bool background=backgroundSession!=null;
   bool antigravity=service=="Antigravity";
   bool systemProxy=!background&&explicitSearch&&(useSystemProxy??_autoAiSystemProxy.Checked);
   if(_preview||_nativeBusy||_routeChangeInProgress||_updatePreparing)return;
   if(AiRoutePinned) {
    if(!background&&!automatic)AutomaticAiFeedback("Снимите закрепление, чтобы подобрать другой маршрут.");
    return;
   }
   if(_findingPublicProxy) {
    AutomaticAiFeedback("Дождитесь окончания текущей проверки публичных прокси.");
    return;
   }
   if(!systemProxy&&!automatic&&!antigravity&&SystemDnsManager.HelperInProgress()){
    if(!background)AutomaticAiFeedback("Дождитесь результата предыдущей операции DNS.");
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
   var appRoute=antigravity?cfg.AntigravityLaunchRoute():null;
   DateTime now=DateTime.UtcNow;
   bool recovering=antigravity&&(refused!=null||refusedAddresses!=null||_antigravityRoutes.HasRecentRejection(now));
   var avoided=antigravity?_antigravityRoutes.RefusedSmartDnsAddresses(now):null;
   if(antigravity&&refusedAddresses!=null)avoided.UnionWith(refusedAddresses);
   bool allowPublic=!background&&(!recovering||explicitSearch)&&!(retry!=null&&changeDns)&&_autoAiPublic.Checked;
   foreach(var key in _recoveryRejectedRoutes.Where(entry=>entry.Value<=now).Select(entry=>entry.Key).ToArray())
    _recoveryRejectedRoutes.Remove(key);
   var temporarilyRejected=new HashSet<string>(_recoveryRejectedRoutes.Keys,StringComparer.Ordinal);
   bool windowsDnsUnavailable=false;
   Predicate<AiRoute> needsSystemDns=route=>route.Dns!=null&&!(route.ProfileDns??cfg.UsesProfileDns(route.Proxy,route.Dns));
   Predicate<AiRoute> allowed=route=>AiRouteExclusions.MatchesRetry(route,retry,changeDns)&&
    (!windowsDnsUnavailable||!needsSystemDns(route))&&
    (!automatic||!temporarilyRejected.Contains(RecoveryRouteKey(service,route,systemProxy)));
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
   if(useProxy&&cfg.ActiveAutomaticHttpsReserve&&configuredProxy!=cfg.AutomaticHttpsReserve)currentValid=false;
   var current=currentValid?new AiRoute("Текущий маршрут",configuredProxy,useDns?snapshot.Dns:null,snapshot.PublicProxy&&useProxy):null;
   string requestedDns=background?snapshot.Dns:dnsInput;
   string explicitMode=cfg.SelectedProxyMode;
   var decisions=new List<string>();
   int duration=_autoAiDuration.SelectedIndex;
   bool extended=!background&&duration>=1;
   int searchTimeout=AutomaticAiRoute.SearchDuration(duration,background);
   var history=new AiRouteSearchHistory();
   var searchCancellation=new CancellationTokenSource();
   var searchDeadline=new CancellationTokenSource(searchTimeout);
   var searchLifetime=CancellationTokenSource.CreateLinkedTokenSource(searchCancellation.Token,searchDeadline.Token);
   var token=searchLifetime.Token;
   if(background) {
    backgroundSession.ModelRecoveryAttempted=true;
    backgroundSession.ModelRecoveryPending=true;
    backgroundSession.ModelRecoveryProgress=null;
    UpdateAppActionState();
   } else {
    _nativeBusy=true;
    SetNativeButtonsEnabled(false);
    _autoAiSearchCancellation=searchCancellation;
    _automaticSearchRunning=automatic;
    RouteReadiness(service,"подбираем маршрут — подождите");
    _autoAiRouteButton.Text="Отменить подбор";
    _autoAiRouteButton.Enabled=true;
    _autoAiService.Enabled=_autoAiPublic.Enabled=_autoAiDuration.Enabled=_autoAiSystemProxy.Enabled=_pinAiRoute.Enabled=false;
    AutomaticAiFeedback((retry!=null?(changeDns?"Ищем другой DNS":"Ищем другой прокси"):
     recovering?"Antigravity · проверяем другие маршруты":"Подбираем подключение для "+service)+
     (searchTimeout==Timeout.Infinite?" · без общего лимита":" · до "+searchTimeout/1000+" с"));
   }
   var currentBridge=_rescueBridge;
   var currentBridgeRoute=_rescueAiRoute;

   PublicProxyScan publicScan=null;
   var publicRoutes=allowPublic?new AutomaticPublicRoutes(extended,endpoint=>{
    if(retry==null)return true;
    var candidate=new AiRoute("Публичный прокси",endpoint.GetLeftPart(UriPartial.Authority),retry.Dns,true);
    return AiRouteExclusions.MatchesRetry(candidate,retry,false);
   }):null;
   Func<bool,string> searchDetails=interrupted=>"\r\n\r\n"+
    history.Details(allowPublic,publicRoutes==null?null:publicRoutes.Snapshot(),interrupted);
   bool showProbeProgress=true;
   var routeProgress=new Progress<AiRouteProgress>(progress=>{
    if(!showProbeProgress||token.IsCancellationRequested||IsDisposed||Disposing||_exitRequested)return;
    if(background) {
     backgroundSession.ModelRecoveryProgress=progress;
     UpdateAppActionState();
    } else {
     AutomaticAiFeedback(progress.Summary);
     RouteReadiness(service,"подбор · проверено "+progress.Checked+" из "+progress.Total);
    }
   });
   IProgress<string> publicProgress=new Progress<string>(message=>{
    if(showProbeProgress&&!token.IsCancellationRequested&&!IsDisposed&&!Disposing&&!_exitRequested) {
     AutomaticAiFeedback(message);
     RouteReadiness(service,"проверяем публичные прокси — подождите");
    }
   });
   Func<string> findPublic=allowPublic?(Func<string>)(()=>{
    string proxy=publicRoutes.NextBatch(service,publicProgress,token,history);
    publicScan=publicRoutes.Latest;
    if(proxy==null||allowed(new AiRoute("Публичный прокси",proxy,null,true)))return proxy;
    return publicScan.OtherPassedNumbers().Select(publicScan.Address)
     .FirstOrDefault(address=>allowed(new AiRoute("Публичный прокси",address,null,true)));
   }):null;
   Func<bool> canSearchPublic=()=>publicRoutes!=null&&publicRoutes.HasRemaining;
   var timing=token.Register(history.Finish);
   bool statisticsConsent=!background&&RouteStatistics.Enabled;
   var statisticsClock=System.Diagnostics.Stopwatch.StartNew();
   string searchOutcome="error";
   AiRoute attemptedRoute=null;
   int applyFailures=0;
   bool passedProbe=false;
   try {
    string network=background?null:await Task.Run((Func<string>)WindowsNetworkProfile.CurrentKey,token);
    string dns=await System.Threading.Tasks.Task.Run(()=>DnsProviders.IsValidSpec(requestedDns,token)?requestedDns.Trim():null,token);
    if(IsDisposed||Disposing||_exitRequested)return;
    token.ThrowIfCancellationRequested();
    string reserve=cfg.AutomaticHttpsReserve;
    var external=background?null:cfg.ExternalProfileForDraft();
    var candidates=AutomaticAiRoute.Candidates(service,current,hasKey,custom,dns,allowPublic,reserve);
    if(!background)AutomaticAiRoute.IncludeSelectedManagedProfile(candidates,explicitMode,hasKey);
    if(!background&&appRoute!=null&&(!appRoute.PublicProxy||allowPublic)) {
     string appKey=appRoute.SearchKey;
     candidates.RemoveAll(route=>route.SearchKey==appKey);
     candidates.Add(appRoute);
     AutomaticAiRoute.IncludeIndependentRoutes(candidates,appRoute);
    }
    AutomaticAiRoute.IncludeExternalProfile(candidates,external);
    if(automatic) {
     var ownPorts=new HashSet<int>{oldPort};
     foreach(var active in _nativeSessions.Values)
      if(active.PrivateBridge!=null)ownPorts.Add(active.PrivateBridge.BoundPort);
     var local=ApplicationRuntime.LocalProxyCandidates(cfg,ownPorts)
      .Select(candidate=>candidate.Route).Where(route=>allowed(route)).ToArray();
     var reachable=await Task.Run(()=>local.AsParallel().WithDegreeOfParallelism(4).WithCancellation(token)
      .Where(route=>ApplicationRuntime.ExternalPortOpen(route.Proxy)).ToArray(),token);
     foreach(var route in reachable)
      if(!candidates.Any(candidate=>candidate.SearchKey==route.SearchKey))candidates.Add(route);
    }
    bool? retryProfileDns=null;
    if(retry!=null) {
     if(retry.Dns!=null)retryProfileDns=retry.ProfileDns??cfg.UsesProfileDns(retry.Proxy,retry.Dns);
     else if(changeDns&&external!=null&&external.Proxy==retry.Proxy)retryProfileDns=true;
     if(changeDns)
      candidates.AddRange(candidates.Where(route=>AutomaticAiRoute.Stage(route)==0)
       .Select(route=>new AiRoute(route.Name,retry.Proxy,route.Dns,retry.PublicProxy)).ToArray());
     else if(retry.Dns!=null)
      candidates.AddRange(AutomaticAiRoute.CombinedRoutes(
       candidates.Where(route=>route.Dns==null&&route.UpstreamKey!="direct"),
       new[]{new AiRoute("Текущий DNS",null,retry.Dns)}).ToArray());
     if(retryProfileDns.HasValue)
      candidates=candidates.Select(route=>route.Dns==null?route:
       new AiRoute(route.Name,route.Proxy,route.Dns,route.PublicProxy){ProfileDns=retryProfileDns}).ToList();
    }
    if(background) {
     var launchedRoute=backgroundSession.PrivateBridge==null?null:backgroundSession.ModelRoute;
     candidates=launchedRoute==null?
      AutomaticAiRoute.BackgroundAntigravityCandidates(candidates,current,useProxy,useDns,dns):
      AutomaticAiRoute.BackgroundAntigravityCandidates(candidates,launchedRoute,launchedRoute.Proxy!=null,
       launchedRoute.Dns!=null,launchedRoute.Dns);
    }
    if(antigravity)candidates=_antigravityRoutes.Prioritize(candidates,refused,now,decisions);
    candidates=System.Linq.Enumerable.ToList(System.Linq.Enumerable.OrderBy(candidates,AutomaticAiRoute.Stage));
    string reserveScope=(systemProxy?"Windows ":"")+service+"\n"+network;
    var preferredRoutes=AutomaticAiRoute.PreferredRoutes(preferred??cfg.VerifiedAiRoute(service),current,custom,reserve,external,explicitMode);
    if(automatic&&_verifiedReserveScope==reserveScope&&now<_verifiedReserveUntil) {
     var warm=_verifiedReserves.Where(route=>allowed(route)&&
      (route.PublicProxy?allowPublic:candidates.Any(candidate=>candidate.SameRoute(route)))).ToArray();
     foreach(var route in warm)
      if(!candidates.Any(candidate=>candidate.SameRoute(route)))candidates.Add(route);
     preferredRoutes=warm.Concat(preferredRoutes);
    }
    var priority=background?new[]{preferred}:preferredRoutes;
    Logger.Log("[Auto AI route] "+service+" · вариантов для проверки: "+candidates.Count);
    Func<IEnumerable<AiRoute>> publicCombinations=allowPublic?(Func<IEnumerable<AiRoute>>)(()=>{
     if(retry==null||retry.Dns==null)
      return AutomaticAiRoute.PublicProxyCombinations(publicScan,candidates,recent:true);
     if(publicScan==null)return new AiRoute[0];
     return System.Linq.Enumerable.Select(publicScan.RecentRespondedNumbers(),
      number=>new AiRoute("Публичный прокси №"+number,publicScan.Address(number),retry.Dns,true){ProfileDns=retryProfileDns});
    }):null;
    Func<AiRoute,CancellationToken,string> probe=(route,waveToken)=>AutomaticAiRoute.ProbeWithinBudget(attempt=>{
     if(antigravity)return AutomaticAiRoute.ProbeAntigravity(route,avoided,attempt);
     bool reuse=!systemProxy&&!automatic&&retry==null&&route.SameRoute(current)&&route.SameRoute(currentBridgeRoute)&&oldPort>0;
     return reuse?AutomaticAiRoute.VerifyRunning(oldPort,service,ManagedAccess.IsProfile(route.Proxy),attempt):
      AutomaticAiRoute.Probe(route,service,attempt);
    },waveToken,extended);
    AiRouteSelection result=null;
    var remembered=retry==null&&external==null?cfg.VerifiedNetworkRoute(network,service,systemProxy):null;
    bool eligible=remembered!=null&&allowed(remembered)&&
     (remembered.PublicProxy?allowPublic:candidates.Any(candidate=>candidate.SameRoute(remembered)));
    if(eligible) {
     history.SetStage(AiRouteSearchStage.Routes);
     AutomaticAiFeedback("Проверяем рабочий маршрут этой сети…");
     var cached=await Task.Run(()=>AutomaticAiRoute.Select(new[]{remembered},(route,waveToken)=>
      AutomaticAiRoute.ProbeWithDeadline(attempt=>antigravity?AutomaticAiRoute.ProbeAntigravity(route,avoided,attempt):
       AutomaticAiRoute.Probe(route,service,attempt),waveToken,5000),null,token:token),token);
     if(IsDisposed||Disposing||_exitRequested)return;
     if(cached.Route!=null) {
      history.RecordRoute(remembered,true);
      cached.Remaining=candidates.Where(candidate=>!history.HasProbed(candidate)).ToList();
      result=cached;
      decisions.Add("Последний рабочий маршрут этой сети прошёл быструю проверку.");
     } else {
      decisions.Add("Быстрая проверка рабочего маршрута этой сети не прошла. Запущен полный подбор.");
      if(remembered.PublicProxy&&!candidates.Any(candidate=>candidate.SameRoute(remembered)))candidates.Add(remembered);
     }
    }
    if(result==null)result=await Task.Run(()=>AutomaticAiRoute.Select(candidates,
     probe,findPublic,routeProgress,publicCombinations,token,priority,history,canSearchPublic,allowed:allowed),token);
    showProbeProgress=false;
    passedProbe=result.Route!=null||history.Passed>0||publicScan!=null&&publicScan.Passed>0;
    if(IsDisposed||Disposing||_exitRequested)return;
    token.ThrowIfCancellationRequested();
    string networkAfterSearch=network==null?null:await Task.Run((Func<string>)WindowsNetworkProfile.CurrentKey,token);
    if(IsDisposed||Disposing||_exitRequested)return;
    token.ThrowIfCancellationRequested();
    if(AiRoutePinned||network!=networkAfterSearch||
       cfg.LastProxy!=snapshot.Proxy||cfg.CustomProxy!=savedCustom||cfg.DnsHost!=snapshot.Dns||
       cfg.PublicProxySelected!=snapshot.PublicProxy||cfg.UseProxy!=useProxy||cfg.UseDagamiDns!=useDns||
       cfg.DnsObfuscation!=obfuscation||cfg.DpiDesyncMode!=dpiMode||_proxyBox.Text!=manualInput||_dnsBox.Text!=dnsInput||
       cfg.SelectedProxyMode!=explicitMode||cfg.AutomaticHttpsReserve!=reserve||ManagedAccess.HasActiveDevice()!=hasKey||_bridgePort!=oldPort||_rescueBridge!=currentBridge) {
     searchOutcome="configuration_changed";
     if(!background) {
      RouteReadiness(service,network!=networkAfterSearch?"сеть сменилась · повторите подбор":"настройки изменились · повторите подбор");
      AutomaticAiFeedback("Подключение изменилось. Запустите подбор ещё раз.");
     }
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
     searchOutcome="no_match";
     if(automatic)ScheduleNextRecoveryAttempt(service);
     string reason=result.Report.FirstOrDefault(item=>item.Contains(" — "));
     RouteReadiness(service,reason==null?"HTTPS · рабочий маршрут не найден":ShortRouteFailure(reason));
     Logger.Log("[Auto AI route] "+service+" · подходящий маршрут не найден · проверено "+result.Progress.Checked+
      " · публичные прокси: "+(!allowPublic?"выключены":publicScan==null?"каталог недоступен":"проверено "+publicScan.Checked));
     foreach(var failure in result.Report.Take(8))
      Logger.Trace("[Auto AI route] "+BugReports.Clean(failure));
     AutomaticAiFeedback(publicScan==null?"Для "+service+" маршрут не найден · Подробности":publicScan.Summary(),
      (retry==null?"Подходящий маршрут не найден. Текущее подключение сохранено.":
      changeDns?"Другой DNS для этого маршрута не прошёл проверку. Текущее подключение сохранено.":
       "Другой прокси с текущим DNS не прошёл проверку. Текущее подключение сохранено.")+searchDetails(false)+
       (publicScan==null?"":"\r\n\r\n"+publicScan.Details())+failures);
     return;
    }
    Action requireNetwork=()=>WindowsNetworkProfile.RequireCurrent(network,WindowsNetworkProfile.CurrentKey);
    bool appOnly=antigravity&&!systemProxy;
    bool switchLive=automatic&&!systemProxy;
    var running=appOnly&&!switchLive?RouteTargetSession(service):recoverySession;
    bool unchanged=false;
    var remaining=result.Remaining;
    var ready=new Queue<AiRoute>();
    var queued=new HashSet<string>(StringComparer.Ordinal);
    Action<AiRoute> enqueue=route=>{if(allowed(route)&&queued.Add(route.SearchKey))ready.Enqueue(route);};
    Action<AiRouteSelection> collectAlternatives=selection=>{
     if(selection.Route!=null)queued.Add(selection.Route.SearchKey);
     foreach(var alternate in selection.Alternatives)enqueue(alternate);
     if(selection.Route!=null&&selection.Route.PublicProxy&&selection.Route.Dns==null&&publicScan!=null&&
        publicScan.SelectedNumber!=0)
      foreach(int number in publicScan.OtherPassedNumbers().Concat(new[]{publicScan.SelectedNumber}))
       enqueue(new AiRoute("Публичный прокси №"+number,publicScan.Address(number),null,true));
    };
    collectAlternatives(result);
    while(result.Route!=null) {
     token.ThrowIfCancellationRequested();
     requireNetwork();
     history.SetStage(appOnly?AiRouteSearchStage.AppSave:AiRouteSearchStage.WindowsApply);
     unchanged=result.Route.SameRoute(current);
     attemptedRoute=result.Route;
     if(!systemProxy&&!appOnly&&!switchLive&&!unchanged&&!EnsureSessionsStoppedForRouteChange()){
      searchOutcome="cancelled";
      const string canceled="Смена отменена. Текущее подключение сохранено.";
      AutomaticAiFeedback(canceled+" · Подробности",canceled+searchDetails(true)+
       (publicScan==null?"":"\r\n\r\n"+publicScan.Details()));
      return;
     }
     token.ThrowIfCancellationRequested();
     IOException applyFailure=null;
     try {
      Logger.Log("[Auto AI route] "+service+" · HTTPS-проверка пройдена: "+result.Route.Name+" · применяем маршрут");
      AutomaticAiFeedback("HTTPS-проверка пройдена. Применяем: "+result.Route.Name+"…");
      RouteReadiness(service,"применяем проверенный маршрут");
      if(switchLive)await ApplyAutomaticRecovery(result.Route,service,recoverySession,recoveryOwner,token,requireNetwork);
      else if(appOnly) {
       if(running!=null)await ApplyAutomaticRecovery(result.Route,service,running,running.PrivateBridge??_rescueBridge,token,requireNetwork);
       else cfg.SaveAntigravityLaunchRoute(result.Route);
      }
      else if(systemProxy)await ApplyAutomaticSystemProxy(result.Route,service,history,token,requireNetwork);
      else await ApplyVerifiedAiRoute(result.Route,service,oldPort,history,token,extended,
       unchanged&&result.Route.SameRoute(currentBridgeRoute)&&oldPort>0&&retry==null,
       changeDns&&retry!=null?retry.Dns:null,requireNetwork);
      searchOutcome=appOnly&&running==null?"saved":"applied";
      break;
     }catch(IOException error) {applyFailure=error;applyFailures++;}
     {
      var error=applyFailure;
      string failure=BugReports.Clean(error.Message);
      Logger.Log("[Auto AI route] "+service+" · HTTPS пройден, применить не удалось: "+result.Route.Name+" · "+failure);
      bool dnsBlocked=false;
       for(Exception cause=error;cause!=null;cause=cause.InnerException) {
       if(cause is AutomaticRouteRollbackException||cause is AutomaticNetworkChangedException)throw cause;
       var windowsError=cause as System.ComponentModel.Win32Exception;
       if(cause is AutomaticDnsApplyRejectedException||windowsError!=null&&windowsError.NativeErrorCode==1223)dnsBlocked=true;
       }
       token.ThrowIfCancellationRequested();
       if(dnsBlocked&&!windowsDnsUnavailable) {
        windowsDnsUnavailable=true;
        remaining.RemoveAll(needsSystemDns);
        ready=new Queue<AiRoute>(ready.Where(route=>!needsSystemDns(route)));
       }
       failures+="\r\n"+result.Route.Name+" — "+failure;
       if(ready.Count>0) {
        result.Route=ready.Dequeue();
        Logger.Trace("[Auto AI route] Пробуем уже проверенный резерв: "+result.Route.Name);
        continue;
       }
       bool tryPublicNext=!result.Route.PublicProxy&&canSearchPublic();
       if(remaining.Count==0&&!canSearchPublic())
        throw new IOException("Проверенный маршрут не удалось применить. "+failures,error);
      RouteReadiness(service,"HTTPS прошёл · применение не удалось");
      AutomaticAiFeedback("HTTPS прошёл · "+ShortRouteFailure(failure)+" · проверяем следующий маршрут");
      showProbeProgress=true;
      result=await System.Threading.Tasks.Task.Run(()=>AutomaticAiRoute.Select(remaining,
       probe,
       canSearchPublic()?findPublic:null,routeProgress,publicCombinations,token,
        history:history,publicRemaining:canSearchPublic,publicFirst:tryPublicNext,allowed:allowed),token);
      showProbeProgress=false;
      if(IsDisposed||Disposing||_exitRequested)return;
      token.ThrowIfCancellationRequested();
      remaining=result.Remaining;
      collectAlternatives(result);
      if(result.Report.Count>0)failures+="\r\n"+string.Join("\r\n",result.Report);
      if(result.Route==null)throw new IOException("Остальные маршруты не прошли проверку. "+failures,error);
     }
    }
    RememberAutomaticResult(result.Route,service,systemProxy);
    try {
     if(network!=null&&network==await Task.Run((Func<string>)WindowsNetworkProfile.CurrentKey)&&!IsDisposed&&!Disposing&&!_exitRequested)
      cfg.RememberNetworkRoute(network,service,systemProxy,result.Route);
    } catch(IOException error) {
     Logger.Trace("[Auto AI route] Не удалось запомнить маршрут сети: "+error.GetType().Name);
    }
    string activeEndpoint=AiRouteExclusions.ProxyKey(result.Route);
    _verifiedReserves=ready.Where(route=>route.UpstreamKey!="direct"&&
     !StringComparer.OrdinalIgnoreCase.Equals(AiRouteExclusions.ProxyKey(route),activeEndpoint))
     .GroupBy(AiRouteExclusions.ProxyKey,StringComparer.OrdinalIgnoreCase).Select(group=>group.First()).Take(4).ToArray();
    _verifiedReserveScope=reserveScope;
    _verifiedReserveUntil=DateTime.UtcNow.AddMinutes(5);
    if(appOnly||switchLive) {
     _failedRecoverySearches=0;
     RouteReady(service,running);
     bool pendingLaunch=appOnly&&running==null;
     string outcomeLabel=pendingLaunch?"маршрут сохранён":"маршрут применён к новым соединениям";
     Logger.Log("[Auto AI route] "+service+" · "+outcomeLabel+" · "+result.Route.Name);
     AutomaticAiFeedback(service+" · "+outcomeLabel+" · Подробности",
      result.Route.Name+" прошёл HTTPS-проверку. "+(pendingLaunch?
       "Запустите Antigravity через Dagami с главной страницы.":
       "Новый маршрут используется для следующих соединений.")+searchDetails(false)+failures);
     return;
    }
    if(systemProxy) {
     _failedRecoverySearches=0;
     SystemRouteReady(service);
    } else RouteReady(service,RouteTargetSession(service));
    string outcome=unchanged?"Подключение активно":result.Route.Name+" включён";
    int connectedNumber=publicScan!=null&&result.Route.PublicProxy?publicScan.NumberOf(result.Route.Proxy):0;
    if(connectedNumber!=0) {
     RememberPublicRoute(result.Route.Proxy,connectedNumber);
     outcome=result.Route.Dns==null?"Подключён публичный прокси №"+connectedNumber:"Подключён "+result.Route.Name;
    }
    int connectedWithoutDns=result.Route.Dns==null?connectedNumber:0;
    Logger.Log("[Auto AI route] "+service+" · "+outcome+" · HTTPS-проверка прошла");
    AutomaticAiFeedback(connectedWithoutDns!=0?publicScan.Summary(connectedWithoutDns):service+" · "+outcome+" · Подробности",
     outcome+". "+_automaticSystemSummary+" Проверка подключения прошла. Если маршрут не подходит, нажмите «Сменить прокси» или «Сменить DNS» в разделе «Подключение»."+searchDetails(false)+
     (publicScan==null?"":"\r\n\r\n"+(result.Route.Dns==null?"":"Проверка публичных прокси без DNS\r\n")+
      publicScan.Details(connectedWithoutDns))+failures);
   } catch(AutomaticNetworkChangedException error) {
    searchOutcome="configuration_changed";
    if(!IsDisposed&&!Disposing&&!_exitRequested) {
     RouteReadiness(service,"сеть сменилась · повторите подбор");
     AutomaticAiFeedback(error.Message);
    }
   } catch(Exception error) {
    if(error is OperationCanceledException&&searchCancellation.IsCancellationRequested)searchOutcome="cancelled";
    else if(searchDeadline.IsCancellationRequested)searchOutcome="timeout";
    else if(applyFailures>0||passedProbe)searchOutcome="apply_failed";
    if(!IsDisposed&&!Disposing&&!_exitRequested) {
     Logger.Log("[Auto AI route] "+error.GetType().Name);
     if(!background)RouteReadiness(service,error is OperationCanceledException?
      "подбор остановлен":passedProbe?"HTTPS прошёл · "+ShortRouteFailure(error.Message):
      "маршрут не применён"+(automatic?" — повторим поиск":""));
     if(automatic&&!searchCancellation.IsCancellationRequested)ScheduleNextRecoveryAttempt(service);
     if(!background&&error is OperationCanceledException&&searchCancellation.IsCancellationRequested)
      AutomaticAiFeedback("Подбор отменён · Подробности","Подбор подключения для "+service+" отменён."+searchDetails(true));
     else if(!background&&error is OperationCanceledException&&searchDeadline.IsCancellationRequested) {
       string details="Истёк лимит поиска для "+service+" ("+searchTimeout/1000+" с)."+searchDetails(true);
       AutomaticAiFeedback("Истёк лимит поиска · Подробности",details);
      }
     else if(!background)AutomaticAiFeedback("Не удалось настроить "+service+" · Подробности",
       (error is IOException||error is WindowsProxyConflictException?BugReports.Clean(error.Message):"Не удалось завершить подбор. Подробности в журнале.")+
       searchDetails(true)+
       (publicScan==null?"":"\r\n\r\n"+publicScan.Details()));
    }
   } finally {
    showProbeProgress=false;
    timing.Dispose();
    if(statisticsConsent&&!_exitRequested) {
     try {
      RouteStatistics.Record(service,automatic,searchOutcome,attemptedRoute,statisticsClock.ElapsedMilliseconds,
       applyFailures,passedProbe);
     } catch(Exception error) {
      Logger.Trace("[Route statistics] "+error.GetType().Name);
     }
    }
    searchLifetime.Dispose();
    searchDeadline.Dispose();
    searchCancellation.Dispose();
    if(background) {
     backgroundSession.ModelRecoveryPending=false;
     if(!IsDisposed&&!Disposing&&!_exitRequested)UpdateAppActionState();
    } else {
     _nativeBusy=false;
     _autoAiSearchCancellation=null;
     _automaticSearchRunning=false;
     if(!IsDisposed&&!Disposing) {
     _autoAiService.Enabled=_autoAiPublic.Enabled=_autoAiDuration.Enabled=_pinAiRoute.Enabled=true;
     UpdateAutomaticAiScope();
     SetNativeButtonsEnabled(true);
     UpdateNativeStatus();
     }
    }
   }
  }

  static string ShortRouteFailure(string reason) {
   string clean=BugReports.Clean(reason);
   int line=clean.IndexOfAny(new[]{'\r','\n'});
   if(line>=0)clean=clean.Substring(0,line);
   return clean.Length>110?clean.Substring(0,107)+"…":clean;
  }

  static string RecoveryRouteKey(string service,AiRoute route,bool systemProxy) {
   return (systemProxy?"Windows ":"")+service+"\n"+route.SearchKey;
  }

  static string SystemProxyUrl(int port) {
   return "http://127.0.0.1:"+port+SelectiveProxyRules.Path;
  }

  void ScheduleNextRecoveryAttempt(string service) {
   _recoveryWaitingService=service;
   _failedRecoverySearches=Math.Min(3,_failedRecoverySearches+1);
   _nextRecoveryCheck=DateTime.UtcNow.AddSeconds(15*(1<<_failedRecoverySearches));
  }

  async Task ApplyAutomaticRecovery(AiRoute route,string service,NativeSession session,LocalProxyBridge owner,CancellationToken token,Action requireNetwork) {
   var config=ConfigManager.Instance;
   if(session==null&&service=="Antigravity") {
    token.ThrowIfCancellationRequested();
    config.SaveAntigravityLaunchRoute(route);
    return;
   }
   if(owner==null) {
    token.ThrowIfCancellationRequested();
    StartRescueBridge(candidate:route);
    if(_rescueBridge==null||_bridgePort<=0)throw new IOException("Локальный мост не запустился.");
    if(service=="Antigravity")config.SaveAntigravityLaunchRoute(route);
    else AutomaticAiRoute.SaveProfile(config,route,service);
    return;
   }
   LocalProxyBridge replacement=null;
   try {
    replacement=await Task.Run(()=>{
     var bridge=AutomaticAiRoute.StartAntigravityBridge(route,token);
     if(bridge==null)throw new IOException("Локальный мост не запустился.");
     try {
      string failure=AutomaticAiRoute.ProbeWithinBudget(attempt=>service=="Antigravity"
       ?AutomaticAiRoute.VerifyAntigravity(bridge,new HashSet<IPAddress>(),attempt)
       :AutomaticAiRoute.VerifyRunning(bridge.BoundPort,service,bridge.IsManagedRoute,attempt),token,false);
      if(failure!=null)throw new IOException(failure);
      return bridge;
     } catch {bridge.Dispose();throw;}
    },token);
    token.ThrowIfCancellationRequested();
    if(IsDisposed||Disposing||_exitRequested)throw new OperationCanceledException();
    if(session!=null&&!_nativeSessions.ContainsValue(session)||
       owner!=(session!=null&&session.PrivateBridge!=null?session.PrivateBridge:_rescueBridge))
     throw new IOException("Сессия изменилась во время подбора.");
    var retired=owner.CurrentRoute;
    var rejectedProcesses=session!=null&&session.ModelBridge==retired&&session.ModelRouteObserved&&
     session.ModelOutcome==AntigravityModelOutcome.RegionRejected?session.ProcessIds():null;
    if(!owner.SwitchConnectionsTo(replacement,()=>{
     requireNetwork();
     if(service=="Antigravity")config.SaveAntigravityLaunchRoute(route);
     if(owner==_rescueBridge&&service!="Antigravity")AutomaticAiRoute.SaveProfile(config,route,service);
    }))throw new IOException("Мост завершает прежние соединения. Dagami повторит попытку.");
    if(rejectedProcesses!=null)retired.CloseRejectedModelTunnels(rejectedProcesses);
    if(owner==_rescueBridge)_rescueAiRoute=route;
    else if(session!=null)session.PrivateRoute=route;
    UpdateSessionRouteWorkers(owner,replacement,route);
    replacement=null;
    _recoveryFailures=0;
    _failedRecoverySearches=0;
   } catch(IOException error) {
    if(error is AutomaticNetworkChangedException)throw;
    _recoveryRejectedRoutes[RecoveryRouteKey(service,route,false)]=DateTime.UtcNow.AddMinutes(2);
    throw;
   } finally {if(replacement!=null)replacement.Dispose();}
  }

  void UpdateSessionRouteWorkers(LocalProxyBridge owner,LocalProxyBridge replacement,AiRoute route) {
   foreach(var active in _nativeSessions.Values) {
    if(active.ModelBridge==null||(active.PrivateBridge??_rescueBridge)!=owner)continue;
    active.ModelBridge=replacement.WorkerForHost("cloudcode-pa.googleapis.com")??replacement;
    active.ModelRoute=replacement.RoutingPlan==null?route:replacement.RoutingPlan.RouteForHost("cloudcode-pa.googleapis.com");
    active.ModelOutcome=AntigravityModelOutcome.None;
    active.ModelRouteObserved=false;
    active.ModelDnsSource=null;
    active.ModelRelay=null;
    active.ModelSmartDnsAddresses.Clear();
    active.LastScannedModelTunnels=0;
   }
  }

  async Task ApplyAutomaticSystemProxy(AiRoute route,string service,AiRouteSearchHistory history,CancellationToken token,
   Action requireNetwork,Func<int,Task<string>> verify=null,AiRoutePlan plan=null) {
   var owner=_rescueBridge;
   var previous=owner==null?null:owner.CurrentRoute;
   string previousPac=WindowsSelectiveProxy.ActiveUrl(), candidatePac=null;
   LocalProxyBridge candidate=null;
   bool staged=false;
   try {
    candidate=await Task.Run(()=>plan==null?AutomaticAiRoute.StartAntigravityBridge(route,token):plan.Start(token),token);
    if(candidate==null)throw new IOException("Локальный мост не запустился.");
    if(plan!=null) {
     AutomaticAiFeedback("Проверяем маршруты по сервисам через один мост…");
     var preliminary=await Task.Run(()=>AiServiceCoverage.ProbeBridge(candidate,token),token);
     if(!preliminary.Preserves(plan.Expected))throw new IOException("Маршруты по сервисам не подтвердились через общий мост.");
     requireNetwork();
    }
    token.ThrowIfCancellationRequested();
    if(IsDisposed||Disposing||_exitRequested||owner!=_rescueBridge)throw new OperationCanceledException();
    int port=owner==null?candidate.BoundPort:owner.BoundPort;
    if(owner!=null) {
     staged=owner.SwitchConnectionsTo(candidate,()=>{});
     if(!staged)throw new IOException("Мост завершает прежние соединения. Повторите подбор позже.");
    }
    candidatePac=SystemProxyUrl(port);
    if(previousPac!=candidatePac)WindowsSelectiveProxy.Enable(port);
    history.SetStage(AiRouteSearchStage.WindowsVerify);
    RouteReadiness(service,"проверяем системный прокси Windows — подождите");
    AutomaticAiFeedback("Проверяем HTTPS через системный прокси Windows…");
    string failure=await (verify==null?AutomaticAiRoute.VerifySystem(service,port,cancellation:token):verify(port));
    token.ThrowIfCancellationRequested();
    if(IsDisposed||Disposing||_exitRequested)throw new OperationCanceledException();
    if(failure!=null)throw new IOException("Проверка прокси Windows: "+failure);
    if(WindowsSelectiveProxy.ActiveUrl()!=candidatePac)throw new IOException("Настройки прокси Windows изменились во время проверки.");
    requireNetwork();
    var config=ConfigManager.Instance;
    if(plan==null)AutomaticAiRoute.SaveProfile(config,route,service);
    if(owner==null) {
     _rescueBridge=candidate;
     _bridgePort=port;
    }
    _rescueAiRoute=route;
    UpdateSessionRouteWorkers(_rescueBridge,candidate,route);
    candidate=null;
   } catch(Exception failure) {
    if(staged&&candidate!=null)owner.RestoreConnectionsAfterFailedSwitch(candidate,previous);
    try {
     if(!_exitRequested&&candidatePac!=null&&previousPac!=candidatePac&&WindowsSelectiveProxy.ActiveUrl()==candidatePac) {
      if(previousPac==null)WindowsSelectiveProxy.Disable();
      else WindowsSelectiveProxy.Enable(new Uri(previousPac).Port);
     }
    } catch(Exception restore) {
     throw new AutomaticRouteRollbackException("Не удалось восстановить системный прокси Windows. Воспользуйтесь «Восстановить интернет».",
      new AggregateException(failure,restore));
    }
    throw;
   } finally {if(candidate!=null)candidate.Dispose();}
   RefreshRuntimeReserve();
   _dnsBox.Text=ConfigManager.Instance.DnsHost;
   SyncProxyModeSelection();
   SyncRouteCheckboxes();
   _automaticSystemSummary="Системный прокси Windows включён для поддерживаемых сервисов. "+
    (route.Dns==null?"":"DNS маршрута действует в мосту Dagami. ")+
    (verify==null?" Проверен HTTPS-доступ для "+service+".":"");
  }

  async System.Threading.Tasks.Task ApplyVerifiedAiRoute(AiRoute route,string service,int oldPort,
   AiRouteSearchHistory history,CancellationToken token,bool extended,bool reuse,string previousAutoDns,Action requireNetwork) {
   var cfg=ConfigManager.Instance;
   int port=oldPort>0?oldPort:53200;
   _pageControls[1].Enabled=_pageControls[2].Enabled=false;
   _routeChangeInProgress=true;
   try {
    await AutomaticAiRoute.StartAndVerify(
     ()=>{if(!reuse)RestartRescueBridge(port,true,route);return _bridgePort;},
     candidatePort=>System.Threading.Tasks.Task.Run(()=>AutomaticAiRoute.ProbeWithinBudget(
      attempt=>AutomaticAiRoute.VerifyRunning(candidatePort,service,ManagedAccess.IsProfile(route.Proxy),attempt),token,extended),token),
     ()=>{});
    token.ThrowIfCancellationRequested();
    bool wantProxy=route.Proxy!=null&&!ApplicationRuntime.IsDirectProxyValue(route.Proxy);
    bool installedDns=false,switchedDns=false;
    string installedDnsState=null;
    Func<string,string,Task<string>> switchDns=(expected,replacement)=>Task.Run(()=>SystemDnsManager.Execute(new SystemDnsRequest {
     JobId=Guid.NewGuid().ToString("N"),Operation="SwitchUpstream",ExpectedDnsState=_lastAutomaticDnsState,
     ExpectedUpstreamSpec=expected,CustomUpstreamSpec=DnsCatalogue.ServiceSpec(replacement)
    }));
    bool profileDns=route.ProfileDns??cfg.UsesProfileDns(route.Proxy,route.Dns);
    string previousPac=WindowsSelectiveProxy.ActiveUrl();
    await AutomaticSystemRoute.Apply(
     async ()=>{
      token.ThrowIfCancellationRequested();
      if(route.Dns==null||profileDns)return false;
      if(SystemDnsManager.NeedsRestore()) {
       string path=Path.Combine(DnsServiceHost.DirectoryPath,"dns-custom.json");
       var value=File.Exists(path)?new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,object>>(SystemDnsManager.ReadStoredText(path)):null;
       if(SystemDnsManager.EncryptedDnsActive()&&DnsServiceHost.IsRunning()&&value!=null&&value.ContainsKey("Spec")&&DnsCatalogue.SameServiceSpec(route.Dns,Convert.ToString(value["Spec"])))return false;
       if(previousAutoDns!=null&&_lastAutomaticDnsState!=null&&value!=null&&value.ContainsKey("Spec")&&
          DnsCatalogue.SameServiceSpec(previousAutoDns,Convert.ToString(value["Spec"]))) {
        AutomaticAiFeedback("Меняем источник DNS Dagami. Подтвердите запрос UAC…");
        await switchDns(previousAutoDns,route.Dns);
        switchedDns=true;
        return true;
       }
       throw new AutomaticDnsApplyRejectedException("В Windows уже действует другая настройка DNS. Она сохранена; для этого варианта нужен другой маршрут или восстановление прежнего DNS.");
      }
      AutomaticAiFeedback("Записываем проверенный DNS в Windows. Подтвердите запрос UAC…");
      var request=new SystemDnsRequest{JobId=Guid.NewGuid().ToString("N"),Operation="Apply",Server="127.0.0.1",EncryptedStub=true,CustomUpstreamSpec=DnsCatalogue.ServiceSpec(route.Dns),Preset="Development",UseNrpt=true,ChangeAdapters=false,ReplaceExisting=false,KeepExternalChanges=true,ReplaceActiveSetup=false,Adapters=new SystemDnsAdapter[0]};
      await System.Threading.Tasks.Task.Run(()=>SystemDnsManager.Execute(request),token);
      installedDnsState=request.JobId;
      installedDns=true;
      return true;
     },
     ()=>{
      token.ThrowIfCancellationRequested();
      if(wantProxy){WindowsSelectiveProxy.Enable(_bridgePort);return previousPac!=WindowsSelectiveProxy.ActiveUrl();}
      return WindowsSelectiveProxy.Disable();
     },
     ()=>{
      history.SetStage(AiRouteSearchStage.WindowsVerify);
      token.ThrowIfCancellationRequested();
      if(wantProxy&&(_rescueBridge==null||!_rescueBridge.ServesSelectivePac||
         WindowsSelectiveProxy.ActiveUrl()!="http://127.0.0.1:"+_bridgePort+SelectiveProxyRules.Path))
       return System.Threading.Tasks.Task.FromResult("PAC · Windows не сохранила прокси Dagami.");
      if(profileDns&&!wantProxy)return System.Threading.Tasks.Task.FromResult<string>(null);
      AutomaticAiFeedback(wantProxy?"Проверяем HTTPS через системный прокси Windows…":"Проверяем HTTPS через системный DNS Windows…");
      return AutomaticAiRoute.VerifySystem(service,wantProxy?_bridgePort:0,cancellation:token);
     },
     async ()=>{
      if(switchedDns)await switchDns(route.Dns,previousAutoDns);
      else await Task.Run(()=>SystemDnsManager.Execute(new SystemDnsRequest{JobId=Guid.NewGuid().ToString("N"),Operation="Restore",KeepExternalChanges=true}));
     },
     ()=>{WindowsSelectiveProxy.Disable();if(previousPac!=null&&oldPort>0)WindowsSelectiveProxy.Enable(oldPort);},
     ()=>{
      token.ThrowIfCancellationRequested();
      if(IsDisposed||Disposing||_exitRequested)throw new OperationCanceledException();
      requireNetwork();
      AutomaticAiRoute.SaveProfile(cfg,route,service);
     });
    RefreshRuntimeReserve();
    if(installedDnsState!=null)_lastAutomaticDnsState=installedDnsState;
    _automaticSystemSummary=(profileDns?"DNS применяется в профиле Dagami. ":(installedDns||switchedDns)?"DNS Windows: включён для ИИ. ":"DNS Windows: прежние настройки сохранены. ")+(wantProxy?"Прокси Windows: включён.":"Прокси Windows Dagami: выключен.");
   } catch(Exception error) {
    if(IsDisposed||Disposing||_exitRequested)throw;
    if(!reuse)RestartRescueBridge(port,true);
    ReconcileAutomaticWindowsProxy();
    if(error is OperationCanceledException&&token.IsCancellationRequested)throw;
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

  bool _lastKeyActivatedPrivateBest;
  void StartPrivateDagamiBridge(PrivateDagamiResult res, string baseMessage) {
   string targetProxy = !string.IsNullOrEmpty(res.ProxyUrl) ? res.ProxyUrl : "direct";
   bool useWinProxy = !ApplicationRuntime.IsDirectProxyValue(targetProxy);
   bool useScopedDoh = !useWinProxy && !string.IsNullOrEmpty(res.DohUrl);
   string bridgeDns = useScopedDoh ? res.DohUrl : null;
   LocalProxyBridge candidate = new LocalProxyBridge();
   try {
    if (!candidate.StartProfile(0, targetProxy, bridgeDns, useScopedDoh))
     throw new IOException("Не удалось запустить локальный мост для private.dagami.best.");
    if (useWinProxy) WindowsSelectiveProxy.Enable(candidate.BoundPort);
    else WindowsSelectiveProxy.Disable();
    var previous = _rescueBridge;
    _rescueBridge = candidate;
    _bridgePort = candidate.BoundPort;
    _rescueAiRoute = new AiRoute(PrivateDagamiAccess.ProfileName, targetProxy, bridgeDns, false);
    candidate = null;
    if (previous != null) previous.Dispose();
    SyncProxyModeSelection();
    SyncRouteCheckboxes();
    RefreshRuntimeReserve();
    UpdateNativeStatus();
   } catch (Exception routeErr) {
    _connectionFeedback.Text = baseMessage + "\r\nПримечание при запуске моста: " + routeErr.Message;
   } finally {
    if (candidate != null) candidate.Dispose();
   }
  }

  DialogResult OpenManagedKey(bool activateRoute = true) {
   _lastKeyActivatedPrivateBest = false;
   if(_preview)return DialogResult.Cancel;
   bool privateBest = false;
   PrivateDagamiResult privateRes = null;
   using(var dialog=new ProxyKeyForm(new Func<bool>(()=>EnsureSessionsStoppedForRouteChange()),activateRoute)) {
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
    privateBest = dialog.ActivatedPrivateBest;
    privateRes = dialog.PrivateBestResult;
   }
   _activationKeySaved=false;
   if (privateBest && privateRes != null) {
    _lastKeyActivatedPrivateBest = true;
    if (_dnsBox != null && !string.IsNullOrEmpty(privateRes.DohUrl)) _dnsBox.Text = privateRes.DohUrl;
    if (_dnsEnabled != null) _dnsEnabled.Checked = string.IsNullOrEmpty(privateRes.ProxyUrl) && !string.IsNullOrEmpty(privateRes.DohUrl);
    if (_proxyBox != null && !string.IsNullOrEmpty(privateRes.ProxyUrl)) _proxyBox.Text = privateRes.ProxyUrl;
    string msg = privateRes.Status +
     (string.IsNullOrEmpty(privateRes.DohUrl) ? "" : "\r\nDNS: " + PrivateDagamiAccess.Mask(privateRes.DohUrl)) +
     (string.IsNullOrEmpty(privateRes.ProxyUrl) ? "" : "\r\nПрокси: " + PrivateDagamiAccess.Mask(privateRes.ProxyUrl)) +
     (string.IsNullOrEmpty(privateRes.FallbackProxyUrl) ? "" : "\r\nРезерв: " + PrivateDagamiAccess.Mask(privateRes.FallbackProxyUrl));
    _connectionFeedback.Text = msg;
    StartPrivateDagamiBridge(privateRes, msg);
    return DialogResult.OK;
   }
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
   rows.Controls.Add(new Label{Size=new Size(520,38),ForeColor=FluentTheme.Muted,Text="По умолчанию используется внешний метод (ярлыки, конфиги и обёртки CLI без правки EXE). Старый бинарный патч включается галкой «Использовать старый метод» в карточке приложения."});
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
   if(!_preview)TrySaveAppDns(DnsDraftSpec(),_dnsDraftEnabled.Checked,_dnsScopeStatus);
  }

  bool TrySaveAppDns(string dns,bool enabled,Label status){
   if(!DnsProviders.IsValidSpec(dns)){status.Text="Введите корректный DNS или выберите провайдера.";return false;}
   var config=ConfigManager.Instance;
   bool routeChanged=dns!=config.DnsHost||enabled!=config.UseDagamiDns;
   if(routeChanged&&!EnsureSessionsStoppedForRouteChange())return false;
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
   return true;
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
