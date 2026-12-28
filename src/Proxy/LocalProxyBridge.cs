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
        private bool _isPaidCustomProxy;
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
        private long _totalSent, _totalReceived;
        public long TotalSentBytes { get { return Interlocked.Read(ref _totalSent); } }
        public long TotalReceivedBytes { get { return Interlocked.Read(ref _totalReceived); } }
        private enum TunnelTraffic { None, Paid, Reserve }

        internal string MeteredTrafficStatus {
            get {
                var parts = new List<string>();
                long paidSent = Interlocked.Read(ref _paidSent), paidReceived = Interlocked.Read(ref _paidReceived);
                long reserveSent = Interlocked.Read(ref _reserveSent), reserveReceived = Interlocked.Read(ref _reserveReceived);
                if ((_managed != null && _managed.PaidPool) || _isPaidCustomProxy || paidSent != 0 || paidReceived != 0)
                    parts.Add("платный CONNECT ↑ " + paidSent + " Б ↓ " + paidReceived + " Б");
                if (_httpsFailover != null || reserveSent != 0 || reserveReceived != 0)
                    parts.Add("HTTPS-резерв ↑ " + reserveSent + " Б ↓ " + reserveReceived + " Б");
                return string.Join(" · ", parts);
            }
        }

        private void AddTunnelTraffic(TunnelTraffic traffic, bool upload, int count) {
            if (upload) Interlocked.Add(ref _totalSent, count);
            else Interlocked.Add(ref _totalReceived, count);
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
                    _isPaidCustomProxy = _isHttps &&
                        ((u.UserInfo != null && u.UserInfo.StartsWith("dgmp_", StringComparison.OrdinalIgnoreCase)) ||
                         string.Equals(_upstreamHost, "private.dagami.best", StringComparison.OrdinalIgnoreCase));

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
                    _isPaidCustomProxy = false;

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

        private static int FindHeaderEnd(byte[] buffer, int start, int totalRead)
        {
            int from = Math.Max(0, start - 3);
            for (int i = from; i <= totalRead - 4; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static void ConfigureKeepAlive(TcpClient tcp)
        {
            if (tcp == null || tcp.Client == null) return;
            try
            {
                tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                byte[] keepAlive = new byte[12];
                BitConverter.GetBytes((uint)1).CopyTo(keepAlive, 0);
                BitConverter.GetBytes((uint)60000).CopyTo(keepAlive, 4);
                BitConverter.GetBytes((uint)10000).CopyTo(keepAlive, 8);
                tcp.Client.IOControl(IOControlCode.KeepAliveValues, keepAlive, null);
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (PlatformNotSupportedException) { }
        }

        private void ListenLoop()

        {
            int transientErrors = 0;

            while (_running)

            {

                try

                {

                    TcpClient client = _listener.AcceptTcpClient();
                    transientErrors = 0;
                    ConfigureKeepAlive(client);

                    lock(_routeSwitchLock)(_nextRoute??this).QueueClient(client);

                }

                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException error)
                {
                    if (!_running) break;
                    transientErrors++;
                    if (transientErrors <= 3 || transientErrors % 50 == 0)
                        Logger.Trace("LocalProxyBridge accept transient error #" + transientErrors + ": " + error.SocketErrorCode);
                    if (transientErrors >= 200)
                    {
                        Logger.Log("[Bridge] Accept loop stopped after repeated socket errors: " + error.SocketErrorCode);
                        break;
                    }
                    Thread.Sleep(Math.Min(250, transientErrors * 20));
                }
                catch (Exception error)
                {
                    if (!_running) break;
                    Logger.Log("[Bridge] Accept loop stopped: " + ErrorKind(error));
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

                int previous = totalRead;

                int r = clientStream.Read(buffer, totalRead, buffer.Length - totalRead);

                if (r <= 0) break;

                totalRead += r;

                headerEnd = FindHeaderEnd(buffer, previous, totalRead);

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
                        if ((_managed != null && _managed.PaidPool) || _isPaidCustomProxy) traffic=TunnelTraffic.Paid;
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

                    string phaseHint = phase == "upstream-connect" || phase == "upstream-CONNECT"
                        ? "Вышестоящий прокси/шлюз недоступен (" + phase + "). Выберите другой маршрут в Dagami."
                        : phase.StartsWith("smart-dns", StringComparison.Ordinal)
                            ? "Ошибка Smart DNS (" + phase + "). Проверьте DNS или выберите рабочий прокси."
                            : "Ошибка маршрута (" + phase + "). Смотрите журнал диагностики.";
                    byte[] body = Encoding.UTF8.GetBytes("Dagami Proxy: " + phaseHint + " (" + ex.GetType().Name + ")");

                    var refused = ex as UpstreamConnectException;

                    string reason = refused == null ? "" : "X-Dagami-Upstream-Status: " + refused.Status + "\r\n";

                    byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nX-Dagami-Failure-Phase: " + phase + "\r\n" + reason + "Content-Type: text/plain; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");

                    Stream output = client.GetStream(); output.Write(header, 0, header.Length); output.Write(body, 0, body.Length);

                }

                catch (Exception writeErr) { Logger.Trace("[Bridge 502 write] " + writeErr.GetType().Name); }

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
                ConfigureKeepAlive(tcp);
                TrackConnection(tcp);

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

                return tcp;

            } catch { CloseConnection(tcp); tcp.Close(); throw; }

        }

        private sealed class UpstreamTunnel {
            internal TcpClient Socket;
            internal Stream Stream;
            internal byte[] InitialData;
            internal TunnelTraffic Traffic;
        }

        private UpstreamTunnel OpenConfiguredTunnel(string authority,Uri reserve) {
            try {
                return OpenConfiguredTunnelCore(authority, reserve);
            } catch (Exception err) {
                bool networkErr = err is IOException || err is SocketException || err is TimeoutException || err is AuthenticationException;
                if (_isPaidCustomProxy && reserve != null && networkErr && ManagedAccess.HasActiveDevice()) {
                    Logger.Trace("[Proxy] Переключение платного маршрута на резервный управляемый шлюз Dagami (" + err.GetType().Name + ").");
                    return OpenManagedPaidReserveTunnel(authority);
                }
                throw;
            }
        }

        private UpstreamTunnel OpenManagedPaidReserveTunnel(string authority) {
            var paidManaged = ManagedAccess.LoadActive(true);
            Stream stream;
            var socket = paidManaged.ConnectTls(out stream, TrackConnection, CloseConnection);
            try {
                var tunnel = new UpstreamTunnel {
                    Socket = socket,
                    Stream = stream,
                    Traffic = TunnelTraffic.Reserve
                };
                byte[] wire = Encoding.ASCII.GetBytes(paidManaged.ConnectRequest(authority));
                stream.Write(wire, 0, wire.Length);
                stream.Flush();
                byte[] response = new byte[16384];
                int length = ReadConnectResponse(stream, response);
                var header = Encoding.ASCII.GetString(response, 0, length);
                int status = ConnectStatus(header);
                Volatile.Write(ref _upstreamAnswered, 1);
                if (status < 200 || status >= 300) throw new UpstreamConnectException(status);
                int end = header.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                if (end < length) {
                    tunnel.InitialData = new byte[length - end];
                    Buffer.BlockCopy(response, end, tunnel.InitialData, 0, length - end);
                }
                return tunnel;
            } catch {
                CloseConnection(socket);
                throw;
            }
        }

        private UpstreamTunnel OpenConfiguredTunnelCore(string authority,Uri reserve) {
            Stream stream;
            var socket=ConnectUpstream(null,out stream,reserve);
            try {
                var tunnel=new UpstreamTunnel {
                    Socket=socket, Stream=stream,
                    Traffic=reserve!=null?TunnelTraffic.Reserve:((_managed!=null&&_managed.PaidPool)||_isPaidCustomProxy)?TunnelTraffic.Paid:TunnelTraffic.None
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
            string targetHost = reserve!=null ? reserve.IdnHost.Trim('[',']') : endpoint==null ? _upstreamHost : endpoint.ToString();
            int targetPort = reserve!=null ? reserve.Port : endpoint==null ? _upstreamPort : 443;
            if (endpoint == null && (_isHttps || reserve != null) && targetPort == 443 &&
                string.Equals(targetHost, "private.dagami.best", StringComparison.OrdinalIgnoreCase)) {
                var gw = GatewayTransport.Open(new Uri("https://private.dagami.best:443"), "private-paid-proxy",
                    reserve == null ? 10000 : 6000, TrackConnection, CloseConnection);
                stream = gw.Stream;
                return gw.Client;
            }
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
                ConfigureKeepAlive(tcp);
                TrackConnection(tcp);

                var pending = tcp.BeginConnect(address, endpoint.Port, null, null);

                using (pending.AsyncWaitHandle) {

                    if (!pending.AsyncWaitHandle.WaitOne(8000)) throw new TimeoutException("Loopback connection timed out.");

                    tcp.EndConnect(pending);

                }

                stream = tcp.GetStream(); stream.ReadTimeout = 15000; stream.WriteTimeout = 15000;

                if (!opaqueTunnel && endpoint.Scheme == "https") {

                    var tls = TlsDiagnostics.Connect(stream, host, "loopback-backend", 15000); stream = tls;

                }

                return tcp;

            } catch { CloseConnection(tcp); tcp.Close(); throw; }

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
            var clientPipe = PipeAsync(first, second, upstream as TcpClient, failure=>finished(failure), connection + " client->upstream", traffic, true);
            var upstreamPipe = PipeAsync(second, first, client as TcpClient, failure=>finished(true), connection + " upstream->client", traffic, false);
            ObservePipeTask(clientPipe, connection + " client->upstream");
            ObservePipeTask(upstreamPipe, connection + " upstream->client");
        }

        private static void ObservePipeTask(System.Threading.Tasks.Task task, string connection)
        {
            if (task == null) return;
            task.ContinueWith(t =>
            {
                if (t.IsFaulted && t.Exception != null)
                    Logger.Trace(connection + " unexpected fault=" + ErrorKind(t.Exception.GetBaseException()));
            }, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
        }

        private async System.Threading.Tasks.Task PipeAsync(Stream from, Stream to, TcpClient destination, Action<bool> finished, string connection, TunnelTraffic traffic, bool upload) {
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
}
