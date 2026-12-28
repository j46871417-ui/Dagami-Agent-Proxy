using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DevProxyApp {
 public static class ApplicationSupport {
  static bool Name(AppTarget target, params string[] names) { string file=Path.GetFileName(target.ExePath??"");return Array.Exists(names,x=>file.Equals(x,StringComparison.OrdinalIgnoreCase)); }
  public static string Kind(AppTarget target) {
   if(target==null)return "unknown"; string id=(target.Id??"").ToLowerInvariant();
   if(id=="codex"||id.EndsWith("_cli"))return "cli";
   if(NativeCliApps.IsCli(target)&&!Name(target,"git.exe","cmd.exe","powershell.exe","pwsh.exe"))return "cli";
   if(id=="codex-gui"||Name(target,"Codex.exe"))return "codex-desktop";
   if(id=="claude-gui"||Name(target,"Claude.exe"))return "claude-desktop";
   if(id=="opencode-gui"||Name(target,"OpenCode.exe"))return "opencode-desktop";
   if(Name(target,"chrome.exe","msedge.exe","brave.exe") ||
      (Name(target,"browser.exe") && target.ExePath.Replace('/','\\').IndexOf(@"\YandexBrowser\",StringComparison.OrdinalIgnoreCase)>=0))
    return "chromium-browser";
   if(id.StartsWith("jb_")||IsJetBrains(target.ExePath))return "jetbrains";
   if(id=="git"||Name(target,"git.exe"))return "git";
   if(Name(target,"cmd.exe","powershell.exe","pwsh.exe"))return "terminal";
   if(Name(target,"Antigravity.exe","Antigravity IDE.exe","Code.exe","Code - Insiders.exe","Cursor.exe","Windsurf.exe","VSCodium.exe")||
      id=="antigravity"||id=="vscode"||id=="vscode-insiders"||id=="cursor"||id=="windsurf"||id=="vscodium")return "vscode";
   if(AppProxyPolicy.IsGemini(target))return "webview";
   return NativeCliApps.IsCli(target)?"cli":"unknown";
  }
  public static bool IsJetBrains(string executable) {
   if(string.IsNullOrEmpty(executable))return false;
   string name=Path.GetFileName(executable).ToLowerInvariant();
   string bin=Path.GetDirectoryName(executable),root=string.IsNullOrEmpty(bin)?null:Path.GetDirectoryName(bin);
   return !string.IsNullOrEmpty(root)&&Array.Exists(new[]{"idea64.exe","pycharm64.exe","webstorm64.exe","phpstorm64.exe","clion64.exe","goland64.exe","rider64.exe","datagrip64.exe","rubymine64.exe","rustrover64.exe","dataspell64.exe"},x=>x==name)&&File.Exists(Path.Combine(root,"product-info.json"));
  }
  public static string SettingsPath(AppTarget target) {
   string kind=Kind(target),root=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
   if(kind=="jetbrains") {
    string bin=Path.GetDirectoryName(target.ExePath??""),install=string.IsNullOrEmpty(bin)?null:Path.GetDirectoryName(bin);
    if(string.IsNullOrEmpty(install))return null;
    string product=Path.Combine(install,"product-info.json");
    if(!File.Exists(product))return target.ConfigPath;
    var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(product));object value;
    if(data==null)return null;
    string directory=data.TryGetValue("dataDirectoryName",out value)?Convert.ToString(value):"";
    if(string.IsNullOrWhiteSpace(directory)||directory.IndexOfAny(Path.GetInvalidFileNameChars())>=0||directory=="."||directory=="..")return null;
    return Path.Combine(root,"JetBrains",directory,"options","proxy.settings.xml");
   }
   if(kind!="vscode")return null;
   string file=Path.GetFileName(target.ExePath??"").ToLowerInvariant(),id=(target.Id??"").ToLowerInvariant();
   string folder=file=="cursor.exe"||id=="cursor"?"Cursor":file=="windsurf.exe"||id=="windsurf"?"Windsurf":file=="vscodium.exe"||id=="vscodium"?"VSCodium":file=="antigravity ide.exe"||id=="antigravity-ide"?"Antigravity IDE":file=="antigravity.exe"||id=="antigravity"?"Antigravity":file=="code - insiders.exe"?"Code - Insiders":"Code";
   if(!string.IsNullOrEmpty(target.ExePath)) {
    string portable=Path.Combine(Path.GetDirectoryName(target.ExePath),"data");
    string portableSettings=Path.Combine(portable,"user-data","User","settings.json");
    if(Directory.Exists(portable))return portableSettings;
    if(string.Equals(target.ConfigPath,portableSettings,StringComparison.OrdinalIgnoreCase))return Path.Combine(root,folder,"User","settings.json");
   }
   return !string.IsNullOrEmpty(target.ConfigPath)?target.ConfigPath:Path.Combine(root,folder,"User","settings.json");
  }
  public static bool SupportsSettings(AppTarget target) {if(target==null)return false;string kind=Kind(target);return kind=="vscode"||kind=="jetbrains";}
  public static void ResolveSettings(AppTarget target) {
   string path=SettingsPath(target);
   if(path==null&&Kind(target)=="jetbrains")throw new InvalidDataException("Каталог настроек JetBrains не определён: проверьте product-info.json. Прежний путь не используется.");
   if(path!=null)target.ConfigPath=path;
  }
  public static string LocalSettingsProxy(string value) {
   Uri uri;if(Uri.TryCreate(value,UriKind.Absolute,out uri)&&uri.Scheme=="http"&&uri.Host=="127.0.0.1"&&string.IsNullOrEmpty(uri.UserInfo))return uri.AbsoluteUri.TrimEnd('/');
   return "http://127.0.0.1:53200";
  }
  public static void ConfigureProcess(ProcessStartInfo start,string localProxy) {
   AppProxyPolicy.ChromiumArguments(localProxy); // Validate the shared bridge contract.
   foreach(string key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","http_proxy","https_proxy","all_proxy"})start.EnvironmentVariables[key]=localProxy;
   start.EnvironmentVariables["NO_PROXY"]=start.EnvironmentVariables["no_proxy"]="localhost,127.0.0.1,::1";
   start.EnvironmentVariables["NODE_USE_ENV_PROXY"]="1";
  }
  public static void ConfigureLaunch(AppTarget target,ProcessStartInfo start,string localProxy) {
   ConfigureProcess(start,localProxy);string kind=Kind(target);
   if(kind=="chromium-browser") {
    var arguments=new List<string>();
    string[] original=NativeCliApps.SplitArguments(start.Arguments);
    int separator=Array.IndexOf(original,"--");
    int optionCount=separator<0?original.Length:separator;
    for(int i=0;i<optionCount;i++) {
     if(original[i].StartsWith("--user-data-dir=",StringComparison.OrdinalIgnoreCase))continue;
     if(original[i].Equals("--user-data-dir",StringComparison.OrdinalIgnoreCase)) {
      if(i+1<optionCount&&!original[i+1].StartsWith("--",StringComparison.Ordinal))i++;
      continue;
     }
     arguments.Add(NativeShortcuts.Quote(original[i]));
    }
    string executable=Path.GetFullPath(target.ExePath).ToUpperInvariant();
    string id=AntigravityIntegration.Hash(Encoding.UTF8.GetBytes(executable)).Substring(0,16);
    string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
     "devproxy","browser-profiles",Path.GetFileNameWithoutExtension(target.ExePath)+"-"+id);
    arguments.Add(NativeShortcuts.Quote("--user-data-dir="+profile));
    start.Arguments=AppProxyPolicy.ManagedChromiumArguments(string.Join(" ",arguments),localProxy);
    for(int i=optionCount;i<original.Length;i++)start.Arguments+=" "+NativeShortcuts.Quote(original[i]);
   }
   if(kind=="opencode-desktop") {
    string current=start.EnvironmentVariables["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"];
    start.EnvironmentVariables["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"]=AppProxyPolicy.ManagedChromiumArguments(current,localProxy);
    if(IsElectronDesktop(target))start.Arguments=AppProxyPolicy.ManagedChromiumArguments(start.Arguments,localProxy);
   }
   if(kind=="jetbrains") {
    var uri=new Uri(localProxy);string existing=start.EnvironmentVariables["JAVA_TOOL_OPTIONS"];
    start.EnvironmentVariables["JAVA_TOOL_OPTIONS"]=(existing??"")+" -Dhttp.proxyHost=127.0.0.1 -Dhttp.proxyPort="+uri.Port+" -Dhttps.proxyHost=127.0.0.1 -Dhttps.proxyPort="+uri.Port+" -Dhttp.nonProxyHosts=localhost|127.*|[::1]";
   }
   if(kind=="git") {
    int count;string raw=start.EnvironmentVariables["GIT_CONFIG_COUNT"];
    if(!string.IsNullOrEmpty(raw)&&(!int.TryParse(raw,out count)||count<0||count>64))throw new InvalidOperationException("Некорректный GIT_CONFIG_COUNT.");
    count=string.IsNullOrEmpty(raw)?0:int.Parse(raw);
    foreach(var pair in new[]{new[]{"http.proxy",localProxy},new[]{"http.sslVerify","true"}}) {start.EnvironmentVariables["GIT_CONFIG_KEY_"+count]=pair[0];start.EnvironmentVariables["GIT_CONFIG_VALUE_"+count]=pair[1];count++;}
    start.EnvironmentVariables["GIT_CONFIG_COUNT"]=count.ToString();
   }
  }
  public static bool IsElectronDesktop(AppTarget target) {
   if(target==null||string.IsNullOrEmpty(target.ExePath))return false;
   string root=Path.GetDirectoryName(target.ExePath);
   if(string.IsNullOrEmpty(root))return false;
   return File.Exists(Path.Combine(root,"resources","app.asar"))||File.Exists(Path.Combine(root,"resources","app","package.json"));
  }
  public static string[] RelatedExecutables(AppTarget target) {
   var result=new List<string>();
   if(target==null||string.IsNullOrEmpty(target.ExePath))return result.ToArray();
   result.Add(Path.GetFullPath(AppProxyPolicy.Executable(target)));
   foreach(string path in AppProxyPolicy.GeminiExecutables(target))
    if(File.Exists(path)&&!result.Exists(value=>string.Equals(value,path,StringComparison.OrdinalIgnoreCase)))result.Add(path);
   if(AntigravityIntegration.IsIde(target.ExePath))try{foreach(string path in AntigravityIntegration.BackendPaths(target.ExePath))if(!result.Contains(path))result.Add(path);}catch(UnsupportedAntigravityBinaryException){}
   if(Kind(target)=="opencode-desktop")foreach(string folder in new[]{Path.GetDirectoryName(target.ExePath),Path.Combine(Path.GetDirectoryName(target.ExePath),"resources")})
    foreach(string name in new[]{"opencode-cli.exe","opencode-server.exe"}){string path=Path.Combine(folder,name);if(File.Exists(path))result.Add(path);}
   return result.ToArray();
  }
  public static string Describe(AppTarget target) {
   switch(Kind(target)) {
    case "vscode":return "Внешний метод: settings.json, ярлыки (.lnk), флаги Chromium (--proxy-server) и переменные прокси (HTTP_PROXY/HTTPS_PROXY/NODE_USE_ENV_PROXY=1). Исполняемые файлы не меняются (старый бинарный патч включается отдельной галкой).";
    case "codex-desktop":return "Патч: ярлыки, Chromium и окружение backend. config.toml и настройки sandbox не меняются.";
    case "claude-desktop":return "Запуск: параметры Chromium и окружение. Для Cowork и удалённых коннекторов проверьте маршрут отдельно.";
    case "opencode-desktop":return "Патч: ярлыки, Electron/WebView2 по структуре установки и окружение backend. Старый фоновый сервер нужно закрыть. JSON-ключ proxy не добавляется.";
    case "chromium-browser":return "Запуск через локальный мост Dagami с отдельным профилем браузера. Выберите рабочий прокси для Gemini и ChatGPT. В новый профиль нужно войти отдельно.";
    case "jetbrains":return "Патч: proxy.settings.xml, JVM и ярлыки. Gradle/Maven/SSH могут иметь отдельные настройки.";
    case "git":return "Патч: отдельная команда dagami-git и HTTP(S)-окружение. Обычный git и глобальный .gitconfig сохраняются; SSH требует своей настройки.";
    case "terminal":return "Патч: ярлык терминала с окружением прокси для дочерних команд. Системные команды в PATH не заменяются.";
    case "cli":return "Внешний метод: обёртка CLI в %LOCALAPPDATA%\\DagamiAgentProxy\\shims\\ и переменные прокси; исходные файлы CLI, параметры моделей и авторизации не меняются.";
    case "webview":return "Ярлыки и параметры WebView2/Chromium/Qt. Gemini использует отдельный мост с выбранным подключением. Доступность входа и чата проверяется отдельно.";
    default:return "Только управляемый запуск: ярлык и окружение HTTP(S). Файлы приложения и его настройки не меняются. Если программа игнорирует прокси, этот способ не перенаправит её трафик.";
   }
  }
 }
}
