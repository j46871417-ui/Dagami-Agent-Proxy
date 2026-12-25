using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DevProxyApp
{
    public sealed class BrowserExtensionTarget
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ExePath { get; set; }
        public string ExtensionsPage { get; set; }
        public string[] RegistryBases { get; set; }
        public bool SupportsRegistryAutoInstall { get; set; }
        public string InstalledVersion { get; set; }

        public bool IsInstalledInBrowser
        {
            get { return !string.IsNullOrEmpty(InstalledVersion); }
        }

        public bool NeedsUpdate
        {
            get
            {
                return IsInstalledInBrowser &&
                       !string.Equals(InstalledVersion.Trim(), BrowserExtensionManager.Version, StringComparison.OrdinalIgnoreCase);
            }
        }

        public string StatusLabel
        {
            get
            {
                if (!SupportsRegistryAutoInstall)
                    return "ручная установка (" + ExtensionsPage + ")";
                if (!IsInstalledInBrowser)
                    return "не установлено";
                if (NeedsUpdate)
                    return "v" + InstalledVersion + " → доступно v" + BrowserExtensionManager.Version;
                return "установлено v" + InstalledVersion;
            }
        }

        public override string ToString()
        {
            return Name + " — " + StatusLabel;
        }
    }

    /// <summary>
    /// Installs, updates and removes Dagami Proxy 0.5.7 browser extension per specific browser.
    /// Uses embedded signed CRX3 (public key/signature only — no private key).
    /// </summary>
    public static class BrowserExtensionManager
    {
        public const string Version = "0.5.7";
        public const string ExtensionId = "agoglmjdgbckdpofafbagelkhjockhjp";
        public const string CrxResourceName = "DevProxy.BrowserExtension.Crx";
        public static readonly string[] ExtensionFiles = new[]
        {
            "manifest.json",
            "background.js",
            "config.js",
            "route.js",
            "popup.html",
            "popup.css",
            "popup.js",
            "popup-sites.js",
            "unlock-hook.js",
            "unlock-manager.js",
            "unlock-sites.js",
            "unlock-status.js",
            "icon-16.png",
            "icon-32.png",
            "icon-48.png",
            "icon-128.png",
            "LICENSE"
        };

        sealed class BrowserSpec
        {
            public string Id;
            public string Name;
            public string ExeName;
            public string ExtensionsPage;
            public string[] RelativePaths;
            public string[] RegistryBases;
            public bool Auto;
        }

        static readonly BrowserSpec[] Specs = new[]
        {
            new BrowserSpec
            {
                Id = "chrome",
                Name = "Google Chrome",
                ExeName = "chrome.exe",
                ExtensionsPage = "chrome://extensions/",
                RelativePaths = new[]
                {
                    @"Google\Chrome\Application\chrome.exe"
                },
                RegistryBases = new[] { @"Software\Google\Chrome\Extensions" },
                Auto = true
            },
            new BrowserSpec
            {
                Id = "edge",
                Name = "Microsoft Edge",
                ExeName = "msedge.exe",
                ExtensionsPage = "edge://extensions/",
                RelativePaths = new[]
                {
                    @"Microsoft\Edge\Application\msedge.exe"
                },
                RegistryBases = new[] { @"Software\Microsoft\Edge\Extensions" },
                Auto = true
            },
            new BrowserSpec
            {
                Id = "brave",
                Name = "Brave",
                ExeName = "brave.exe",
                ExtensionsPage = "brave://extensions/",
                RelativePaths = new[]
                {
                    @"BraveSoftware\Brave-Browser\Application\brave.exe"
                },
                RegistryBases = new[]
                {
                    @"Software\BraveSoftware\Brave-Browser\Extensions",
                    @"Software\BraveSoftware\Brave\Extensions"
                },
                Auto = true
            },
            new BrowserSpec
            {
                Id = "yandex",
                Name = "Yandex Browser",
                ExeName = "browser.exe",
                ExtensionsPage = "browser://extensions/",
                RelativePaths = new[]
                {
                    @"Yandex\YandexBrowser\Application\browser.exe"
                },
                RegistryBases = new[] { @"Software\Yandex\YandexBrowser\Extensions" },
                Auto = true
            },
            new BrowserSpec
            {
                Id = "opera",
                Name = "Opera",
                ExeName = "opera.exe",
                ExtensionsPage = "opera://extensions/",
                RelativePaths = new[]
                {
                    @"Opera\opera.exe",
                    @"Programs\Opera\opera.exe",
                    @"Programs\Opera Browser\opera.exe"
                },
                RegistryBases = new string[0],
                Auto = false
            },
            new BrowserSpec
            {
                Id = "operagx",
                Name = "Opera GX",
                ExeName = "opera.exe",
                ExtensionsPage = "opera://extensions/",
                RelativePaths = new[]
                {
                    @"Programs\Opera GX\opera.exe",
                    @"Opera GX\opera.exe"
                },
                RegistryBases = new string[0],
                Auto = false
            }
        };

        public static string InstallRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DagamiProxy"); }
        }

        public static string ExtensionDir
        {
            get { return Path.Combine(InstallRoot, "extension"); }
        }

        public static string LegacyExtensionDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DagamiAgentProxy", "browser-extension"); }
        }

        public static string CrxPath
        {
            get { return Path.Combine(InstallRoot, "Dagami-Proxy-" + Version + ".crx"); }
        }

        static string AutoUpdatePrefPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "devproxy", "extension-autoupdate.txt"); }
        }

        public static bool AutoUpdateEnabled
        {
            get
            {
                try
                {
                    if (!File.Exists(AutoUpdatePrefPath)) return true;
                    string val = File.ReadAllText(AutoUpdatePrefPath).Trim();
                    return val != "0" && !string.Equals(val, "false", StringComparison.OrdinalIgnoreCase);
                }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }
            set
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(AutoUpdatePrefPath));
                    File.WriteAllText(AutoUpdatePrefPath, value ? "1" : "0", Encoding.ASCII);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public static List<BrowserExtensionTarget> DetectBrowsers()
        {
            var result = new List<BrowserExtensionTarget>();
            foreach (var spec in Specs)
            {
                string exe = FindBrowserExe(spec);
                if (string.IsNullOrEmpty(exe)) continue;
                result.Add(new BrowserExtensionTarget
                {
                    Id = spec.Id,
                    Name = spec.Name,
                    ExePath = exe,
                    ExtensionsPage = spec.ExtensionsPage,
                    RegistryBases = spec.RegistryBases,
                    SupportsRegistryAutoInstall = spec.Auto,
                    InstalledVersion = spec.Auto ? ReadRegisteredVersion(spec.RegistryBases) : null
                });
            }
            return result;
        }

        static string FindBrowserExe(BrowserSpec spec)
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };
            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                foreach (string rel in spec.RelativePaths)
                {
                    string candidate = Path.Combine(root, rel);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            // Only query THIS browser's own App Paths key (never cross-browser keys!).
            if (spec.Id != "operagx")
            {
                string appPathKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + spec.ExeName;
                string wowKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\" + spec.ExeName;
                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    foreach (var sub in new[] { appPathKey, wowKey })
                    {
                        try
                        {
                            using (var key = hive.OpenSubKey(sub))
                            {
                                string val = key == null ? null : key.GetValue(null) as string;
                                if (string.IsNullOrWhiteSpace(val)) continue;
                                val = val.Trim().Trim('"');
                                if (File.Exists(val)) return val;
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            return null;
        }

        static string ReadRegisteredVersion(string[] registryBases)
        {
            if (registryBases == null) return null;
            foreach (string regBase in registryBases)
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(regBase + "\\" + ExtensionId))
                    {
                        if (key == null) continue;
                        string ver = key.GetValue("version") as string;
                        if (!string.IsNullOrWhiteSpace(ver)) return ver.Trim();
                    }
                }
                catch (Exception) { }
            }
            return null;
        }

        public static void ExtractFiles(string directory, int port, bool writeCrx)
        {
            if (port < 1 || port > 65535) port = 53200;
            Directory.CreateDirectory(directory);
            string pac = SelectiveProxyRules.GenerateBrowserPac(port);
            string configJs = "// Generated by Dagami Agent Proxy " + Brand.Version + "\n" +
                              "globalThis.dagamiConfig = " +
                              new JavaScriptSerializer().Serialize(new { port = port, pac = pac }) + ";\n";

            var asm = typeof(BrowserExtensionManager).Assembly;
            foreach (string name in ExtensionFiles)
            {
                string destination = Path.Combine(directory, name);
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    if (name == "config.js")
                    {
                        File.WriteAllText(temporary, configJs, new UTF8Encoding(false));
                    }
                    else
                    {
                        using (var input = asm.GetManifestResourceStream("DevProxy.BrowserExtension." + name))
                        {
                            if (input == null)
                                throw new InvalidOperationException("В сборке отсутствует файл расширения: " + name);
                            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                                input.CopyTo(output);
                        }
                    }
                    if (File.Exists(destination)) File.Replace(temporary, destination, null);
                    else File.Move(temporary, destination);
                }
                finally
                {
                    if (File.Exists(temporary)) try { File.Delete(temporary); } catch (IOException) { }
                }
            }

            if (writeCrx)
            {
                Directory.CreateDirectory(InstallRoot);
                byte[] crxBytes;
                using (var input = asm.GetManifestResourceStream(CrxResourceName))
                {
                    if (input == null)
                        throw new InvalidOperationException("В сборке отсутствует подписанный CRX-пакет расширения.");
                    using (var ms = new MemoryStream())
                    {
                        input.CopyTo(ms);
                        crxBytes = ms.ToArray();
                    }
                }
                bool sameExisting = false;
                if (File.Exists(CrxPath))
                {
                    try
                    {
                        var fi = new FileInfo(CrxPath);
                        if (fi.Length == crxBytes.Length)
                        {
                            byte[] cur = File.ReadAllBytes(CrxPath);
                            sameExisting = true;
                            for (int i = 0; i < cur.Length; i++)
                                if (cur[i] != crxBytes[i]) { sameExisting = false; break; }
                        }
                    }
                    catch (IOException) { }
                }
                if (!sameExisting)
                {
                    string tempCrx = CrxPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(tempCrx, crxBytes);
                        if (File.Exists(CrxPath)) File.Replace(tempCrx, CrxPath, null);
                        else File.Move(tempCrx, CrxPath);
                    }
                    finally
                    {
                        if (File.Exists(tempCrx)) try { File.Delete(tempCrx); } catch (IOException) { }
                    }
                }
                File.WriteAllText(Path.Combine(InstallRoot, "version.txt"), Version, Encoding.ASCII);
            }
        }

        public static string InstallOrUpdateBrowser(BrowserExtensionTarget target, int port)
        {
            if (target == null) throw new ArgumentNullException("target");
            ExtractFiles(ExtensionDir, port, true);
            try { ExtractFiles(LegacyExtensionDir, port, false); } catch (IOException) { }

            if (!target.SupportsRegistryAutoInstall || target.RegistryBases == null || target.RegistryBases.Length == 0)
            {
                return target.Name + ": файлы расширения v" + Version + " распакованы в " + ExtensionDir +
                       ". Откройте " + target.ExtensionsPage + ", включите «Режим разработчика», нажмите «Загрузить распакованное» и выберите эту папку.";
            }

            foreach (string regBase in target.RegistryBases)
            {
                using (var key = Registry.CurrentUser.CreateSubKey(regBase + "\\" + ExtensionId))
                {
                    key.SetValue("path", CrxPath, RegistryValueKind.String);
                    key.SetValue("version", Version, RegistryValueKind.String);
                }
            }
            target.InstalledVersion = Version;
            return target.Name + ": расширение v" + Version + " зарегистрировано. Перезапустите " + target.Name + ", чтобы применить.";
        }

        public static string UninstallFromBrowser(BrowserExtensionTarget target)
        {
            if (target == null) throw new ArgumentNullException("target");
            if (!target.SupportsRegistryAutoInstall || target.RegistryBases == null || target.RegistryBases.Length == 0)
                return target.Name + ": удалите расширение вручную на странице " + target.ExtensionsPage + ".";

            int removed = 0;
            foreach (string regBase in target.RegistryBases)
            {
                try
                {
                    using (var parent = Registry.CurrentUser.OpenSubKey(regBase, true))
                    {
                        if (parent != null && parent.OpenSubKey(ExtensionId) != null)
                        {
                            parent.DeleteSubKeyTree(ExtensionId, false);
                            removed++;
                        }
                    }
                }
                catch (Exception) { }
            }
            target.InstalledVersion = null;
            return removed > 0
                ? target.Name + ": запись расширения удалена. Перезапустите " + target.Name + "."
                : target.Name + ": расширение не было зарегистрировано.";
        }

        /// <summary>
        /// Automatically updates ONLY browsers where Dagami Proxy extension is already installed.
        /// Never installs into browsers the user has not chosen.
        /// </summary>
        public static List<string> AutoUpdateInstalled(int port, bool force)
        {
            var notes = new List<string>();
            if (!force && !AutoUpdateEnabled) return notes;

            var browsers = DetectBrowsers();
            var toUpdate = new List<BrowserExtensionTarget>();
            foreach (var b in browsers)
            {
                if (b.SupportsRegistryAutoInstall && b.IsInstalledInBrowser && (b.NeedsUpdate || !File.Exists(CrxPath)))
                    toUpdate.Add(b);
            }
            if (toUpdate.Count == 0) return notes;

            ExtractFiles(ExtensionDir, port, true);
            try { ExtractFiles(LegacyExtensionDir, port, false); } catch (IOException) { }
            foreach (var b in toUpdate)
            {
                try
                {
                    foreach (string regBase in b.RegistryBases)
                    {
                        using (var key = Registry.CurrentUser.CreateSubKey(regBase + "\\" + ExtensionId))
                        {
                            key.SetValue("path", CrxPath, RegistryValueKind.String);
                            key.SetValue("version", Version, RegistryValueKind.String);
                        }
                    }
                    b.InstalledVersion = Version;
                    notes.Add(b.Name + ": обновлено до v" + Version);
                }
                catch (Exception ex)
                {
                    notes.Add(b.Name + ": не удалось обновить (" + ex.Message + ")");
                }
            }
            return notes;
        }
    }
}
