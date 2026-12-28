using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public sealed class PrivateDagamiConfig
    {
        public string DohUrl { get; set; }
        public string ProxyUrl { get; set; }
        public string FallbackProxyUrl { get; set; }
        public string ExitSlot { get; set; }
        public string CabinetCode { get; set; }
        public string FetchedAtUtc { get; set; }
        public string LastStatus { get; set; }
        public int DeviceCount { get; set; }
    }

    public sealed class PrivateDagamiResult
    {
        public bool Ok { get; set; }
        public string DohUrl { get; set; }
        public string ProxyUrl { get; set; }
        public string FallbackProxyUrl { get; set; }
        public string ExitSlot { get; set; }
        public string Status { get; set; }
        public int DeviceCount { get; set; }
        public bool UsedDirectUrl { get; set; }
    }

    /// <summary>
    /// Supports personal paid HTTPS proxy URLs, direct personal DoH URLs, and web-cabinet codes from https://private.dagami.best/.
    /// All secrets (cabinet code, personal DoH URL, proxy credentials) are protected with Windows DPAPI.
    /// </summary>
    public static class PrivateDagamiAccess
    {
        public const string BaseUrl = "https://private.dagami.best/";
        public const string FallbackBaseUrl = "https://48.102.164.96/";
        public const string ProfileName = "Private Dagami (private.dagami.best)";
        static readonly Uri BaseUri = new Uri(BaseUrl);
        static readonly Uri FallbackBaseUri = new Uri(FallbackBaseUrl);
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Dagami.PrivateBest.v1");
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "devproxy");
        static readonly string StoreFile = Path.Combine(Folder, "private-dagami.dat");
        static readonly Regex Token43Regex = new Regex("^[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant);

        static readonly Regex CsrfRegex = new Regex(
            "name\\s*=\\s*[\"']csrf[\"'][^>]*value\\s*=\\s*[\"']([^\"']+)[\"']",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex CsrfAltRegex = new Regex(
            "value\\s*=\\s*[\"']([^\"']+)[\"'][^>]*name\\s*=\\s*[\"']csrf[\"']",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex DohUrlRegex = new Regex(
            "https://[^\\s\"'<>]*(?:private\\.dagami\\.best|dagami\\.best)[^\\s\"'<>]*(?:dns-query|doh|/q|/dns)[^\\s\"'<>]*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex AnyDohUrlRegex = new Regex(
            "https://[^\\s\"'<>]+/dns-query[^\\s\"'<>]*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ProxyUrlRegex = new Regex(
            "(?:https?|socks5s?|socks5|socks4a?)://[^\\s\"'<>]+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ErrorBoxRegex = new Regex(
            "<(?:p|div|span)[^>]*class\\s*=\\s*[\"'][^\"']*error[^\"']*[\"'][^>]*>(.*?)</(?:p|div|span)>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        static readonly Regex NoticeBoxRegex = new Regex(
            "<(?:p|div|span)[^>]*class\\s*=\\s*[\"'][^\"']*notice[^\"']*[\"'][^>]*>(.*?)</(?:p|div|span)>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        static readonly Regex FormTagRegex = new Regex(
            "<form\\b([^>]*)>(.*?)</form>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        static readonly Regex ActionAttrRegex = new Regex(
            "action\\s*=\\s*[\"']([^\"']*)[\"']",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsPrivateBestInput(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.Length == 0) return false;
            if (ManagedAccess.IsAccessCode(value)) return false;
            return IsDirectPaidProxyUrl(value) || IsDirectDohUrl(value) || LooksLikeCabinetCode(value);
        }

        public static bool IsDirectPaidProxyUrl(string raw)
        {
            string value = (raw ?? "").Trim();
            Uri u;
            if (!Uri.TryCreate(value, UriKind.Absolute, out u)) return false;
            if (!string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.IsNullOrEmpty(u.UserInfo)) return false;
            string path = u.AbsolutePath ?? "";
            if (path.Length > 0 && path != "/") return false;
            int colon = u.UserInfo.IndexOf(':');
            if (colon <= 0 || colon >= u.UserInfo.Length - 1) return false;
            string user = Uri.UnescapeDataString(u.UserInfo.Substring(0, colon));
            string host = (u.IdnHost ?? "").ToLowerInvariant();
            if (user.StartsWith("dgmp_", StringComparison.OrdinalIgnoreCase)) return true;
            return host == "private.dagami.best" || host.EndsWith(".dagami.best") || host == "48.102.164.96";
        }

        public static bool IsDirectDohUrl(string raw)
        {
            string value = (raw ?? "").Trim();
            if (IsDirectPaidProxyUrl(value)) return false;
            Uri u;
            if (!Uri.TryCreate(value, UriKind.Absolute, out u)) return false;
            if (!string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(u.UserInfo)) return false;
            string host = (u.IdnHost ?? "").ToLowerInvariant();
            if (host == "private.dagami.best" || host.EndsWith(".dagami.best") || host == "dagami.best")
                return true;
            if (u.AbsolutePath.IndexOf("/dns-query", StringComparison.OrdinalIgnoreCase) >= 0 &&
                host.IndexOf("dagami", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        internal static string SavedPaidProxyReserve()
        {
            var cfg = Load();
            if (cfg == null || string.IsNullOrWhiteSpace(cfg.ProxyUrl)) return null;
            Uri u;
            if (!UpstreamProxyDiagnostics.TryParse(cfg.ProxyUrl.Trim(), out u) || u.Scheme != Uri.UriSchemeHttps)
                return null;
            return cfg.ProxyUrl.Trim();
        }

        public static bool LooksLikeCabinetCode(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.Length < 6 || value.Length > 256) return false;
            if (value.IndexOf("://", StringComparison.Ordinal) >= 0) return false;
            if (value.IndexOf(' ') >= 0 || value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0) return false;
            if (ManagedAccess.IsAccessCode(value)) return false;
            return true;
        }

        public static bool HasSaved()
        {
            return File.Exists(StoreFile);
        }

        public static PrivateDagamiConfig Load()
        {
            try
            {
                if (!File.Exists(StoreFile)) return null;
                byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(StoreFile), Entropy, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(clear);
                var cfg = new JavaScriptSerializer().Deserialize<PrivateDagamiConfig>(json);
                if (cfg == null) return null;
                if (string.IsNullOrWhiteSpace(cfg.DohUrl) && string.IsNullOrWhiteSpace(cfg.ProxyUrl) && string.IsNullOrWhiteSpace(cfg.CabinetCode))
                    return null;
                return cfg;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (CryptographicException) { return null; }
            catch (ArgumentException) { return null; }
        }

        public static void Save(PrivateDagamiConfig cfg)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            Directory.CreateDirectory(Folder);
            string json = new JavaScriptSerializer().Serialize(cfg);
            byte[] protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), Entropy, DataProtectionScope.CurrentUser);
            string temp = Path.Combine(Folder, ".private-dagami-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllBytes(temp, protectedBytes);
                if (File.Exists(StoreFile)) File.Replace(temp, StoreFile, null);
                else File.Move(temp, StoreFile);
            }
            finally
            {
                if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { }
            }
        }

        public static void Clear()
        {
            try { if (File.Exists(StoreFile)) File.Delete(StoreFile); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static string Mask(string value)
        {
            string s = (value ?? "").Trim();
            if (s.Length == 0) return "";
            Uri u;
            if (Uri.TryCreate(s, UriKind.Absolute, out u))
            {
                string hostPart = u.IsDefaultPort ? u.Host : (u.Host + ":" + u.Port);
                if (!string.IsNullOrEmpty(u.UserInfo))
                {
                    int colon = u.UserInfo.IndexOf(':');
                    string user = colon > 0 ? Uri.UnescapeDataString(u.UserInfo.Substring(0, colon)) : "";
                    hostPart = (user.Length > 0 ? (user + ":•••@") : "•••@") + hostPart;
                }
                string path = u.AbsolutePath ?? "";
                bool safePath = path.Length == 0 || path == "/" || string.Equals(path, "/dns-query", StringComparison.OrdinalIgnoreCase);
                if (!safePath || !string.IsNullOrEmpty(u.Query))
                    return u.Scheme + "://" + hostPart + "/…";
                return u.Scheme + "://" + hostPart + (path == "/" && !string.IsNullOrEmpty(u.UserInfo) ? "" : path);
            }
            if (s.Length <= 8) return "••••";
            return s.Substring(0, 4) + "…" + s.Substring(s.Length - 2);
        }

        public static PrivateDagamiResult Connect(string rawInput, bool applyToConfig)
        {
            string input = (rawInput ?? "").Trim();
            if (string.IsNullOrEmpty(input))
                return new PrivateDagamiResult { Ok = false, Status = "Введите код, персональный прокси или DoH-ссылку с https://private.dagami.best/." };

            PrivateDagamiResult res;
            if (IsDirectPaidProxyUrl(input))
            {
                Uri proxyUri;
                if (!Uri.TryCreate(input, UriKind.Absolute, out proxyUri))
                    return new PrivateDagamiResult { Ok = false, Status = "Укажите корректный адрес HTTPS-прокси." };
                int colon = proxyUri.UserInfo.IndexOf(':');
                string pass = colon > 0 ? Uri.UnescapeDataString(proxyUri.UserInfo.Substring(colon + 1)) : "";
                string doh = Token43Regex.IsMatch(pass) ? ("https://private.dagami.best/dns/" + pass) : "";
                string fallback = "";
                if (Token43Regex.IsMatch(pass) && !string.Equals(proxyUri.IdnHost, "48.102.164.96", StringComparison.OrdinalIgnoreCase))
                    fallback = "https://" + proxyUri.UserInfo + "@48.102.164.96:443";
                res = new PrivateDagamiResult
                {
                    Ok = true,
                    ProxyUrl = input,
                    FallbackProxyUrl = fallback,
                    DohUrl = doh,
                    DeviceCount = 1,
                    UsedDirectUrl = true,
                    Status = "Отдельный платный HTTPS-прокси сохранён и подключён."
                };
                Save(new PrivateDagamiConfig
                {
                    DohUrl = res.DohUrl,
                    ProxyUrl = res.ProxyUrl,
                    FallbackProxyUrl = res.FallbackProxyUrl,
                    CabinetCode = "",
                    FetchedAtUtc = DateTime.UtcNow.ToString("o"),
                    LastStatus = res.Status,
                    DeviceCount = 1
                });
            }
            else if (IsDirectDohUrl(input))
            {
                Uri dohUri;
                if (!Uri.TryCreate(input, UriKind.Absolute, out dohUri) || dohUri.Scheme != "https")
                    return new PrivateDagamiResult { Ok = false, Status = "Укажите корректную HTTPS DoH-ссылку." };
                res = new PrivateDagamiResult
                {
                    Ok = true,
                    DohUrl = input,
                    UsedDirectUrl = true,
                    Status = "Персональный DoH с private.dagami.best сохранён."
                };
                Save(new PrivateDagamiConfig
                {
                    DohUrl = res.DohUrl,
                    ProxyUrl = "",
                    FallbackProxyUrl = "",
                    CabinetCode = "",
                    FetchedAtUtc = DateTime.UtcNow.ToString("o"),
                    LastStatus = res.Status,
                    DeviceCount = 1
                });
            }
            else
            {
                res = FetchFromCabinet(input);
                if (!res.Ok) return res;
                Save(new PrivateDagamiConfig
                {
                    DohUrl = res.DohUrl ?? "",
                    ProxyUrl = res.ProxyUrl ?? "",
                    FallbackProxyUrl = res.FallbackProxyUrl ?? "",
                    ExitSlot = res.ExitSlot ?? "",
                    CabinetCode = input,
                    FetchedAtUtc = DateTime.UtcNow.ToString("o"),
                    LastStatus = res.Status,
                    DeviceCount = res.DeviceCount
                });
            }

            if (applyToConfig) ApplyToConfig(res.DohUrl, res.ProxyUrl, res.FallbackProxyUrl);
            return res;
        }

        public static PrivateDagamiResult RefreshSaved(bool applyToConfig)
        {
            var cfg = Load();
            if (cfg == null)
                return new PrivateDagamiResult { Ok = false, Status = "Сохраните код, прокси или DoH-ссылку private.dagami.best." };
            if (!string.IsNullOrWhiteSpace(cfg.CabinetCode))
            {
                var refreshed = FetchFromCabinet(cfg.CabinetCode);
                if (refreshed.Ok)
                {
                    cfg.DohUrl = !string.IsNullOrWhiteSpace(refreshed.DohUrl) ? refreshed.DohUrl : cfg.DohUrl;
                    cfg.ProxyUrl = !string.IsNullOrWhiteSpace(refreshed.ProxyUrl) ? refreshed.ProxyUrl : cfg.ProxyUrl;
                    cfg.FallbackProxyUrl = !string.IsNullOrWhiteSpace(refreshed.FallbackProxyUrl) ? refreshed.FallbackProxyUrl : cfg.FallbackProxyUrl;
                    cfg.ExitSlot = !string.IsNullOrWhiteSpace(refreshed.ExitSlot) ? refreshed.ExitSlot : cfg.ExitSlot;
                    cfg.FetchedAtUtc = DateTime.UtcNow.ToString("o");
                    cfg.LastStatus = refreshed.Status;
                    cfg.DeviceCount = refreshed.DeviceCount;
                    Save(cfg);
                    if (applyToConfig) ApplyToConfig(cfg.DohUrl, cfg.ProxyUrl, cfg.FallbackProxyUrl);
                    return refreshed;
                }
                if (string.IsNullOrWhiteSpace(cfg.DohUrl) && string.IsNullOrWhiteSpace(cfg.ProxyUrl))
                    return refreshed;
            }
            if (applyToConfig) ApplyToConfig(cfg.DohUrl, cfg.ProxyUrl, cfg.FallbackProxyUrl);
            return new PrivateDagamiResult
            {
                Ok = !string.IsNullOrWhiteSpace(cfg.DohUrl) || !string.IsNullOrWhiteSpace(cfg.ProxyUrl),
                DohUrl = cfg.DohUrl,
                ProxyUrl = cfg.ProxyUrl,
                FallbackProxyUrl = cfg.FallbackProxyUrl,
                ExitSlot = cfg.ExitSlot,
                DeviceCount = cfg.DeviceCount,
                Status = "Используются сохранённые адреса private.dagami.best."
            };
        }

        public static void ApplyToConfig(string dohUrl, string proxyUrl, string fallbackProxyUrl = null)
        {
            bool clearedLaunchRoute = false;
            bool hasProxy = !string.IsNullOrWhiteSpace(proxyUrl);
            ConfigManager.Instance.ChangeConnection(cfg =>
            {
                if (!string.IsNullOrWhiteSpace(dohUrl))
                {
                    cfg.DnsHost = dohUrl.Trim();
                    // When a paid HTTPS proxy is active, tunnel AI domains through the proxy gateway
                    // instead of bypassing it via local Smart-DNS resolution.
                    cfg.UseDagamiDns = !hasProxy;
                    cfg.ActiveExternalDns = false;
                }
                else if (hasProxy)
                {
                    cfg.UseDagamiDns = false;
                    cfg.ActiveExternalDns = false;
                }
                if (hasProxy)
                {
                    cfg.CustomProxy = proxyUrl.Trim();
                    cfg.LastProxy = proxyUrl.Trim();
                    cfg.PublicProxySelected = false;
                    cfg.ActiveAutomaticHttpsReserve = false;
                    cfg.UseProxy = true;
                    cfg.SetProxySelectionDraft("custom", proxyUrl.Trim(), cfg.SavedProxyRequireGemini);
                }
                else
                {
                    // DoH-only private.dagami.best profile: disable any stale upstream proxy so
                    // non-Smart-DNS traffic does not hit a dead previous gateway and return 502.
                    cfg.PublicProxySelected = false;
                    cfg.ActiveAutomaticHttpsReserve = false;
                    cfg.UseProxy = false;
                    cfg.LastProxy = "direct";
                }
                clearedLaunchRoute = cfg.ClearAntigravityLaunchRouteInPlace();
            });
            if (hasProxy && !string.IsNullOrWhiteSpace(fallbackProxyUrl))
            {
                string existingReserve = ConfigManager.Instance.AutomaticHttpsReserve;
                if (string.IsNullOrWhiteSpace(existingReserve) || IsDirectPaidProxyUrl(existingReserve))
                {
                    try { ConfigManager.Instance.SaveAutomaticHttpsReserve(fallbackProxyUrl.Trim(), true); }
                    catch (ArgumentException) { }
                }
            }
            if (clearedLaunchRoute)
                Logger.Log("[Antigravity] Сохранённый автоподбором маршрут сброшен после настройки private.dagami.best.");
        }

        public static PrivateDagamiResult FetchFromCabinet(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return new PrivateDagamiResult { Ok = false, Status = "Пустой код доступа private.dagami.best." };

            ManagedAccess.ConfigureControlTls();
            PrivateDagamiResult apiRes;
            if (TryConnectJsonApi(BaseUri, code.Trim(), out apiRes) || TryConnectJsonApi(FallbackBaseUri, code.Trim(), out apiRes))
                return apiRes;

            var cookies = new CookieContainer();
            try
            {
                string landingHtml = HttpGet(BaseUri, cookies);
                string csrf = ExtractCsrf(landingHtml);
                if (string.IsNullOrEmpty(csrf))
                    return new PrivateDagamiResult { Ok = false, Status = "Не удалось получить форму входа на private.dagami.best." };

                // Try /login first (existing cabinet).
                string body = "csrf=" + Uri.EscapeDataString(csrf) + "&code=" + Uri.EscapeDataString(code.Trim());
                string html = HttpPostForm(new Uri(BaseUri, "login"), body, cookies);

                var parsed = ParseCabinetHtml(html);
                if (string.IsNullOrEmpty(parsed.DohUrl) && string.IsNullOrEmpty(parsed.ProxyUrl))
                {
                    // If /login returned an error or landed back on the login form, try /activate once.
                    string loginErr = ExtractFirstMatch(ErrorBoxRegex, html);
                    string activateCsrf = ExtractCsrf(html);
                    if (string.IsNullOrEmpty(activateCsrf))
                    {
                        string reload = HttpGet(BaseUri, cookies);
                        activateCsrf = ExtractCsrf(reload);
                    }
                    bool stillOnForm = html.IndexOf("action=\"/login\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       html.IndexOf("action='/login'", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       html.IndexOf("action=\"/activate\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       html.IndexOf("action='/activate'", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (stillOnForm && !string.IsNullOrEmpty(activateCsrf))
                    {
                        string actBody = "csrf=" + Uri.EscapeDataString(activateCsrf) + "&code=" + Uri.EscapeDataString(code.Trim());
                        string actHtml = HttpPostForm(new Uri(BaseUri, "activate"), actBody, cookies);
                        var actParsed = ParseCabinetHtml(actHtml);
                        if (!string.IsNullOrEmpty(actParsed.DohUrl) || !string.IsNullOrEmpty(actParsed.ProxyUrl))
                        {
                            html = actHtml;
                            parsed = actParsed;
                        }
                        else
                        {
                            string actErr = ExtractFirstMatch(ErrorBoxRegex, actHtml);
                            if (!string.IsNullOrEmpty(actErr))
                                return new PrivateDagamiResult { Ok = false, Status = "private.dagami.best: " + actErr };
                            html = actHtml;
                            parsed = actParsed;
                        }
                    }
                    else if (!string.IsNullOrEmpty(loginErr))
                    {
                        return new PrivateDagamiResult { Ok = false, Status = "private.dagami.best: " + loginErr };
                    }
                }

                // If logged into cabinet without a device yet, try submitting the "add device" form once.
                if (string.IsNullOrEmpty(parsed.DohUrl) && string.IsNullOrEmpty(parsed.ProxyUrl))
                {
                    string addAction, addCsrf;
                    if (TryFindAddDeviceForm(html, out addAction, out addCsrf))
                    {
                        Uri target = new Uri(BaseUri, addAction);
                        if (string.Equals(target.Host, BaseUri.Host, StringComparison.OrdinalIgnoreCase))
                        {
                            string devBody = "csrf=" + Uri.EscapeDataString(addCsrf) + "&name=" + Uri.EscapeDataString("Dagami Agent Proxy Windows");
                            string devHtml = HttpPostForm(target, devBody, cookies);
                            var devParsed = ParseCabinetHtml(devHtml);
                            if (!string.IsNullOrEmpty(devParsed.DohUrl) || !string.IsNullOrEmpty(devParsed.ProxyUrl))
                                parsed = devParsed;
                        }
                    }
                }

                if (string.IsNullOrEmpty(parsed.DohUrl) && string.IsNullOrEmpty(parsed.ProxyUrl))
                {
                    string notice = ExtractFirstMatch(NoticeBoxRegex, html);
                    string err = ExtractFirstMatch(ErrorBoxRegex, html);
                    if (!string.IsNullOrEmpty(err))
                        return new PrivateDagamiResult { Ok = false, Status = "private.dagami.best: " + err };
                    if (!string.IsNullOrEmpty(notice))
                        return new PrivateDagamiResult { Ok = false, Status = "Кабинет открыт (" + notice + "), но адрес DoH/прокси не найден. Скопируйте персональную DoH-ссылку из кабинета и вставьте сюда." };
                    return new PrivateDagamiResult { Ok = false, Status = "Не удалось извлечь DoH или прокси с private.dagami.best. Нажмите «Открыть private.dagami.best», создайте устройство и вставьте персональную DoH-ссылку." };
                }

                string summary = "Подключено к private.dagami.best";
                if (!string.IsNullOrEmpty(parsed.DohUrl) && !string.IsNullOrEmpty(parsed.ProxyUrl))
                    summary += " (DNS и прокси получены автоматически).";
                else if (!string.IsNullOrEmpty(parsed.DohUrl))
                    summary += " (DoH-адрес получен автоматически).";
                else
                    summary += " (адрес прокси получен автоматически).";
                parsed.Ok = true;
                parsed.Status = summary;
                return parsed;
            }
            catch (WebException ex)
            {
                using (var resp = ex.Response as HttpWebResponse)
                {
                    if (resp != null)
                        return new PrivateDagamiResult { Ok = false, Status = "private.dagami.best вернул HTTP " + (int)resp.StatusCode + "." };
                }
                return new PrivateDagamiResult { Ok = false, Status = "Не удалось связаться с private.dagami.best: " + ex.Message };
            }
            catch (Exception ex)
            {
                return new PrivateDagamiResult { Ok = false, Status = "Ошибка private.dagami.best: " + ex.Message };
            }
        }

        public static PrivateDagamiResult ParseCabinetHtml(string html)
        {
            var res = new PrivateDagamiResult();
            if (string.IsNullOrEmpty(html)) return res;

            string decoded = WebUtility.HtmlDecode(html);
            var dohMatch = DohUrlRegex.Match(decoded);
            if (!dohMatch.Success) dohMatch = AnyDohUrlRegex.Match(decoded);
            if (dohMatch.Success)
            {
                string candidate = TrimUrlPunctuation(dohMatch.Value);
                Uri u;
                if (Uri.TryCreate(candidate, UriKind.Absolute, out u) && u.Scheme == "https")
                    res.DohUrl = candidate;
            }

            foreach (Match m in ProxyUrlRegex.Matches(decoded))
            {
                string candidate = TrimUrlPunctuation(m.Value);
                Uri u;
                if (!Uri.TryCreate(candidate, UriKind.Absolute, out u)) continue;
                string host = (u.IdnHost ?? "").ToLowerInvariant();
                if (string.IsNullOrEmpty(host)) continue;
                if (((host == "private.dagami.best" || host == "dagami.best") && string.IsNullOrEmpty(u.UserInfo)) ||
                    host.EndsWith(".apple.com") || host.EndsWith("google.com") || host.EndsWith("mozilla.org") ||
                    host.EndsWith("brave.com") || host.EndsWith("microsoft.com") || host.EndsWith("github.com") || host == "t.me")
                    continue;
                if (!string.IsNullOrEmpty(res.DohUrl) && string.Equals(candidate, res.DohUrl, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (candidate.IndexOf("/dns-query", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    u.AbsolutePath.IndexOf("/dns/", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                if (u.Scheme.StartsWith("socks", StringComparison.OrdinalIgnoreCase) ||
                    (u.Port != 80 && u.Port != 443) || u.UserInfo.Length > 0)
                {
                    if (string.IsNullOrEmpty(res.ProxyUrl))
                    {
                        res.ProxyUrl = candidate;
                    }
                    else if (string.IsNullOrEmpty(res.FallbackProxyUrl) && !string.Equals(candidate, res.ProxyUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        res.FallbackProxyUrl = candidate;
                        break;
                    }
                }
            }

            int devMatches = Regex.Matches(decoded, "class\\s*=\\s*[\"'][^\"']*\\bdevice\\b[^\"']*[\"']", RegexOptions.IgnoreCase).Count;
            res.DeviceCount = devMatches > 0 ? devMatches : (!string.IsNullOrEmpty(res.DohUrl) ? 1 : 0);
            return res;
        }

        public static string ExtractCsrf(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            var m = CsrfRegex.Match(html);
            if (!m.Success) m = CsrfAltRegex.Match(html);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        }

        static bool TryFindAddDeviceForm(string html, out string action, out string csrf)
        {
            action = null;
            csrf = null;
            if (string.IsNullOrEmpty(html)) return false;
            foreach (Match fm in FormTagRegex.Matches(html))
            {
                string attrs = fm.Groups[1].Value;
                string inner = fm.Groups[2].Value;
                var am = ActionAttrRegex.Match(attrs);
                if (!am.Success) continue;
                string act = am.Groups[1].Value;
                if (act.IndexOf("device", StringComparison.OrdinalIgnoreCase) < 0 &&
                    act.IndexOf("add", StringComparison.OrdinalIgnoreCase) < 0 &&
                    inner.IndexOf("Добавить устройство", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (act.IndexOf("delete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    act.IndexOf("revoke", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    act.IndexOf("remove", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                string token = ExtractCsrf(inner);
                if (!string.IsNullOrEmpty(token))
                {
                    action = act;
                    csrf = token;
                    return true;
                }
            }
            return false;
        }

        static string TrimUrlPunctuation(string url)
        {
            return (url ?? "").Trim().TrimEnd('.', ',', ';', ')', ']', '}', '`');
        }

        static string ExtractFirstMatch(Regex rx, string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            var m = rx.Match(html);
            if (!m.Success) return null;
            string plain = Regex.Replace(WebUtility.HtmlDecode(m.Groups[1].Value), "<[^>]+>", " ");
            plain = Regex.Replace(plain, "\\s+", " ").Trim();
            return plain.Length == 0 ? null : plain;
        }

        static bool ShouldRetryWithoutSystemProxy(WebException ex)
        {
            if (ex == null) return false;
            var resp = ex.Response as HttpWebResponse;
            if (resp != null)
            {
                int code = (int)resp.StatusCode;
                return code == 502 || code == 503 || code == 504 || code == 407;
            }
            return ex.Status == WebExceptionStatus.ConnectFailure ||
                   ex.Status == WebExceptionStatus.ProxyNameResolutionFailure ||
                   ex.Status == WebExceptionStatus.NameResolutionFailure ||
                   ex.Status == WebExceptionStatus.Timeout ||
                   ex.Status == WebExceptionStatus.SendFailure ||
                   ex.Status == WebExceptionStatus.ReceiveFailure ||
                   ex.Status == WebExceptionStatus.KeepAliveFailure ||
                   ex.Status == WebExceptionStatus.ConnectionClosed;
        }

        static string HttpGet(Uri url, CookieContainer cookies)
        {
            try { return HttpGetOnce(url, cookies, false); }
            catch (WebException ex)
            {
                if (!ShouldRetryWithoutSystemProxy(ex)) throw;
                using (ex.Response) { }
                return HttpGetOnce(url, cookies, true);
            }
        }

        static string HttpGetOnce(Uri url, CookieContainer cookies, bool bypassProxy)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            if (bypassProxy) req.Proxy = null;
            req.CookieContainer = cookies;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 5;
            req.Timeout = bypassProxy ? 10000 : 7000;
            req.ReadWriteTimeout = 10000;
            req.UserAgent = "DagamiAgentProxy/" + Brand.Version;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return ReadLimited(sr, 262144);
        }

        static string HttpPostForm(Uri url, string body, CookieContainer cookies)
        {
            try { return HttpPostFormOnce(url, body, cookies, false); }
            catch (WebException ex)
            {
                if (!ShouldRetryWithoutSystemProxy(ex)) throw;
                using (ex.Response) { }
                return HttpPostFormOnce(url, body, cookies, true);
            }
        }

        static string HttpPostFormOnce(Uri url, string body, CookieContainer cookies, bool bypassProxy)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            if (bypassProxy) req.Proxy = null;
            req.ContentType = "application/x-www-form-urlencoded";
            req.CookieContainer = cookies;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 5;
            req.Referer = BaseUrl;
            req.Timeout = bypassProxy ? 12000 : 8000;
            req.ReadWriteTimeout = 12000;
            req.UserAgent = "DagamiAgentProxy/" + Brand.Version;
            byte[] data = Encoding.UTF8.GetBytes(body);
            req.ContentLength = data.Length;
            using (var os = req.GetRequestStream()) os.Write(data, 0, data.Length);
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return ReadLimited(sr, 262144);
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null && ((int)resp.StatusCode == 400 || (int)resp.StatusCode == 401 || (int)resp.StatusCode == 403 || (int)resp.StatusCode == 422))
                {
                    using (resp)
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        return ReadLimited(sr, 262144);
                }
                throw;
            }
        }

        static bool TryConnectJsonApi(Uri baseUri, string code, out PrivateDagamiResult result)
        {
            result = null;
            try
            {
                Uri apiUri = new Uri(baseUri, "api/client/connect");
                string payload = new JavaScriptSerializer().Serialize(new Dictionary<string, string>
                {
                    { "code", code },
                    { "device_name", "Dagami Agent Proxy Windows" }
                });
                int statusCode;
                string rawJson = HttpPostJson(apiUri, payload, out statusCode);
                if (string.IsNullOrWhiteSpace(rawJson)) return false;
                var dict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(rawJson);
                if (dict == null) return false;
                bool ok = dict.ContainsKey("ok") && dict["ok"] is bool && (bool)dict["ok"];
                string dohUrl = dict.ContainsKey("doh_url") && dict["doh_url"] != null ? dict["doh_url"].ToString().Trim() : "";
                string proxyUrl = dict.ContainsKey("proxy_url") && dict["proxy_url"] != null ? dict["proxy_url"].ToString().Trim() : "";
                string fallbackUrl = dict.ContainsKey("fallback_proxy_url") && dict["fallback_proxy_url"] != null ? dict["fallback_proxy_url"].ToString().Trim() : "";
                string exitSlot = dict.ContainsKey("exit_slot") && dict["exit_slot"] != null ? dict["exit_slot"].ToString().Trim() : "";
                int devCount = 1;
                if (dict.ContainsKey("device_count") && dict["device_count"] != null)
                {
                    int parsedCount;
                    if (int.TryParse(dict["device_count"].ToString(), out parsedCount) && parsedCount > 0)
                        devCount = parsedCount;
                }
                if (statusCode == 200 && ok && (!string.IsNullOrEmpty(proxyUrl) || !string.IsNullOrEmpty(dohUrl)))
                {
                    string status = "Подключено к private.dagami.best";
                    if (!string.IsNullOrEmpty(proxyUrl) && !string.IsNullOrEmpty(exitSlot))
                        status += " (выделенный прокси " + exitSlot + " и DNS получены автоматически).";
                    else if (!string.IsNullOrEmpty(proxyUrl) && !string.IsNullOrEmpty(dohUrl))
                        status += " (DNS и прокси получены автоматически).";
                    else if (!string.IsNullOrEmpty(proxyUrl))
                        status += " (адрес прокси получен автоматически).";
                    else
                        status += " (DoH-адрес получен автоматически).";
                    result = new PrivateDagamiResult
                    {
                        Ok = true,
                        DohUrl = dohUrl,
                        ProxyUrl = proxyUrl,
                        FallbackProxyUrl = fallbackUrl,
                        ExitSlot = exitSlot,
                        DeviceCount = devCount,
                        Status = status
                    };
                    return true;
                }
                if (statusCode == 403 && dict.ContainsKey("error") && dict["error"] != null)
                {
                    string err = dict["error"].ToString().Trim();
                    if (!string.IsNullOrEmpty(err))
                    {
                        result = new PrivateDagamiResult { Ok = false, Status = "private.dagami.best: " + err };
                        return true;
                    }
                }
            }
            catch
            {
                // Fall back to next endpoint or HTML cabinet flow.
            }
            return false;
        }

        static string HttpPostJson(Uri url, string jsonBody, out int statusCode)
        {
            try { return HttpPostJsonOnce(url, jsonBody, false, out statusCode); }
            catch (WebException ex)
            {
                if (!ShouldRetryWithoutSystemProxy(ex)) throw;
                using (ex.Response) { }
            }
            try { return HttpPostJsonOnce(url, jsonBody, true, out statusCode); }
            catch (WebException)
            {
                if (string.Equals(url.IdnHost, "private.dagami.best", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(url.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                {
                    return HttpPostJsonViaGateway(url, jsonBody, out statusCode);
                }
                throw;
            }
        }

        static string HttpPostJsonViaGateway(Uri url, string jsonBody, out int statusCode)
        {
            statusCode = 0;
            Uri gwUri = new Uri("https://private.dagami.best:443");
            var conn = GatewayTransport.Open(gwUri, "Кабинет private.dagami.best", 9000);
            try
            {
                conn.Client.ReceiveTimeout = 9000;
                conn.Client.SendTimeout = 9000;
                byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                string reqHead =
                    "POST " + url.PathAndQuery + " HTTP/1.1\r\n" +
                    "Host: " + url.IdnHost + "\r\n" +
                    "User-Agent: DagamiAgentProxy/" + Brand.Version + "\r\n" +
                    "Content-Type: application/json\r\n" +
                    "Accept: application/json\r\n" +
                    "Content-Length: " + bodyBytes.Length + "\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] headBytes = Encoding.ASCII.GetBytes(reqHead);
                conn.Stream.Write(headBytes, 0, headBytes.Length);
                conn.Stream.Write(bodyBytes, 0, bodyBytes.Length);
                conn.Stream.Flush();

                using (var ms = new MemoryStream())
                {
                    byte[] buf = new byte[4096];
                    int r;
                    while (ms.Length < 65536 && (r = conn.Stream.Read(buf, 0, buf.Length)) > 0)
                        ms.Write(buf, 0, r);
                    string rawResp = Encoding.UTF8.GetString(ms.ToArray());
                    int sep = rawResp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (sep < 0) return "";
                    string head = rawResp.Substring(0, sep);
                    string payload = rawResp.Substring(sep + 4);
                    string firstLine = head.Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
                    string[] parts = firstLine.Split(' ');
                    if (parts.Length >= 2) int.TryParse(parts[1], out statusCode);
                    int braceStart = payload.IndexOf('{');
                    int braceEnd = payload.LastIndexOf('}');
                    if (braceStart >= 0 && braceEnd >= braceStart)
                        return payload.Substring(braceStart, braceEnd - braceStart + 1);
                    return payload;
                }
            }
            finally
            {
                try { conn.Stream.Dispose(); } catch { }
                try { conn.Client.Close(); } catch { }
            }
        }

        static string HttpPostJsonOnce(Uri url, string jsonBody, bool bypassProxy, out int statusCode)
        {
            statusCode = 0;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            if (bypassProxy) req.Proxy = null;
            req.ContentType = "application/json";
            req.Accept = "application/json";
            req.AllowAutoRedirect = false;
            req.Timeout = bypassProxy ? 10000 : 7000;
            req.ReadWriteTimeout = 10000;
            req.UserAgent = "DagamiAgentProxy/" + Brand.Version;
            byte[] data = Encoding.UTF8.GetBytes(jsonBody);
            req.ContentLength = data.Length;
            using (var os = req.GetRequestStream()) os.Write(data, 0, data.Length);
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    statusCode = (int)resp.StatusCode;
                    return ReadLimited(sr, 32768);
                }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null && ((int)resp.StatusCode == 400 || (int)resp.StatusCode == 401 || (int)resp.StatusCode == 403 || (int)resp.StatusCode == 422))
                {
                    using (resp)
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        statusCode = (int)resp.StatusCode;
                        return ReadLimited(sr, 32768);
                    }
                }
                throw;
            }
        }

        static string ReadLimited(StreamReader reader, int maxChars)
        {
            var buf = new char[4096];
            var sb = new StringBuilder();
            int read;
            while (sb.Length < maxChars && (read = reader.Read(buf, 0, Math.Min(buf.Length, maxChars - sb.Length))) > 0)
                sb.Append(buf, 0, read);
            return sb.ToString();
        }
    }
}
