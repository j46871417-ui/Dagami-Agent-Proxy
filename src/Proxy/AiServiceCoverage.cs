using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace DevProxyApp {
 internal sealed class AiServiceCoverage {
  internal readonly string[] Failures;

  internal AiServiceCoverage(string[] failures) {Failures=failures;}

  internal int Count {get {return Failures.Count(failure=>failure==null);}}
  internal bool AllPassed {get {return Count==Failures.Length;}}

  internal bool Preserves(AiServiceCoverage previous) {
   return !previous.Failures.Where((failure,index)=>failure==null&&Failures[index]!=null).Any();
  }

  internal string Summary {get {return Count+" из "+Failures.Length+" прошли HTTPS-проверку";}}
  internal string PassedServices {get {
   return string.Join(", ",AutomaticAiRoute.Services.Where((service,index)=>Failures[index]==null));
  }}
  internal string Details {get {
   return string.Join("\r\n",AutomaticAiRoute.Services.Select((service,index)=>
    service+" · "+(Failures[index]==null?"доступен":BugReports.Clean(Failures[index]))));
  }}

  internal static AiServiceCoverage Check(Func<string,CancellationToken,string> verify,CancellationToken token) {
   var results=new string[AutomaticAiRoute.Services.Length];
   Parallel.For(0,results.Length,new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},index=>{
    results[index]=AutomaticAiRoute.ProbeWithDeadline(attempt=>verify(AutomaticAiRoute.Services[index],attempt),token,7000);
   });
   token.ThrowIfCancellationRequested();
   return new AiServiceCoverage(results);
  }

  internal static AiServiceCoverage Probe(AiRoute route,CancellationToken token) {
   using(var bridge=AutomaticAiRoute.StartAntigravityBridge(route,token)) {
    if(bridge==null)return Failed("локальный мост не запустился");
    return ProbeBridge(bridge,token);
   }
  }

  internal static AiServiceCoverage ProbeBridge(LocalProxyBridge bridge,CancellationToken token) {
   var refused=new HashSet<IPAddress>();
   var antigravity=bridge.WorkerForHost("cloudcode-pa.googleapis.com")??bridge;
   return Check((service,attempt)=>service=="Antigravity"?AutomaticAiRoute.VerifyAntigravity(antigravity,refused,attempt):
    AutomaticAiRoute.VerifyRunning(bridge.BoundPort,service,bridge.IsManagedRoute,attempt),token);
  }

  internal static Task<AiServiceCoverage> VerifyWindows(int port,CancellationToken token) {
   return Task.Run(()=>Check((service,attempt)=>AutomaticAiRoute.VerifySystem(service,port,
    port==0?(Func<IWebProxy>)WebRequest.GetSystemWebProxy:null,cancellation:attempt).GetAwaiter().GetResult(),token),token);
  }

  static AiServiceCoverage Failed(string reason) {
   return new AiServiceCoverage(AutomaticAiRoute.Services.Select(_=>reason).ToArray());
  }

  internal sealed class Candidate {
   internal readonly AiRoute Route;
   internal readonly AiServiceCoverage Coverage;
   internal Candidate(AiRoute route,AiServiceCoverage coverage) {Route=route;Coverage=coverage;}
  }

  internal static Candidate[] Find(IEnumerable<AiRoute> candidates,AiServiceCoverage baseline,
   Func<AiRoute,CancellationToken,AiServiceCoverage> probe,CancellationToken token) {
   var improvements=new List<Candidate>();
   using(var pending=candidates.GetEnumerator()) {
    int width=1;
    while(!token.IsCancellationRequested) {
     var batch=new List<AiRoute>(width);
     while(batch.Count<width&&!token.IsCancellationRequested&&pending.MoveNext())batch.Add(pending.Current);
     width=2;
     if(batch.Count==0)break;
     var results=new Candidate[batch.Count];
     Parallel.For(0,batch.Count,index=>{
      var route=batch[index];
      try {
       var coverage=probe(route,token);
       bool preserves=coverage.Preserves(baseline);
       Logger.Log("[All AI] Проверен: "+BugReports.Clean(route.Name)+" · "+coverage.Summary+
        " · прошли: "+(coverage.Count==0?"—":coverage.PassedServices)+
        (preserves?"":" · исключён: теряет доступ к ранее рабочим сервисам"));
       if(coverage.Count>baseline.Count&&preserves)results[index]=new Candidate(route,coverage);
      } catch(OperationCanceledException) {
       if(!token.IsCancellationRequested)throw;
      } catch(IOException error) {
       Logger.Trace("[All AI] "+route.Name+" · "+error.GetType().Name);
      } catch(System.Net.Sockets.SocketException error) {
       Logger.Trace("[All AI] "+route.Name+" · "+error.SocketErrorCode);
      }
     });
     improvements.AddRange(results.Where(item=>item!=null));
     if(improvements.Any(item=>item.Coverage.AllPassed))break;
    }
   }
   return improvements.OrderByDescending(item=>item.Coverage.Count).ToArray();
  }
 }
}
