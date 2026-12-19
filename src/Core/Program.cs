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
#if !DAGAMI_CLI
using System.Drawing;
using System.Windows.Forms;
#endif

namespace DevProxyApp
{
    static class Program

    {

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool AllocConsole();

        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int number);

        [DllImport("kernel32.dll")] static extern uint GetFileType(IntPtr handle);

        [DllImport("kernel32.dll")] static extern uint GetConsoleOutputCP();

        static bool consoleEncodingConfigured;

        static void EnsureConsole() {

            // Keep inherited pipes intact for CLI calls to the GUI executable.

            if (GetFileType(GetStdHandle(-11)) != 0) return;

            if (!AttachConsole(-1)) AllocConsole();

        }

        internal static void ConfigureConsoleEncoding() {

            if (consoleEncodingConfigured) return;
            var utf8 = new UTF8Encoding(false);

            if (GetConsoleOutputCP() != 0) {
                Console.InputEncoding = Console.OutputEncoding = utf8;
                consoleEncodingConfigured = true;
                return;
            }

            // A GUI-subsystem EXE can inherit valid pipes without a console.

            // Console.OutputEncoding calls SetConsoleOutputCP and fails there.

            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });

            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });

            Console.SetIn(new StreamReader(Console.OpenStandardInput(), utf8));
            consoleEncodingConfigured = true;

        }

        public static void EnsureRecoveryConsole() { EnsureConsole(); ConfigureConsoleEncoding(); }

#if !DAGAMI_CLI
        [STAThread]
        static void Main(string[] args)
        {
            // Check before starting a bridge, saving config or launching children.
            // A Low-labelled build image lowers even an Explorer-launched process.
            int integrity;
            try { integrity = WindowsExecutionContext.IntegrityRid(); }
            catch { integrity = -1; }
            if (args != null && args.Length == 1 && args[0] == "--permissions-info") {
                EnsureConsole(); ConfigureConsoleEncoding();
                Console.WriteLine(new JavaScriptSerializer().Serialize(new { integrityRid = integrity, normalUserAccess = integrity >= 8192 }));
                Environment.ExitCode = integrity < 0 ? 1 : 0;
                return;
            }
            string startupProblem = WindowsExecutionContext.StartupProblem(integrity);
            if (startupProblem != null) {
                if (args != null && args.Length > 0) { EnsureConsole(); ConfigureConsoleEncoding(); Console.Error.WriteLine(startupProblem); }
                else MessageBox.Show(startupProblem, Brand.Name + " — ограниченные права процесса", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Environment.ExitCode = 5;
                return;
            }

            if(args!=null&&args.Length==1&&args[0]=="--remove-dns-service") {
                try { DnsServiceHost.RemoveOwned(); } catch { Environment.ExitCode=1; } return;
            }

            string image=Path.GetFileNameWithoutExtension(typeof(Program).Assembly.Location);
            if(RecoveryTool.Opens(image,args)) {
                RecoveryTool.Run(args,image.Equals("DagamiUninstall",StringComparison.OrdinalIgnoreCase));return;
            }

            if(args!=null&&args.Length==1&&args[0]=="--install-windivert"){
                Environment.ExitCode=WinDivertPacketTest.Run(args);return;
            }
            if(args!=null&&args.Length>0&&(args[0]=="--packet-test"||args[0]=="--packet-test-local")){
                EnsureConsole(); ConfigureConsoleEncoding();
                Environment.ExitCode=WinDivertPacketTest.Run(args);return;
            }

            if(args!=null&&args.Length==1&&args[0]=="--dns-service"){DnsServiceHost.Run();return;}

            // A DNS helper never enters shim, console, tray or GUI startup.

            // The caller reads the protected job report, so no dialogs here.

            if (args != null && args.Length > 0 && args[0] == "--system-dns-helper") {

                try {

                    if (args.Length != 3) throw new ArgumentException("Invalid DNS helper request.");

                    Environment.ExitCode = SystemDnsManager.RunElevatedHelper(args[1], args[2]);

                } catch { Environment.ExitCode = 1; }

                return;

            }

            if (args != null && args.Length == 1 && args[0] == "--dns-window") {

                Application.EnableVisualStyles();

                Application.SetCompatibleTextRenderingDefault(false);

                using (var form = new SystemDnsForm()) Application.Run(form);

                return;

            }

            AppDomain.CurrentDomain.UnhandledException += (s, e) => {

                Logger.Log("[CRITICAL DOMAIN EXCEPTION] " + (e.ExceptionObject != null ? e.ExceptionObject.ToString() : "null"));

            };

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            Application.ThreadException += (s, e) => {

                Logger.Log("[CRITICAL THREAD EXCEPTION] " + (e.Exception != null ? e.Exception.ToString() : "null"));

            };

            bool cliInvocation=false;

            IDisposable activity=null;

            try

            {

                if(args!=null&&args.Length==2&&args[0]=="--update-helper"){Environment.ExitCode=UpdateInstaller.RunHelper(args[1]);return;}

                cliInvocation=NativeCliApps.IsShimLocation();

                if (cliInvocation) EnsureConsole();

                activity=NativeUpdates.AcquireActivity(false);

                if(NativeCliApps.TryRunShim(args ?? new string[0]))return;

                if(args!=null && args.Length==1 && args[0]=="--autostart") {

                    Application.EnableVisualStyles();

                    Application.SetCompatibleTextRenderingDefault(false);

                    NativeLaunchBroker.Run(null,true);

                    return;

                }

                Logger.Log("[MAIN START] argument_count=" + (args==null?0:args.Length));

                if (args != null && args.Length >= 2 && args[0].Equals("--shortcut-launch", StringComparison.OrdinalIgnoreCase))

                {

                    Application.EnableVisualStyles();

                    Application.SetCompatibleTextRenderingDefault(false);

                    if (args.Length != 2 && (args.Length != 4 || args[2] != "--shortcut-key")) throw new ArgumentException("Некорректные параметры ярлыка.");

                    NativeLaunchBroker.Run(new NativeLaunchRequest { TargetId = args[1], ShortcutKey = args.Length == 4 ? args[3] : null });

                    return;

                }

                if (args != null && args.Length > 0)

                {

                    EnsureConsole();

                    RunCli(args);

                    return;

                }

                Application.EnableVisualStyles();

                Application.SetCompatibleTextRenderingDefault(false);

                Logger.Log("[MAIN BEFORE RUN]");

                NativeLaunchBroker.Run(null);

                Logger.Log("[MAIN EXIT]");

            }

            catch (Exception ex)

            {

                Logger.Log("[CRASH] " + ex.ToString());

                if (cliInvocation || (args != null && args.Length > 0)) {
                    Console.Error.WriteLine(ex.Message);
                    Environment.ExitCode = 1;
                }

                else MessageBox.Show(ex.ToString(), Brand.Name + " — ошибка запуска", MessageBoxButtons.OK, MessageBoxIcon.Error);

            }

            finally {if(activity!=null)activity.Dispose();}

        }

        static void RunCli(string[] args)

        {

            if (NativeCli.Handle(args)) return;

            ConfigureConsoleEncoding();

            string cmd = args[0].Trim();

            Logger.Log("[CLI] Вызвана команда совместимости.");

            if (cmd == "--proxy-shortcuts" || cmd == "--restore-shortcuts") {

                if (args.Length != 2) throw new ArgumentException("Укажите ID приложения.");

                var target = ProxyEngine.ScanAllTargets().Find(x => x.Id == args[1]);

                if (target == null) throw new InvalidOperationException("Приложение не найдено.");

                var store = NativeShortcuts.Current;

                var paths = cmd == "--proxy-shortcuts" ? store.Enable(target, Process.GetCurrentProcess().MainModule.FileName, NativeShortcuts.UserFolders()) : store.Restore(target.Id);

                foreach (string path in paths) Console.WriteLine(path);

                Console.WriteLine("Ярлыков: " + paths.Count); return;

            }

            if (cmd == "--antigravity-inspect" || cmd == "--antigravity-prepare" || cmd == "--antigravity-restore")

            {

                if (args.Length != 2) throw new ArgumentException("Укажите полный путь к Antigravity.exe.");

                Console.WriteLine(cmd == "--antigravity-inspect" ? AntigravityIntegration.InspectClient(args[1]) :

                    cmd == "--antigravity-prepare" ? AntigravityIntegration.PrepareClient(args[1]).Message : AntigravityIntegration.RestoreClient(args[1]));

                return;

            }

            if (cmd == "--status" || cmd == "-s" || cmd == "status")

            {

                ProxyEngine.ShowStatus();

                return;

            }

            if (cmd == "--remove" || cmd == "-r" || cmd == "clean" || cmd == "remove")

            {

                ProxyEngine.RemoveAll();

                return;

            }

            string norm = ProxyEngine.NormalizeProxy(cmd);

            if (norm != null)

            {

                ConfigManager.Instance.ChangeConnection(cfg => { cfg.LastProxy = norm; cfg.PublicProxySelected = false; });
                ProxyEngine.ApplyProxyAll(norm);
                return;

            }

            Console.WriteLine("[-] Некорректный формат прокси."); Environment.ExitCode = 2;

        }
#endif

    }
}
