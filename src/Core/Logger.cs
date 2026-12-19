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
    public static class Logger

    {

        private static readonly object _lock = new object();

        private static string _logFilePath;

        public static Action<DateTime, string> OnLog;

        public static string LogFilePath

        {

            get

            {

                if (_logFilePath == null)

                {

                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

                    string dir = WindowsCli.StateDirectory ?? Path.Combine(appData, "devproxy");

                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                    _logFilePath = Path.Combine(dir, "devproxy.log");

                }

                return _logFilePath;

            }

        }

        // Diagnostic traffic must never block CONNECT, EOF propagation or slot
        // cleanup on a slow disk/UI. Journals continue to use synchronous Save.
        static readonly System.Collections.Concurrent.BlockingCollection<Tuple<DateTime, string>> traces =
            new System.Collections.Concurrent.BlockingCollection<Tuple<DateTime, string>>(256);
        static int traceWriter;
        public static void Trace(string message) {
            var entry = Tuple.Create(DateTime.Now, message);
            if(Interlocked.CompareExchange(ref traceWriter,1,0)==0) {
                try {
                    var writer=new Thread(()=>{
                        foreach (var trace in traces.GetConsumingEnumerable())
                            try { WriteEntry(trace.Item1, trace.Item2); } catch { }
                    });
                    writer.IsBackground=true;writer.Name="Dagami diagnostic log";writer.Start();
                }catch{Interlocked.Exchange(ref traceWriter,0);return;}
            }
            traces.TryAdd(entry); // Drop diagnostics under overload, never network data.
        }

        public static void Log(string msg)
        {
            WriteEntry(DateTime.Now, msg);
        }

        private static void WriteEntry(DateTime timestamp, string msg)

        {

            msg = BugReports.Clean(Redact(msg));

            string line = string.Format("[{0}] {1}", timestamp.ToString("yyyy-MM-dd HH:mm:ss"), msg);

            lock (_lock)

            {

                try

                {

                    if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024) {
                        string prevLog = Path.Combine(Path.GetDirectoryName(LogFilePath), "devproxy.prev.log");
                        if (File.Exists(prevLog)) File.Delete(prevLog);
                        File.Move(LogFilePath, prevLog);
                    }
                    File.AppendAllText(LogFilePath, line + Environment.NewLine, Encoding.UTF8);

                }

                catch { }

            }

            var notify = OnLog;
            if (notify != null)

            {

                try { notify(timestamp, msg); } catch { }

            }

        }

        internal static string Redact(string value)

        {

            if (string.IsNullOrEmpty(value)) return value;

            value = Regex.Replace(value, @"(?i)(?:https?|socks4a?|socks5[hs]?)://[^\s<>""']+", match => {

                Uri uri;

                return Uri.TryCreate(match.Value, UriKind.Absolute, out uri) ? uri.GetLeftPart(UriPartial.Authority).Replace(uri.UserInfo + "@", "") + "/[redacted]" : "[url redacted]";

            });

            return Regex.Replace(value, @"(?i)\b(password|token|state|code|code_verifier|cookie|authorization)\s*[:=]\s*[^\s,;]+", "$1=[redacted]");

        }

        public static void SaveToFile(string path, string text)

        {

            string destination = Path.GetFullPath(path);

            string temporary = Path.Combine(Path.GetDirectoryName(destination), ".dagami-log-" + Guid.NewGuid().ToString("N") + ".tmp");

            try {

                File.WriteAllText(temporary, BugReports.Clean(text), new UTF8Encoding(true));

                if (File.Exists(destination)) File.Replace(temporary, destination, null);

                else File.Move(temporary, destination);

            } finally {

                if (File.Exists(temporary)) File.Delete(temporary);

            }

        }

        public static void Clear()

        {

            lock (_lock)

            {

                try { File.WriteAllText(LogFilePath, string.Empty, Encoding.UTF8); } catch { }

            }

        }

    }
}
