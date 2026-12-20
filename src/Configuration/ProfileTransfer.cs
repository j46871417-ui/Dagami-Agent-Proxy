using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public sealed class ExportedProfile
    {
        public string Name { get; set; }
        public string ColorTag { get; set; }
        public bool Favorite { get; set; }
        public string Scheme { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string DnsHost { get; set; }
    }

    public sealed class ProfileBundle
    {
        public int SchemaVersion { get; set; }
        public string ExportedUtc { get; set; }
        public bool SecretsIncluded { get; set; }
        public List<ExportedProfile> Profiles { get; set; }

        public ProfileBundle()
        {
            SchemaVersion = 1;
            SecretsIncluded = false;
            Profiles = new List<ExportedProfile>();
        }
    }

    // Exports/imports non-secret profile metadata (never exports passwords, tokens, private keys, or device IDs).
    public static class ProfileTransfer
    {
        public const int MaxProfiles = 64;
        public const int MaxQrPayloadBytes = 1200;
        public const string QrUriPrefix = "dagami://profile/v1?data=";
        private static readonly Regex HexColorRegex = new Regex("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);

        public static string DefaultMetadataPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DagamiAgentProxy",
                    "profile-metadata.json");
            }
        }

        public static string NormalizeColorTag(string value)
        {
            string s = (value ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return "";
            if (HexColorRegex.IsMatch(s)) return s.ToLowerInvariant();
            switch (s.ToLowerInvariant())
            {
                case "blue":
                case "green":
                case "orange":
                case "red":
                case "purple":
                case "gray":
                    return s.ToLowerInvariant();
                default:
                    return "";
            }
        }

        public static ProfileBundle BuildSanitizedBundle(IEnumerable<ProxyProfileItem> profiles)
        {
            var bundle = new ProfileBundle
            {
                SchemaVersion = 1,
                ExportedUtc = DateTime.UtcNow.ToString("o"),
                SecretsIncluded = false
            };
            if (profiles != null)
            {
                foreach (var p in profiles)
                {
                    if (p == null) continue;
                    string raw = (p.Url ?? "").Trim();
                    // Never export managed-access device profiles or invalid URIs.
                    if (string.IsNullOrEmpty(raw) || ManagedAccess.IsProfile(raw)) continue;
                    Uri parsed;
                    if (!Uri.TryCreate(raw, UriKind.Absolute, out parsed) || string.IsNullOrWhiteSpace(parsed.Host)) continue;
                    string scheme = NormalizeSupportedScheme(parsed.Scheme);
                    if (scheme == null) continue;
                    // Never include UserInfo (username:password) even if present in the source URL.
                    int port = parsed.Port > 0
                        ? parsed.Port
                        : (scheme == "https" ? 443 : 80);
                    if (bundle.Profiles.Count >= MaxProfiles) break;
                    bundle.Profiles.Add(new ExportedProfile
                    {
                        Name = (p.Name ?? "").Trim(),
                        ColorTag = NormalizeColorTag(p.ColorTag),
                        Favorite = p.Favorite,
                        Scheme = scheme,
                        Host = parsed.Host,
                        Port = port,
                        DnsHost = SanitizeDnsHost(p.DnsHost)
                    });
                }
            }
            return bundle;
        }

        public static string ExportSanitizedJson(IEnumerable<ProxyProfileItem> profiles)
        {
            return new JavaScriptSerializer().Serialize(BuildSanitizedBundle(profiles));
        }

        // Produces a compact non-secret URI suitable for PC -> Android QR transfer.
        public static string BuildQrTransferUri(ProxyProfileItem profile, out string error)
        {
            error = "";
            if (profile == null)
            {
                error = "Профиль не выбран.";
                return "";
            }
            if (ManagedAccess.IsProfile(profile.Url))
            {
                error = "Управляемый профиль устройства нельзя передавать через QR-код.";
                return "";
            }
            var bundle = BuildSanitizedBundle(new[] { profile });
            if (bundle.Profiles.Count != 1)
            {
                error = "Некорректный адрес прокси для переноса через QR-код.";
                return "";
            }
            string json = new JavaScriptSerializer().Serialize(bundle.Profiles[0]);
            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            if (utf8.Length > MaxQrPayloadBytes)
            {
                error = "Слишком большой профиль для QR-кода.";
                return "";
            }
            string b64 = Convert.ToBase64String(utf8).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return QrUriPrefix + b64;
        }

        public static ExportedProfile ParseQrTransferUri(string uri, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(uri) || !uri.StartsWith(QrUriPrefix, StringComparison.Ordinal))
            {
                error = "Неверный формат QR-ссылки Dagami.";
                return null;
            }
            try
            {
                string b64 = uri.Substring(QrUriPrefix.Length).Trim().Replace('-', '+').Replace('_', '/');
                switch (b64.Length % 4)
                {
                    case 2: b64 += "=="; break;
                    case 3: b64 += "="; break;
                    case 0: break;
                    default:
                        error = "Повреждённые данные QR-ссылки.";
                        return null;
                }
                byte[] utf8 = Convert.FromBase64String(b64);
                if (utf8.Length == 0 || utf8.Length > MaxQrPayloadBytes)
                {
                    error = "Недопустимый размер данных QR-ссылки.";
                    return null;
                }
                string itemJson = Encoding.UTF8.GetString(utf8);
                var item = new JavaScriptSerializer().Deserialize<ExportedProfile>(itemJson);
                if (item == null || string.IsNullOrWhiteSpace(item.Host) || item.Host.Contains("@") || item.Host.Contains("://") || item.Port < 1 || item.Port > 65535)
                {
                    error = "Некорректное содержимое профиля в QR-ссылке.";
                    return null;
                }
                string qrScheme = NormalizeSupportedScheme(item.Scheme);
                if (qrScheme == null)
                {
                    error = "Неподдерживаемая схема прокси в QR-ссылке.";
                    return null;
                }
                item.Scheme = qrScheme;
                item.ColorTag = NormalizeColorTag(item.ColorTag);
                item.DnsHost = SanitizeDnsHost(item.DnsHost);
                return item;
            }
            catch (FormatException)
            {
                error = "Некорректная кодировка base64url в QR-ссылке.";
                return null;
            }
            catch (Exception ex)
            {
                error = "Ошибка разбора QR-ссылки: " + ex.GetType().Name;
                return null;
            }
        }

        public static ProfileBundle ParseAndValidate(string json, out List<string> errors)
        {
            errors = new List<string>();
            if (string.IsNullOrWhiteSpace(json))
            {
                errors.Add("Пустой файл импорта профилей.");
                return null;
            }
            ProfileBundle bundle;
            try
            {
                bundle = new JavaScriptSerializer().Deserialize<ProfileBundle>(json);
            }
            catch (Exception error)
            {
                errors.Add("Некорректный JSON: " + error.GetType().Name);
                return null;
            }
            if (bundle == null || bundle.SchemaVersion != 1 || bundle.Profiles == null)
            {
                errors.Add("Неподдерживаемая версия схемы профилей.");
                return null;
            }
            if (bundle.Profiles.Count > MaxProfiles)
            {
                errors.Add("Слишком много профилей в файле импорта (лимит " + MaxProfiles + ").");
                return null;
            }
            foreach (var p in bundle.Profiles)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Host))
                {
                    errors.Add("Профиль без адреса сервера.");
                    continue;
                }
                if (p.Host.Contains("@") || p.Host.Contains("://"))
                {
                    errors.Add("Недопустимый формат адреса (возможные учётные данные): " + p.Name);
                    continue;
                }
                if (p.Port < 1 || p.Port > 65535)
                {
                    errors.Add("Некорректный порт в профиле: " + p.Name);
                    continue;
                }
                string validScheme = NormalizeSupportedScheme(p.Scheme);
                if (validScheme == null)
                {
                    errors.Add("Неподдерживаемая схема прокси в профиле: " + p.Name);
                    continue;
                }
                p.Scheme = validScheme;
                p.ColorTag = NormalizeColorTag(p.ColorTag);
                p.DnsHost = SanitizeDnsHost(p.DnsHost);
            }
            return errors.Count == 0 ? bundle : null;
        }

        // Stores non-secret UI metadata (ColorTag, Favorite, DnsHost) separately from legacy ConfigManager JSON.
        public static void LoadMetadata(IEnumerable<ProxyProfileItem> profiles, string path = null)
        {
            if (profiles == null) return;
            string file = string.IsNullOrWhiteSpace(path) ? DefaultMetadataPath : path;
            if (!File.Exists(file)) return;
            try
            {
                var info = new FileInfo(file);
                if (info.Length <= 0 || info.Length > 128 * 1024) return;
                var map = new JavaScriptSerializer().Deserialize<Dictionary<string, ExportedProfile>>(File.ReadAllText(file, Encoding.UTF8));
                if (map == null) return;
                foreach (var p in profiles)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.Name)) continue;
                    ExportedProfile meta;
                    if (map.TryGetValue(p.Name.Trim(), out meta) && meta != null)
                    {
                        p.ColorTag = NormalizeColorTag(meta.ColorTag);
                        p.Favorite = meta.Favorite;
                        p.DnsHost = SanitizeDnsHost(meta.DnsHost);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        public static bool SaveMetadata(IEnumerable<ProxyProfileItem> profiles, string path = null)
        {
            if (profiles == null) return false;
            string file = string.IsNullOrWhiteSpace(path) ? DefaultMetadataPath : path;
            var map = new Dictionary<string, ExportedProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in profiles)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Name)) continue;
                string key = p.Name.Trim();
                string color = NormalizeColorTag(p.ColorTag);
                string dns = SanitizeDnsHost(p.DnsHost);
                if (string.IsNullOrEmpty(color) && !p.Favorite && string.IsNullOrEmpty(dns)) continue;
                map[key] = new ExportedProfile { Name = key, ColorTag = color, Favorite = p.Favorite, DnsHost = dns };
            }
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(map));
                string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(file)) File.Replace(tmp, file, null);
                    else File.Move(tmp, file);
                }
                finally
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string SanitizeDnsHost(string dnsHost)
        {
            string s = (dnsHost ?? "").Trim();
            if (s.Length > 253 || s.Contains("@") || s.Contains(" ") || s.Contains("\r") || s.Contains("\n"))
                return "";
            return s;
        }

        private static string NormalizeSupportedScheme(string scheme)
        {
            string s = (scheme ?? "").Trim().ToLowerInvariant();
            if (s == "http" || s == "https" || s == "socks5" || s == "socks4" || s == "socks4a" || s == "socks5s")
                return s;
            return null;
        }
    }

    // Stores the optional startup UI mode preference ("simple" / "advanced") without altering legacy config.json.
    public static class UiModePreference
    {
        public static string DefaultPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DagamiAgentProxy",
                    "ui-mode.txt");
            }
        }

        public static bool LoadStartInSimpleMode(string path = null)
        {
            string file = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            if (!File.Exists(file)) return false;
            try
            {
                string raw = File.ReadAllText(file, Encoding.UTF8).Trim().ToLowerInvariant();
                return raw == "simple";
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static bool SaveStartInSimpleMode(bool simple, string path = null)
        {
            string file = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                byte[] bytes = Encoding.UTF8.GetBytes(simple ? "simple" : "advanced");
                string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(file)) File.Replace(tmp, file, null);
                    else File.Move(tmp, file);
                }
                finally
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
