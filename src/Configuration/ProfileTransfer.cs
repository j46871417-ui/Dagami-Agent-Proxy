using System;
using System.Collections.Generic;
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
        public static string ExportSanitizedJson(IEnumerable<ProxyProfileItem> profiles)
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
                    // Never export managed-access device profiles or URIs with embedded credentials.
                    if (string.IsNullOrEmpty(raw) || ManagedAccess.IsProfile(raw)) continue;
                    Uri parsed;
                    if (!Uri.TryCreate(raw, UriKind.Absolute, out parsed) || string.IsNullOrWhiteSpace(parsed.Host)) continue;
                    int port = parsed.Port > 0 ? parsed.Port : (parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
                    bundle.Profiles.Add(new ExportedProfile
                    {
                        Name = (p.Name ?? "").Trim(),
                        ColorTag = "",
                        Favorite = false,
                        Scheme = SanitizeScheme(parsed.Scheme),
                        Host = parsed.Host,
                        Port = port,
                        DnsHost = ""
                    });
                }
            }
            return new JavaScriptSerializer().Serialize(bundle);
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
            if (bundle.Profiles.Count > 64)
            {
                errors.Add("Слишком много профилей в файле импорта (лимит 64).");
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
                }
            }
            return errors.Count == 0 ? bundle : null;
        }

        private static string SanitizeScheme(string scheme)
        {
            string s = (scheme ?? "http").Trim().ToLowerInvariant();
            if (s == "https" || s == "socks5" || s == "socks4" || s == "socks4a" || s == "socks5s")
                return s;
            return "http";
        }
    }
}
