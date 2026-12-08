using System;
#if !DAGAMI_CLI
using System.Drawing;
#endif
using System.Reflection;
[assembly: AssemblyTitle("Dagami Agent Proxy")]
[assembly: AssemblyProduct("Dagami Agent Proxy")]
[assembly: AssemblyVersion(DevProxyApp.Brand.WindowsVersion)]
[assembly: AssemblyFileVersion(DevProxyApp.Brand.WindowsVersion)]
[assembly: AssemblyInformationalVersion(DevProxyApp.Brand.Version)]
namespace DevProxyApp {
    internal static class Brand {
        internal const string Name = "Dagami Agent Proxy";
        internal const string NumericVersion = "0.8.5";
        internal const string Version = NumericVersion + "-beta";
        internal const string WindowsVersion = NumericVersion + ".0";
        internal const string DonateUrl = "https://pay.cloudtips.ru/p/671fda86";
        internal const string TelegramChannel = "https://t.me/dagamivibe";
        internal const string TelegramDiscussion = "https://t.me/dagamvi/2140";
        internal const string ReleaseTag = "v" + Version;
#if !DAGAMI_CLI
        internal static Image LoadImage() {
            using(var stream=typeof(Brand).Assembly.GetManifestResourceStream("Dagami.AgentProxy.png"))
            using(var image=Image.FromStream(stream)) return new Bitmap(image);
        }
        internal static Icon LoadIcon() {
            using (var stream = typeof(Brand).Assembly.GetManifestResourceStream("Dagami.AgentProxy.ico")) {
                if (stream == null) throw new InvalidOperationException("Application icon is missing.");
                using (var icon = new Icon(stream)) return (Icon)icon.Clone();
            }
        }
#endif

    }
}
