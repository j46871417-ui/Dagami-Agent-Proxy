using System;
using System.Threading.Tasks;
using System.IO;
using System.Net.Sockets;

namespace DevProxyApp {
 internal sealed class HttpsProxyFailover {
  static readonly TimeSpan FailureWindow=TimeSpan.FromSeconds(30);
  static readonly TimeSpan ReservePeriod=TimeSpan.FromSeconds(60);
  readonly object sync=new object();
  readonly Func<DateTime> clock;
  int failures;
  DateTime lastFailure,reserveUntil;

  internal Uri Endpoint { get; private set; }

  internal HttpsProxyFailover(Uri endpoint,Func<DateTime> clock=null) {
   Endpoint=endpoint;
   this.clock=clock??(()=>DateTime.UtcNow);
  }

  internal bool IsUsingReserve {
   get { lock(sync)return clock()<reserveUntil; }
  }

  internal T Open<T>(Func<T> primary,Func<T> reserve) {
   if(IsUsingReserve)return reserve();
   try {
    T result=primary();
    PrimaryAnswered();
    return result;
   } catch(Exception error) {
    if(!IsNetworkFailure(error)){
     PrimaryAnswered();
     throw;
    }
    if(!UseReserveAfterFailure())throw;
   }
   return reserve();
  }

  void PrimaryAnswered() {
   lock(sync) {
    if(clock()>=reserveUntil) {
     failures=0;
     reserveUntil=DateTime.MinValue;
    }
   }
  }

  bool UseReserveAfterFailure() {
   lock(sync) {
    DateTime now=clock();
    if(now<reserveUntil)return true;
    failures=now-lastFailure>FailureWindow?1:failures+1;
    lastFailure=now;
    if(failures<2&&reserveUntil==DateTime.MinValue)return false;
    reserveUntil=now+ReservePeriod;
    Logger.Trace("[Proxy] Сетевой сбой основного маршрута. Новые туннели используют HTTPS-резерв.");
    return true;
   }
  }

  static bool IsNetworkFailure(Exception error) {
   var refusal=error as UpstreamConnectException;
   if(refusal!=null)return refusal.Status==502||refusal.Status==503||refusal.Status==504;
   var socks=error as SocksConnectException;
   if(socks!=null)return socks.Status>=3&&socks.Status<=6;
   if(error is TimeoutException||error is EndOfStreamException)return true;
   var socket=error as SocketException;
   if(socket!=null)switch(socket.SocketErrorCode) {
    case SocketError.ConnectionRefused: case SocketError.ConnectionReset: case SocketError.ConnectionAborted:
    case SocketError.TimedOut: case SocketError.NetworkUnreachable: case SocketError.NetworkDown: case SocketError.NetworkReset:
    case SocketError.HostUnreachable: case SocketError.HostDown: case SocketError.HostNotFound: case SocketError.TryAgain:
     return true;
   }
   return error is IOException&&error.InnerException!=null&&IsNetworkFailure(error.InnerException);
  }
 }

 // One shared, bounded probe per bridge. It verifies a transport, never an
 // account's region, model access or the availability of every AI service.
 public sealed class RouteHealth {
  readonly object sync=new object(); Task<bool> pending; DateTime checkedAt;
  public bool Check(Func<bool> probe,int waitMilliseconds=12000) {
   Task<bool> current;
   lock(sync) {
    if(pending==null||(pending.IsCompleted&&DateTime.UtcNow-checkedAt>TimeSpan.FromSeconds(20))) {
     pending=Task.Run(()=>{try{return probe();}catch{return false;}});
     checkedAt=DateTime.UtcNow;
    }
    current=pending;
   }
   return current.Wait(waitMilliseconds)&&current.Result;
  }
 }
}
