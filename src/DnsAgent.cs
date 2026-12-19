using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DevProxyApp {
 public sealed class LocalDnsAgent : IDisposable {
  readonly Func<byte[],byte[]> exchange;
  readonly List<UdpClient> udp=new List<UdpClient>();readonly List<TcpListener> tcp=new List<TcpListener>();
  readonly HashSet<TcpClient> clients=new HashSet<TcpClient>();readonly object sync=new object();
  readonly SemaphoreSlim slots=new SemaphoreSlim(48);volatile bool running;
  readonly Dictionary<string,DateTime> cooldown=new Dictionary<string,DateTime>();
  public int Port {get;private set;}
  public LocalDnsAgent(Func<byte[],byte[]> resolver=null){exchange=resolver??Forward;}
  static readonly object customSync=new object();
  static DateTime customWriteUtc=DateTime.MinValue;
  static DnsEndpoint[] cachedCustomPool;
  static DnsEndpoint[] ActivePool(){
   try{
    string customPath=Path.Combine(DnsServiceHost.DirectoryPath,"dns-custom.json");
    if(File.Exists(customPath)){
     DateTime writeUtc=File.GetLastWriteTimeUtc(customPath);
     lock(customSync){
      if(writeUtc!=customWriteUtc&&new FileInfo(customPath).Length<16384){
       customWriteUtc=writeUtc;cachedCustomPool=null;
       var cfg=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(customPath));
       if(cfg!=null){
        if(cfg.ContainsKey("DnsObfuscation")){bool obf=Convert.ToBoolean(cfg["DnsObfuscation"]);if(ConfigManager.Instance.DnsObfuscation!=obf)ConfigManager.Instance.DnsObfuscation=obf;}
        if(cfg.ContainsKey("DpiDesyncMode")){string dpi=Convert.ToString(cfg["DpiDesyncMode"]);if(ConfigManager.Instance.DpiDesyncMode!=dpi)ConfigManager.Instance.DpiDesyncMode=dpi;}
        if(cfg.ContainsKey("Spec")){
         string spec=Convert.ToString(cfg["Spec"]);
         if(!string.IsNullOrEmpty(spec)&&ConfigManager.Instance.DnsHost!=spec)ConfigManager.Instance.DnsHost=spec;
         var customPool=DnsProviders.ExtendedPool(spec);
         if(customPool!=null&&customPool.Length>0)cachedCustomPool=customPool;
         else{IPAddress plainIp;if(IPAddress.TryParse(spec,out plainIp))cachedCustomPool=new[]{new DnsEndpoint("custom-udp",plainIp.ToString(),plainIp.ToString(),"","UDP",53)};}
        }
       }
      }
      if(cachedCustomPool!=null&&cachedCustomPool.Length>0)return cachedCustomPool;
     }
    }
   }catch(Exception error){Logger.Trace("[DNS] Custom pool load failed: "+error.GetType().Name);}
   var configured=DnsProviders.ExtendedPool(ConfigManager.Instance.DnsHost);
   if(configured!=null&&configured.Length>0)return configured;
   return DnsProviders.AllBuiltInEndpoints();
  }
  static int MaxUdpPayload(byte[] query){
   try{
    if(query==null||query.Length<12)return 512;
    int arCount=(query[10]<<8)|query[11];if(arCount==0)return 512;
    int offset=DnsHttpsTransport.QuestionLength(query);
    int rrs=((query[6]<<8)|query[7])+((query[8]<<8)|query[9]);
    for(int i=0;i<rrs&&offset<query.Length;i++){
     while(offset<query.Length){int len=query[offset];if(len==0){offset++;break;}if((len&192)==192){offset+=2;break;}offset+=1+len;}
     if(offset+10>query.Length)return 512;
     int rdlen=(query[offset+8]<<8)|query[offset+9];offset+=10+rdlen;
    }
    for(int i=0;i<arCount&&offset<query.Length;i++){
     if(query[offset]==0&&offset+11<=query.Length&&((query[offset+1]<<8)|query[offset+2])==41){
      int size=(query[offset+3]<<8)|query[offset+4];
      return Math.Max(512,Math.Min(size,1232));
     }
     while(offset<query.Length){int len=query[offset];if(len==0){offset++;break;}if((len&192)==192){offset+=2;break;}offset+=1+len;}
     if(offset+10>query.Length)break;
     int rdlen=(query[offset+8]<<8)|query[offset+9];offset+=10+rdlen;
    }
   }catch(Exception error){Logger.Trace("[DNS] Custom pool load failed: "+error.GetType().Name);}
   return 512;
  }
  byte[] Forward(byte[] query){
   var preferred=new List<DnsEndpoint>();var delayed=new List<DnsEndpoint>();
   foreach(var endpoint in ActivePool()){
    string key=endpoint.Protocol+":"+endpoint.Address+":"+endpoint.Port;
    bool cooling;lock(sync){DateTime until;cooling=cooldown.TryGetValue(key,out until)&&until>DateTime.UtcNow;}
    (cooling?delayed:preferred).Add(endpoint);
   }
   preferred.AddRange(delayed);
   var elapsed=Stopwatch.StartNew();
   int remainingAttempts=preferred.Count;
   foreach(var endpoint in preferred){
    int remaining=10000-(int)elapsed.ElapsedMilliseconds;if(remaining<=0)break;
    string key=endpoint.Protocol+":"+endpoint.Address+":"+endpoint.Port;
    int timeout=DnsProviders.AttemptTimeout(remaining,remainingAttempts--,2400);
    try{
     byte[] response;
     if(ConfigManager.Instance.DnsObfuscation){
      var attempt=Stopwatch.StartNew();
      try{response=DnsHttpsTransport.Exchange(endpoint,query,Math.Max(1,timeout/2),true);}
      catch(Exception first){
       if(!(first is IOException)&&!(first is SocketException)&&!(first is System.TimeoutException)&&!(first is System.Security.Authentication.AuthenticationException))throw;
       int left=timeout-(int)attempt.ElapsedMilliseconds;if(left<=0)throw;
       response=DnsHttpsTransport.Exchange(endpoint,query,left,false);
      }
     }else response=DnsHttpsTransport.Exchange(endpoint,query,Math.Min(timeout,remaining));
     if((response[3]&15)==2)throw new IOException("Resolver SERVFAIL.");
     lock(sync)cooldown.Remove(key);
     return response;
    }
    catch(Exception error){
     if(!(error is IOException)&&!(error is InvalidDataException)&&!(error is SocketException)&&!(error is System.TimeoutException)&&!(error is System.Security.Authentication.AuthenticationException))throw;
     lock(sync)cooldown[key]=DateTime.UtcNow.AddSeconds(30);
    }
   }
   throw new IOException("All encrypted DNS resolvers are unavailable.");
  }
  public void Start(int port=53,bool ipv6=true){
   if(running)throw new InvalidOperationException("DNS agent already running.");running=true;
   try{Bind(IPAddress.Loopback,port);Port=((IPEndPoint)tcp[0].LocalEndpoint).Port;if(ipv6&&Socket.OSSupportsIPv6)try{Bind(IPAddress.IPv6Loopback,Port);}catch(SocketException error){if(error.SocketErrorCode!=SocketError.AddressNotAvailable&&error.SocketErrorCode!=SocketError.AddressFamilyNotSupported)throw;}
    foreach(var socket in udp){UdpClient listener=socket;new Thread(()=>ReceiveUdp(listener)){IsBackground=true}.Start();}
    foreach(var socket in tcp){TcpListener listener=socket;new Thread(()=>ReceiveTcp(listener)){IsBackground=true}.Start();}
   }catch{Dispose();throw;}
  }
  void Bind(IPAddress address,int port){
   var stream=new TcpListener(address,port);stream.Server.ExclusiveAddressUse=true;if(address.AddressFamily==AddressFamily.InterNetworkV6)stream.Server.DualMode=false;stream.Start();
   UdpClient datagrams=null;try{datagrams=new UdpClient(address.AddressFamily);datagrams.Client.ExclusiveAddressUse=true;if(address.AddressFamily==AddressFamily.InterNetworkV6)datagrams.Client.DualMode=false;datagrams.Client.Bind(new IPEndPoint(address,((IPEndPoint)stream.LocalEndpoint).Port));tcp.Add(stream);udp.Add(datagrams);}catch{stream.Stop();if(datagrams!=null)datagrams.Close();throw;}
  }
  static byte[] Failure(byte[] query){if(query==null||query.Length<12)return null;int length;try{length=DnsHttpsTransport.QuestionLength(query);}catch{length=12;}byte[] response=new byte[length];Array.Copy(query,response,length);response[2]=(byte)(128|(query[2]&1));response[3]=130;if(length==12)response[4]=response[5]=0;for(int i=6;i<12;i++)response[i]=0;return response;}
  static byte[] NxDomain(byte[] query){byte[] response=Failure(query);if(response!=null)response[3]=131;return response;}
  byte[] Answer(byte[] query){
   try{
    if(query.Length>65535||query.Length<12||(query[2]&248)!=0)throw new InvalidDataException();
    string qname=DnsHttpsTransport.QuestionName(query);
    if(qname!=null&&AntigravityUpdateGuard.ShouldBlockUpdaterHost(qname))return NxDomain(query);
    byte[] response=exchange(query);
    if(response.Length<12||response.Length>65535||response[0]!=query[0]||response[1]!=query[1]||!DnsHttpsTransport.SameQuestion(query,response))throw new InvalidDataException();
    return response;
   }catch{return Failure(query);}
  }
  void ReceiveUdp(UdpClient listener){while(running)try{IPEndPoint peer=null;byte[] query=listener.Receive(ref peer);IPEndPoint destination=peer;if(!IPAddress.IsLoopback(peer.Address))continue;if(!slots.Wait(0)){byte[] busy=Failure(query);if(busy!=null)listener.Send(busy,busy.Length,destination);continue;}
    ThreadPool.QueueUserWorkItem(state=>{try{byte[] response=Answer(query);if(response!=null){int maxUdp=MaxUdpPayload(query);if(response.Length>maxUdp){byte code=(byte)(response[3]&143);response=Failure(query);response[2]|=2;response[3]=code;}listener.Send(response,response.Length,destination);}}catch(Exception error){if(running)Logger.Trace("[DNS] UDP reply failed: "+error.GetType().Name);}finally{slots.Release();}});
   }catch(SocketException){if(!running)return;}catch(ObjectDisposedException){return;}}
  static byte[] Read(Stream stream,int length){byte[] bytes=new byte[length];int offset=0;while(offset<length){int count=stream.Read(bytes,offset,length-offset);if(count==0)throw new EndOfStreamException();offset+=count;}return bytes;}
  void ReceiveTcp(TcpListener listener){while(running)try{var client=listener.AcceptTcpClient();if(!slots.Wait(0)){client.Close();continue;}lock(sync){if(!running){client.Close();slots.Release();return;}clients.Add(client);}
    ThreadPool.QueueUserWorkItem(state=>{try{using(client){var stream=client.GetStream();stream.ReadTimeout=8000;stream.WriteTimeout=8000;for(int queries=0;queries<16&&running;queries++){byte[] prefix=Read(stream,2);int length=(prefix[0]<<8)|prefix[1];if(length<12)break;byte[] response=Answer(Read(stream,length));if(response==null)break;stream.WriteByte((byte)(response.Length>>8));stream.WriteByte((byte)response.Length);stream.Write(response,0,response.Length);stream.Flush();}}}catch(Exception error){if(running&&!(error is EndOfStreamException))Logger.Trace("[DNS] TCP client failed: "+error.GetType().Name);}finally{lock(sync)clients.Remove(client);slots.Release();}});
   }catch(SocketException){if(!running)return;}catch(ObjectDisposedException){return;}}
  public void Dispose(){running=false;foreach(var socket in udp)socket.Close();foreach(var socket in tcp)socket.Stop();lock(sync){foreach(var client in clients)client.Close();clients.Clear();}udp.Clear();tcp.Clear();slots.Dispose();}
 }
 public sealed class DagamiDnsWindowsService : ServiceBase {
  LocalDnsAgent agent;
  public DagamiDnsWindowsService(){ServiceName=DnsServiceHost.ServiceName;CanStop=true;AutoLog=true;}
  protected override void OnStart(string[] args){DnsProviders.Initialize(Path.Combine(DnsServiceHost.DirectoryPath,"dns-endpoints.json"));agent=new LocalDnsAgent();agent.Start();}
  protected override void OnStop(){if(agent!=null){agent.Dispose();agent=null;}}
 }
 public interface IDnsServiceControl {
  bool Exists();string ImagePath();void Create(string imagePath);void Start();void Stop();void Delete();
 }
 public sealed class WindowsDnsServiceControl : IDnsServiceControl {
  public bool Exists(){using(var service=new ServiceController(DnsServiceHost.ServiceName))try{var status=service.Status;return true;}catch(InvalidOperationException error){var cause=error.InnerException as System.ComponentModel.Win32Exception;if(cause!=null&&cause.NativeErrorCode==1060)return false;throw;}}
  public string ImagePath(){using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+DnsServiceHost.ServiceName))return key==null?null:Convert.ToString(key.GetValue("ImagePath"));}
  static void Command(string arguments){var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"sc.exe"),arguments){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};using(var process=Process.Start(start)){var output=System.Threading.Tasks.Task.Factory.StartNew(()=>process.StandardOutput.ReadToEnd());var error=System.Threading.Tasks.Task.Factory.StartNew(()=>process.StandardError.ReadToEnd());if(!process.WaitForExit(20000)){process.Kill();throw new IOException("DNS service control timeout.");}System.Threading.Tasks.Task.WaitAll(output,error);if(process.ExitCode!=0)throw new IOException("DNS service control failed; code="+process.ExitCode);}}
  public void Create(string imagePath){Command("create "+DnsServiceHost.ServiceName+" binPath= "+NativeShortcuts.Quote(imagePath)+" start= auto DisplayName= "+NativeShortcuts.Quote("Dagami encrypted DNS"));try{Command("failure "+DnsServiceHost.ServiceName+" reset= 86400 actions= restart/5000/restart/15000/restart/60000");}catch{try{Command("delete "+DnsServiceHost.ServiceName);}catch{}throw;}}
  public void Start(){Command("config "+DnsServiceHost.ServiceName+" start= auto");using(var service=new ServiceController(DnsServiceHost.ServiceName)){if(service.Status==ServiceControllerStatus.Running)return;service.Start();service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(20));}}
  public void Stop(){using(var service=new ServiceController(DnsServiceHost.ServiceName)){if(service.Status!=ServiceControllerStatus.Stopped){service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));}}Command("config "+DnsServiceHost.ServiceName+" start= demand");}
  public void Delete(){Command("delete "+DnsServiceHost.ServiceName);}
 }
 public static class DnsServiceHost {
  public const string ServiceName="DagamiEncryptedDns";
  public static string DirectoryPath {get{return Path.Combine(SystemDnsManager.StoreRoot,"service");}}
  public static void Run(){ServiceBase.Run(new DagamiDnsWindowsService());}
  static string Hash(string path){using(var input=File.OpenRead(path))using(var hash=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(hash.ComputeHash(input));}
  public static bool Probe(){return Probe(IPAddress.Loopback);}
  public static bool IsRunning(){try{var control=new WindowsDnsServiceControl();string executable=Path.Combine(DirectoryPath,"DagamiAgentProxy.exe"),marker=Path.Combine(DirectoryPath,"owner.json"),image=NativeShortcuts.Quote(executable)+" --dns-service";if(!control.Exists()||!File.Exists(marker)||control.ImagePath()!=image)return false;using(var service=new ServiceController(ServiceName))return service.Status==ServiceControllerStatus.Running;}catch{return false;}}
  public static bool Probe(IPAddress address){try{byte[] question=DnsHttpsTransport.Question("example.com");using(var client=new UdpClient(address.AddressFamily)){client.Client.ReceiveTimeout=15000;client.Connect(address,53);client.Send(question,question.Length);IPEndPoint peer=null;byte[] answer=client.Receive(ref peer);int ttl;ScopedDnsResolver.ParseAnswer(answer,new byte[]{0,0},"example.com",out ttl);return true;}}catch{return false;}}
  public static void SaveCustomUpstream(string spec){
   {
    Directory.CreateDirectory(DirectoryPath);
    string customPath=Path.Combine(DirectoryPath,"dns-custom.json");
    string targetSpec=(spec??"").Trim();
    if(string.IsNullOrEmpty(targetSpec))targetSpec=DnsProviders.MagicDnsHost;
    string temporary=customPath+"."+Guid.NewGuid().ToString("N")+".tmp";
    try {
     File.WriteAllText(temporary,new JavaScriptSerializer().Serialize(new{Spec=targetSpec,DnsObfuscation=ConfigManager.Instance.DnsObfuscation,DpiDesyncMode=ConfigManager.Instance.DpiDesyncMode}),new System.Text.UTF8Encoding(false));
     if(File.Exists(customPath))File.Replace(temporary,customPath,null);else File.Move(temporary,customPath);
    } finally {if(File.Exists(temporary))File.Delete(temporary);}
   }
  }
  public static void EnsureInstalled(){EnsureInstalled(ConfigManager.Instance.DnsHost);}
  public static void EnsureInstalled(string upstream){
   SystemDnsManager.ProtectServiceDirectory(DirectoryPath);
   string custom=Path.Combine(DirectoryPath,"dns-custom.json");bool existed=File.Exists(custom);byte[] previous=existed?File.ReadAllBytes(custom):null;
   try {SaveCustomUpstream(upstream);EnsureInstalled(DirectoryPath,Assembly.GetExecutingAssembly().Location,new WindowsDnsServiceControl(),Probe);}
   catch(Exception failure) {
    try {
     if(existed){string temporary=custom+"."+Guid.NewGuid().ToString("N")+".restore";try{File.WriteAllBytes(temporary,previous);if(File.Exists(custom))File.Replace(temporary,custom,null);else File.Move(temporary,custom);}finally{if(File.Exists(temporary))File.Delete(temporary);}}
     else if(File.Exists(custom))File.Delete(custom);
    }catch(Exception restore){throw new IOException("Encrypted DNS setup failed and upstream configuration rollback failed: "+restore.GetType().Name,failure);}
    throw;
   }
  }
  public static void StopOwned(){var control=new WindowsDnsServiceControl();if(!control.Exists())return;string executable=Path.Combine(DirectoryPath,"DagamiAgentProxy.exe"),marker=Path.Combine(DirectoryPath,"owner.json"),image=NativeShortcuts.Quote(executable)+" --dns-service";if(!File.Exists(marker)||control.ImagePath()!=image)throw new IOException("Foreign DNS service was not stopped.");var owner=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(marker));if(Convert.ToString(owner["ImagePath"])!=image)throw new IOException("DNS service ownership mismatch.");control.Stop();}
  public static void RemoveOwned() {
   using(var mutex=new Mutex(false,@"Global\Dagami.EncryptedDns.Helper")) {
    bool owns=false;try {try{owns=mutex.WaitOne(0);}catch(AbandonedMutexException){owns=true;}
     if(!owns)throw new IOException("DNS operation in progress; service preserved.");
     using(var operation=new Mutex(false,@"Global\DevProxy.SystemDns.Operation")) {
      bool locked=false;try {try{locked=operation.WaitOne(0);}catch(AbandonedMutexException){locked=true;}
       if(!locked)throw new IOException("DNS operation in progress; service preserved.");
       RemoveOwnedCore();
      }finally{if(locked)operation.ReleaseMutex();}
     }
    }finally{if(owns)mutex.ReleaseMutex();}
   }
  }
  static void RemoveOwnedCore() {
   RemoveOwned(DirectoryPath,new WindowsDnsServiceControl(),()=> {
    // Dot-source to retain the library functions in this scope.
    string script="$ErrorActionPreference='Stop'; . {\n"+SystemDnsManager.Script()+"\n} -LibraryOnly; if(-not (Test-NoLocalDnsReferences)){exit 2}";
    string encoded=Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
    var start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"WindowsPowerShell\v1.0\powershell.exe"),"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "+encoded){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
    start.EnvironmentVariables["PSModulePath"]=Path.Combine(Path.GetDirectoryName(start.FileName),"Modules");
    using(var process=Process.Start(start)){if(!process.WaitForExit(30000))throw new IOException("DNS reference check timed out; service preserved.");return process.ExitCode==0;}
   });
  }
  internal static void RemoveOwned(string directory,IDnsServiceControl control,Func<bool> noReferences) {
   if(!control.Exists())return;
   string root=Path.GetFullPath(directory),marker=Path.Combine(root,"owner.json"),image=NativeShortcuts.Quote(Path.Combine(root,"DagamiAgentProxy.exe"))+" --dns-service";
   if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||!File.Exists(marker)||control.ImagePath()!=image)throw new IOException("Foreign DNS service was not removed.");
   var owner=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(marker));
   if(!owner.ContainsKey("ImagePath")||Convert.ToString(owner["ImagePath"])!=image)throw new IOException("DNS service ownership mismatch.");
   if(!noReferences())throw new IOException("Local DNS is still referenced; service preserved. Restore DNS first.");
   control.Stop();control.Delete();
   // Protected recovery data and the service image are intentionally retained.
  }
  internal static void EnsureInstalled(string directory,string source,IDnsServiceControl control,Func<bool> probe){
   directory=Path.GetFullPath(directory);Directory.CreateDirectory(directory);if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new IOException("DNS service directory is a reparse point.");
   string executable=Path.Combine(directory,"DagamiAgentProxy.exe"),marker=Path.Combine(directory,"owner.json"),image=NativeShortcuts.Quote(executable)+" --dns-service";
   bool existed=control.Exists();
   if(existed){if(!File.Exists(marker)||control.ImagePath()!=image)throw new IOException("A foreign DNS service already uses this name; it was not changed.");var owner=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(marker));if(Convert.ToString(owner["ImagePath"])!=image)throw new IOException("DNS service ownership record does not match.");}
   string backup=null,staging=executable+"."+Guid.NewGuid().ToString("N")+".tmp";bool created=false,replaced=false;
   try{
    if(!File.Exists(executable)||Hash(source)!=Hash(executable)){
     File.Copy(source,staging,false);if(Hash(source)!=Hash(staging))throw new IOException("DNS service executable copy failed verification.");
     if(existed)control.Stop();
     if(File.Exists(executable)){backup=executable+"."+Guid.NewGuid().ToString("N")+".bak";File.Replace(staging,executable,backup);}else File.Move(staging,executable);replaced=true;
    }
    if(!existed){
     File.WriteAllText(marker,new JavaScriptSerializer().Serialize(new{ImagePath=image,Version=1}));
     try{control.Create(image);created=true;}
     catch{if(control.Exists()&&control.ImagePath()==image)created=true;else if(File.Exists(marker))File.Delete(marker);throw;}
    }
    control.Start();if(!probe())throw new IOException("Encrypted DNS service did not pass a resolver check. System DNS was not changed.");
    if(backup!=null)File.Delete(backup);
   }catch(Exception original){
    var errors=new List<string>();
    if(created){try{control.Stop();}catch(Exception error){errors.Add("stop:"+error.GetType().Name);}bool deleted=false;try{control.Delete();deleted=!control.Exists();}catch(Exception error){errors.Add("delete:"+error.GetType().Name);}if(deleted&&File.Exists(marker))File.Delete(marker);}
    else if(existed&&replaced){
     try{control.Stop();}catch(Exception error){errors.Add("stop:"+error.GetType().Name);}
     bool restored=backup==null;
     if(backup!=null&&File.Exists(backup))try{File.Copy(backup,executable,true);restored=Hash(backup)==Hash(executable);if(!restored)throw new IOException("Restored service hash mismatch.");}catch(Exception error){errors.Add("restore:"+error.GetType().Name);}
     if(restored)try{control.Start();if(backup!=null)File.Delete(backup);}catch(Exception error){errors.Add("restart:"+error.GetType().Name);}
    }
    if(errors.Count>0)throw new IOException("DNS service operation failed; rollback requires attention. "+string.Join(", ",errors.ToArray())+". Backup: "+(backup??"not created"),original);
    throw;
   }finally{if(File.Exists(staging))File.Delete(staging);}
  }
 }
}

