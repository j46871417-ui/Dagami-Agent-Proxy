using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public static class ProxyEngine

    {

        static readonly string[] ProxyEnvironmentNames = new string[] {

            "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "AGY_PROXY_URL",

            "http_proxy", "https_proxy", "all_proxy", "agy_proxy_url", "NO_PROXY", "no_proxy"

        };

        public static string NormalizeProxy(string raw)

        {

            if (string.IsNullOrEmpty(raw)) return null;

            raw = raw.Trim().Trim('"', '\'');

            if (raw.IndexOf("://", StringComparison.Ordinal) < 0) raw = "http://" + raw;

            Uri parsed;

            if (!Uri.TryCreate(raw, UriKind.Absolute, out parsed) || string.IsNullOrEmpty(parsed.Host) || parsed.Port <= 0)

                return null;

            string scheme = parsed.Scheme.ToLowerInvariant();

            if (scheme != "http" && scheme != "https") return null;

            return parsed.AbsoluteUri.TrimEnd('/');

        }

        public static List<AppTarget> ScanAllTargets(IEnumerable<AppTarget> customTargets = null)

        {

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            var list = new List<AppTarget>();

            // 1. Google Antigravity

            string antigravityExe = FindFirstExisting(new string[] {

                Path.Combine(localAppData, @"Programs\antigravity\Antigravity.exe"),

                Path.Combine(localAppData, @"antigravity\Antigravity.exe"),

                Path.Combine(progFiles, @"Antigravity\Antigravity.exe")

            });

            list.Add(new AppTarget {

                Id = "antigravity",

                DisplayName = "Google Antigravity",

                ExePath = antigravityExe,

                ConfigPath = Path.Combine(appData, @"Antigravity\User\settings.json")

            });

            // IDE 2.6 is a separate application; keep Manager and IDE discoverable together.

            list.Add(new AppTarget {

                Id = "antigravity-ide", DisplayName = "Antigravity IDE",

                ExePath = ApplicationDiscovery.AntigravityIde(new[] { Path.Combine(localAppData, "Programs"), localAppData, progFiles, progFilesX86 }),

                ConfigPath = Path.Combine(appData, @"Antigravity IDE\User\settings.json")

            });

            // 2. Cursor

            string cursorExe = FindFirstExisting(new string[] {

                Path.Combine(localAppData, @"Programs\cursor\Cursor.exe"),

                Path.Combine(localAppData, @"cursor\Cursor.exe"),

                Path.Combine(progFiles, @"Cursor\Cursor.exe")

            });

            list.Add(new AppTarget {

                Id = "cursor",

                DisplayName = "Cursor",

                ExePath = cursorExe,

                ConfigPath = Path.Combine(appData, @"Cursor\User\settings.json")

            });

            // 3. VS Code

            string codeExe = FindFirstExisting(new string[] {

                Path.Combine(localAppData, @"Programs\Microsoft VS Code\Code.exe"),

                Path.Combine(progFiles, @"Microsoft VS Code\Code.exe"),

                Path.Combine(progFilesX86, @"Microsoft VS Code\Code.exe")

            });

            list.Add(new AppTarget {

                Id = "vscode",

                DisplayName = "Visual Studio Code",

                ExePath = codeExe,

                ConfigPath = Path.Combine(appData, @"Code\User\settings.json")

            });

            // 4. Windsurf

            string windsurfExe = FindFirstExisting(new string[] {

                Path.Combine(localAppData, @"Programs\Windsurf\Windsurf.exe"),

                Path.Combine(localAppData, @"Windsurf\Windsurf.exe"),

                Path.Combine(progFiles, @"Windsurf\Windsurf.exe")

            });

            list.Add(new AppTarget {

                Id = "windsurf",

                DisplayName = "Windsurf",

                ExePath = windsurfExe,

                ConfigPath = Path.Combine(appData, @"Windsurf\User\settings.json")

            });

            // 5. VSCodium

            string vscodiumExe = FindFirstExisting(new string[] {

                Path.Combine(localAppData, @"Programs\VSCodium\VSCodium.exe"),

                Path.Combine(progFiles, @"VSCodium\VSCodium.exe")

            });

            list.Add(new AppTarget {

                Id = "vscodium",

                DisplayName = "VSCodium",

                ExePath = vscodiumExe,

                ConfigPath = Path.Combine(appData, @"VSCodium\User\settings.json")

            });

            // 6. OpenAI Codex CLI

            string codexExe = null;

            string codexBinDir = Path.Combine(localAppData, @"OpenAI\Codex\bin");

            if (Directory.Exists(codexBinDir))

            {

                try

                {

                    string[] matches = Directory.GetFiles(codexBinDir, "codex.exe", SearchOption.AllDirectories);

                    Array.Sort(matches,(a,b)=>File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));

                    if (matches.Length > 0) codexExe = matches[0];

                }

                catch { }

            }

            codexExe=ApplicationDiscovery.Cli("codex")??codexExe;

            list.Add(new AppTarget {

                Id = "codex",

                DisplayName = "Codex CLI",

                ExePath = codexExe,

                ConfigPath = null

            });

            foreach(string command in new[]{"agy","opencode","gemini","claude"}) {

                string exe=ApplicationDiscovery.Cli(command);

                list.Add(new AppTarget{Id=command+"_cli",DisplayName=command=="gemini"?"Gemini CLI":command=="claude"?"Claude Code":command=="opencode"?"OpenCode CLI":"agy CLI",ExePath=exe,ConfigPath=null});

            }

            // 8. JetBrains IDEs

            list.AddRange(ApplicationDiscovery.JetBrains(new[]{Path.Combine(progFiles,"JetBrains"),Path.Combine(localAppData,@"JetBrains\Toolbox\apps"),Path.Combine(localAppData,@"Programs\JetBrains")}));

            list.Add(new AppTarget{Id="codex-gui",DisplayName="Codex Desktop",ExePath=ApplicationDiscovery.Desktop("Codex",new[]{Path.Combine(localAppData,@"Programs\Codex\Codex.exe"),Path.Combine(localAppData,@"OpenAI\Codex\Codex.exe"),Path.Combine(progFiles,@"Codex\Codex.exe")})});

            list.Add(new AppTarget{Id="claude-gui",DisplayName="Claude Desktop",ExePath=ApplicationDiscovery.Desktop("Claude",new[]{Path.Combine(localAppData,@"AnthropicClaude\Claude.exe"),Path.Combine(localAppData,@"Programs\Claude\Claude.exe")})});
            list.Add(new AppTarget{Id="gemini-gui",DisplayName="Gemini Desktop",ExePath=ApplicationDiscovery.Desktop("Gemini",new[]{Path.Combine(localAppData,@"Programs\Gemini\Gemini.exe"),Path.Combine(progFiles,@"Google\Gemini\Gemini.exe")})??ApplicationDiscovery.Desktop("GeminiAppLauncher",new[]{Path.Combine(localAppData,@"Programs\Gemini\GeminiAppLauncher.exe")})});

            list.Add(new AppTarget{Id="opencode-gui",DisplayName="OpenCode Desktop",ExePath=ApplicationDiscovery.Desktop("OpenCode",new[]{Path.Combine(localAppData,@"Programs\OpenCode\OpenCode.exe"),Path.Combine(localAppData,@"OpenCode\OpenCode.exe"),Path.Combine(progFiles,@"OpenCode\OpenCode.exe")})});

            list.Add(new AppTarget{Id="git",DisplayName="Git (dagami-git)",ExePath=NativeCliApps.FindCommand("git",Environment.GetEnvironmentVariable("PATH"),NativeCliApps.Current.BinDirectory)??FindFirstExisting(new[]{Path.Combine(progFiles,@"Git\cmd\git.exe"),Path.Combine(localAppData,@"Programs\Git\cmd\git.exe")})});

            foreach(var target in list)try{ApplicationSupport.ResolveSettings(target);}catch(Exception ex){Logger.Log("[Detect] "+target.DisplayName+": "+ex.Message);}

            // 9. Load saved custom targets from ConfigManager

            foreach (var custom in customTargets ?? ConfigManager.Instance.CustomTargets)

            {

                list.Add(custom);

            }

            try {ApplicationDiscovery.IncludeRegistered(list,NativeCliApps.Current.RegisteredTargets());}

            catch(Exception ex){Logger.Log("[Detect] Журнал CLI: "+ex.GetType().Name);}

            try {ApplicationDiscovery.IncludeRegistered(list,NativeShortcuts.Current.RegisteredTargets());}

            catch(Exception ex){Logger.Log("[Detect] Журнал ярлыков: "+ex.GetType().Name);}

            return list;

        }

        public static string FindFirstExisting(string[] paths)

        {

            if (paths == null) return null;

            foreach (string p in paths)

            {

                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;

            }

            return null;

        }

        static string FindInPath(string exeName)

        {

            string pathEnv = Environment.GetEnvironmentVariable("PATH");

            if (string.IsNullOrEmpty(pathEnv)) return null;

            string[] dirs = pathEnv.Split(';');

            foreach (string d in dirs)

            {

                try

                {

                    string full = Path.Combine(d.Trim(), exeName);

                    if (File.Exists(full)) return full;

                }

                catch { }

            }

            return null;

        }

        public static bool ApplyProxyToTarget(AppTarget target, string proxyUrl, out string msg)

        {

            if(!ApplicationSupport.SupportsSettings(target)){msg="Этот тип приложения настраивается через управляемый запуск; конфигурация не изменена.";return false;}

            try { ApplicationSupport.ResolveSettings(target); }

            catch(Exception ex) { msg=ex.Message; return false; }

            if(ApplicationSupport.Kind(target)=="jetbrains")return JetBrainsProxySettings.Apply(target,proxyUrl,out msg);

            if (target.ConfigPath == "git://global")

            {

                msg = "Постоянное изменение глобального Git config отключено; используйте изолированную сессию или настройте Git вручную.";

                return false;

            }

            if (string.IsNullOrEmpty(target.ConfigPath))

            {

                msg = target.DisplayName + ": постоянная конфигурация для этого типа приложения не поддерживается.";

                return false;

            }

            try

            {

                string dir = Path.GetDirectoryName(target.ConfigPath);

                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string content = "{\n}";

                if (File.Exists(target.ConfigPath))

                {

                    content = File.ReadAllText(target.ConfigPath, Encoding.UTF8);

                }

                var settings = ParseSettings(content);

                object serverUrl;

                Uri server, bridge;

                if (AntigravityIntegration.IsIde(target.ExePath) && settings.TryGetValue("antigravity.serverUrl", out serverUrl) &&

                    Uri.TryCreate(Convert.ToString(serverUrl), UriKind.Absolute, out server) && Uri.TryCreate(proxyUrl, UriKind.Absolute, out bridge) &&

                    LocalProxyBridge.IsBridgeEndpoint(bridge, bridge.Port) && LocalProxyBridge.IsBridgeEndpoint(server, bridge.Port)) {

                    throw new InvalidDataException("antigravity.serverUrl указывает на прокси-мост. Удалите это значение или укажите настоящий backend agy. Прокси задаётся в http.proxy; serverUrl и CSRF не изменены.");

                }

                string backup = target.ConfigPath + ".devproxy.bak";

                if(!File.Exists(backup))WriteAtomic(backup,content);

                settings["http.proxy"] = proxyUrl;

                settings["http.proxyStrictSSL"] = true;

                settings["http.proxySupport"] = "override";

                settings["http.noProxy"] = new[]{"localhost","127.0.0.1","::1"};

                content = new JavaScriptSerializer().Serialize(settings);

                WriteAtomic(target.ConfigPath, content);

                msg = "Настройки записаны в " + target.ConfigPath;

                return true;

            }

            catch (Exception ex)

            {

                msg = ex.Message;

                return false;

            }

        }

        public static bool RestoreTarget(AppTarget target, out string msg)

        {

            if(!ApplicationSupport.SupportsSettings(target)){msg="Этот тип приложения не использует настройки IDE; конфигурация не изменена.";return false;}

            try { ApplicationSupport.ResolveSettings(target); }

            catch(Exception ex) { msg=ex.Message; return false; }

            if(ApplicationSupport.Kind(target)=="jetbrains")return JetBrainsProxySettings.Restore(target,out msg);

            if (target.ConfigPath == "git://global")

            {

                msg = "DevProxy не изменяет глобальный Git config.";

                return false;

            }

            if (string.IsNullOrEmpty(target.ConfigPath) || (!File.Exists(target.ConfigPath)&&!File.Exists(target.ConfigPath+".devproxy.bak")))

            {

                msg = "Файл конфигурации не найден.";

                return false;

            }

            try

            {

                string bak = target.ConfigPath + ".devproxy.bak";

                if (File.Exists(bak))

                {

                    var originalSettings = ParseSettings(File.ReadAllText(bak, Encoding.UTF8));

                    var currentSettings = File.Exists(target.ConfigPath)?ParseSettings(File.ReadAllText(target.ConfigPath, Encoding.UTF8)):new Dictionary<string,object>(originalSettings);

                    string[] managedKeys = new string[] {

                        "http.proxy", "http.proxyStrictSSL", "http.proxySupport", "http.noProxy"

                    };

                    foreach (string key in managedKeys)

                    {

                        if (originalSettings.ContainsKey(key)) currentSettings[key] = originalSettings[key];

                        else currentSettings.Remove(key);

                    }

                    WriteAtomic(target.ConfigPath, new JavaScriptSerializer().Serialize(currentSettings));

                    File.Delete(bak);

                    msg = "Исходные прокси-настройки восстановлены из .devproxy.bak. Ручные изменения этих ключей заменены; остальные параметры сохранены.";

                    return true;

                }

                string content = File.ReadAllText(target.ConfigPath, Encoding.UTF8);

                var settings = ParseSettings(content);

                settings.Remove("http.proxy");

                settings.Remove("http.proxyStrictSSL");

                settings.Remove("http.proxySupport");

                settings.Remove("http.noProxy");

                content = new JavaScriptSerializer().Serialize(settings);

                WriteAtomic(target.ConfigPath, content);

                msg = "Ключи прокси, включая ручные значения, удалены из " + target.ConfigPath;

                return true;

            }

            catch (Exception ex)

            {

                msg = ex.Message;

                return false;

            }

        }

        public static void UpdateAppShortcut(AppTarget target, string proxyUrl, bool remove)

        {

            try

            {

                if (string.IsNullOrEmpty(target.ExePath)) return;

                string exeName = Path.GetFileNameWithoutExtension(target.ExePath);

                string[] desktopDirs = new string[] {

                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),

                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive\\Desktop")

                };

                foreach (string d in desktopDirs)

                {

                    if (!Directory.Exists(d)) continue;

                    string lnkPath = Path.Combine(d, exeName + ".lnk");

                    if (!File.Exists(lnkPath))

                    {

                        foreach (string file in Directory.GetFiles(d, "*.lnk"))

                        {

                            if (Path.GetFileNameWithoutExtension(file).Equals(exeName, StringComparison.OrdinalIgnoreCase) ||

                                (target.Id == "antigravity" && Path.GetFileNameWithoutExtension(file).IndexOf("Antigravity", StringComparison.OrdinalIgnoreCase) >= 0))

                            {

                                lnkPath = file;

                                break;

                            }

                        }

                    }

                    if (File.Exists(lnkPath))

                    {

                        UpdateShortcutFile(lnkPath, target.ExePath, proxyUrl, remove);

                    }

                }

            }

            catch (Exception error)
            {
                Logger.Trace("[Shortcut] Update failed for " + target.Id + ": " + error.GetType().Name);
            }

        }

        static void WriteAtomic(string path, string content)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(path)) {
                byte[] existing = File.ReadAllBytes(path);
                bool bom = existing.Length >= 3 && existing[0] == 239 && existing[1] == 187 && existing[2] == 191;
                // ReadAllText hides BOM, but IDE components using JSON.parse do
                // not accept it. Identical text must still repair legacy files.
                if (!bom && string.Equals(Encoding.UTF8.GetString(existing), content, StringComparison.Ordinal)) return;
            }
            string temporary = Path.Combine(directory, ".devproxy-" + Guid.NewGuid().ToString("N") + ".tmp");
            try {
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            } finally {
                if (File.Exists(temporary)) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        static void UpdateShortcutFile(string lnkPath, string exePath, string proxyUrl, bool remove)

        {

            object shell = null;

            object shortcut = null;

            try

            {

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");

                if (shellType == null) return;

                shell = Activator.CreateInstance(shellType);

                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });

                Type scType = shortcut.GetType();

                string existingArguments = Convert.ToString(scType.InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null));

                string existingTarget = Convert.ToString(scType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null));

                if (existingArguments.StartsWith("--shortcut-launch ", StringComparison.Ordinal) &&

                    (Path.GetFileNameWithoutExtension(existingTarget).StartsWith("DevProxy", StringComparison.OrdinalIgnoreCase) ||

                     Path.GetFileNameWithoutExtension(existingTarget).Equals("DagamiAgentProxy", StringComparison.OrdinalIgnoreCase)))

                {

                    Logger.Log("[Shortcut] Управляемый ярлык сохранён; для отката используйте «Вернуть прямой запуск».");

                    return;

                }

                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { exePath });

                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(exePath) });

                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { exePath + ",0" });

                if (remove || string.IsNullOrEmpty(proxyUrl))

                {

                    scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { "" });

                }

                else

                {

                    scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { "--proxy-server=\"" + proxyUrl + "\" --proxy-bypass-list=\"<-loopback>;<local>;localhost;127.0.0.1;::1\"" });

                }

                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);

                Logger.Log("[*] Ярлык на рабочем столе обновлен: " + Path.GetFileName(lnkPath));

            }

            catch (Exception ex)

            {

                Logger.Log("[-] Ошибка обновления ярлыка: " + ex.Message);

            }

            finally {

                if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);

                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);

            }

        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]

        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        const int HWND_BROADCAST = 0xffff;

        const uint WM_SETTINGCHANGE = 0x001A;

        const uint SMTO_ABORTIFHUNG = 0x0002;

        public static void BroadcastEnvironmentChange()

        {

            try

            {

                UIntPtr result;

                SendMessageTimeout((IntPtr)HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 2000, out result);

            }

            catch { }

        }

        public static void ApplySystemEnvironment(string proxyUrl) {
            ProxyEnvironment.Apply(ConfigManager.Instance, new WindowsProxyEnvironmentStore(), proxyUrl);
        }
        public static void ClearSystemEnvironment() {
            ProxyEnvironment.Restore(ConfigManager.Instance, new WindowsProxyEnvironmentStore());
        }
        public static void BroadcastProxyEnvironmentChange() { BroadcastEnvironmentChange(); }

        public static void RunGitCmd(string args)

        {

            try

            {

                ProcessStartInfo psi = new ProcessStartInfo("git", args);

                psi.UseShellExecute = false;

                psi.CreateNoWindow = true;

                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(3000);
                }

            }

            catch (Exception error) { throw new IOException("Не удалось изменить переменные прокси Windows. Копия для восстановления сохранена.", error); }

        }

        public static bool ApplyProxyAll(string proxyUrl)

        {

            bool attempted = false;

            bool success = true;

            foreach (var t in ScanAllTargets())

            {

                string msg;

                if (ApplyProxyToTarget(t, proxyUrl, out msg))

                {

                    attempted = true;

                    Console.WriteLine("[+] " + t.DisplayName + ": " + msg);

                }

                else if (!string.IsNullOrEmpty(t.ConfigPath) && t.ConfigPath != "git://global")

                {

                    attempted = true;

                    success = false;

                    Logger.Log("[-] " + t.DisplayName + ": " + msg);

                }

            }

            if (ConfigManager.Instance.SetSystemEnv) ApplySystemEnvironment(proxyUrl);

            return attempted && success;

        }

        public static bool RemoveAll()

        {

            bool restored = false;

            foreach (var t in ScanAllTargets())

            {

                string msg;

                if (RestoreTarget(t, out msg))

                {

                    restored = true;

                    Console.WriteLine("[+] " + t.DisplayName + ": " + msg);

                }

            }

            if (ConfigManager.Instance.SetSystemEnv) ClearSystemEnvironment();

            return restored;

        }

        public static void ShowStatus()

        {

            foreach (var t in ScanAllTargets())

            {

                Console.WriteLine("• " + t.DisplayName + (t.IsInstalled ? " (Установлено)" : " (Не найдено)"));

            }

        }

        public static string StripJsonComments(string json)

        {

            StringBuilder sb = new StringBuilder();

            bool inString = false;

            bool escape = false;

            int i = 0;

            int n = json.Length;

            while (i < n)

            {

                char c = json[i];

                if (inString)

                {

                    sb.Append(c);

                    if (escape) escape = false;

                    else if (c == '\\') escape = true;

                    else if (c == '"') inString = false;

                    i++;

                    continue;

                }

                if (c == '"')

                {

                    inString = true;

                    sb.Append(c);

                    i++;

                    continue;

                }

                if (c == '/' && i + 1 < n)

                {

                    if (json[i + 1] == '/')

                    {

                        while (i < n && json[i] != '\n') i++;

                        if (i < n) { sb.Append(json[i]); i++; }

                        continue;

                    }

                    if (json[i + 1] == '*')

                    {

                        i += 2;

                        while (i + 1 < n && !(json[i] == '*' && json[i + 1] == '/')) i++;

                        i += 2;

                        continue;

                    }

                }

                sb.Append(c);

                i++;

            }

            return sb.ToString();

        }

        static Dictionary<string, object> ParseSettings(string json)

        {

            string cleaned = StripTrailingCommas(StripJsonComments(json));

            var settings = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(cleaned);

            if (settings == null) throw new InvalidDataException("Configuration root must be a JSON object.");

            return settings;

        }

        static string StripTrailingCommas(string json)

        {

            StringBuilder output = new StringBuilder();

            bool inString = false;

            bool escape = false;

            for (int i = 0; i < json.Length; i++)

            {

                char current = json[i];

                if (inString)

                {

                    output.Append(current);

                    if (escape) escape = false;

                    else if (current == '\\') escape = true;

                    else if (current == '"') inString = false;

                    continue;

                }

                if (current == '"')

                {

                    inString = true;

                    output.Append(current);

                    continue;

                }

                if (current == ',')

                {

                    int lookahead = i + 1;

                    while (lookahead < json.Length && char.IsWhiteSpace(json[lookahead])) lookahead++;

                    if (lookahead < json.Length && (json[lookahead] == '}' || json[lookahead] == ']')) continue;

                }

                output.Append(current);

            }

            return output.ToString();

        }

        static string UpsertJsonField(string json, string key, string value)

        {

            string pattern = @"\""" + Regex.Escape(key) + @"\""\s*:\s*(?:\""[^\""]*\""|true|false|\d+|null)";

            if (Regex.IsMatch(json, pattern))

            {

                return Regex.Replace(json, pattern, "\"" + key + "\": " + value);

            }

            int lastBrace = json.LastIndexOf('}');

            if (lastBrace >= 0)

            {

                string prefix = json.Substring(0, lastBrace).TrimEnd();

                bool hasProps = prefix.Length > 0 && prefix[prefix.Length - 1] != '{';

                return prefix + (hasProps ? ",\n" : "\n") + "  \"" + key + "\": " + value + "\n}";

            }

            return json;

        }

        static string RemoveJsonField(string json, string key)

        {

            string pattern = @"\""" + Regex.Escape(key) + @"\""\s*:\s*(?:\""[^\""]*\""|true|false|\d+|null)\s*,?";

            string res = Regex.Replace(json, pattern, "");

            res = Regex.Replace(res, @",\s*(\})", "$1");

            return res;

        }

        static string EscapeJson(string str)

        {

            if (str == null) return "";

            return str.Replace("\\", "\\\\").Replace("\"", "\\\"");

        }

    }
}
