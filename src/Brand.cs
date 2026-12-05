using System;
#if !DAGAMI_CLI
using System.Drawing;
#endif
using System.Reflection;
[assembly: AssemblyTitle("Dagami Agent Proxy")]
[assembly: AssemblyProduct("Dagami Agent Proxy")]
[assembly: AssemblyVersion("0.8.4.0")]
[assembly: AssemblyFileVersion("0.8.4.0")]
[assembly: AssemblyInformationalVersion("0.8.4-beta")]
namespace DevProxyApp {
    internal static class Brand {
        internal const string Name = "Dagami Agent Proxy";
        internal const string Version = "0.8.4-beta";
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
