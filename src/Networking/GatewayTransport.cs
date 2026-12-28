using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;

namespace DevProxyApp {
 internal sealed class GatewayConnection {
  internal readonly TcpClient Client;internal readonly Stream Stream;
  internal GatewayConnection(TcpClient client,Stream stream){Client=client;Stream=stream;}
 }
 internal static class GatewayTransport {
  static readonly object HealthSync = new object();
  static readonly Dictionary<string, EndpointState> EndpointHealth = new Dictionary<string, EndpointState>(StringComparer.OrdinalIgnoreCase);
  static string _preferredAuthorityKey;
  static string _preferredHost;

  sealed class EndpointState {
   public int Failures;
   public DateTime CooldownUntilUtc;
  }

  internal static void ResetHealth() {
   lock (HealthSync) {
    EndpointHealth.Clear();
    _preferredAuthorityKey = null;
    _preferredHost = null;
   }
  }

  static string HealthKey(string authority, string host) {
   return (authority ?? "") + "|" + (host ?? "");
  }

  internal static void RecordSuccess(string authority, string host) {
   lock (HealthSync) {
    EndpointHealth.Remove(HealthKey(authority, host));
    _preferredAuthorityKey = authority;
    _preferredHost = host;
   }
  }

  internal static void RecordFailure(string authority, string host) {
   lock (HealthSync) {
    string key = HealthKey(authority, host);
    EndpointState state;
    if (!EndpointHealth.TryGetValue(key, out state)) {
     state = new EndpointState();
     EndpointHealth[key] = state;
    }
    state.Failures = Math.Min(3, state.Failures + 1);
    int seconds = 15 * (1 << (state.Failures - 1)); // 15s, 30s, 60s
    state.CooldownUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
    if (string.Equals(_preferredAuthorityKey, authority, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_preferredHost, host, StringComparison.OrdinalIgnoreCase)) {
     _preferredHost = null;
    }
   }
  }

  internal static string[] OrderedCandidates(Uri address) {
   var baseList = Candidates(address);
   if (baseList.Length <= 1) return baseList;
   string authority = address.Authority;
   var now = DateTime.UtcNow;
   var healthy = new List<string>(baseList.Length);
   var cooling = new List<string>(baseList.Length);
   string preferred;
   lock (HealthSync) {
    preferred = string.Equals(_preferredAuthorityKey, authority, StringComparison.OrdinalIgnoreCase) ? _preferredHost : null;
    foreach (string host in baseList) {
     EndpointState state;
     if (EndpointHealth.TryGetValue(HealthKey(authority, host), out state) && state.CooldownUntilUtc > now)
      cooling.Add(host);
     else
      healthy.Add(host);
    }
   }
   if (preferred != null) {
    int idx = healthy.FindIndex(h => string.Equals(h, preferred, StringComparison.OrdinalIgnoreCase));
    if (idx > 0) {
     healthy.RemoveAt(idx);
     healthy.Insert(0, preferred);
    }
   }
   healthy.AddRange(cooling);
   return healthy.ToArray();
  }

  internal static string[] Candidates(Uri address) {
   // Control-plane may use a different country. Proxy data never falls back to RU.
   if(address.Authority.Equals("test-dns.dagami.ru:9443",StringComparison.OrdinalIgnoreCase))
    return new[]{address.IdnHost,"179.254.186.80","31.76.52.235","150.241.83.174"};
   if(address.IdnHost.Equals("private.dagami.best",StringComparison.OrdinalIgnoreCase)&&address.Port==443)
    return new[]{address.IdnHost,"195.209.211.194","48.102.164.96"};
   return new[]{address.IdnHost};
  }
  internal static GatewayConnection TryCandidates(IEnumerable<string> hosts,Func<string,TcpClient> dial,Func<TcpClient,Stream> secure) {
   return TryCandidatesCore(hosts,dial,secure,client=>client.Close(),null);
  }

  static GatewayConnection TryCandidatesCore(IEnumerable<string> hosts,Func<string,TcpClient> dial,
   Func<TcpClient,Stream> secure,Action<TcpClient> close,string authority) {
   Exception last=null;
   foreach(string host in hosts) {
    TcpClient client=null;
    string phase="TCP";
    try {
     client=dial(host);phase="TLS";
     var stream=secure(client);
     if(authority!=null)RecordSuccess(authority,host);
     return new GatewayConnection(client,stream);
    }
    catch(Exception failure) {
     if(client!=null)close(client);
     if(!(failure is IOException)&&!(failure is SocketException)&&!(failure is AuthenticationException)&&!(failure is TimeoutException))throw;
     if(authority!=null)RecordFailure(authority,host);
     Logger.Log("[Gateway] endpoint="+host+" phase="+phase+" error="+failure.GetType().Name);
     last=failure;
    }
   }
   throw new IOException("Не удалось подключиться к шлюзу прокси. Попробуйте другую сеть. Подробности записаны в журнале.",last);
  }
  internal static GatewayConnection Open(Uri address,string phase,int timeout,
   Action<TcpClient> track=null,Action<TcpClient> release=null) {
   var clock=Stopwatch.StartNew();
   Action<TcpClient> close=release??(client=>client.Close());
   Func<int> remaining=()=>{int value=timeout-(int)clock.ElapsedMilliseconds;if(value<=0)throw new TimeoutException("Истекло время подключения к шлюзу.");return value;};
   return TryCandidatesCore(OrderedCandidates(address),host=> {
    var client=new TcpClient {NoDelay=true};
    try {
     // TcpClient.Close clears its socket reference. Retain the socket for
     // pending operations so concurrent bridge disposal raises cancellation.
     var socket=client.Client;
     if(track!=null)track(client);
     var connect=socket.BeginConnect(host,address.Port,null,null);
     using(connect.AsyncWaitHandle)if(!connect.AsyncWaitHandle.WaitOne(Math.Min(2500,remaining())))throw new TimeoutException("TCP шлюза не отвечает.");
     socket.EndConnect(connect);return client;
    }catch{close(client);throw;}
   },client=>TlsDiagnostics.Connect(client.GetStream(),address.IdnHost,phase,Math.Min(3500,remaining())),close,address.Authority);
  }
 }
}
