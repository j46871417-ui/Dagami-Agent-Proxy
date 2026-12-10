using System;

using System.IO;
using System.Linq;

using System.Net;

using System.Net.Sockets;

using System.Text;

using System.Text.RegularExpressions;

using System.Diagnostics;

using System.Threading;

using System.Runtime.InteropServices;

#if !DAGAMI_CLI
using System.Drawing;

using System.Windows.Forms;

#endif
using System.Collections.Generic;

using System.Security.Principal;

using System.Reflection;

using System.Net.Security;

using System.Security.Cryptography;

using System.Security.Authentication;

using System.Web.Script.Serialization;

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

    public class JobObjectManager : IDisposable

    {

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]

        static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool TerminateJobObject(IntPtr hJob, uint exitCode);

        const int JobObjectExtendedLimitInformation = 9;

        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]

        struct IO_COUNTERS

        {

            public ulong ReadOperationCount;

            public ulong WriteOperationCount;

            public ulong OtherOperationCount;

            public ulong ReadTransferCount;

            public ulong WriteTransferCount;

            public ulong OtherTransferCount;

        }

        [StructLayout(LayoutKind.Sequential)]

        struct JOBOBJECT_BASIC_LIMIT_INFORMATION

        {

            public long PerProcessUserTimeLimit;

            public long PerJobUserTimeLimit;

            public uint LimitFlags;

            public UIntPtr MinimumWorkingSetSize;

            public UIntPtr MaximumWorkingSetSize;

            public uint ActiveProcessLimit;

            public UIntPtr Affinity;

            public uint PriorityClass;

            public uint SchedulingClass;

        }

        [StructLayout(LayoutKind.Sequential)]

        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION

        {

            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;

            public IO_COUNTERS IoInfo;

            public UIntPtr ProcessMemoryLimit;

            public UIntPtr JobMemoryLimit;

            public UIntPtr PeakProcessMemoryLimit;

            public UIntPtr PeakJobMemoryLimit;

        }

        IntPtr handle;

        public JobObjectManager(bool killOnClose = true)

        {

            handle = CreateJobObject(IntPtr.Zero, null);

            if (handle != IntPtr.Zero)

            {

                JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();

                info.BasicLimitInformation.LimitFlags = killOnClose ? JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE : 0;

                int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));

                IntPtr pInfo = Marshal.AllocHGlobal(length);

                try

                {

                    Marshal.StructureToPtr(info, pInfo, false);

                    SetInformationJobObject(handle, JobObjectExtendedLimitInformation, pInfo, (uint)length);

                }

                finally

                {

                    Marshal.FreeHGlobal(pInfo);

                }

            }

        }

        public bool AssignProcess(IntPtr hProcess)

        {

            if (handle == IntPtr.Zero) return false;

            return AssignProcessToJobObject(handle, hProcess);

        }

        public void Terminate() { if(handle!=IntPtr.Zero && !TerminateJobObject(handle,1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr buffer, uint length, out uint returned);

        public int[] ProcessIds() {

            if(handle==IntPtr.Zero)return new int[0];

            int size=4096;

            for(int attempt=0;attempt<4;attempt++,size*=2) {

                IntPtr buffer=Marshal.AllocHGlobal(size);

                try {

                    uint returned;

                    if(QueryInformationJobObject(handle,3,buffer,(uint)size,out returned)) {

                        int count=Marshal.ReadInt32(buffer,4);

                        if(count<0 || count>(size-8)/IntPtr.Size)throw new InvalidDataException("Invalid job process list.");

                        var ids=new int[count];

                        for(int i=0;i<count;i++)ids[i]=checked((int)Marshal.ReadIntPtr(buffer,8+i*IntPtr.Size).ToInt64());

                        return ids;

                    }

                    if(Marshal.GetLastWin32Error()!=234) return new int[0];

                } finally {Marshal.FreeHGlobal(buffer);}

            }

            return new int[0];

        }

        public void Dispose()

        {

            if (handle != IntPtr.Zero)

            {

                CloseHandle(handle);

                handle = IntPtr.Zero;

            }

        }

    }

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

        private static string Redact(string value)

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

    public class LocalProxyBridge : IDisposable

    {

        private readonly object _connectionLock = new object();

        private readonly HashSet<TcpClient> _connections = new HashSet<TcpClient>();
        private readonly Dictionary<TcpClient,Tuple<int,TcpClient>> _modelTunnels =
            new Dictionary<TcpClient,Tuple<int,TcpClient>>();

        private void TrackModelTunnel(Uri destination,int pid,TcpClient client,TcpClient upstream) {
            if(pid<=0||destination.Port!=443||!IsCloudCodeApiHost(destination.Host))return;
            lock(_connectionLock)if(_connections.Contains(client))
                _modelTunnels[client]=Tuple.Create(pid,upstream);
        }

        internal void CloseRejectedModelTunnels(HashSet<int> processes) {
            var rejected=new List<KeyValuePair<TcpClient,Tuple<int,TcpClient>>>();
            lock(_connectionLock)foreach(var pair in _modelTunnels)
                if(processes.Contains(pair.Value.Item1))rejected.Add(pair);
            foreach(var pair in rejected) {
                CloseConnection(pair.Key);
                CloseConnection(pair.Value.Item2);
            }
        }
        private readonly object _routeSwitchLock = new object();
        private readonly List<LocalProxyBridge> _retiredRoutes = new List<LocalProxyBridge>();
        private LocalProxyBridge _nextRoute;
        private volatile Dictionary<string,LocalProxyBridge> _domainWorkers;
        internal AiRoutePlan RoutingPlan { get; private set; }

        internal void SetRoutePlan(AiRoutePlan plan,Dictionary<string,LocalProxyBridge> workers) {
            foreach(var worker in workers.Values.Distinct()) {
                worker._listener.Stop();
                worker.BoundPort=BoundPort;
            }
            RoutingPlan=plan;
            _domainWorkers=workers;
        }

        private bool HasRouteConnections() {
            lock(_connectionLock)if(_connections.Count!=0)return true;
            var workers=_domainWorkers;
            return workers!=null&&workers.Values.Any(worker=>worker.HasRouteConnections());
        }

        private void SetPublishedPort(int port) {
            BoundPort=port;
            var workers=_domainWorkers;
            if(workers!=null)foreach(var worker in workers.Values)worker.BoundPort=port;
        }

        internal LocalProxyBridge WorkerForHost(string host) {
            var workers=_domainWorkers;
            if(workers==null)return null;
            string group=AiRoutePlan.GroupForHost(host);
            LocalProxyBridge worker;
            return group!=null&&workers.TryGetValue(group,out worker)?worker:null;
        }

        internal LocalProxyBridge CurrentRoute {
            get { lock(_routeSwitchLock)return _nextRoute??this; }
        }

        internal bool SwitchConnectionsTo(LocalProxyBridge next,Action persist) {
            lock(_routeSwitchLock) {
                if(!_running||next==null||!next._running||next==this)return false;
                for(int i=_retiredRoutes.Count-1;i>=0;i--) {
                    var worker=_retiredRoutes[i];
                    if(worker.HasRouteConnections())continue;
                    worker.Dispose();
                    _retiredRoutes.RemoveAt(i);
                }
                if(_retiredRoutes.Count>=4)return false;
                persist();
                // Keep the published port, PAC and established streams. The
                // new worker only accepts sockets passed to it by this listener.
                next._listener.Stop();
                next.SetPublishedPort(BoundPort);
                if(_nextRoute!=null)_retiredRoutes.Add(_nextRoute);
                _nextRoute=next;
                return true;
            }
        }

        internal void RestoreConnectionsAfterFailedSwitch(LocalProxyBridge rejected,LocalProxyBridge previous) {
            lock(_routeSwitchLock) {
                if(!_running||_nextRoute!=rejected)return;
                _retiredRoutes.Remove(previous);
                _nextRoute=previous==this?null:previous;
            }
        }

        private void QueueClient(TcpClient client,ParsedConnection parsed=null) {
            if(!_connectionSlots.Wait(0)) {
                try {
                    var stream=client.GetStream();
                    stream.WriteTimeout=500;
                    byte[] busy=Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                    stream.Write(busy,0,busy.Length);
                } catch {} finally {client.Close();}
                return;
            }
            try {
                TrackConnection(client);
                if(!ThreadPool.QueueUserWorkItem(HandleConnection,(object)parsed??client))
                    throw new IOException("Не удалось поставить соединение в очередь.");
            } catch {CloseConnection(client);_connectionSlots.Release();}
        }

        private void TrackConnection(TcpClient client) {

            lock (_connectionLock) {

                if (!_running) { client.Close(); throw new ObjectDisposedException("LocalProxyBridge"); }

                _connections.Add(client);

            }

        }

        private void CloseConnection(TcpClient client) {

            if (client == null) return;

            lock (_connectionLock) {
                _connections.Remove(client);
                _modelTunnels.Remove(client);
            }

            try { client.Close(); } catch { }

        }

        private TcpListener _listener;

        private Thread _thread;

        private volatile bool _running;

        private string _upstreamHost;

        private int _upstreamPort;

        private bool _isHttps;
        private Uri _socksProxy;

        private string _authHeader;
        private ManagedAccess _managed;
        private volatile HttpsProxyFailover _httpsFailover;
        private bool _resolveBeforeProxy;

        internal bool IsHttpsReserveInUse {
            get {
                var failover=_httpsFailover;
                return failover!=null&&failover.IsUsingReserve;
            }
        }

        internal void ConfigureHttpsReserve(string reserve) {
            Uri endpoint;
            if(_upstreamHost==null||!UpstreamProxyDiagnostics.TryParse(reserve,out endpoint)||
               endpoint.Scheme!=Uri.UriSchemeHttps||IsBridgeEndpoint(endpoint,BoundPort)||
               _isHttps&&endpoint.Port==_upstreamPort&&string.Equals(endpoint.IdnHost.Trim('[',']'),_upstreamHost,StringComparison.OrdinalIgnoreCase)) {
                _httpsFailover=null;
                return;
            }
            var existing=_httpsFailover;
            if(existing==null||existing.Endpoint.AbsoluteUri!=endpoint.AbsoluteUri)_httpsFailover=new HttpsProxyFailover(endpoint);
        }

        private ScopedDnsResolver _scopedDns;

        private readonly object _routeLock = new object();

        private readonly Dictionary<string, int> _routeCounts = new Dictionary<string, int>();

        private static int _connectionSequence;

        private int _activeConnections;
        private long _totalConnections, _establishedTunnels;
        private long _paidSent, _paidReceived, _reserveSent, _reserveReceived;
        private enum TunnelTraffic { None, Paid, Reserve }

        internal string MeteredTrafficStatus {
            get {
                var parts = new List<string>();
                long paidSent = Interlocked.Read(ref _paidSent), paidReceived = Interlocked.Read(ref _paidReceived);
                long reserveSent = Interlocked.Read(ref _reserveSent), reserveReceived = Interlocked.Read(ref _reserveReceived);
                if ((_managed != null && _managed.PaidPool) || paidSent != 0 || paidReceived != 0)
                    parts.Add("платный CONNECT ↑ " + paidSent + " Б ↓ " + paidReceived + " Б");
                if (_httpsFailover != null || reserveSent != 0 || reserveReceived != 0)
                    parts.Add("HTTPS-резерв ↑ " + reserveSent + " Б ↓ " + reserveReceived + " Б");
                return string.Join(" · ", parts);
            }
        }

        private void AddTunnelTraffic(TunnelTraffic traffic, bool upload, int count) {
            switch (traffic) {
                case TunnelTraffic.Paid:
                    if (upload) Interlocked.Add(ref _paidSent, count);
                    else Interlocked.Add(ref _paidReceived, count);
                    break;
                case TunnelTraffic.Reserve:
                    if (upload) Interlocked.Add(ref _reserveSent, count);
                    else Interlocked.Add(ref _reserveReceived, count);
                    break;
            }
        }
        internal sealed class AntigravityApiPeer
        {
            internal long Sequence;
            internal int ProcessId;
            internal IPAddress SmartDnsAddress;
            internal DnsEndpoint DnsSource;
        }

        private readonly Queue<AntigravityApiPeer> _antigravityApiPeers = new Queue<AntigravityApiPeer>();
        private long _antigravityApiConnections;
        internal long AntigravityApiConnections { get { return Interlocked.Read(ref _antigravityApiConnections); } }
        private int _upstreamAnswered;
        internal bool UpstreamAnswered { get { return Volatile.Read(ref _upstreamAnswered) != 0; } }

        internal List<AntigravityApiPeer> AntigravityApiPeers(long after, HashSet<int> pids)
        {
            var peers = new List<AntigravityApiPeer>();
            lock (_routeLock)
            {
                foreach (var entry in _antigravityApiPeers)
                    if (entry.Sequence > after && pids.Contains(entry.ProcessId)) peers.Add(entry);
            }
            return peers;
        }

        internal bool IsManagedRoute { get { return _managed != null; } }

        private void NoteAntigravityApiConnection(Uri destination, int pid, IPAddress smartDnsAddress, DnsEndpoint dnsSource)
        {
            if (destination.Port == 443 && IsCloudCodeApiHost(destination.Host))
            {
                lock (_routeLock)
                {
                    long sequence = Interlocked.Increment(ref _antigravityApiConnections);
                    _antigravityApiPeers.Enqueue(new AntigravityApiPeer {
                        Sequence = sequence, ProcessId = pid, SmartDnsAddress = smartDnsAddress, DnsSource = dnsSource
                    });
                    if (_antigravityApiPeers.Count > 128) _antigravityApiPeers.Dequeue();
                }
            }
        }
        public const int MaximumConcurrentConnections = 128;
        private readonly SemaphoreSlim _connectionSlots = new SemaphoreSlim(MaximumConcurrentConnections);

        public int ActiveConnections {
            get {
                lock (_routeSwitchLock) {
                    int active = Volatile.Read(ref _activeConnections);
                    if (_nextRoute != null) active += Volatile.Read(ref _nextRoute._activeConnections);
                    foreach (var route in _retiredRoutes) active += Volatile.Read(ref route._activeConnections);
                    return active;
                }
            }
        }
        public long TotalConnections {get{return Interlocked.Read(ref _totalConnections);}}
        public long EstablishedTunnels {get{return Interlocked.Read(ref _establishedTunnels);}}

        public int BoundPort { get; private set; }
        internal string SelectedDnsProvider { get; private set; }
        public bool ServesSelectivePac { get { return _running; } }
        private RouteHealth _routeHealth = new RouteHealth();

        public bool Start(int port, string proxyUrl, string dnsHost = null) {
            return StartCore(port,proxyUrl,dnsHost,CancellationToken.None,false);
        }

        internal bool StartProfile(int port,string proxyUrl,string dnsHost,bool profileDns) {
            return StartCore(port,proxyUrl,dnsHost,CancellationToken.None,profileDns);
        }

        internal bool StartForProbe(string proxyUrl,string dnsHost,CancellationToken token,bool profileDns=false) {
            return StartCore(0,proxyUrl,dnsHost,token,profileDns);
        }

        private bool StartCore(int port,string proxyUrl,string dnsHost,CancellationToken token,bool profileDns)
        {
            token.ThrowIfCancellationRequested();
            try

            {

                if (_running) throw new InvalidOperationException("Мост уже запущен.");
                Volatile.Write(ref _upstreamAnswered, 0);
                _httpsFailover=null;

                if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException("port");

                _managed = ManagedAccess.IsProfile(proxyUrl) ? ManagedAccess.LoadActive(ManagedAccess.IsPaidProfile(proxyUrl)) : null;
                if (_managed != null) {
                    proxyUrl = _managed.Endpoint.AbsoluteUri;
                    dnsHost = null;
                }
                Uri u = null;

                bool isDirect = string.IsNullOrWhiteSpace(proxyUrl) || proxyUrl.Trim().Equals("direct", StringComparison.OrdinalIgnoreCase) || proxyUrl.Trim().StartsWith("direct://", StringComparison.OrdinalIgnoreCase);

                if (!isDirect)

                {

                    if (!UpstreamProxyDiagnostics.TryParse(proxyUrl, out u))

                        throw new ArgumentException("Укажите адрес HTTP, HTTPS, SOCKS4/4a или SOCKS5 без пути и параметров.");

                    _socksProxy = UpstreamProxyDiagnostics.IsSocks(u) ? u : null;
                    _upstreamHost = u.IdnHost.Trim('[',']');

                    _upstreamPort = u.Port > 0 ? u.Port : 8080;

                    _isHttps = UpstreamProxyDiagnostics.UsesTls(u);

                    if (_socksProxy == null && !string.IsNullOrEmpty(u.UserInfo))

                    {

                        byte[] b = Encoding.UTF8.GetBytes(Uri.UnescapeDataString(u.UserInfo));

                        _authHeader = "Basic " + Convert.ToBase64String(b);

                    }

                    else

                    {

                        _authHeader = null;

                    }

                }

                else

                {

                    _socksProxy = null;
                    _upstreamHost = null;

                    _upstreamPort = 0;

                    _isHttps = false;

                    _authHeader = null;

                }

                _scopedDns = string.IsNullOrWhiteSpace(dnsHost) ? null : new ScopedDnsResolver(dnsHost,token,profileDns);
                _resolveBeforeProxy=profileDns&&_upstreamHost!=null;
                SelectedDnsProvider = _scopedDns == null ? null :
                    _scopedDns.ProfileDnsProvider??DnsProviders.PrimaryProvider(dnsHost,token);
                token.ThrowIfCancellationRequested();

                var ports = new List<int>();

                if (port != 0) for (int candidate = port; candidate <= 65535 && candidate < port + 10; candidate++) ports.Add(candidate);

                ports.Add(0); // Windows may exclude the entire preferred range.

                string bindError = null;

                foreach (int tryPort in ports)

                {

                    try

                    {

                        _listener = new TcpListener(IPAddress.Loopback, tryPort);

                        _listener.ExclusiveAddressUse = true;

                        _listener.Start(100);

                        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;

                        if (u != null && IsBridgeEndpoint(u, BoundPort)) {

                            _listener.Stop(); _listener = null; BoundPort = 0;

                            bindError = "upstream points to the bridge port"; continue;

                        }

                        _routeHealth = new RouteHealth();
                        _running = true;

                        break;

                    }

                    catch (Exception error) {

                        var socketError = error as SocketException;

                        bindError = socketError == null ? error.GetType().Name : socketError.SocketErrorCode.ToString();

                        try { if (_listener != null) _listener.Stop(); } catch { }
            lock(_routeSwitchLock) {
                if(_nextRoute!=null){_nextRoute.Dispose();_nextRoute=null;}
                foreach(var retired in _retiredRoutes)retired.Dispose();
                _retiredRoutes.Clear();
            }

                        _listener = null; BoundPort = 0;

                    }

                }

                if (!_running || _listener == null)

                {

                    Logger.Trace("[-] Не удалось привязать порт моста, включая свободный порт Windows. Причина: " + bindError + ". Проверьте зарезервированные порты и правила защиты.");

                    return false;

                }

                _thread = new Thread(ListenLoop);

                _thread.IsBackground = true;

                _thread.Start();

                return true;

            }

            catch (Exception ex)

            {

                token.ThrowIfCancellationRequested();
                Logger.Trace("[-] Ошибка запуска моста на порту " + port + ": " + ex.Message);

                return false;

            }

        }

        private void ListenLoop()

        {

            while (_running)

            {

                try

                {

                    TcpClient client = _listener.AcceptTcpClient();

                    lock(_routeSwitchLock)(_nextRoute??this).QueueClient(client);

                }

                catch

                {

                    break;

                }

            }

        }

        private sealed class ParsedConnection {
            internal TcpClient Client;
            internal byte[] Buffer;
            internal int TotalRead,BodyOffset,PeerPid;
            internal string Header,Method,Target;
            internal Uri Destination;
        }

        private static ParsedConnection ReadConnection(TcpClient client,NetworkStream clientStream,int peerPid) {
            byte[] buffer = new byte[16384];

            int totalRead = 0;

            int headerEnd = -1;

            while (totalRead < buffer.Length)

            {

                int r = clientStream.Read(buffer, totalRead, buffer.Length - totalRead);

                if (r <= 0) break;

                totalRead += r;

                string curr = Encoding.ASCII.GetString(buffer, 0, totalRead);

                headerEnd = curr.IndexOf("\r\n\r\n");

                if (headerEnd >= 0) break;

            }

            if (headerEnd < 0)return null;

            int bodyOffset = headerEnd + 4;

            string headerText = Encoding.ASCII.GetString(buffer, 0, bodyOffset);

            string firstLine = headerText.Substring(0, headerText.IndexOf("\r\n"));

            string[] parts = firstLine.Split(' ');

            if (parts.Length < 3)return null;

            string method = parts[0];

            string target = parts[1];

            Uri requestDestination=HttpDestination(method,target,headerText);

            return new ParsedConnection {Client=client,Buffer=buffer,TotalRead=totalRead,BodyOffset=bodyOffset,
                PeerPid=peerPid,Header=headerText,Method=method,Target=target,Destination=requestDestination};
        }

        private void HandleConnection(object state)

        {

            Interlocked.Increment(ref _activeConnections);
            Interlocked.Increment(ref _totalConnections);

            var parsed=state as ParsedConnection;
            TcpClient client=parsed==null?(TcpClient)state:parsed.Client;

            TcpClient upstream = null;

            string connection = "[Bridge #" + Interlocked.Increment(ref _connectionSequence) + "]";

            string phase = "client-header";

            bool tunnelEstablished = false;

            bool relaying = false;
            bool handedOff=false;

            var elapsed = Stopwatch.StartNew();

            try

            {

                client.NoDelay = true;

                NetworkStream clientStream = client.GetStream();

                clientStream.ReadTimeout = 15000;
                int peerPid=parsed==null?0:parsed.PeerPid;
                if(parsed==null&&!LoopbackPeer.IsCurrentUser(client, out peerPid)) {
                    byte[] forbidden=Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                    clientStream.Write(forbidden,0,forbidden.Length);return;
                }

                if(parsed==null)parsed=ReadConnection(client,clientStream,peerPid);
                if(parsed==null)return;
                byte[] buffer=parsed.Buffer;
                int totalRead=parsed.TotalRead,bodyOffset=parsed.BodyOffset;
                string headerText=parsed.Header,method=parsed.Method,target=parsed.Target;
                Uri requestDestination=parsed.Destination;
                var worker=WorkerForHost(requestDestination.Host);
                if(worker!=null) {
                    // Carry the validated request and every byte already read to the new owner.
                    worker.QueueClient(client,parsed);
                    lock(_connectionLock)_connections.Remove(client);
                    handedOff=true;
                    return;
                }
                if(method=="GET" && target=="/dagami-health" && requestDestination.Host=="127.0.0.1" && requestDestination.Port==BoundPort) {
                    bool reachable=_routeHealth.Check(()=>ConnectionDiagnostics.Check(BoundPort).Available);
                    byte[] health=Encoding.ASCII.GetBytes("{\"dagami\":true,\"transportReachable\":"+(reachable?"true":"false")+",\"scope\":\"userinfo-route-only\"}");
                    byte[] response=Encoding.ASCII.GetBytes("HTTP/1.1 "+(reachable?"200 OK":"503 Service Unavailable")+"\r\nContent-Type: application/json\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: "+health.Length+"\r\n\r\n");
                    clientStream.Write(response,0,response.Length);clientStream.Write(health,0,health.Length);return;
                }

                if (method == "GET" && target == SelectiveProxyRules.Path &&
                    requestDestination.Host == "127.0.0.1" && requestDestination.Port == BoundPort) {
                    byte[] body = Encoding.UTF8.GetBytes(SelectiveProxyRules.BuiltInPac(BoundPort));
                    string status = "200 OK";
                    byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + status +
                        "\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nCache-Control: no-store" +
                        "\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
                    clientStream.Write(headers, 0, headers.Length);
                    clientStream.Write(body, 0, body.Length);
                    return;
                }

                if (requestDestination.Host.Equals("metadata.google.internal",StringComparison.OrdinalIgnoreCase) && requestDestination.Port==80)

                {

                    if(method.Equals("CONNECT",StringComparison.OrdinalIgnoreCase)) {

                        // The client may tunnel plain HTTP on port 80. A CONNECT

                        // needs a 200 before the inner HTTP request and response.

                        Interlocked.Increment(ref _establishedTunnels);
                        byte[] established=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");

                        clientStream.Write(established,0,established.Length);clientStream.Flush();tunnelEstablished=true;

                        clientStream.ReadTimeout=5000;int count=totalRead-bodyOffset;

                        if(count>0)Buffer.BlockCopy(buffer,bodyOffset,buffer,0,count);

                        while(Encoding.ASCII.GetString(buffer,0,count).IndexOf("\r\n\r\n",StringComparison.Ordinal)<0) {

                            if(count==buffer.Length)throw new InvalidDataException("Metadata request headers too large.");

                            int read=clientStream.Read(buffer,count,buffer.Length-count);if(read<=0)return;count+=read;

                        }

                    }

                    byte[] notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nX-Dagami-Notice: not-in-gce\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");

                    clientStream.Write(notFound, 0, notFound.Length); clientStream.Flush();

                    return;

                }

                Uri localEndpoint = LoopbackDestination(method, target, headerText);

                if (localEndpoint != null) {

                    if (IsBridgeEndpoint(localEndpoint, BoundPort)) throw new InvalidDataException("Локальный backend указывает на сам прокси-мост. antigravity.serverUrl должен содержать адрес backend agy, а не адрес прокси.");

                    phase = "loopback-connect";

                    Stream localStream;

                    upstream = ConnectLoopback(localEndpoint, method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase), out localStream);

                    connection += " loopback:" + localEndpoint.Port;

                    Logger.Trace(connection + " start route=loopback");

                    byte[] initialLocal=new byte[totalRead-bodyOffset];
                    if(initialLocal.Length>0)Buffer.BlockCopy(buffer,bodyOffset,initialLocal,0,initialLocal.Length);
                    if (!method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase)) {
                        string localHeaders=HttpWire.RequestHeaders(headerText,localEndpoint,false,null);
                        relaying=HttpWire.Exchange(clientStream,localStream,headerText,localHeaders,initialLocal,
                            (input,output)=>Relay(input,output,client,upstream,connection),()=>tunnelEstablished=true);
                        return;
                    }
                    Interlocked.Increment(ref _establishedTunnels);
                    byte[] localOk=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");
                    clientStream.Write(localOk,0,localOk.Length);clientStream.Flush();tunnelEstablished=true;
                    if(initialLocal.Length>0)localStream.Write(initialLocal,0,initialLocal.Length);
                    localStream.Flush();
                    Relay(clientStream, localStream, client, upstream, connection);

                    relaying = true;

                    return;

                }

                string routedHost = null;

                IPAddress dnsEndpoint = null;
                DnsEndpoint dnsSource = null;

                string destinationLabel = method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase)

                    ? SafeAuthority(target) : "HTTP";

                connection += " " + destinationLabel;

                string checkHost = target;

                if (checkHost.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {

                    Uri parsedUri;

                    if (Uri.TryCreate(checkHost, UriKind.Absolute, out parsedUri)) checkHost = parsedUri.Host;

                } else {

                    int col = checkHost.LastIndexOf(':');

                    if (col > 0) checkHost = checkHost.Substring(0, col);

                }

                if (AntigravityUpdateGuard.ShouldBlockUpdaterHost(checkHost)) {

                    Logger.Trace("[UpdateGuard] Заблокирован фоновый запрос автообновления: " + checkHost);

                    byte[] blocked = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nX-Dagami-Update-Guard: blocked\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");

                    clientStream.Write(blocked, 0, blocked.Length); clientStream.Flush();

                    return;

                }

                if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))

                {

                    int colon = target.LastIndexOf(':');

                    string host = colon > 0 ? target.Substring(0, colon) : target;

                    if (_scopedDns != null && ScopedDnsResolver.IsApplicationScoped(host, _upstreamHost == null))

                    {

                        if (colon <= 0 || target.Substring(colon + 1) != "443")

                            throw new InvalidDataException("Antigravity DNS route supports only TLS port 443.");

                        phase = "smart-dns-resolve";

                        try {

                            dnsEndpoint = _scopedDns.ResolveWithSource(host, out dnsSource);

                            routedHost = host;

                            Logger.Trace("[DNS] " + host + " → " + dnsEndpoint + (_resolveBeforeProxy?":443 через прокси.":":443 через Smart DNS напрямую."));

                        } catch (Exception dnsError) {

                            if (_resolveBeforeProxy || _upstreamHost == null || !(dnsError is IOException || dnsError is SocketException || dnsError is TimeoutException || dnsError is AuthenticationException)) throw;

                            Logger.Trace(connection + " Smart DNS недоступен; используется настроенный внешний прокси (" + dnsError.GetType().Name + ").");

                        }

                    }

                }

                Logger.Trace(connection + " start route=" + (dnsEndpoint == null ? (_upstreamHost == null ? "direct" : "upstream") : "smart-dns"));

                phase = dnsEndpoint == null ? (_upstreamHost == null ? "direct-connect" : "upstream-connect") : "smart-dns-connect";

                Stream upstreamStream = null;

                bool isDirect = false;
                var failover = _httpsFailover;
                bool configuredTunnel = _upstreamHost!=null&&method.Equals("CONNECT",StringComparison.OrdinalIgnoreCase)&&
                    (dnsEndpoint==null?failover!=null:_resolveBeforeProxy);
                byte[] initialProxyData=null;
                TunnelTraffic traffic=TunnelTraffic.None;

                if (configuredTunnel) {
                    phase="upstream-CONNECT";
                    string authority=dnsEndpoint==null?target:dnsEndpoint.ToString()+":443";
                    var tunnel=failover==null?OpenConfiguredTunnel(authority,null):
                        failover.Open(()=>OpenConfiguredTunnel(authority,null),()=>OpenConfiguredTunnel(authority,failover.Endpoint));
                    upstream=tunnel.Socket;
                    upstreamStream=tunnel.Stream;
                    initialProxyData=tunnel.InitialData;
                    traffic=tunnel.Traffic;
                }
                else if (dnsEndpoint == null && _upstreamHost == null)

                {

                    Uri destination=HttpDestination(method,target,headerText);

                    if(!method.Equals("CONNECT",StringComparison.OrdinalIgnoreCase) && destination.Scheme!="http")throw new InvalidDataException("Direct HTTP requires an http:// destination.");

                    upstream = ConnectDirect(destination.IdnHost, destination.Port, out upstreamStream);

                    isDirect = true;

                }

                else

                {

                    try

                    {

                        upstream = ConnectUpstream(dnsEndpoint, out upstreamStream);

                    }

                    catch (Exception connectError)

                    {

                        if (dnsEndpoint != null && _upstreamHost != null && (connectError is SocketException || connectError is TimeoutException || connectError is IOException))

                        {

                            Logger.Trace(connection + " Smart DNS не соединился; используется настроенный внешний прокси (" + connectError.GetType().Name + ").");

                            dnsEndpoint=null;routedHost=null;phase="upstream-connect";

                            upstream=ConnectUpstream(null,out upstreamStream);

                        }

                        else throw;

                    }

                }

                if (dnsEndpoint != null || isDirect || configuredTunnel)

                {

                    if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))

                    {

                        Interlocked.Increment(ref _establishedTunnels);
                        byte[] success = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");

                        clientStream.Write(success, 0, success.Length); clientStream.Flush();

                        tunnelEstablished = true;

                        NoteAntigravityApiConnection(requestDestination, peerPid, dnsEndpoint, dnsSource);
                        TrackModelTunnel(requestDestination,peerPid,client,upstream);
                        if (initialProxyData!=null) {
                            clientStream.Write(initialProxyData,0,initialProxyData.Length);
                            AddTunnelTraffic(traffic,false,initialProxyData.Length);
                        }
                        if (bodyOffset < totalRead) {
                            upstreamStream.Write(buffer,bodyOffset,totalRead-bodyOffset);
                            AddTunnelTraffic(traffic,true,totalRead-bodyOffset);
                        }

                        if (routedHost != null) lock (_routeLock)

                        {

                            if (!_routeCounts.ContainsKey(routedHost)) _routeCounts[routedHost] = 0;

                            _routeCounts[routedHost]++;

                        }

                        Relay(clientStream, upstreamStream, client, upstream, connection, traffic);

                        relaying = true;

                        return;

                    }

                }

                if (_socksProxy != null && dnsEndpoint == null && !isDirect) {
                    Uri destination = HttpDestination(method, target, headerText);
                    UpstreamProxyDiagnostics.ConnectSocks(upstreamStream, _socksProxy, destination.IdnHost, destination.Port);
                    if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase)) {
                        Interlocked.Increment(ref _establishedTunnels);
                        byte[] success = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");
                        clientStream.Write(success, 0, success.Length); clientStream.Flush(); tunnelEstablished = true;
                        NoteAntigravityApiConnection(requestDestination, peerPid, null, null);
                        TrackModelTunnel(requestDestination,peerPid,client,upstream);
                        if (bodyOffset < totalRead) upstreamStream.Write(buffer, bodyOffset, totalRead - bodyOffset);
                        Relay(clientStream, upstreamStream, client, upstream, connection, traffic); relaying = true; return;
                    }
                    string outgoingSocks = HttpWire.RequestHeaders(headerText, destination, false, null);
                    byte[] socksBody = new byte[totalRead-bodyOffset];
                    if (socksBody.Length > 0) Buffer.BlockCopy(buffer,bodyOffset,socksBody,0,socksBody.Length);
                    relaying = HttpWire.Exchange(clientStream,upstreamStream,headerText,outgoingSocks,socksBody,
                        (input,output)=>Relay(input,output,client,upstream,connection),()=>tunnelEstablished=true);
                    return;
                }

                if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))

                {

                    string connectReq = string.IsNullOrEmpty(_authHeader)

                        ? string.Format("CONNECT {0} HTTP/1.1\r\nHost: {0}\r\n\r\n", target)

                        : string.Format("CONNECT {0} HTTP/1.1\r\nHost: {0}\r\nProxy-Authorization: {1}\r\n\r\n", target, _authHeader);

                    byte[] conBytes = Encoding.ASCII.GetBytes(connectReq);

                    byte[] respBuf = new byte[16384];

                    int respRead = 0;

                    phase = "upstream-CONNECT";

                    for (int attempt = 1; attempt <= 3; attempt++)

                    {

                        if (_managed != null) conBytes = Encoding.ASCII.GetBytes(_managed.ConnectRequest(target));
                        upstreamStream.Write(conBytes, 0, conBytes.Length);

                        upstreamStream.Flush();

                        try { respRead = ReadConnectResponse(upstreamStream, respBuf); break; }

                        catch (EndOfStreamException)

                        {

                            Logger.Trace(connection + " upstream EOF before CONNECT response; attempt=" + attempt);

                            if (attempt == 3) throw;

                            // No tunnel/data has been acknowledged. Reconnect only;

                            // never replay application requests or OAuth codes.

                            upstreamStream.Dispose(); CloseConnection(upstream);

                            Thread.Sleep(attempt * 150);

                            upstream = ConnectUpstream(null, out upstreamStream);

                        }

                    }

                    string respText = Encoding.ASCII.GetString(respBuf, 0, respRead);

                    int status = ConnectStatus(respText);

                    Volatile.Write(ref _upstreamAnswered, 1);

                    Logger.Trace(connection + " CONNECT status=" + status + " elapsed_ms=" + elapsed.ElapsedMilliseconds);

                    if (status >= 200 && status < 300)

                    {

                        if (routedHost != null) lock (_routeLock)

                        {

                            if (!_routeCounts.ContainsKey(routedHost)) _routeCounts[routedHost] = 0;

                            _routeCounts[routedHost]++;

                        }

                        Interlocked.Increment(ref _establishedTunnels);
                        byte[] okBytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");

                        clientStream.Write(okBytes, 0, okBytes.Length);

                        clientStream.Flush();

                        tunnelEstablished = true;

                        NoteAntigravityApiConnection(requestDestination, peerPid, null, null);
                        TrackModelTunnel(requestDestination,peerPid,client,upstream);
                        if (_managed != null && _managed.PaidPool) traffic=TunnelTraffic.Paid;
                        int upstreamHeaderEnd = respText.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;

                        if (upstreamHeaderEnd > 3 && upstreamHeaderEnd < respRead) {
                            clientStream.Write(respBuf, upstreamHeaderEnd, respRead - upstreamHeaderEnd);
                            AddTunnelTraffic(traffic,false,respRead-upstreamHeaderEnd);
                        }
                        if (bodyOffset < totalRead) {
                            upstreamStream.Write(buffer, bodyOffset, totalRead - bodyOffset);
                            AddTunnelTraffic(traffic,true,totalRead-bodyOffset);
                        }

                        Relay(clientStream, upstreamStream, client, upstream, connection, traffic);

                        relaying = true;

                    }

                    else

                    {

                        Logger.Trace("[Proxy] CONNECT HTTP " + status + ": " + (status == 407 ? "прокси отклонил авторизацию; проверьте логин/пароль и доступ у провайдера" : "отказ внешнего прокси до TLS с целевым сервисом"));

                        throw new UpstreamConnectException(status);

                    }

                }

                else

                {

                    Uri destination=HttpDestination(method,target,headerText);
                    if (_managed != null) {
                        string authority = destination.IdnHost.Trim('[',']');
                        if(authority.Contains(":"))authority="["+authority+"]";
                        authority+=":"+destination.Port;
                        byte[] connect = Encoding.ASCII.GetBytes(_managed.ConnectRequest(authority));
                        upstreamStream.Write(connect, 0, connect.Length);
                        upstreamStream.Flush();
                        byte[] response = new byte[16384];
                        int length = ReadConnectResponse(upstreamStream, response);
                        int status = ConnectStatus(Encoding.ASCII.GetString(response, 0, length));
                        if (status != 200) throw new UpstreamConnectException(status);
                    }
                    bool absolute = !isDirect && _managed == null;
                    string outgoing=HttpWire.RequestHeaders(headerText,destination,absolute,absolute?_authHeader:null);
                    byte[] initialBody=new byte[totalRead-bodyOffset];
                    if(initialBody.Length>0)Buffer.BlockCopy(buffer,bodyOffset,initialBody,0,initialBody.Length);
                    relaying=HttpWire.Exchange(clientStream,upstreamStream,headerText,outgoing,initialBody,
                        (input,output)=>Relay(input,output,client,upstream,connection),()=>tunnelEstablished=true);

                }

            }

            catch (Exception ex)

            {

                if(!_running) {
                    Logger.Trace(connection + " canceled phase=" + phase + " elapsed_ms=" + elapsed.ElapsedMilliseconds);
                    return;
                }
                Logger.Trace(connection + " failed phase=" + phase + " elapsed_ms=" + elapsed.ElapsedMilliseconds + " " + ErrorKind(ex));

                try

                {

                    if (tunnelEstablished) throw new IOException("Tunnel already established; do not inject HTTP into TLS.");

                    byte[] body = Encoding.UTF8.GetBytes("DevProxy: " + ex.GetType().Name + ". Смотрите журнал диагностики.");

                    var refused = ex as UpstreamConnectException;

                    string reason = refused == null ? "" : "X-Dagami-Upstream-Status: " + refused.Status + "\r\n";

                    byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nX-Dagami-Failure-Phase: " + phase + "\r\n" + reason + "Content-Type: text/plain; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");

                    Stream output = client.GetStream(); output.Write(header, 0, header.Length); output.Write(body, 0, body.Length);

                }

                catch { }

                try { client.Close(); } catch { }

                try { if (upstream != null) upstream.Close(); } catch { }

            }

            finally {

                if(handedOff)_connectionSlots.Release();
                else if(!relaying) {CloseConnection(client);CloseConnection(upstream);_connectionSlots.Release();}

                Interlocked.Decrement(ref _activeConnections);

            }

        }

        protected virtual TcpClient ConnectDirect(string host, int port, out Stream stream)

        {

            var tcp = new TcpClient();

            try {

                tcp.NoDelay = true;

                IAsyncResult result;

                IPAddress ip;
                // Direct means the Windows/VPN route. Smart DNS was selected
                // explicitly above; do not silently resolve again here.
                if (IPAddress.TryParse(host, out ip))
                    result = tcp.BeginConnect(ip, port, null, null);
                else
                    result = tcp.BeginConnect(host, port, null, null);

                using (result.AsyncWaitHandle) {

                    if (!result.AsyncWaitHandle.WaitOne(8000)) throw new TimeoutException("Direct connection timed out.");

                    tcp.EndConnect(result);

                }

                stream = tcp.GetStream(); stream.ReadTimeout = 15000; stream.WriteTimeout = 15000;

                if (ConfigManager.Instance.DnsObfuscation) {

                    var dpiMode = DpiDesyncStream.ParseMode(ConfigManager.Instance.DpiDesyncMode);

                    if (dpiMode != DpiDesyncMode.Off && dpiMode != DpiDesyncMode.ExternalEngine)

                        stream = new DpiDesyncStream(stream, tcp.Client, dpiMode);

                }

                TrackConnection(tcp); return tcp;

            } catch { tcp.Close(); throw; }

        }

        private sealed class UpstreamTunnel {
            internal TcpClient Socket;
            internal Stream Stream;
            internal byte[] InitialData;
            internal TunnelTraffic Traffic;
        }

        private UpstreamTunnel OpenConfiguredTunnel(string authority,Uri reserve) {
            Stream stream;
            var socket=ConnectUpstream(null,out stream,reserve);
            try {
                var tunnel=new UpstreamTunnel {
                    Socket=socket, Stream=stream,
                    Traffic=reserve!=null?TunnelTraffic.Reserve:_managed!=null&&_managed.PaidPool?TunnelTraffic.Paid:TunnelTraffic.None
                };
                if(reserve==null&&_socksProxy!=null) {
                    var target=HttpDestination("CONNECT",authority,"");
                    UpstreamProxyDiagnostics.ConnectSocks(stream,_socksProxy,target.IdnHost,target.Port);
                } else {
                    string auth=_authHeader;
                    if(reserve!=null)auth=string.IsNullOrEmpty(reserve.UserInfo)?null:
                        "Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(reserve.UserInfo)));
                    string request=reserve==null&&_managed!=null?_managed.ConnectRequest(authority):
                        "CONNECT "+authority+" HTTP/1.1\r\nHost: "+authority+"\r\n"+
                        (auth==null?"":"Proxy-Authorization: "+auth+"\r\n")+"\r\n";
                    byte[] wire=Encoding.ASCII.GetBytes(request);
                    stream.Write(wire,0,wire.Length);
                    stream.Flush();
                    byte[] response=new byte[16384];
                    int length=ReadConnectResponse(stream,response);
                    var header=Encoding.ASCII.GetString(response,0,length);
                    int status=ConnectStatus(header);
                    Volatile.Write(ref _upstreamAnswered,1);
                    if(status<200||status>=300)throw new UpstreamConnectException(status);
                    int end=header.IndexOf("\r\n\r\n",StringComparison.Ordinal)+4;
                    if(end<length) {
                        tunnel.InitialData=new byte[length-end];
                        Buffer.BlockCopy(response,end,tunnel.InitialData,0,length-end);
                    }
                }
                return tunnel;
            } catch {
                CloseConnection(socket);
                throw;
            }
        }

        private TcpClient ConnectUpstream(IPAddress endpoint, out Stream stream, Uri reserve=null)

        {

            if (endpoint == null && reserve==null && _managed != null) return _managed.ConnectTls(out stream,TrackConnection,CloseConnection);
            var tcp = new TcpClient();

            try {

                tcp.NoDelay = true;
                Socket socket=tcp.Client;
                TrackConnection(tcp);
                string connectHost = reserve!=null ? reserve.IdnHost.Trim('[',']') : endpoint==null ? _upstreamHost : endpoint.ToString();
                int connectPort = reserve!=null ? reserve.Port : endpoint==null ? _upstreamPort : 443;
                int connectTimeout = reserve!=null ? 3500 : endpoint==null ? 8000 : 4500;
                try {
                    var result = socket.BeginConnect(connectHost, connectPort, null, null);
                    using (result.AsyncWaitHandle) {
                        if (!result.AsyncWaitHandle.WaitOne(connectTimeout)) throw new TimeoutException("Upstream connection timed out.");
                        socket.EndConnect(result);
                    }
                } catch {
                    if (endpoint == null||!_running) throw;
                    CloseConnection(tcp);
                    tcp = new TcpClient { NoDelay = true };
                    socket=tcp.Client;
                    TrackConnection(tcp);
                    var retry = socket.BeginConnect(connectHost, connectPort, null, null);
                    using (retry.AsyncWaitHandle) {
                        if (!retry.AsyncWaitHandle.WaitOne(4500)) throw new TimeoutException("Upstream connection timed out.");
                        socket.EndConnect(retry);
                    }
                }

                stream = new NetworkStream(socket,false); stream.ReadTimeout = reserve==null?15000:6000; stream.WriteTimeout = stream.ReadTimeout;

                if (endpoint != null && ConfigManager.Instance.DnsObfuscation) {

                    var dpiMode = DpiDesyncStream.ParseMode(ConfigManager.Instance.DpiDesyncMode);

                    if (dpiMode != DpiDesyncMode.Off && dpiMode != DpiDesyncMode.ExternalEngine)

                        stream = new DpiDesyncStream(stream, socket, dpiMode);

                }

                if (endpoint == null && (_isHttps || reserve!=null)) {

                    var tls = TlsDiagnostics.Connect(stream, reserve==null?_upstreamHost:reserve.IdnHost,
                        "https-proxy", reserve==null?15000:5000);

                    stream = tls;

                }

                return tcp;

            } catch { CloseConnection(tcp); throw; }

        }

        public static bool IsBridgeEndpoint(Uri endpoint, int port) {

            if (endpoint.Port != port) return false;

            string host = endpoint.Host.Trim('[', ']');

            IPAddress address;

            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||

                (IPAddress.TryParse(host, out address) && (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).Equals(IPAddress.Loopback));

        }

        private static Uri HttpDestination(string method, string target, string headers) {

            Uri endpoint;

            if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase)) {

                SafeAuthority(target);

                endpoint = new Uri("https://" + target);

            } else if (target.StartsWith("/", StringComparison.Ordinal) && !target.StartsWith("//", StringComparison.Ordinal)) {

                string host = null;

                foreach (string line in headers.Split(new[] { "\r\n" }, StringSplitOptions.None)) {

                    if (!line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) continue;

                    if (host != null) throw new InvalidDataException("Duplicate Host header.");

                    host = line.Substring(5).Trim();

                }

                if (host == null || !Uri.TryCreate("http://" + host + target, UriKind.Absolute, out endpoint))

                    throw new InvalidDataException("Invalid HTTP destination.");

            } else if (!Uri.TryCreate(target, UriKind.Absolute, out endpoint) || (endpoint.Scheme != "http" && endpoint.Scheme != "https")) {

                throw new InvalidDataException("Expected an HTTP proxy request.");

            }

            if (!string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Fragment)) throw new InvalidDataException("Invalid HTTP authority.");

            return endpoint;

        }

        public static Uri LoopbackDestination(string method, string target, string headers) {

            Uri endpoint=HttpDestination(method,target,headers);

            IPAddress address;

            string hostName = endpoint.Host.Trim('[', ']');

            return hostName.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||

                (IPAddress.TryParse(hostName, out address) && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)) ? endpoint : null;

        }

        private TcpClient ConnectLoopback(Uri endpoint, bool opaqueTunnel, out Stream stream) {

            string host = endpoint.Host.Trim('[', ']');

            // Never resolve an arbitrary name into a direct/internal route.

            IPAddress address = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback : IPAddress.Parse(host);

            var tcp = new TcpClient(address.AddressFamily);

            try {

                tcp.NoDelay = true;

                var pending = tcp.BeginConnect(address, endpoint.Port, null, null);

                using (pending.AsyncWaitHandle) {

                    if (!pending.AsyncWaitHandle.WaitOne(8000)) throw new TimeoutException("Loopback connection timed out.");

                    tcp.EndConnect(pending);

                }

                stream = tcp.GetStream(); stream.ReadTimeout = 15000; stream.WriteTimeout = 15000;

                if (!opaqueTunnel && endpoint.Scheme == "https") {

                    var tls = TlsDiagnostics.Connect(stream, host, "loopback-backend", 15000); stream = tls;

                }

                TrackConnection(tcp); return tcp;

            } catch { tcp.Close(); throw; }

        }

        public static string SafeAuthority(string target)

        {

            Uri authority;

            if (!Uri.TryCreate("https://" + target, UriKind.Absolute, out authority) || !string.IsNullOrEmpty(authority.UserInfo) ||

                authority.AbsolutePath != "/" || !string.IsNullOrEmpty(authority.Query) || !string.IsNullOrEmpty(authority.Fragment) || authority.HostNameType == UriHostNameType.Unknown)

                throw new InvalidDataException("Invalid CONNECT authority.");

            return authority.IdnHost + ":" + authority.Port;

        }

        public static bool IsCloudCodeApiHost(string host) {

            string name=(host??"").TrimEnd('.');

            return name.Equals("cloudcode-pa.googleapis.com",StringComparison.OrdinalIgnoreCase) ||

                   name.Equals("daily-cloudcode-pa.googleapis.com",StringComparison.OrdinalIgnoreCase);

        }

        public static int ReadConnectResponse(Stream stream, byte[] buffer)

        {

            int count = 0;

            while (count < buffer.Length) {

                int n = stream.Read(buffer, count, buffer.Length-count);

                if (n == 0) throw new EndOfStreamException("Upstream closed before a complete CONNECT response.");

                count += n;

                if (Encoding.ASCII.GetString(buffer, 0, count).IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) return count;

            }

            throw new InvalidDataException("Upstream CONNECT header too large.");

        }

        public static int ConnectStatus(string response)

        {

            var match = Regex.Match(response, @"^HTTP/1\.[01] ([0-9]{3})(?: |\r\n)");

            if (!match.Success) throw new InvalidDataException("Invalid upstream CONNECT status.");

            return int.Parse(match.Groups[1].Value);

        }

        private static string ErrorKind(Exception error)

        {

            var socket = error as SocketException;

            string result = error.GetType().Name;

            if (socket != null) result += " socket=" + socket.SocketErrorCode;

            if (error is System.Security.Authentication.AuthenticationException && error.Message.StartsWith("TLS host=", StringComparison.Ordinal)) result += " " + error.Message;

            // Messages may contain untrusted response text. Only generated status

            // and phase information are logged; headers and payloads stay opaque.

            if (error.InnerException != null) result += " inner=" + ErrorKind(error.InnerException);

            return result;

        }

        private void Relay(Stream first, Stream second, IDisposable client, IDisposable upstream, string connection, TunnelTraffic traffic=TunnelTraffic.None) {
            if (first.CanTimeout) first.ReadTimeout = Timeout.Infinite;
            if (second.CanTimeout) second.ReadTimeout = Timeout.Infinite;
            Interlocked.Increment(ref _activeConnections);
            int remaining = 2;
            var drain = new System.Threading.Timer(_ => { try { client.Dispose(); } catch { } try { upstream.Dispose(); } catch { } }, null, Timeout.Infinite, Timeout.Infinite);
            Action<bool> finished = drainPeer => {
                if (Interlocked.Decrement(ref remaining) == 0) {
                    drain.Dispose();
                    try { client.Dispose(); } catch { }
                    try { upstream.Dispose(); } catch { }
                    CloseConnection(client as TcpClient); CloseConnection(upstream as TcpClient);
                    Interlocked.Decrement(ref _activeConnections);
                    _connectionSlots.Release();
                } else if(drainPeer) {
                    // Upstream EOF/errors cannot leave a stalled client holding a slot.
                    // Client upload EOF alone may precede a long streamed response.
                    try { drain.Change(5000, Timeout.Infinite); } catch (ObjectDisposedException) { }
                }
            };
            PipeAsync(first, second, upstream as TcpClient, failure=>finished(failure), connection + " client->upstream", traffic, true);
            PipeAsync(second, first, client as TcpClient, failure=>finished(true), connection + " upstream->client", traffic, false);
        }

        private async void PipeAsync(Stream from, Stream to, TcpClient destination, Action<bool> finished, string connection, TunnelTraffic traffic, bool upload) {
            byte[] buffer = new byte[16384]; long bytes = 0;
            var elapsed = Stopwatch.StartNew(); string outcome = "EOF";
            try {
                int count;
                while ((count = await from.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0) {
                    await to.WriteAsync(buffer, 0, count).ConfigureAwait(false);
                    bytes += count;
                    AddTunnelTraffic(traffic,upload,count);
                }
            } catch (Exception failure) { outcome = ErrorKind(failure); }
            finally {
                try { CompleteWrite(to, destination); }
                finally { finished(outcome!="EOF"); }
                Logger.Trace(connection + " end=" + outcome + " bytes=" + bytes + " elapsed_ms=" + elapsed.ElapsedMilliseconds);
            }
        }

        public static void CompleteWrite(Stream destinationStream, TcpClient destination)

        {

            // TCP shutdown bypasses SslStream and truncates the TLS record layer.

            // Continue reading the opposite direction until the TLS peer closes.

            if (destinationStream is SslStream) return;

            // A rejected tunnel or bridge shutdown may already have closed the client.
            Socket socket = destination == null ? null : destination.Client;
            if (socket == null) return;

            try { socket.Shutdown(SocketShutdown.Send); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }

        }

        public void Dispose()

        {

            _running = false;

            try { if (_listener != null) _listener.Stop(); } catch { }
            lock(_routeSwitchLock) {
                if(_nextRoute!=null){_nextRoute.Dispose();_nextRoute=null;}
                foreach(var retired in _retiredRoutes)retired.Dispose();
                _retiredRoutes.Clear();
            }

            var workers=_domainWorkers;
            if(workers!=null)foreach(var worker in workers.Values.Distinct())worker.Dispose();
            TcpClient[] connections;
            lock (_connectionLock) { connections = new TcpClient[_connections.Count]; _connections.CopyTo(connections); _connections.Clear(); _modelTunnels.Clear(); }

            foreach (var client in connections) try { client.Close(); } catch { }

        }

        public string RouteReport()

        {

            lock (_routeLock)

            {

                var lines = new List<string>();

                var hosts = new List<string>(ScopedDnsResolver.Hosts); hosts.AddRange(ScopedDnsResolver.GoogleDependencies);

                foreach (string host in hosts)

                            lines.Add(host + ": установленных туннелей через Smart DNS — " + (_routeCounts.ContainsKey(host) ? _routeCounts[host] : 0));

                return string.Join(Environment.NewLine, lines.ToArray());

            }

        }

    }

    public class AppTarget

    {

        public string Id { get; set; }

        public string DisplayName { get; set; }

        public string ExePath { get; set; }

        public string ConfigPath { get; set; }

        public bool IsCustom { get; set; }

        public bool IsInstalled

        {

            get { return !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath); }

        }

        public override string ToString()

        {

            string status = IsInstalled ? "[Установлено]" : "[Не найдено]";

            return string.Format("{0}  —  {1}", DisplayName, status);

        }

    }

    public class ProxyProfileItem

    {

        public string Name { get; set; }

        public string Url { get; set; }

        public override string ToString()

        {

            return string.Format("{0} ({1})", Name, Url);

        }

    }

    public class ConfigManager

    {

        static ConfigManager instance;

        public static ConfigManager Instance

        {

            get

            {

                if (instance == null)

                {

                    instance = new ConfigManager();

                    instance.Load();

                }

                return instance;

            }

        }

        private string _lastProxy;
        public string LastProxy {
            get { return _lastProxy; }
            set {
                if(_lastProxy!=value){ActiveAutomaticHttpsReserve=false;ActiveExternalDns=false;}
                _lastProxy=value;
            }
        }
        internal bool ActiveAutomaticHttpsReserve { get; set; }
        public string CustomProxy { get; set; }
        internal string AutomaticHttpsReserve { get; private set; }
        internal bool AutomaticHttpsFailover { get; private set; }
        internal bool ActiveExternalDns { get; set; }
        internal string SelectedExternalClient { get; private set; }
        private Dictionary<string,string[]> _externalProfiles=new Dictionary<string,string[]>();

        internal ExternalConnectionProfile SavedExternalProfile(string id) {
            string[] record;
            return id!=null&&_externalProfiles.TryGetValue(id,out record)&&record!=null&&record.Length==2?
                new ExternalConnectionProfile(record[0],record[1]):null;
        }

        internal ExternalConnectionProfile SelectedExternalProfile(string mode,string proxy) {
            var profile=mode=="custom"?SavedExternalProfile(SelectedExternalClient):null;
            return profile!=null&&profile.Proxy==proxy?profile:null;
        }

        internal ExternalConnectionProfile ExternalProfileForDraft() {
            return SelectedExternalProfile(SelectedProxyMode,SelectedProxyAddress);
        }

        internal void SaveExternalProfile(string id,string proxy,string dns,int bridgePort) {
            var profile=ApplicationRuntime.ExternalProfile(id,proxy,dns,bridgePort);
            ChangeConnection(cfg=>{
                var profiles=new Dictionary<string,string[]>(_externalProfiles);
                profiles[id]=new[]{profile.Proxy,profile.Dns};
                cfg._externalProfiles=profiles;
                cfg.SetProxySelectionDraft("custom",profile.Proxy,cfg.SavedProxyRequireGemini);
                cfg.SelectedExternalClient=id;
            });
        }

        internal bool UsesProfileDns(string proxy,string dns) {
            if(dns==null)return false;
            proxy=ApplicationRuntime.IsDirectProxyValue(proxy)?"direct":proxy;
            var profile=SelectedExternalProfile(SelectedProxyMode,proxy);
            return (ActiveExternalDns&&LastProxy==proxy&&DnsHost==dns)||(profile!=null&&profile.Dns==dns);
        }

        internal string HttpsReserveFor(string primary,bool publicProxy) {
            if(!AutomaticHttpsFailover||publicProxy||ApplicationRuntime.IsDirectProxyValue(primary)||
               string.IsNullOrEmpty(AutomaticHttpsReserve))return null;
            Uri address,backup;
            if(UpstreamProxyDiagnostics.TryParse(primary,out address)&&
               UpstreamProxyDiagnostics.TryParse(AutomaticHttpsReserve,out backup)&&address.Authority==backup.Authority&&
               address.Scheme==backup.Scheme)return null;
            return AutomaticHttpsReserve;
        }
        private Dictionary<string,string[]> _verifiedAiRoutes = new Dictionary<string,string[]>();
        const string AntigravityLaunchRouteKey = "AntigravityLaunch";
        internal AiRoute VerifiedAiRoute(string service) {
            string[] record;
            if(!_verifiedAiRoutes.TryGetValue(service,out record)||record==null||(record.Length<3||record.Length>5))return null;
            return new AiRoute("Последний рабочий маршрут",record[0],record[1],record[2]=="public") {
                ProfileDns=record.Length>=4&&record[3]!=null?(bool?)(record[3]=="profile-dns"):null
            };
        }
        internal void RememberVerifiedAiRoute(string service,AiRoute route) {
            var updated=new Dictionary<string,string[]>(_verifiedAiRoutes);
            string access=route.PublicProxy?"public":"";
            updated[service]=route.ProfileDns.HasValue
                ?new[]{route.Proxy,route.Dns,access,route.ProfileDns.Value?"profile-dns":""}
                :new[]{route.Proxy,route.Dns,access};
            _verifiedAiRoutes=updated;
        }
        const string NetworkRoutePrefix = "network:";
        static string NetworkRouteKey(string network,string service,bool systemProxy) {
            return NetworkRoutePrefix+network+":"+(systemProxy?"windows:":"app:")+service;
        }

        internal AiRoute VerifiedNetworkRoute(string network,string service,bool systemProxy) {
            if(network==null)return null;
            var route=VerifiedAiRoute(NetworkRouteKey(network,service,systemProxy));
            return route==null?null:new AiRoute("Последний рабочий маршрут этой сети",route.Proxy,route.Dns,route.PublicProxy) {
                ProfileDns=route.ProfileDns
            };
        }

        internal void RememberNetworkRoute(string network,string service,bool systemProxy,AiRoute route) {
            if(network==null)return;
            ChangeConnection(cfg=>{
                string key=NetworkRouteKey(network,service,systemProxy);
                var updated=new Dictionary<string,string[]>(cfg._verifiedAiRoutes);
                updated[key]=new[]{route.Proxy,route.Dns,route.PublicProxy?"public":"",
                    (route.ProfileDns??cfg.UsesProfileDns(route.Proxy,route.Dns))?"profile-dns":"",
                    DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                long ticks;
                var stale=updated.Where(entry=>entry.Key!=key&&entry.Key.StartsWith(NetworkRoutePrefix,StringComparison.Ordinal))
                    .OrderByDescending(entry=>entry.Value!=null&&entry.Value.Length==5&&
                        long.TryParse(entry.Value[4],out ticks)?ticks:0).Skip(31).Select(entry=>entry.Key).ToArray();
                foreach(string old in stale)updated.Remove(old);
                cfg._verifiedAiRoutes=updated;
            });
        }

        internal bool HasAntigravityLaunchRoute {
            get { return _verifiedAiRoutes.ContainsKey(AntigravityLaunchRouteKey); }
        }
        internal AiRoute AntigravityLaunchRoute() {
            var route=VerifiedAiRoute(AntigravityLaunchRouteKey);
            return route!=null&&ManagedAccess.IsProfile(route.Proxy)&&!ManagedAccess.HasActiveDevice()?null:route;
        }
        internal void SaveAntigravityLaunchRoute(AiRoute route) {
            ChangeConnection(cfg=>{
                var saved=new AiRoute(route.Name,route.Proxy,route.Dns,route.PublicProxy) {
                    ProfileDns=route.ProfileDns??cfg.UsesProfileDns(route.Proxy,route.Dns)
                };
                cfg.RememberVerifiedAiRoute(AntigravityLaunchRouteKey,saved);
                cfg.RememberVerifiedAiRoute("Antigravity",saved);
            });
        }
        internal void ClearAntigravityLaunchRoute() {
            if(!HasAntigravityLaunchRoute)return;
            ChangeConnection(cfg=>{
                var updated=new Dictionary<string,string[]>(cfg._verifiedAiRoutes);
                updated.Remove(AntigravityLaunchRouteKey);
                updated.Remove("Antigravity");
                cfg._verifiedAiRoutes=updated;
            });
        }
        internal void SaveAutomaticHttpsReserve(string proxy,bool enableFailover=false) {
            if(!string.IsNullOrEmpty(proxy)){
                Uri address;
                if(!UpstreamProxyDiagnostics.TryParse(proxy,out address)||address.Scheme!=Uri.UriSchemeHttps)
                    throw new ArgumentException("Укажите резервный прокси в формате https://имя:порт.");
            }
            ChangeConnection(cfg=>{
                cfg.AutomaticHttpsReserve=proxy;
                cfg.AutomaticHttpsFailover=enableFailover&&!string.IsNullOrEmpty(proxy);
            });
        }
        public bool PublicProxySelected { get; set; }
        public string SavedCustomProxy {
            get { return PublicProxySelected || ManagedAccess.IsProfile(LastProxy) || ActiveAutomaticHttpsReserve || string.IsNullOrWhiteSpace(LastProxy) ? CustomProxy ?? "" : LastProxy; }
        }
        internal void SelectCustomRoute(string proxy) { SelectExplicitProxy(proxy,false); }
        internal void SelectPublicRoute(string proxy) { SelectExplicitProxy(proxy,true); }

        void SelectExplicitProxy(string proxy,bool publicProxy) {
            ChangeConnection(cfg => {
                cfg.CustomProxy = publicProxy ? cfg.SavedCustomProxy : proxy;
                cfg.LastProxy = proxy;
                cfg.ActiveAutomaticHttpsReserve = false;
                cfg.ActiveExternalDns = false;
                cfg.SelectedExternalClient = null;
                cfg.PublicProxySelected = publicProxy;
                cfg.UseProxy = true;
                cfg.UseDagamiDns = false;
                cfg.SetProxySelectionDraft(publicProxy?"public":"custom",cfg.CustomProxy,cfg.SavedProxyRequireGemini);
            });
        }
        public string SavedProxyMode { get; private set; }
        public string SavedProxyAddress { get; private set; }
        public bool SavedProxyRequireGemini { get; private set; }
        public string SelectedProxyMode {
            get { return SavedProxyMode ?? (ManagedAccess.IsPaidProfile(LastProxy)?"paid":ManagedAccess.IsProfile(LastProxy) ? "key" : PublicProxySelected ? "public" : "custom"); }
        }
        public string SelectedProxyAddress {
            get { return SavedProxyMode == null ? SavedCustomProxy : SavedProxyAddress ?? ""; }
        }
        internal void SaveProxySelection(string mode, string address, bool requireGemini) {
            ChangeConnection(cfg => cfg.SetProxySelectionDraft(mode,address,requireGemini));
        }
        internal void SetProxySelectionDraft(string mode,string address,bool requireGemini) {
            if (mode != "key" && mode != "paid" && mode != "public" && mode != "custom") throw new ArgumentException("Неизвестный источник прокси.");
            if(mode!="custom"||address!=SavedProxyAddress)SelectedExternalClient=null;
            SavedProxyMode=mode;SavedProxyAddress=address;SavedProxyRequireGemini=requireGemini;
        }
        public bool UseProxy { get; set; }
        internal string SettingsPath { get { return configFile; } }
        public string LastLoadError { get; private set; }
        public string EffectiveProxy { get {
            if (!string.IsNullOrEmpty(LastLoadError)) throw new IOException(LastLoadError);
            if (!UseProxy) return "direct";
            if (ApplicationRuntime.IsDirectProxyValue(LastProxy)) return "direct";
            if (ManagedAccess.IsProfile(LastProxy)) return LastProxy;
            Uri parsed;
            if (!UpstreamProxyDiagnostics.TryParse(LastProxy, out parsed))
                throw new IOException("Прокси включён, но настройки отсутствуют или недоступны. Сохраните подключение.");
            return LastProxy;
        } }

        public bool SetSystemEnv { get; set; }

        public bool UseDagamiDns { get; set; }

        public string DnsHost { get; set; }

        public bool PrepareAntigravityClient { get; set; }

        public bool BlockAntigravityUpdates { get; set; }

        public bool DnsObfuscation { get; set; }

        public string DpiDesyncMode { get; set; }

        public List<ProxyProfileItem> Profiles { get; set; }

        public List<string> CheckedIds { get; set; }

        public List<AppTarget> CustomTargets { get; set; }

        public Dictionary<string, string> EnvironmentBackup { get; set; }

        string configDir;

        string configFile;

        string localConfigDir;

        string localConfigFile;

        public ConfigManager()

        {

            Profiles = new List<ProxyProfileItem>();

            CheckedIds = new List<string>();

            CustomTargets = new List<AppTarget>();

            EnvironmentBackup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            SetSystemEnv = true;

            UseProxy = true;
            UseDagamiDns = false;

            DnsHost = DnsProviders.MagicDnsHost;

            PrepareAntigravityClient = true;

            BlockAntigravityUpdates = false;

            // Opt in: splitting can interfere with working TLS routes.

            DnsObfuscation = false;

            DpiDesyncMode = "AutoSplit";

            LastProxy = "direct";

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            configDir = WindowsCli.StateDirectory ?? Path.Combine(appData, "devproxy");

            configFile = Path.Combine(configDir, "config.json");

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            localConfigDir = WindowsCli.StateDirectory ?? Path.Combine(localAppData, "devproxy");

            localConfigFile = Path.Combine(localConfigDir, "config.json");

        }

        public void Load()

        {

            LastLoadError = null;
            try

            {

                if (!Directory.Exists(configDir)) Directory.CreateDirectory(configDir);

                if (File.Exists(configFile))

                {

                    string content = File.ReadAllText(configFile, Encoding.UTF8);

                    ParseJsonConfig(content);

                }

                else if (!string.IsNullOrEmpty(localConfigFile) && File.Exists(localConfigFile))

                {

                    string content = File.ReadAllText(localConfigFile, Encoding.UTF8);

                    configFile = localConfigFile;
                    configDir = localConfigDir;
                    ParseJsonConfig(content);

                }

            }

            catch (Exception error) {
                LastLoadError = "Не удалось загрузить настройки подключения (" + error.GetType().Name + "). Запуск заблокирован до повторного сохранения настроек.";
                LastProxy = "";
                Logger.Log("[Config] " + LastLoadError);
                EnsureDefaultProfiles();
                return;
            }

            // Old settings without a source should start on the system route.
            if (string.IsNullOrWhiteSpace(LastProxy)) LastProxy = "direct";

            // Ensure baseline presets exist in profiles

            EnsureDefaultProfiles();

        }

        public string LastSaveError { get; private set; }
        public bool Save()

        {

            try

            {

                if (!Directory.Exists(configDir)) Directory.CreateDirectory(configDir);

                StringBuilder sb = new StringBuilder();

                sb.AppendLine("{");
                sb.AppendLine("  \"connection_policy_version\": 1,");

                sb.AppendFormat("  \"last_proxy_protected\": \"{0}\",\n", EscapeJson(ProtectString(LastProxy)));
                sb.AppendFormat("  \"public_proxy_selected\": {0},\n", PublicProxySelected ? "true" : "false");
                if (SavedProxyMode != null) {
                    sb.AppendFormat("  \"saved_proxy_mode\": \"{0}\",\n", EscapeJson(SavedProxyMode));
                    sb.AppendFormat("  \"saved_proxy_address_protected\": \"{0}\",\n", EscapeJson(ProtectString(SavedProxyAddress)));
                    sb.AppendFormat("  \"saved_proxy_require_gemini\": {0},\n", SavedProxyRequireGemini ? "true" : "false");
                }
                if (!string.IsNullOrEmpty(AutomaticHttpsReserve))
                    sb.AppendFormat("  \"automatic_https_reserve_protected\": \"{0}\",\n", EscapeJson(ProtectString(AutomaticHttpsReserve)));
                if (AutomaticHttpsFailover) sb.AppendLine("  \"automatic_https_failover\": true,");
                if (ActiveExternalDns) sb.AppendLine("  \"active_external_dns\": true,");
                if (SelectedExternalClient!=null)
                    sb.AppendFormat("  \"selected_external_client\": \"{0}\",\n", EscapeJson(SelectedExternalClient));
                if (_externalProfiles.Count>0)
                    sb.AppendFormat("  \"external_profiles_protected\": \"{0}\",\n", EscapeJson(ProtectString(new JavaScriptSerializer().Serialize(_externalProfiles))));
                if (ActiveAutomaticHttpsReserve) sb.AppendLine("  \"active_automatic_https_reserve\": true,");
                if (_verifiedAiRoutes.Count>0)
                    sb.AppendFormat("  \"verified_ai_routes_protected\": \"{0}\",\n", EscapeJson(ProtectString(new JavaScriptSerializer().Serialize(_verifiedAiRoutes))));
                string customProxy = SavedCustomProxy;
                if (!string.IsNullOrEmpty(customProxy) && customProxy != LastProxy)
                    sb.AppendFormat("  \"custom_proxy_protected\": \"{0}\",\n", EscapeJson(ProtectString(customProxy)));

                sb.AppendFormat("  \"set_system_env\": {0},\n", SetSystemEnv ? "true" : "false");

                sb.AppendFormat("  \"use_proxy\": {0},\n", UseProxy ? "true" : "false");
                sb.AppendFormat("  \"use_dagami_dns\": {0},\n", UseDagamiDns ? "true" : "false");

                sb.AppendFormat("  \"dns_host\": \"{0}\",\n", EscapeJson(DnsHost));

                sb.AppendFormat("  \"prepare_antigravity_client\": {0},\n", PrepareAntigravityClient ? "true" : "false");

                sb.AppendFormat("  \"block_antigravity_updates\": {0},\n", BlockAntigravityUpdates ? "true" : "false");

                sb.AppendFormat("  \"dns_obfuscation\": {0},\n", DnsObfuscation ? "true" : "false");

                sb.AppendFormat("  \"dpi_desync_mode\": \"{0}\",\n", EscapeJson(DpiDesyncMode ?? "AutoSplit"));

                // Checked IDs

                sb.Append("  \"checked_ids\": [");

                for (int i = 0; i < CheckedIds.Count; i++)

                {

                    sb.AppendFormat("\"{0}\"{1}", EscapeJson(CheckedIds[i]), (i < CheckedIds.Count - 1 ? ", " : ""));

                }

                sb.AppendLine("],");

                // Profiles

                sb.AppendLine("  \"profiles\": [");

                for (int i = 0; i < Profiles.Count; i++)

                {

                    sb.AppendFormat("    {{\"name\": \"{0}\", \"url_protected\": \"{1}\"}}{2}\n",

                        EscapeJson(Profiles[i].Name),

                        EscapeJson(ProtectString(Profiles[i].Url)),

                        (i < Profiles.Count - 1 ? "," : ""));

                }

                sb.AppendLine("  ],");

                sb.AppendLine("  \"environment_backup\": [");

                int envIndex = 0;

                foreach (var entry in EnvironmentBackup)

                {

                    sb.AppendFormat("    {{\"name\": \"{0}\", \"value_protected\": \"{1}\"}}{2}\n",

                        EscapeJson(entry.Key), EscapeJson(ProtectString(entry.Value)),

                        envIndex < EnvironmentBackup.Count - 1 ? "," : "");

                    envIndex++;

                }

                sb.AppendLine("  ],");

                // Custom Targets

                sb.AppendLine("  \"custom_targets\": [");

                for (int i = 0; i < CustomTargets.Count; i++)

                {

                    sb.AppendFormat("    {{\"id\": \"{0}\", \"name\": \"{1}\", \"exe\": \"{2}\"}}{3}\n",

                        EscapeJson(CustomTargets[i].Id),

                        EscapeJson(CustomTargets[i].DisplayName),

                        EscapeJson(CustomTargets[i].ExePath),

                        (i < CustomTargets.Count - 1 ? "," : ""));

                }

                sb.AppendLine("  ]");

                sb.AppendLine("}");

                SafeWriteConfig(configFile, sb.ToString());
                LastSaveError = null;
                LastLoadError = null;
                return true;
            }
            catch (Exception ex) {
                LastSaveError = "Не удалось сохранить параметры (" + ex.GetType().Name + "). Проверьте права доступа к профилю пользователя.";
                Logger.Log("[Config] " + LastSaveError);
                return false;
            }
        }
        private static void SafeWriteConfig(string path, string content)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir, ".devproxy-config-" + Guid.NewGuid().ToString("N") + ".tmp");
            try {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(content);
                    file.Write(bytes, 0, bytes.Length); file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            } finally {
                if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        public void ChangeConnection(Action<ConfigManager> update)
        {
            string proxy = LastProxy, customProxy = CustomProxy, dns = DnsHost, dpiMode = DpiDesyncMode;
            bool useProxy = UseProxy, useDns = UseDagamiDns, obfuscation = DnsObfuscation, block = BlockAntigravityUpdates;
            bool prepare = PrepareAntigravityClient, systemEnv = SetSystemEnv, publicProxy = PublicProxySelected;
            string savedMode = SavedProxyMode, savedAddress = SavedProxyAddress, reserve = AutomaticHttpsReserve;
            var verifiedAiRoutes = _verifiedAiRoutes;
            var externalProfiles = _externalProfiles;
            string externalClient = SelectedExternalClient;
            bool activeExternalDns = ActiveExternalDns, httpsFailover = AutomaticHttpsFailover;
            bool savedGemini = SavedProxyRequireGemini, activeReserve = ActiveAutomaticHttpsReserve;
            try {
                update(this);
                if (!Save()) throw new IOException(LastSaveError);
            } catch {
                PublicProxySelected = publicProxy;
                SavedProxyMode = savedMode; SavedProxyAddress = savedAddress; SavedProxyRequireGemini = savedGemini;
                AutomaticHttpsReserve = reserve; _verifiedAiRoutes = verifiedAiRoutes;
                _externalProfiles = externalProfiles; SelectedExternalClient = externalClient; AutomaticHttpsFailover = httpsFailover;
                LastProxy = proxy; ActiveAutomaticHttpsReserve = activeReserve; ActiveExternalDns = activeExternalDns; CustomProxy = customProxy; DnsHost = dns; DpiDesyncMode = dpiMode;
                UseProxy = useProxy; UseDagamiDns = useDns; DnsObfuscation = obfuscation; BlockAntigravityUpdates = block;
                PrepareAntigravityClient = prepare; SetSystemEnv = systemEnv;
                throw;
            }
        }
        void ParseJsonConfig(string json)

        {

            var selection = string.IsNullOrWhiteSpace(json) || json.Length > 1024*1024 ? null :
                new JavaScriptSerializer { MaxJsonLength=1024*1024 }.DeserializeObject(json) as Dictionary<string,object>;
            if (selection == null) throw new InvalidDataException("Некорректный файл настроек.");
            object selectedMode, selectedAddress, selectedGemini, reserve, verifiedRoutes, activeReserve;
            object external, externalRecords, activeExternal, useFailover;
            _externalProfiles = selection.TryGetValue("external_profiles_protected",out externalRecords)
                ? new JavaScriptSerializer().Deserialize<Dictionary<string,string[]>>(UnprotectString(externalRecords as string ?? "") ?? "{}")
                  ?? new Dictionary<string,string[]>()
                : new Dictionary<string,string[]>();
            string externalId=selection.TryGetValue("selected_external_client",out external)?external as string:null;
            SelectedExternalClient=SavedExternalProfile(externalId)==null?null:externalId;
            AutomaticHttpsFailover=selection.TryGetValue("automatic_https_failover",out useFailover)&&object.Equals(useFailover,true);
            AutomaticHttpsReserve = selection.TryGetValue("automatic_https_reserve_protected",out reserve) ? UnprotectString(reserve as string ?? "") : null;
            _verifiedAiRoutes = selection.TryGetValue("verified_ai_routes_protected",out verifiedRoutes)
                ? new JavaScriptSerializer().Deserialize<Dictionary<string,string[]>>(UnprotectString(verifiedRoutes as string ?? "") ?? "{}")
                  ?? new Dictionary<string,string[]>()
                : new Dictionary<string,string[]>();
            string mode = selection.TryGetValue("saved_proxy_mode",out selectedMode) ? selectedMode as string : null;
            SavedProxyMode = mode == "key" || mode == "paid" || mode == "public" || mode == "custom" ? mode : null;
            SavedProxyAddress = selection.TryGetValue("saved_proxy_address_protected",out selectedAddress) ? UnprotectString(selectedAddress as string ?? "") : null;
            SavedProxyRequireGemini = selection.TryGetValue("saved_proxy_require_gemini",out selectedGemini) && object.Equals(selectedGemini,true);
            // Protected values are preferred; legacy plaintext is read only for migration.

            Match mProtectedProxy = Regex.Match(json, @"\""last_proxy_protected\""\s*:\s*\""([^\""]*)\""");

            if (mProtectedProxy.Success)

                LastProxy = UnprotectString(UnescapeJson(mProtectedProxy.Groups[1].Value));

            else

            {

                Match mProxy = Regex.Match(json, @"\""last_proxy\""\s*:\s*\""([^\""]*)\""");

                if (mProxy.Success) LastProxy = UnescapeJson(mProxy.Groups[1].Value);

            }

            ActiveAutomaticHttpsReserve = selection.TryGetValue("active_automatic_https_reserve",out activeReserve) && object.Equals(activeReserve,true);
            ActiveExternalDns = selection.TryGetValue("active_external_dns",out activeExternal)&&object.Equals(activeExternal,true);
            Match customProxy = Regex.Match(json, @"\""custom_proxy_protected\""\s*:\s*\""([^\""]*)\""");
            if (customProxy.Success) CustomProxy = UnprotectString(UnescapeJson(customProxy.Groups[1].Value));
            // set_system_env

            Match mEnv = Regex.Match(json, @"\""set_system_env\""\s*:\s*(true|false)");

            if (mEnv.Success) SetSystemEnv = mEnv.Groups[1].Value.ToLower() == "true";

            // use_dagami_dns

            PublicProxySelected = Regex.IsMatch(json, @"""public_proxy_selected""\s*:\s*true\b");
            Match mUseProxy = Regex.Match(json, @"\""use_proxy\""\s*:\s*(true|false)");
            if (mUseProxy.Success) UseProxy = mUseProxy.Groups[1].Value.ToLower() == "true";
            Match mDns = Regex.Match(json, @"\""use_dagami_dns\""\s*:\s*(true|false)");

            if (mDns.Success) UseDagamiDns = mDns.Groups[1].Value.ToLower() == "true";

            Match mDnsHost = Regex.Match(json, @"\""dns_host\""\s*:\s*\""([^\""]+)\""");

            if (mDnsHost.Success) DnsHost = UnescapeJson(mDnsHost.Groups[1].Value);

            Match mPrepare = Regex.Match(json, @"\""prepare_antigravity_client\""\s*:\s*(true|false)");

            if (mPrepare.Success) PrepareAntigravityClient = mPrepare.Groups[1].Value == "true";

            Match mBlockUpdates = Regex.Match(json, @"\""block_antigravity_updates\""\s*:\s*(true|false)");

            if (mBlockUpdates.Success) BlockAntigravityUpdates = mBlockUpdates.Groups[1].Value == "true";

            Match mDnsObf = Regex.Match(json, @"\""dns_obfuscation\""\s*:\s*(true|false)");

            if (mDnsObf.Success) DnsObfuscation = mDnsObf.Groups[1].Value == "true";

            Match mDpiMode = Regex.Match(json, @"\""dpi_desync_mode\""\s*:\s*\""([^\""]+)\""");

            if (mDpiMode.Success) DpiDesyncMode = UnescapeJson(mDpiMode.Groups[1].Value);
            if (!Regex.IsMatch(json, @"""connection_policy_version""\s*:\s*1(?:\s*[,}])")) {
                if (DnsObfuscation || BlockAntigravityUpdates)
                    Logger.Log("[Config] Старый формат: дробление TLS и блокировка обновлений отключены. Их можно включить явно в дополнительных параметрах и сохранить.");
                DnsObfuscation = false;
                BlockAntigravityUpdates = false;
            }

            // checked_ids

            Match mChecked = Regex.Match(json, @"\""checked_ids\""\s*:\s*\[([^\]]*)\]");

            if (mChecked.Success)

            {

                CheckedIds.Clear();

                foreach (Match idMatch in Regex.Matches(mChecked.Groups[1].Value, @"\""([^\""]+)\"""))

                {

                    CheckedIds.Add(idMatch.Groups[1].Value);

                }

            }

            // profiles

            Match mProf = Regex.Match(json, @"\""profiles\""\s*:\s*\[(.*?)\]\s*,\s*\""custom", RegexOptions.Singleline);

            if (mProf.Success)

            {

                Profiles.Clear();

                foreach (Match pMatch in Regex.Matches(mProf.Groups[1].Value, @"\{\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""url_protected\""\s*:\s*\""([^\""]+)\""\s*\}"))

                {

                    Profiles.Add(new ProxyProfileItem {

                        Name = UnescapeJson(pMatch.Groups[1].Value),

                        Url = UnprotectString(UnescapeJson(pMatch.Groups[2].Value))

                    });

                }

                foreach (Match pMatch in Regex.Matches(mProf.Groups[1].Value, @"\{\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""url\""\s*:\s*\""([^\""]+)\""\s*\}"))

                {

                    Profiles.Add(new ProxyProfileItem {

                        Name = UnescapeJson(pMatch.Groups[1].Value),

                        Url = UnescapeJson(pMatch.Groups[2].Value)

                    });

                }

            }

            // custom_targets

            Match mCust = Regex.Match(json, @"\""custom_targets\""\s*:\s*\[(.*?)\]", RegexOptions.Singleline);

            if (mCust.Success)

            {

                CustomTargets.Clear();

                foreach (Match cMatch in Regex.Matches(mCust.Groups[1].Value, @"\{\s*\""id\""\s*:\s*\""([^\""]+)\""\s*,\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""exe\""\s*:\s*\""([^\""]*)\""\s*\}"))

                {

                    CustomTargets.Add(new AppTarget {

                        Id = UnescapeJson(cMatch.Groups[1].Value),

                        DisplayName = UnescapeJson(cMatch.Groups[2].Value),

                        ExePath = UnescapeJson(cMatch.Groups[3].Value),

                        IsCustom = true

                    });

                }

            }

            Match mEnvBackup = Regex.Match(json, @"\""environment_backup\""\s*:\s*\[(.*?)\]", RegexOptions.Singleline);

            if (mEnvBackup.Success)

            {

                EnvironmentBackup.Clear();

                foreach (Match entry in Regex.Matches(mEnvBackup.Groups[1].Value, @"\{\s*\""name\""\s*:\s*\""([^\""]+)\""\s*,\s*\""value_protected\""\s*:\s*\""([^\""]*)\""\s*\}"))

                    EnvironmentBackup[UnescapeJson(entry.Groups[1].Value)] = UnprotectString(UnescapeJson(entry.Groups[2].Value));

            }

        }

        public void CaptureEnvironmentBackup(IEnumerable<string> names) {
            bool created = EnvironmentBackup.Count == 0;
            if (created) foreach (string name in names)
                EnvironmentBackup[name] = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? "__DEVPROXY_NULL__";
            if (!Save()) {
                if (created) EnvironmentBackup.Clear();
                throw new IOException("Не удалось сохранить копию переменных Windows. Настройки не менялись. " + LastSaveError);
            }
        }

        public void RestoreEnvironmentBackup() {
            var before = new Dictionary<string,string>(EnvironmentBackup, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in before) {
                string value = entry.Value == "__DEVPROXY_NULL__" ? null : entry.Value;
                Environment.SetEnvironmentVariable(entry.Key, value, EnvironmentVariableTarget.User);
                Environment.SetEnvironmentVariable(entry.Key, value, EnvironmentVariableTarget.Process);
            }
            EnvironmentBackup.Clear();
            if (!Save()) {
                EnvironmentBackup = before;
                throw new IOException("Переменные возвращены, но журнал отката не закрыт. Копия сохранена. " + LastSaveError);
            }
        }

        public void AddProfileIfMissing(string name, string url)

        {

            foreach (var p in Profiles)

            {

                if (p.Url.Equals(url, StringComparison.OrdinalIgnoreCase)) return;

            }

            Profiles.Add(new ProxyProfileItem { Name = name, Url = url });

        }

        void EnsureDefaultProfiles()

        {

            AddProfileIfMissing("v2rayN / Xray HTTP (:10809)", "http://127.0.0.1:10809");

            AddProfileIfMissing("Clash / Sing-box (:7890)", "http://127.0.0.1:7890");

            AddProfileIfMissing("NekoBox / Nekoray HTTP (:2080)", "http://127.0.0.1:2080");

        }

        static string EscapeJson(string str)

        {

            if (str == null) return "";

            return str.Replace("\\", "\\\\").Replace("\"", "\\\"");

        }

        static string UnescapeJson(string str)

        {

            if (str == null) return "";

            return str.Replace("\\\"", "\"").Replace("\\\\", "\\");

        }

        static string ProtectString(string value)

        {

            if (string.IsNullOrEmpty(value)) return "";

            byte[] plain = Encoding.UTF8.GetBytes(value);

            byte[] protectedBytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

            return Convert.ToBase64String(protectedBytes);

        }

        static string UnprotectString(string value)

        {

            if (string.IsNullOrEmpty(value)) return "";

            byte[] protectedBytes = Convert.FromBase64String(value);

            byte[] plain = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);

            return Encoding.UTF8.GetString(plain);

        }

    }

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

            catch { }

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

                Process p = Process.Start(psi);

                if (p != null) p.WaitForExit(3000);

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

    public static class DnsManager

    {

        public const string PrimaryDns = "185.149.145.6";

        public const string SecondaryDns = "1.1.1.1";

        public const string DnsHost = "dns.dagami.ru";

        public static bool IsAdministrator()

        {

            try

            {

                using (var identity = WindowsIdentity.GetCurrent())

                {

                    var principal = new WindowsPrincipal(identity);

                    return principal.IsInRole(WindowsBuiltInRole.Administrator);

                }

            }

            catch { return false; }

        }

        static bool RunElevatedScript(string psCommands, string successDesc, out string msg)

        {

            string tempFile = Path.Combine(Path.GetTempPath(), "devproxy_dns_" + Guid.NewGuid().ToString("N") + ".ps1");

            string resultFile = Path.Combine(Path.GetTempPath(), "devproxy_dns_" + Guid.NewGuid().ToString("N") + ".txt");

            try

            {

                string fullScript =

                    "$adapterNames = ''\r\n" +

                    "try {\r\n" +

                    psCommands + "\r\n" +

                    "[System.IO.File]::WriteAllText('" + resultFile.Replace("\\", "\\\\") + "', ('OK:' + $adapterNames), [System.Text.Encoding]::UTF8)\r\n" +

                    "exit 0\r\n" +

                    "} catch {\r\n" +

                    "[System.IO.File]::WriteAllText('" + resultFile.Replace("\\", "\\\\") + "', ('ERR:' + $_.Exception.Message), [System.Text.Encoding]::UTF8)\r\n" +

                    "exit 1\r\n" +

                    "}";

                File.WriteAllText(tempFile, fullScript, Encoding.UTF8);

                ProcessStartInfo psi = new ProcessStartInfo();

                psi.FileName = "powershell.exe";

                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + tempFile + "\"";

                if (IsAdministrator())

                {

                    psi.UseShellExecute = false;

                    psi.CreateNoWindow = true;

                }

                else

                {

                    psi.Verb = "runas";

                    psi.UseShellExecute = true;

                    psi.WindowStyle = ProcessWindowStyle.Hidden;

                }

                using (var p = Process.Start(psi))

                {

                    if (p != null)

                    {

                        p.WaitForExit(15000);

                    }

                }

                if (File.Exists(resultFile))

                {

                    string output = File.ReadAllText(resultFile, Encoding.UTF8).Trim();

                    if (output.StartsWith("OK:"))

                    {

                        string adapters = output.Substring(3).Trim();

                        msg = successDesc + (!string.IsNullOrEmpty(adapters) ? " для: " + adapters : "");

                        return true;

                    }

                    if (output.StartsWith("ERR:"))

                    {

                        msg = "Ошибка настройки DNS: " + output.Substring(4);

                        return false;

                    }

                }

                msg = successDesc;

                return true;

            }

            catch (System.ComponentModel.Win32Exception wEx)

            {

                if (wEx.NativeErrorCode == 1223) // ERROR_CANCELLED (user clicked "No" on UAC)

                {

                    msg = "Настройка DNS отменена пользователем (отклонен запрос прав администратора).";

                    return false;

                }

                msg = "Ошибка вызова UAC: " + wEx.Message;

                return false;

            }

            catch (Exception ex)

            {

                msg = "Ошибка при установке DNS: " + ex.Message;

                return false;

            }

            finally

            {

                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }

                try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }

            }

        }

        public static bool ApplyDagamiDns(out string msg)

        {

            string commands = string.Format(

                "$adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {{ $_.Status -eq 'Up' -and $_.InterfaceDescription -notlike '*Virtual*' -and $_.InterfaceDescription -notlike '*VMware*' }};\r\n" +

                "if (-not $adapters) {{ $adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {{ $_.Status -eq 'Up' }} }};\r\n" +

                "foreach ($a in $adapters) {{\r\n" +

                "    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue;\r\n" +

                "    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ServerAddresses ('{0}', '{1}') -ErrorAction SilentlyContinue\r\n" +

                "}};\r\n" +

                "Clear-DnsClientCache -ErrorAction SilentlyContinue;\r\n" +

                "$adapterNames = ($adapters | Select-Object -ExpandProperty Name) -join ', '",

                PrimaryDns, SecondaryDns

            );

            return RunElevatedScript(commands, "DNS dagami (" + PrimaryDns + ") установлен", out msg);

        }

        public static bool RestoreDns(out string msg)

        {

            string commands =

                "$adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' };\r\n" +

                "foreach ($a in $adapters) {\r\n" +

                "    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ResetServerAddresses -ErrorAction SilentlyContinue\r\n" +

                "};\r\n" +

                "Clear-DnsClientCache -ErrorAction SilentlyContinue;\r\n" +

                "$adapterNames = ($adapters | Select-Object -ExpandProperty Name) -join ', '";

            return RunElevatedScript(commands, "DNS успешно сброшен на DHCP (автоматический)", out msg);

        }

        public static bool TestDnsServer(out string msg)

        {

            try

            {

                var t0 = DateTime.Now;

                using (var client = new UdpClient())

                {

                    client.Client.ReceiveTimeout = 2500;

                    client.Client.SendTimeout = 2500;

                    client.Connect(PrimaryDns, 53);

                    // Standard DNS query packet for google.com

                    byte[] query = new byte[] {

                        0xAA, 0xBB, // ID

                        0x01, 0x00, // Recursion desired

                        0x00, 0x01, // QDCOUNT: 1

                        0x00, 0x00, // ANCOUNT: 0

                        0x00, 0x00, // NSCOUNT: 0

                        0x00, 0x00, // ARCOUNT: 0

                        // 6 google 3 com 0

                        0x06, 0x67, 0x6F, 0x6F, 0x67, 0x6C, 0x65,

                        0x03, 0x63, 0x6F, 0x6D,

                        0x00,

                        0x00, 0x01, // Type A

                        0x00, 0x01  // Class IN

                    };

                    client.Send(query, query.Length);

                    IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);

                    byte[] resp = client.Receive(ref ep);

                    double ms = (DateTime.Now - t0).TotalMilliseconds;

                    if (resp != null && resp.Length > 12)

                    {

                        msg = string.Format("DNS dagami ({0}:53) доступен! Задержка: {1:F0} мс.", PrimaryDns, ms);

                        return true;

                    }

                }

                msg = "DNS dagami (" + PrimaryDns + ") не ответил вовремя.";

                return false;

            }

            catch (Exception ex)

            {

                msg = "Ошибка проверки DNS: " + ex.Message;

                return false;

            }

        }

    }

#if !DAGAMI_CLI
    public partial class MainForm : Form

    {

        private int _bridgePort = 0;

        private NotifyIcon _trayIcon;

        private ContextMenu _trayMenu;

        private LocalProxyBridge _rescueBridge;
        private AiRoute _rescueAiRoute;

        private Process _activeSessionProc;

        private JobObjectManager _activeJobMgr;

        private List<AppTarget> _cachedTargets = new List<AppTarget>();

        private readonly List<string> _logQueue = new List<string>();

        private readonly object _logLock = new object();

        private readonly bool _preview;

        private readonly bool _shortcutSession;

        private readonly string _shortcutTargetId;

        private bool _exitRequested;

        private readonly bool _startInTray;

        public MainForm(string shortcutTargetId = null, bool shortcutSession = false, bool preview = false, bool startInTray = false)

        {

            _preview = preview;

            _startInTray = startInTray;

            _shortcutTargetId = shortcutTargetId;

            _shortcutSession = shortcutSession;

            this.ShowInTaskbar = false;

            this.Opacity = 0;

            if (!preview) {
                InitLogging();
                _activationKeySaved = ManagedAccess.ReadDeferredKey() != null;
            }

            BuildFluentUi();

            if(_startInTray) { Opacity=0; ShowInTaskbar=false; }

            if (!preview) InitTray();

        }

        protected override void OnLoad(EventArgs e)

        {

            base.OnLoad(e);

            if (!_preview && _startInTray) BeginInvoke(new Action(InitializeBackgroundWork));

            if (_shortcutSession)

            {

                this.Opacity = 0;

                this.ShowInTaskbar = false;

                this.Hide();

                BeginInvoke(new Action(StartShortcutSession));

            }

        }

        protected override void OnShown(EventArgs e) {

            base.OnShown(e);

            if (_startInTray) Hide();
            else if (_preview) BeginInvoke(new Action(RefreshNativeTargets));
            else if (!_shortcutSession) BeginInvoke(new Action(InitializeBackgroundWork));

        }

        protected override void OnFormClosing(FormClosingEventArgs e)

        {

            if (e.CloseReason == CloseReason.UserClosing && !_exitRequested) {

                e.Cancel = true;

                Hide();

                Logger.Log("[Session] Window hidden; proxy remains active in the tray.");

            }

            base.OnFormClosing(e);

        }

        protected override void OnFormClosed(FormClosedEventArgs e)

        {

            DisableWindowsProxyOnBridgeStop();
            try {ProxyEngine.ClearSystemEnvironment();}catch(Exception failure){Logger.Log("[Exit recovery] "+failure.GetType().Name);}
            DisposeNativeSessions();

            if (_rescueBridge != null) _rescueBridge.Dispose();

            if (_trayIcon != null) _trayIcon.Dispose();

            if (_sessionRefreshTimer != null) _sessionRefreshTimer.Dispose();

            Logger.OnLog = null;

            if(_updateTimer!=null)_updateTimer.Dispose();

            base.OnFormClosed(e);

        }

        private void InitLogging()

        {

            Logger.OnLog = (timestamp, message) => {

                lock (_logLock)

                {

                    _logQueue.Add(timestamp.ToString("HH:mm:ss") + " " + message);

                    if (_logQueue.Count > 1000) _logQueue.RemoveAt(0);
                    if (!_showNativeLog || _logUpdateQueued || !IsHandleCreated || IsDisposed) return;
                    _logUpdateQueued = true;
                }
                try { BeginInvoke(new Action(FlushNativeLog)); }
                catch (InvalidOperationException) { lock (_logLock) _logUpdateQueued = false; }
            };

        }

        private void InitTray()

        {

            _trayMenu = new ContextMenu();

            _trayMenu.MenuItems.Add(new MenuItem("Открыть Dagami Agent Proxy", (s, e) => ShowNativeWindow()));

            _trayMenu.MenuItems.Add("-");

            _trayMenu.MenuItems.Add(new MenuItem("Восстановить обычный интернет", (s,e)=>OpenRecovery(false)));
            _trayMenu.MenuItems.Add(new MenuItem("Удалить Dagami", (s,e)=>OpenRecovery(true)));
            _trayMenu.MenuItems.Add(new MenuItem("Тест прокси-соединения", (s, e) => DoTestProxy()));

            _trayMenu.MenuItems.Add(new MenuItem("Пересканировать IDE", (s, e) => RefreshNativeTargets()));

            _trayMenu.MenuItems.Add("-");

            _trayMenu.MenuItems.Add(new MenuItem("Выход", (s, e) => ExitApplication()));

            _trayIcon = new NotifyIcon();

            _trayIcon.Text = Brand.Name;

            try { _trayIcon.Icon = CreateAppIcon(); } catch { _trayIcon.Icon = SystemIcons.Application; }

            _trayIcon.ContextMenu = _trayMenu;

            _trayIcon.Visible = true;

            _trayIcon.DoubleClick += (s, e) => ShowNativeWindow();

        }

        private Icon CreateAppIcon() { return Brand.LoadIcon(); }

        private bool _backgroundWorkStarted;

        private void InitializeBackgroundWork()
        {
            if (_backgroundWorkStarted || IsDisposed) return;
            _backgroundWorkStarted = true;
            DnsProviders.Initialize();
            RefreshNativeTargets();
            StartUpdateChecks();
            if (_bridgePort == 0) StartRescueBridge();
            UpdateNativeStatus();
        }

        private void StartRescueBridge(int preferredPort = 53200, AiRoute candidate = null)

        {

            try

            {

                var settings = ConfigManager.Instance;
                string proxyUrl = candidate == null ? settings.EffectiveProxy : candidate.Proxy ?? "direct";
                string dnsHost = candidate == null ? (settings.UseDagamiDns ? settings.DnsHost : null) : candidate.Dns;
                if (ManagedAccess.IsProfile(proxyUrl) && !ManagedAccess.HasActiveDevice()) return;
                if (ApplicationRuntime.IsDirectProxyValue(proxyUrl)) proxyUrl = "direct";

                if (UpstreamProxyDiagnostics.IsDnsEndpointMistakenForProxy(proxyUrl))

                {

                    Logger.Log("[!] В поле прокси указан DNS-сервер. Укажите адрес HTTP-, HTTPS- или SOCKS-прокси или выберите прямой режим.");

                    return;

                }

                if (proxyUrl == null)

                    return;

                if (!string.IsNullOrEmpty(proxyUrl))

                {

                    if (!proxyUrl.Equals("direct", StringComparison.OrdinalIgnoreCase))

                    {

                        Uri parsedProxy;

                        if (!ManagedAccess.IsProfile(proxyUrl) && !TryParseSupportedProxy(proxyUrl, out parsedProxy))

                        {

                            Logger.Log("[-] Укажите корректный адрес HTTP-, HTTPS- или SOCKS-прокси.");

                            return;

                        }

                    }

                    if (dnsHost != null && !ManagedAccess.IsProfile(proxyUrl)) DnsProviders.Initialize();
                    _rescueBridge = new LocalProxyBridge();

                    if (_rescueBridge.StartProfile(preferredPort,proxyUrl,dnsHost,(candidate==null?null:candidate.ProfileDns)??settings.UsesProfileDns(proxyUrl,dnsHost)))

                    {

                        _bridgePort = _rescueBridge.BoundPort;
                        bool isPublic = candidate == null ? settings.UseProxy && settings.PublicProxySelected : candidate.PublicProxy;
                        _rescueAiRoute = new AiRoute("Текущий маршрут", proxyUrl, dnsHost, isPublic);
                        if(candidate==null)_rescueBridge.ConfigureHttpsReserve(SessionHttpsReserve(settings,proxyUrl,isPublic));

                        Logger.Log("[+] Спасательный мост запущен на 127.0.0.1:" + _bridgePort);

                        var dpiMode = DpiDesyncStream.ParseMode(ConfigManager.Instance.DpiDesyncMode);

                        if (dnsHost != null && !ManagedAccess.IsProfile(proxyUrl) && ConfigManager.Instance.DnsObfuscation && dpiMode == DpiDesyncMode.ExternalEngine) {

                            string dpiError;

                            if (!DpiEngineManager.StartExternal(out dpiError)) Logger.Log("[DPI] " + dpiError);

                            else Logger.Log("[DPI] Запущен внешний движок обхода DPI.");

                        }

                    }

                }

            }

            catch (Exception ex)

            {

                Logger.Log("[-] Ошибка запуска моста: " + ex.Message);

            }

        }

        private void StartShortcutSession()

        {

            string error = HandleShortcutRequest(new NativeLaunchRequest { TargetId = _shortcutTargetId, ShortcutKey = InitialShortcutKey });

            if (!string.IsNullOrEmpty(error)) {

                MessageBox.Show(error, Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);

                ExitApplication();

            }

        }

        private void KillConflictingProcesses(AppTarget target, string executable)
        {
            NativeLogin.StopExactExecutables(ApplicationSupport.RelatedExecutables(target));
        }

        private bool LaunchTarget(AppTarget target, out string error) { return LaunchTarget(target, "", null, out error); }

        private bool LaunchTarget(AppTarget target, string originalArguments, string originalDirectory, out string error)

        {

            error = null;

            if (target == null || string.IsNullOrEmpty(target.ExePath) || !File.Exists(target.ExePath))

            {

                error = "Исполняемый файл приложения не найден.";

                return false;

            }

            NativeSession session;

            _nativeSessions.TryGetValue(target.Id, out session);

            bool reuse = session != null && session.RunningProcess != null;

            if (reuse && string.IsNullOrWhiteSpace(originalArguments)) {

                _activeSessionProc = session.RunningProcess; _activeJobMgr = session.Job;

                FocusSession(_activeSessionProc); Logger.Log("[Shortcut] Уже работающая сессия: " + target.DisplayName); return true;

            }

            LocalProxyBridge pendingBridge=null;
            try

            {

                bool antigravity = AntigravityIntegration.UsesLaunchRoute(target.ExePath);
                var config = ConfigManager.Instance;
                if(!string.IsNullOrEmpty(config.LastLoadError)){error=config.LastLoadError;return false;}
                var launchRoute = !reuse && antigravity ? config.AntigravityLaunchRoute() : null;
                var scopedRoute = reuse && antigravity && session.PrivateBridge!=null ? session.ModelRoute : launchRoute;
                if(launchRoute==null&&(!reuse||session.PrivateBridge==null)) {
                    string sharedUpstream=config.EffectiveProxy;
                    if(_bridgePort<=0)RestartRescueBridge();
                    if(_bridgePort<=0) {
                        error=ManagedAccess.IsProfile(sharedUpstream)&&!ManagedAccess.HasActiveDevice()
                            ?"Откройте Dagami и привяжите устройство через Telegram в разделе «Подключение»."
                            :"Не удалось запустить прокси. Проверьте подключение в Dagami.";
                        return false;
                    }
                }
                bool gemini = AppProxyPolicy.IsGemini(target);

                string executable = AppProxyPolicy.Executable(target);

                try {
                    if(!reuse && (IsElectronTarget(target)||gemini||ApplicationSupport.Kind(target)=="jetbrains"||ApplicationSupport.Kind(target)=="opencode-desktop"))
                        foreach(string path in ApplicationSupport.RelatedExecutables(target))NativeLogin.RequireStopped(path);
                } catch (InvalidOperationException ex) {
                    bool canPrompt = Application.OpenForms.Count > 0 && Environment.UserInteractive;
                    if (canPrompt) {
                        var res = MessageBox.Show(ex.Message + "\n\nЗавершить работающие процессы и продолжить запуск через Dagami?",
                            "Приложение уже запущено", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                        if (res == DialogResult.Yes) {
                            try {
                                KillConflictingProcesses(target, executable);

                            } catch (Exception killEx) {
                                error = "Не удалось завершить процессы: " + killEx.Message;
                                return false;
                            }
                        } else {
                            error = ex.Message;
                            return false;
                        }
                    } else {
                        error = ex.Message;
                        return false;
                    }
                }

                string modelPreparation = ConfigManager.Instance.PrepareAntigravityClient
                    ? "результат подготовки неизвестен" : "автоподготовка выключена";
                if (AntigravityIntegration.Supports(target.ExePath) && !reuse && ConfigManager.Instance.PrepareAntigravityClient)

                {

                    var preparation=AntigravityIntegration.PrepareClient(target.ExePath);
                    modelPreparation = preparation.Complete ? "клиент подготовлен" :
                        preparation.Prepared ? "клиент подготовлен частично" : "подготовка не выполнена";

                    if(preparation.Complete)_nativeClientNotices.Remove(target.Id);

                    else _nativeClientNotices[target.Id]=preparation.Message;

                    Logger.Log("[Antigravity] " + preparation.Message);

                }

                string localProxy = "http://127.0.0.1:" + _bridgePort;
                if(reuse&&session.PrivateBridge!=null)localProxy="http://127.0.0.1:"+session.PrivateBridge.BoundPort;
                else if(launchRoute!=null) {
                    pendingBridge=AutomaticAiRoute.StartAntigravityBridge(launchRoute);
                    if(pendingBridge==null) {
                        error="Не удалось запустить сохранённый маршрут Antigravity. Повторите автоподбор для Antigravity.";
                        return false;
                    }
                    localProxy="http://127.0.0.1:"+pendingBridge.BoundPort;
                    Logger.Log("[Antigravity] Используется отдельный маршрут, сохранённый автоподбором.");
                }
                else if(gemini) {
                    var route=ConfigManager.Instance;
                    string upstream=route.EffectiveProxy,dns=route.UseDagamiDns?route.DnsHost:null;
                    pendingBridge=AppProxyPolicy.CreateGeminiBridge(target,route.UseProxy,upstream,dns,
                        route.UsesProfileDns(upstream,dns),SessionHttpsReserve(route,upstream,route.PublicProxySelected));
                    if(pendingBridge!=null)localProxy="http://127.0.0.1:"+pendingBridge.BoundPort;
                }

                var psi = new ProcessStartInfo(executable);

                psi.UseShellExecute = false;

                psi.WorkingDirectory = string.IsNullOrEmpty(originalDirectory) ? Path.GetDirectoryName(target.ExePath) : Environment.ExpandEnvironmentVariables(originalDirectory);
                string packageRoot=ApplicationDiscovery.CodexPackageRoot(target);
                if(packageRoot!=null && (string.IsNullOrWhiteSpace(originalDirectory) ||
                    string.Equals(psi.WorkingDirectory.TrimEnd('\\'),packageRoot,StringComparison.OrdinalIgnoreCase) ||
                    psi.WorkingDirectory.StartsWith(packageRoot+"\\",StringComparison.OrdinalIgnoreCase))) {
                    psi.WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }

                psi.Arguments = originalArguments ?? "";

                if(NativeCliApps.IsConsoleTarget(target)) {

                    // GUI launch gets a real console; ordinary command launch

                    // uses NativeCliApps.Run and retains the caller's console.

                    if (string.IsNullOrEmpty(originalDirectory)) psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    psi=NativeCliApps.CreateStart(executable,NativeCliApps.SplitArguments(originalArguments),localProxy,psi.WorkingDirectory);
                    if (string.IsNullOrEmpty(originalArguments) && string.IsNullOrEmpty(originalDirectory) && NativeCliApps.UsesCommandShim(target)) {
                        string cmdLine = string.IsNullOrEmpty(psi.Arguments) ? NativeShortcuts.Quote(psi.FileName) : (NativeShortcuts.Quote(psi.FileName) + " " + psi.Arguments);
                        psi.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                        psi.Arguments = "/d /k \"" + cmdLine + "\"";
                    }

                }

                string noProxy = "localhost,127.0.0.1,::1";

                foreach (string name in new string[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })

                    psi.EnvironmentVariables[name] = localProxy;

                psi.EnvironmentVariables["NO_PROXY"] = noProxy;

                psi.EnvironmentVariables["no_proxy"] = noProxy;

                // Support a server already prepared by an external unlocker too.

                psi.EnvironmentVariables["AG_LS_PROXY"] = localProxy;

                psi.EnvironmentVariables["AGY_PROXY_URL"] = localProxy;

                psi.EnvironmentVariables["agy_proxy_url"] = localProxy;

                psi.EnvironmentVariables["DEVPROXY_DNS_HOST"] = scopedRoute==null?config.DnsHost:scopedRoute.Dns??"";

                if(!NativeCliApps.IsConsoleTarget(target))ApplicationSupport.ConfigureLaunch(target,psi,localProxy);

                // A previous patch may contain the old/default bridge port.

                // Refresh it before each managed start, never upstream credentials.

                ApplicationSupport.ResolveSettings(target);

                if(scopedRoute==null&&!string.IsNullOrEmpty(target.ConfigPath) && File.Exists(target.ConfigPath+".devproxy.bak")) {
                    string settingsMessage;
                    if(!ProxyEngine.ApplyProxyToTarget(target,localProxy,out settingsMessage)) {
                        Logger.Log("[!] Предупреждение: не удалось обновить " + target.ConfigPath + ": " + settingsMessage + ". Запуск продолжается с параметрами командной строки.");
                    }
                }

                if(gemini) {

                    AppProxyPolicy.ConfigureGemini(psi,localProxy);

                    Logger.Log("[Gemini] Chromium/WebView2/Qt proxy parameters configured; normal account profile retained. Network/account success requires verification.");

                }

                if (IsElectronTarget(target))

                {

                    string profileRoot = Path.Combine(

                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),

                        "devproxy", "profiles", SafeFileName(target.Id));

                    psi.Arguments = AppProxyPolicy.ManagedChromiumArguments((psi.Arguments ?? "") + " " + NativeLogin.ElectronArguments(target, localProxy, profileRoot), localProxy);

                }

                if (!reuse) {

                    if (session != null) session.Dispose();

                    session = new NativeSession(); _nativeSessions[target.Id] = session;

                }

                bool usesPackageAlias=ApplicationDiscovery.UseCodexDesktopAlias(psi,target);
                Logger.Log("[Launch] " + target.Id + " · " + (usesPackageAlias ? "MSIX app execution alias" : "direct executable"));
                if (!reuse && (pendingBridge == null || launchRoute != null))
                {
                    session.ModelLog = AntigravityModelLog.ForExecutable(target.ExePath);
                    if (session.ModelLog != null)
                    {
                        var owner=pendingBridge??_rescueBridge;
                        session.ModelBridge=owner==null?null:owner.CurrentRoute;
                        session.ModelRoute = launchRoute ?? _rescueAiRoute;
                        session.ModelPreparationStatus = modelPreparation;
                        session.LastScannedModelTunnels = session.ModelBridge==null?0:session.ModelBridge.AntigravityApiConnections;
                    }
                }
                Process launched = Process.Start(psi);

                if (launched == null) { error = "Процесс приложения не был создан."; return false; }

                session.Processes.Add(launched);
                if (!reuse && session.ModelLog != null) RememberAntigravityReport(session);
                if(pendingBridge!=null) {
                    session.PrivateBridge=pendingBridge;pendingBridge=null;
                    session.PrivateSupportsHttpsReserve=gemini;
                    session.PrivateRoute=launchRoute??new AiRoute("Маршрут приложения",config.EffectiveProxy,
                        config.UseDagamiDns?config.DnsHost:null,config.PublicProxySelected);
                }
                if(gemini)Logger.Log("[Gemini] effective route="+(session.PrivateBridge!=null?"upstream-only":"shared-explicit-route")+" bridge=127.0.0.1:"+new Uri(localProxy).Port+"; доступ чата не проверен.");

                try { if(!session.Job.AssignProcess(launched.Handle)) Logger.Log("[!] Job Object assignment failed; child-process tracking may be incomplete. Win32="+Marshal.GetLastWin32Error()); }

                catch (Exception jobEx) { Logger.Log("[!] Процесс запущен без Job Object: " + jobEx.GetType().Name); }

                _activeSessionProc = session.RunningProcess ?? launched; _activeJobMgr = session.Job;

                Logger.Log("[✓] Процесс запущен: " + target.DisplayName + " (PID: " + launched.Id + "). Параметры подключения переданы; запросы сервиса не проверены.");

                return true;

            }

            catch (System.ComponentModel.Win32Exception ex)
            {
                Logger.Log("[Launch] " + target.Id + " · Win32=" + ex.NativeErrorCode);
                if (ex.NativeErrorCode == 5 && ApplicationDiscovery.CodexPackageRoot(target) != null)
                    error = "Windows отклонила запуск Codex Desktop (код 5). Откройте «Параметры Windows → Приложения → Дополнительные параметры приложений → Псевдонимы выполнения приложений» и проверьте, что включён chatgpt-desktop.exe. Затем обновите список приложений в Dagami и повторите запуск.";
                else
                    error = "Не удалось запустить " + target.DisplayName + " (Windows, код " + ex.NativeErrorCode + "): " + ex.Message;
                return false;
            }
            catch (Exception ex)

            {

                error = "Не удалось запустить приложение: " + ex.Message;

                Logger.Log("[-] " + error);

                return false;
            }
            finally { if(pendingBridge!=null)pendingBridge.Dispose(); }
        }

        private static bool IsElectronTarget(AppTarget target)

        {

            string kind=ApplicationSupport.Kind(target);

            return kind=="vscode"||kind=="codex-desktop"||kind=="claude-desktop"||kind=="unknown"&&ApplicationSupport.IsElectronDesktop(target);

        }

        private static string SafeFileName(string value)

        {

            if (string.IsNullOrWhiteSpace(value)) return "application";

            foreach (char ch in Path.GetInvalidFileNameChars()) value = value.Replace(ch, '_');

            return value.Trim();

        }

        private bool CheckProxyConnection(string proxyUrl)

        {

            return UpstreamProxyDiagnostics.Check(proxyUrl).Available;

        }

        private void DisableWindowsProxyOnBridgeStop()
        {
            try { WindowsSelectiveProxy.Disable(); }
            catch (Exception error) { Logger.Log("[Windows proxy] " + error.GetType().Name); }
        }

        private void RestartRescueBridge(int preferredPort = 53200, bool keepWindowsProxy = false, AiRoute candidate = null)

        {
            if (!keepWindowsProxy) DisableWindowsProxyOnBridgeStop();

            DpiEngineManager.StopExternal();

            if (_rescueBridge != null)

            {

                _rescueBridge.Dispose();

                _rescueBridge = null;

            }

            _bridgePort = 0;
            _rescueAiRoute = null;

            StartRescueBridge(preferredPort, candidate);

        }

        private string GetIdeProxyUrl()

        {

            if (_bridgePort <= 0)

                throw new InvalidOperationException("Локальный прокси-мост не запущен.");

            return "http://127.0.0.1:" + _bridgePort;

        }

        private static bool TryParseSupportedProxy(string value, out Uri proxy)

        {

            return UpstreamProxyDiagnostics.TryParse(value, out proxy);

        }

        private void DoTestProxy()

        {

            ThreadPool.QueueUserWorkItem((o) => {

                Logger.Log("[*] Запуск тестирования соединения...");

                var probe = ConnectionDiagnostics.Check(_bridgePort);

                Logger.Log("[Proxy check] " + probe.Message);

                try { BeginInvoke(new Action(() => {

                    if (_exitRequested || IsDisposed || _trayIcon == null) return;

                    _trayIcon.ShowBalloonTip(5000, Brand.Name, probe.Message, probe.Available ? ToolTipIcon.Info : ToolTipIcon.Warning);

                })); } catch (InvalidOperationException) { }

            });

        }

        private void ExitApplication()

        {

            if (_patchInProgress||_routeChangeInProgress||_nativeBusy) {

                ShowNativeWindow();

                _appFeedback.Text = "Дождитесь завершения подготовки или изменения сети перед выходом из Dagami Agent Proxy.";

                return;

            }

            DisableWindowsProxyOnBridgeStop();
            _exitRequested = true;

            if (_trayIcon != null)

            {

                _trayIcon.Visible = false;

                _trayIcon.Dispose();

            }

            if (_rescueBridge != null)

            {

                _rescueBridge.Dispose();

            }

            Application.Exit();

        }

    }

#endif
}
