using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DevProxyApp {
 internal sealed class SocksConnectException : IOException {
  internal readonly int Status;
  internal SocksConnectException(int status):base("SOCKS CONNECT rejected") { Status=status; }
 }

 public sealed class UpstreamConnectException : IOException {
  public int Status {get;private set;}
  public UpstreamConnectException(int status):this(status,"Upstream proxy refused CONNECT; HTTP status="+status){}
  internal UpstreamConnectException(int status,string message):base(message){Status=status;}
 }
 // Availability of the selected bridge route, not just a separate upstream.
 public static class ConnectionDiagnostics {
  public static ProxyProbeResult CheckService(int bridgePort,string service) {
   if(service=="Antigravity")return Check(bridgePort);
   if(bridgePort<=0)return new ProxyProbeResult{Message="Локальный мост не запущен."};
   try {
    return new ProxyProbeResult{Available=true,Message=AntigravityDiagnostics.ProbeService(bridgePort,service)};
   }catch(Exception error) {
    return new ProxyProbeResult{Message="Проверка "+service+" через Dagami не прошла: "+error.Message};
   }
  }
  public static ProxyProbeResult Check(int bridgePort,Func<int,string> probe=null){
   if(bridgePort<=0)return new ProxyProbeResult{Message="Локальный мост не запущен."};
   try {
    string result=(probe??AntigravityDiagnostics.ProbeUserInfo)(bridgePort);
    return new ProxyProbeResult{Available=true,Status=401,Message="Проверен только маршрут userinfo; ответ модели и регион API не проверены. "+result};
   }catch(Exception error){
    return new ProxyProbeResult{Message="Проверка маршрута через Dagami не прошла ("+error.GetType().Name+"). Проверьте журнал; доступ аккаунта не проверен."};
   }
  }
 }
 public static class TlsDiagnostics {
  public static SslStream Connect(Stream stream,string host,string layer,int timeoutMilliseconds=10000,bool checkRevocation=true) {
   SslPolicyErrors policy=SslPolicyErrors.None; string chainStatus="none"; bool checkedCertificate=false;
   var tls=new SslStream(stream,false,(sender,certificate,chain,errors)=>{
    checkedCertificate=true;policy=errors;
    if(chain!=null) {
     var codes=new System.Collections.Generic.List<string>();
     foreach(var status in chain.ChainStatus)codes.Add(status.Status.ToString());
     if(codes.Count>0)chainStatus=string.Join(",",codes.ToArray());
    }
    return errors==SslPolicyErrors.None;
   });
   try {
    tls.ReadTimeout=timeoutMilliseconds;tls.WriteTimeout=timeoutMilliseconds;
    tls.AuthenticateAsClient(host,null,SslProtocols.Tls12,checkRevocation);return tls;
   } catch(AuthenticationException error) {
    tls.Dispose();
    throw new AuthenticationException("TLS host="+host+" layer="+layer+"; certificate_checked="+checkedCertificate+
     "; policy="+policy+"; chain="+chainStatus+". Проверка TLS не пройдена.",error);
   } catch {tls.Dispose();throw;}
  }
 }
 public sealed class ProxyProbeResult {
  public bool Available {get;set;}
  public int Status {get;set;}
  public string Message {get;set;}
 }
 public static class Socks5Transport {
  internal static void ReadExact(Stream stream,byte[] data,int count) {
   for(int pos=0;pos<count;) {int n=stream.Read(data,pos,count-pos);if(n<=0)throw new EndOfStreamException();pos+=n;}
  }
  public static void Connect(Stream stream,Uri proxy,string host,int port) {
   if(stream==null||proxy==null||string.IsNullOrEmpty(host)||port<1||port>65535)throw new ArgumentException("Invalid SOCKS destination");
   bool auth=!string.IsNullOrEmpty(proxy.UserInfo);
   byte[] greeting=auth?new byte[]{5,1,2}:new byte[]{5,1,0};stream.Write(greeting,0,greeting.Length);
   byte[] reply=new byte[2];ReadExact(stream,reply,2);
   if(reply[0]!=5||reply[1]!=(auth?2:0))throw new IOException("SOCKS authentication method rejected");
   if(auth) {
    string[] parts=proxy.UserInfo.Split(new[]{':'},2);byte[] user=Encoding.UTF8.GetBytes(Uri.UnescapeDataString(parts[0]));
    byte[] password=Encoding.UTF8.GetBytes(parts.Length==2?Uri.UnescapeDataString(parts[1]):"");
    if(user.Length==0||user.Length>255||password.Length==0||password.Length>255)throw new IOException("Invalid SOCKS credentials length");
    byte[] credentials=new byte[3+user.Length+password.Length];credentials[0]=1;credentials[1]=(byte)user.Length;
    Buffer.BlockCopy(user,0,credentials,2,user.Length);credentials[2+user.Length]=(byte)password.Length;Buffer.BlockCopy(password,0,credentials,3+user.Length,password.Length);
    stream.Write(credentials,0,credentials.Length);Array.Clear(credentials,0,credentials.Length);Array.Clear(password,0,password.Length);
    ReadExact(stream,reply,2);if(reply[0]!=1||reply[1]!=0)throw new IOException("SOCKS authentication rejected");
   }
   IPAddress address;byte[] target;byte kind;
   if(IPAddress.TryParse(host.Trim('[',']'),out address)){target=address.GetAddressBytes();kind=target.Length==4?(byte)1:(byte)4;}
   else {host=new System.Globalization.IdnMapping().GetAscii(host);target=Encoding.ASCII.GetBytes(host);if(target.Length==0||target.Length>255)throw new IOException("Invalid SOCKS hostname");kind=3;}
   using(var request=new MemoryStream()) {
    request.Write(new byte[]{5,1,0,kind},0,4);if(kind==3)request.WriteByte((byte)target.Length);request.Write(target,0,target.Length);request.WriteByte((byte)(port>>8));request.WriteByte((byte)port);
    byte[] bytes=request.ToArray();stream.Write(bytes,0,bytes.Length);
   }
   byte[] header=new byte[4];ReadExact(stream,header,4);if(header[0]!=5||header[2]!=0)throw new IOException("Invalid SOCKS CONNECT response");
   if(header[1]!=0)throw new SocksConnectException(header[1]);
   int length;if(header[3]==1)length=4;else if(header[3]==4)length=16;else if(header[3]==3){int n=stream.ReadByte();if(n<1)throw new IOException("Invalid SOCKS reply");length=n;}else throw new IOException("Invalid SOCKS address type");
   ReadExact(stream,new byte[length+2],length+2);
  }
 }
 internal static class Socks4Transport {
  internal static bool ValidUser(Uri proxy) {
   string user=Uri.UnescapeDataString(proxy.UserInfo);
   return !proxy.UserInfo.Contains(":")&&user.IndexOf('\0')<0&&Encoding.UTF8.GetByteCount(user)<=255;
  }
  internal static void Connect(Stream stream,Uri proxy,string host,int port) {
   byte[] name=null;
   IPAddress address;
   if(!IPAddress.TryParse(host,out address)) {
    if(proxy.Scheme=="socks4a") {
     name=Encoding.ASCII.GetBytes(new System.Globalization.IdnMapping().GetAscii(host));
     if(name.Length==0||name.Length>255||Array.IndexOf(name,(byte)0)>=0)throw new IOException("Invalid SOCKS4a hostname");
     address=IPAddress.Parse("0.0.0.1");
    } else {
     IAsyncResult lookup=Dns.BeginGetHostAddresses(host,null,null);
     using(lookup.AsyncWaitHandle)if(!lookup.AsyncWaitHandle.WaitOne(4000))throw new TimeoutException("SOCKS4 name lookup timed out");
     address=Array.Find(Dns.EndGetHostAddresses(lookup),ip=>ip.AddressFamily==AddressFamily.InterNetwork);
    }
   }
   if(address!=null&&address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
   if(address==null||address.AddressFamily!=AddressFamily.InterNetwork)throw new IOException("SOCKS4/4a requires IPv4");
   byte[] ipBytes=address.GetAddressBytes();
   if(name==null&&ipBytes[0]==0&&ipBytes[1]==0&&ipBytes[2]==0)throw new IOException("Invalid SOCKS4 destination");
   byte[] user=Encoding.UTF8.GetBytes(Uri.UnescapeDataString(proxy.UserInfo));
   using(var request=new MemoryStream()) {
    request.Write(new byte[]{4,1,(byte)(port>>8),(byte)port},0,4);
    request.Write(ipBytes,0,ipBytes.Length);request.Write(user,0,user.Length);request.WriteByte(0);
    if(name!=null){request.Write(name,0,name.Length);request.WriteByte(0);}
    byte[] bytes=request.ToArray();
    stream.Write(bytes,0,bytes.Length);
   }
   byte[] reply=new byte[8];Socks5Transport.ReadExact(stream,reply,reply.Length);
   if(reply[0]!=0||reply[1]!=90)throw new IOException("SOCKS4/4a CONNECT rejected");
  }
 }
 internal sealed class PublicProxyProbe {
  internal static readonly PublicProxyProbe AlreadyChecked=new PublicProxyProbe(false,"маршрут уже проверен");
  internal readonly bool Responded;
  internal readonly string Failure;
  internal PublicProxyProbe(bool responded,string failure) {Responded=responded;Failure=failure;}
 }

 internal sealed class PublicProxyScan {
  readonly IList<Uri> _candidates;
  readonly PublicProxyProbe[] _results;
  readonly int _offset;
  readonly IEnumerable<int> _recent;
  internal readonly int SelectedNumber, Total, Checked, Passed, Responded, Skipped;
  internal string Proxy {get {return SelectedNumber==0?null:Address(SelectedNumber);}}
  internal string Address(int number) {return _candidates[number-1].GetLeftPart(UriPartial.Authority);}
  internal IEnumerable<int> OtherPassedNumbers() {
   foreach(int i in _recent) {
    int number=_offset+i+1;
    if(_results[i]!=null&&_results[i].Failure==null&&number!=SelectedNumber)yield return number;
   }
  }
  internal int NumberOf(string proxy) {
   for(int i=0;i<_results.Length;i++) {
    int number=_offset+i+1;
    if(_results[i]!=null&&_results[i].Responded&&Address(number)==proxy)return number;
   }
   return 0;
  }

  internal PublicProxyScan(IList<Uri> candidates,PublicProxyProbe[] results,int offset,int selectedNumber,int[] recent=null) {
   _candidates=candidates;
   _results=(PublicProxyProbe[])results.Clone();
   _offset=offset;
   _recent=recent??Enumerable.Range(0,results.Length);
   SelectedNumber=selectedNumber;
   Total=candidates.Count;
   foreach(var result in _results) {
    if(result==null)continue;
    if(result==PublicProxyProbe.AlreadyChecked){Skipped++;continue;}
    Checked++;
    if(result.Responded)Responded++;
    if(result.Failure==null)Passed++;
   }
  }

  internal IEnumerable<int> RespondedNumbers() {
   for(int i=0;i<_results.Length;i++)
    if(_results[i]!=null&&_results[i].Responded)yield return _offset+i+1;
  }

  internal IEnumerable<int> RecentRespondedNumbers() {
   foreach(int i in _recent)
    if(_results[i]!=null&&_results[i].Responded)yield return _offset+i+1;
  }

  internal IEnumerable<int> RecentCheckedNumbers() {
   foreach(int i in _recent)
    if(_results[i]!=null&&_results[i]!=PublicProxyProbe.AlreadyChecked)yield return _offset+i+1;
  }

  internal string Summary(int connectedNumber=0) {
   string summary="В списке "+Total+" · проверено "+Checked+"/"+_results.Length+" · ответили "+Responded+
    " · HTTPS прошли "+Passed+" · без ответа "+(Checked-Responded);
   if(connectedNumber!=0)return summary+" · подключён №"+connectedNumber;
   return SelectedNumber==0?summary:summary+" · выбран №"+SelectedNumber;
  }

  internal string Details(int connectedNumber=0) {
   var report=new StringBuilder(Summary(connectedNumber));
   if(Responded>Passed)report.Append("\r\nОтветили, но не прошли проверку: ").Append(Responded-Passed).Append('.');
   if(Total>_results.Length)report.Append("\r\nПроверяем адреса №").Append(_offset+1).Append("–").Append(_offset+_results.Length)
    .Append(". Повторный поиск проверит следующую группу.");
   for(int i=0;i<_results.Length;i++) {
    if(_results[i]==null)continue;
    int number=_offset+i+1;
    report.Append("\r\n№").Append(number).Append(" — ");
    if(number==connectedNumber)report.Append("прошёл, подключён");
    else if(connectedNumber==0&&number==SelectedNumber)report.Append("прошёл, выбран для подключения");
    else report.Append(_results[i].Failure??"прошёл");
   }
   return report.ToString();
  }
 }

 internal sealed class PublicProxySearch {
  const int Parallelism=16;
  readonly IList<Uri> candidates;
  readonly PublicProxyProbe[] results;
  int scanned,checkedCount,responded,passed;

  internal PublicProxySearch(IList<Uri> candidates) {
   this.candidates=candidates;
   results=new PublicProxyProbe[candidates.Count];
  }

  internal bool HasRemaining {get {return scanned<results.Length;}}
  internal PublicProxyScan Snapshot() {return new PublicProxyScan(candidates,results,0,0);}

  internal PublicProxyScan Next(Func<Uri,CancellationToken,PublicProxyProbe> verify,IProgress<string> progress,CancellationToken token) {
   return Scan(verify,progress,token,false);
  }

  internal PublicProxyScan NextBatch(Func<Uri,CancellationToken,PublicProxyProbe> verify,IProgress<string> progress,CancellationToken token) {
   return Scan(verify,progress,token,true);
  }

  PublicProxyScan Scan(Func<Uri,CancellationToken,PublicProxyProbe> verify,IProgress<string> progress,CancellationToken token,bool singleBatch) {
   var gate=new object();
   int selected=0;
   int[] batch=new int[0];
   var clock=System.Diagnostics.Stopwatch.StartNew();
   if(progress!=null)progress.Report(Summary());
   while(HasRemaining&&selected==0) {
    token.ThrowIfCancellationRequested();
    int width=singleBatch?8:Parallelism;
    batch=Enumerable.Range(0,results.Length).Where(index=>results[index]==null).Take(width).ToArray();
    AutomaticAiRoute.RunProbeWave(batch.Length,width,token,(slot,attempt,found)=>{
     int index=batch[slot];
     var result=PublicProxyCandidates.ProbeCandidate(candidates[index],verify,attempt);
     lock(gate) {
      attempt.ThrowIfCancellationRequested();
      results[index]=result;
      scanned++;
      if(result==PublicProxyProbe.AlreadyChecked)return;
      checkedCount++;
      if(result.Responded)responded++;
      if(result.Failure==null) {
       passed++;
       if(selected==0)selected=index+1;
       found();
      }
      if(progress!=null&&clock.ElapsedMilliseconds>=250) {
       progress.Report(Summary());
       clock.Restart();
      }
     }
    });
    if(singleBatch)break;
   }
   if(progress!=null)progress.Report(Summary());
   return new PublicProxyScan(candidates,results,0,selected,batch);
  }

  string Summary() {
   return "Публичные прокси · проверено "+checkedCount+"/"+results.Length+" · ответили "+responded+
    " · HTTPS прошли "+passed+" · без ответа "+(checkedCount-responded);
  }
 }

 internal static class PublicProxyCandidates {
  const string Source = "https://raw.githubusercontent.com/ProxyScrape/free-proxy-list/main/proxies/protocols/https/data.txt";
  const string Mirror = "https://cdn.jsdelivr.net/gh/ProxyScrape/free-proxy-list@main/proxies/protocols/https/data.txt";
  const string GeminiHost = "gemini.google.com";
  const int BatchSize = 12;
  static int _batch;
  static readonly string[] OtherHosts = {"github.com","chatgpt.com"};

  static bool IsPublicIpv4(IPAddress address) {
   if(address.AddressFamily!=AddressFamily.InterNetwork)return false;
   byte[] b=address.GetAddressBytes();
   return b[0]!=0 && b[0]!=10 && b[0]!=127 && b[0]<224 &&
     !(b[0]==100 && b[1]>=64 && b[1]<=127) &&
     !(b[0]==169 && b[1]==254) && !(b[0]==172 && b[1]>=16 && b[1]<=31) &&
     !(b[0]==192 && (b[1]==168 || (b[1]==0 && (b[2]==0 || b[2]==2)) ||
        (b[1]==88 && b[2]==99))) &&
     !(b[0]==198 && (b[1]==18 || b[1]==19 || (b[1]==51 && b[2]==100))) &&
     !(b[0]==203 && b[1]==0 && b[2]==113);
  }

  static string Probe(Uri candidate,string host,out bool responded,CancellationToken token) {
   responded=false;
   token.ThrowIfCancellationRequested();
   try {
    using(var tcp=new TcpClient(AddressFamily.InterNetwork))
    using(token.Register(tcp.Close))
    using(var deadline=new System.Threading.Timer(_=>tcp.Close(),null,6000,System.Threading.Timeout.Infinite)) {
     var pending=tcp.BeginConnect(IPAddress.Parse(candidate.Host),candidate.Port,null,null);
     using(var completed=pending.AsyncWaitHandle) {
      int signaled=WaitHandle.WaitAny(new[]{completed,token.WaitHandle},2500);
      token.ThrowIfCancellationRequested();
      if(signaled==WaitHandle.WaitTimeout)return "нет ответа TCP";
      tcp.EndConnect(pending);
     }
     using(var stream=tcp.GetStream()) {
      stream.ReadTimeout=2500;
      stream.WriteTimeout=2500;
      byte[] request=Encoding.ASCII.GetBytes("CONNECT "+host+":443 HTTP/1.1\r\nHost: "+host+":443\r\n\r\n");
      stream.Write(request,0,request.Length);
      byte[] reply=new byte[4096];
      int length=LocalProxyBridge.ReadConnectResponse(stream,reply);
      int status=LocalProxyBridge.ConnectStatus(Encoding.ASCII.GetString(reply,0,length));
      responded=true;
      if(status!=200)return "прокси ответил HTTP "+status;
      using(var tls=TlsDiagnostics.Connect(stream,host,"public-proxy",2500))
       return tls.IsAuthenticated?null:"TLS до сервиса не подтверждён";
     }
    }
   } catch(AuthenticationException) {return "TLS до сервиса не подтверждён";}
   catch(EndOfStreamException) {return responded?"соединение оборвалось после CONNECT":"прокси закрыл соединение без ответа CONNECT";}
   catch(InvalidDataException) {return "некорректный ответ CONNECT";}
   catch(ObjectDisposedException) {return "истёк тайм-аут проверки";}
   catch(SocketException error) {return NetworkFailure(error);}
   catch(IOException error) {
    var socket=error.InnerException as SocketException;
    return socket==null?"соединение оборвалось":NetworkFailure(socket);
   }
  }

  static string NetworkFailure(SocketException error) {
   switch(error.SocketErrorCode) {
    case SocketError.TimedOut: return "истёк тайм-аут";
    case SocketError.ConnectionRefused: return "соединение отклонено";
    case SocketError.Interrupted:
    case SocketError.OperationAborted: return "истёк тайм-аут проверки";
    default: return "соединение оборвалось";
   }
  }

  static List<Uri> Download(string source,CancellationToken token) {
   token.ThrowIfCancellationRequested();
   var request=(HttpWebRequest)WebRequest.Create(source);
   request.AllowAutoRedirect=false;
   request.Timeout=7000;
   request.ReadWriteTimeout=3000;
   request.Proxy=null;
   var candidates=new List<Uri>();
   using(token.Register(request.Abort))
   using(var response=(HttpWebResponse)request.GetResponse())
   using(var input=response.GetResponseStream())
   using(var body=new MemoryStream()) {
    if(response.StatusCode!=HttpStatusCode.OK)throw new IOException("ProxyScrape не вернул список.");
    byte[] buffer=new byte[4096];
    int read;
    var watch=System.Diagnostics.Stopwatch.StartNew();
    while((read=input.Read(buffer,0,buffer.Length))>0) {
     if(body.Length+read>131072||watch.ElapsedMilliseconds>7000)throw new IOException("Превышен лимит загрузки списка.");
     body.Write(buffer,0,read);
    }
    token.ThrowIfCancellationRequested();
    var seen=new HashSet<string>();
    foreach(string line in Encoding.ASCII.GetString(body.ToArray()).Split('\n')) {
     string value=line.Trim();
     Uri uri;
     IPAddress ip;
     if(!UpstreamProxyDiagnostics.TryParse(value,out uri)||uri.Scheme!="http"||uri.UserInfo.Length!=0||
         !IPAddress.TryParse(uri.Host,out ip)||!IsPublicIpv4(ip)||!seen.Add(uri.Authority))continue;
     candidates.Add(uri);
    }
   }
   if(candidates.Count==0)throw new InvalidDataException("В списке нет допустимых адресов.");
   return candidates;
  }

  internal static List<Uri> LoadCandidates(CancellationToken token=default(CancellationToken),
   Func<string,CancellationToken,List<Uri>> download=null) {
   token.ThrowIfCancellationRequested();
   var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
   var sourceToken=lifetime.Token;
   var fetch=download??Download;
   lifetime.CancelAfter(8500);
   var tasks=Array.ConvertAll(new[]{Source,Mirror},source=>Task.Run(()=>LoadSource(source,fetch,sourceToken)));
   var pending=new List<Task<List<Uri>>>(tasks);
   try {
    while(pending.Count>0) {
     int ready=Task.WaitAny(pending.ToArray(),Timeout.Infinite,sourceToken);
     var finished=pending[ready];
     pending.RemoveAt(ready);
     var candidates=finished.GetAwaiter().GetResult();
     if(candidates!=null&&candidates.Count>0)return candidates;
    }
   } catch(OperationCanceledException) {
    token.ThrowIfCancellationRequested();
   } finally {
    lifetime.Cancel();
    Task.WhenAll(tasks).ContinueWith(finished=>{
     if(finished.Exception!=null)Logger.Trace("[Public proxy] "+finished.Exception.GetBaseException().GetType().Name);
     lifetime.Dispose();
    },TaskScheduler.Default);
   }
   token.ThrowIfCancellationRequested();
   throw new IOException("Список ProxyScrape недоступен через GitHub и jsDelivr.");
  }

  static List<Uri> LoadSource(string source,Func<string,CancellationToken,List<Uri>> download,CancellationToken token) {
   try {return download(source,token);}
   catch(WebException error) {
    if(!token.IsCancellationRequested)Logger.Log("[Public proxy] "+new Uri(source).Host+" download: "+error.Status);
   }
   catch(IOException error) {Logger.Log("[Public proxy] "+new Uri(source).Host+" download: "+error.GetType().Name);}
   catch(InvalidDataException) {Logger.Log("[Public proxy] "+new Uri(source).Host+" returned no valid addresses.");}
   return null;
  }

  internal static PublicProxyScan Scan(IList<Uri> candidates,int offset,Func<Uri,PublicProxyProbe> verify,
   IProgress<PublicProxyScan> progress,CancellationToken token) {
   var results=new PublicProxyProbe[Math.Min(candidates.Count-offset,BatchSize)];
   int selected=0;
   if(progress!=null)progress.Report(new PublicProxyScan(candidates,results,offset,selected));
   ProbeRange(candidates,offset,offset+results.Length,4,verify,token,(index,result)=>{
    results[index-offset]=result;
    if(result.Failure==null&&selected==0)selected=index+1;
    if(progress!=null)progress.Report(new PublicProxyScan(candidates,results,offset,selected));
   });
   return new PublicProxyScan(candidates,results,offset,selected);
  }

  internal static void ProbeRange(IList<Uri> candidates,int start,int end,int parallelism,Func<Uri,PublicProxyProbe> verify,
   CancellationToken token,Action<int,PublicProxyProbe> record) {
   var gate=new object();
   Parallel.For(start,end,new ParallelOptions{MaxDegreeOfParallelism=parallelism,CancellationToken=token},index=>{
    var result=ProbeCandidate(candidates[index],(candidate,attempt)=>verify(candidate),token);
    token.ThrowIfCancellationRequested();
    lock(gate)record(index,result);
   });
  }

  internal static PublicProxyProbe ProbeCandidate(Uri candidate,Func<Uri,CancellationToken,PublicProxyProbe> verify,CancellationToken token) {
   try {return verify(candidate,token);}
   catch(TimeoutException) {return new PublicProxyProbe(false,"истёк тайм-аут");}
   catch(SocketException error) {return new PublicProxyProbe(false,NetworkFailure(error));}
   catch(IOException) {return new PublicProxyProbe(false,"соединение оборвалось");}
   catch(AuthenticationException) {return new PublicProxyProbe(false,"TLS не подтверждён");}
  }

  static PublicProxyScan ScanManualBatch(Func<Uri,PublicProxyProbe> verify,IProgress<PublicProxyScan> progress,CancellationToken token) {
   var candidates=LoadCandidates(token);
   uint batch=unchecked((uint)(System.Threading.Interlocked.Increment(ref _batch)-1));
   int groups=(candidates.Count+BatchSize-1)/BatchSize;
   return Scan(candidates,(int)(batch%(uint)groups)*BatchSize,verify,progress,token);
  }

  internal static PublicProxyScan Find(bool requireGemini,IProgress<PublicProxyScan> progress,CancellationToken token,Predicate<Uri> allowed=null) {
   string[] hosts=requireGemini?new[]{GeminiHost}:OtherHosts;
   return ScanManualBatch(candidate=>{
    if(allowed!=null&&!allowed(candidate))return PublicProxyProbe.AlreadyChecked;
    var failures=new List<string>(hosts.Length);
    bool responded=false;
    foreach(string host in hosts) {
     bool answered;
     string failure=Probe(candidate,host,out answered,token);
     token.ThrowIfCancellationRequested();
     responded|=answered;
     if(failure==null)return new PublicProxyProbe(true,null);
     failures.Add(host+" · "+failure);
    }
    return new PublicProxyProbe(responded,string.Join(" / ",failures));
   },progress,token);
  }

 }

 public static class UpstreamProxyDiagnostics {
  internal static bool IsSocks4(Uri proxy) {return proxy.Scheme=="socks4"||proxy.Scheme=="socks4a";}
  internal static bool IsSocks(Uri proxy) {return IsSocks4(proxy)||proxy.Scheme=="socks5"||proxy.Scheme=="socks5h"||proxy.Scheme=="socks5s";}
  internal static bool UsesTls(Uri proxy) {return proxy.Scheme=="https"||proxy.Scheme=="socks5s";}
  internal static void ConnectSocks(Stream stream,Uri proxy,string host,int port) {
   if(IsSocks4(proxy))Socks4Transport.Connect(stream,proxy,host.Trim('[',']'),port);
   else Socks5Transport.Connect(stream,proxy,host,port);
  }
  public static bool IsDnsEndpointMistakenForProxy(string value) {
   if (string.IsNullOrWhiteSpace(value)) return false;
   Uri proxy;if(!Uri.TryCreate(value.Trim(),UriKind.Absolute,out proxy))return false;
   string host=proxy.IdnHost.TrimEnd('.').ToLowerInvariant();
   return host=="dns.dagami.ru" || host=="dns.magicdns.ru" || host==DnsProviders.MagicDnsHost || host=="dns.comss.one" || host=="dns.geohide.ru" || host=="dns.xbox-dns.ru" || host=="dns.malw.link";
  }

  public static bool TryParse(string value,out Uri proxy) {
   proxy=null;
   if(string.IsNullOrWhiteSpace(value)||!Uri.TryCreate(value.Trim(),UriKind.Absolute,out proxy)||
      string.IsNullOrEmpty(proxy.Host)||(proxy.AbsolutePath!="/"&&proxy.AbsolutePath!="")||
      !value.Trim().Contains("://")||value.Trim().TrimEnd('/').EndsWith(":",StringComparison.Ordinal)||
      value.IndexOfAny(new[]{'?','#'})>=0||proxy.Port==0)return false;
   if(!IsSocks(proxy))return proxy.Scheme=="http"||proxy.Scheme=="https";
   if(IsSocks4(proxy)&&!Socks4Transport.ValidUser(proxy))return false;
   if(proxy.Port<0)proxy=new UriBuilder(proxy){Port=1080}.Uri;
   return true;
  }
  public static string StatusMessage(int status) {
   if(status>=200&&status<300)return "Прокси принял CONNECT к www.googleapis.com:443. Вход в аккаунт и ответ модели не проверены.";
   if(status==407)return "Прокси отклонил авторизацию (HTTP 407). Проверьте логин, пароль и состояние доступа у провайдера прокси.";
   if(status==403)return "Прокси запретил CONNECT к www.googleapis.com:443 (HTTP 403). Проверьте ограничения прокси; это не ответ аккаунта Google.";
   return "Прокси не выполнил CONNECT к www.googleapis.com:443 (HTTP "+status+"). Проверьте доступность и ограничения прокси; запрос к аккаунту Google не отправлялся.";
  }
  // Probe the upstream itself: Smart DNS must not mask failed proxy authentication.
  // No account tokens, OAuth codes or application requests are read or replayed.
  public static ProxyProbeResult Check(string value,int timeoutMilliseconds=8000) {
   Uri proxy;
   if(!TryParse(value,out proxy))
    return new ProxyProbeResult{Message="Укажите адрес HTTP, HTTPS, SOCKS4/4a, SOCKS5 или SOCKS5 поверх TLS без пути и параметров."};
   try {
    using(var client=new TcpClient()) {
     var pending=client.BeginConnect(proxy.IdnHost.Trim('[',']'),proxy.Port,null,null);
     using(pending.AsyncWaitHandle){if(!pending.AsyncWaitHandle.WaitOne(timeoutMilliseconds))throw new TimeoutException();client.EndConnect(pending);}
     Stream stream=client.GetStream();stream.ReadTimeout=timeoutMilliseconds;stream.WriteTimeout=timeoutMilliseconds;
     if(UsesTls(proxy))stream=TlsDiagnostics.Connect(stream,proxy.IdnHost,proxy.Scheme+"-proxy",timeoutMilliseconds);
     if(IsSocks(proxy)) { using(stream){ConnectSocks(stream,proxy,"www.googleapis.com",443);return new ProxyProbeResult{Available=true,Status=200,Message="Прокси принял соединение к www.googleapis.com:443. TLS до сервиса, вход и ответ модели не проверены."};} }
     using(stream) {
      string request="CONNECT www.googleapis.com:443 HTTP/1.1\r\nHost: www.googleapis.com:443\r\n";
      if(!string.IsNullOrEmpty(proxy.UserInfo))request+="Proxy-Authorization: Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(proxy.UserInfo)))+"\r\n";
      byte[] bytes=Encoding.ASCII.GetBytes(request+"\r\n");stream.Write(bytes,0,bytes.Length);stream.Flush();
      byte[] response=new byte[16384];int length=LocalProxyBridge.ReadConnectResponse(stream,response);
      int status=LocalProxyBridge.ConnectStatus(Encoding.ASCII.GetString(response,0,length));
      return new ProxyProbeResult{Available=status>=200&&status<300,Status=status,Message=StatusMessage(status)};
     }
    }
   }catch(AuthenticationException error){return new ProxyProbeResult{Message=error.Message};}
   catch(Exception error){return new ProxyProbeResult{Message="Прокси не прошёл проверку CONNECT ("+error.GetType().Name+"). Проверьте адрес, порт и доступность сервера."};}
  }
 }

 public sealed class VpnCompatibilityReport {
  public bool HasActiveVpn {get;set;}
  public bool HasFakeIpDns {get;set;}
  public bool HasProxyLoop {get;set;}
  public string[] ActiveVpnAdapters {get;set;}
  public int[] LocalVpnPorts {get;set;}
  public string StatusBadge {get;set;}
  public string DetailedReport {get;set;}
 }

 public static class VpnDiagnostics {
  static readonly string[] VpnMarkers=new[]{
   "wintun","wireguard","amnezia","tap-windows","openvpn","sing-tun","nekoray","mihomo",
   "clash","outline","tailscale","zerotier","radmin","hamachi","vpn","tun","tap","warp","v2ray","xray","hiddify"
  };
  static readonly int[] KnownLocalVpnPorts=new[]{10808,10809,2080,2081,7890,7891,1080};

  public static bool IsVirtualVpnAdapter(string name,string description,NetworkInterfaceType type) {
   if(type==NetworkInterfaceType.Ppp||type==NetworkInterfaceType.Tunnel)return true;
   string combined=((name??"")+" "+(description??"")).ToLowerInvariant();
   foreach(string marker in VpnMarkers)if(combined.Contains(marker))return true;
   return false;
  }

  public static bool IsFakeIpAddress(IPAddress address) {
   if(address==null||address.AddressFamily!=AddressFamily.InterNetwork)return false;
   byte[] b=address.GetAddressBytes();
   return (b[0]==198&&(b[1]==18||b[1]==19))||(b[0]==100&&(b[1]>=64&&b[1]<=127));
  }

  public static VpnCompatibilityReport Inspect(string configuredProxy,int bridgePort,bool checkDns=true) {
   var vpnAdapters=new List<string>();
   try {
    foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
     if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
     if(IsVirtualVpnAdapter(nic.Name,nic.Description,nic.NetworkInterfaceType))
      vpnAdapters.Add(nic.Name+(string.IsNullOrEmpty(nic.Description)?"":" ("+nic.Description+")"));
    }
   } catch {}

   var localPorts=new List<int>();
   try {
    var listeners=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
    foreach(int port in KnownLocalVpnPorts) {
     if(port==bridgePort)continue;
     foreach(var ep in listeners)if(ep.Port==port){if(!localPorts.Contains(port))localPorts.Add(port);break;}
    }
   } catch {}

   bool loop=false;
   Uri parsed;
   if(UpstreamProxyDiagnostics.TryParse(configuredProxy,out parsed)&&bridgePort>0&&LocalProxyBridge.IsBridgeEndpoint(parsed,bridgePort))
    loop=true;

   bool fakeIp=false;
   string sampleResolved=null;
   if(checkDns) {
    try {
     var addresses=Dns.GetHostAddresses("cloudcode-pa.googleapis.com");
     foreach(var addr in addresses) {
      if(sampleResolved==null)sampleResolved=addr.ToString();
      if(IsFakeIpAddress(addr)){fakeIp=true;sampleResolved=addr.ToString();break;}
     }
    } catch {}
   }

   bool hasVpn=vpnAdapters.Count>0||localPorts.Count>0;
   string badge=loop?"VPN/Прокси: петля портов":
    fakeIp?"VPN активен (Fake-IP обходится через DoH)":
    hasVpn?"VPN: совместим ("+(vpnAdapters.Count>0?vpnAdapters[0].Split('(')[0].Trim():"порт "+localPorts[0])+")":
    "VPN: не обнаружен (прямой режим)";

   var report=new StringBuilder();
   report.AppendLine("[Проверка совместимости с VPN и внешними прокси]");
   report.AppendLine("Активные TUN/VPN-интерфейсы: "+(vpnAdapters.Count==0?"не обнаружены":string.Join(", ",vpnAdapters.ToArray())));
   report.AppendLine("Локальные порты VPN-клиентов (v2rayN/Nekoray/Clash): "+(localPorts.Count==0?"не обнаружены":string.Join(", ",localPorts.ConvertAll(p=>p.ToString()).ToArray())));
   if(loop)report.AppendLine("ВНИМАНИЕ: Адрес прокси указывает на собственный локальный мост Dagami (порт "+bridgePort+"). Измените порт прокси.");
   if(fakeIp)report.AppendLine("Обнаружен перехват системного DNS режимом Fake-IP ("+sampleResolved+"). Шифрованный DNS Dagami (DoH/DoT) обходит Fake-IP и возвращает реальные адреса Google/AI.");
   else if(sampleResolved!=null)report.AppendLine("Системный DNS для cloudcode-pa.googleapis.com: "+sampleResolved+" (без Fake-IP).");
   report.AppendLine("Защита адаптеров: виртуальные TUN-интерфейсы VPN исключены из автовыбора при смене DNS всей сети.");

   return new VpnCompatibilityReport {
    HasActiveVpn=hasVpn,
    HasFakeIpDns=fakeIp,
    HasProxyLoop=loop,
    ActiveVpnAdapters=vpnAdapters.ToArray(),
    LocalVpnPorts=localPorts.ToArray(),
    StatusBadge=badge,
    DetailedReport=report.ToString().TrimEnd()
   };
  }
 }
}
