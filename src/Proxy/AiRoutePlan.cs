using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace DevProxyApp {
 internal sealed class AiRoutePlan {
  sealed class Group {
   internal readonly string Name;
   internal readonly string[] Services,Domains;
   internal Group(string name,string[] services,params string[] domains) {Name=name;Services=services;Domains=domains;}
  }

  static readonly Group[] Groups={
   new Group("Google AI",new[]{"Gemini","Antigravity"},"accounts.google.com","accounts.google.nl","accounts.google.ru",
    "myaccount.google.com","oauth2.googleapis.com","www.googleapis.com","apps.googleusercontent.com","consent.google.com",
    "apis.google.com","ssl.gstatic.com","www.gstatic.com","ai.google.dev","ai.studio","aistudio.google.com","ai.google",
    "gemini.google","gemini.google.com","gemini.app.google","gemini.gstatic.com","geminiweb-pa.clients.google.com",
    "geminiweb-pa.clients6.google.com","generativelanguage.googleapis.com","antigravity.google",
    "antigravity.google.com","antigravity.googleapis.com","antigravity-pa.googleapis.com","antigravity-unleash.goog",
    "cloudcode-pa.googleapis.com","daily-cloudcode-pa.googleapis.com","aicode.googleapis.com","auth.byoid.goog"),
   new Group("OpenAI",new[]{"Codex","ChatGPT"},"openai.com","chatgpt.com","oaistatic.com","oaiusercontent.com"),
   new Group("Claude",new[]{"Claude"},"anthropic.com","claude.ai","claude.com"),
   new Group("Cursor",new[]{"Cursor"},"cursor.com","cursor.sh","cursorapi.com","cursor-cdn.com","cursorvm.com")
  };

  readonly Dictionary<string,AiRoute> routes;
  internal readonly AiRoute Fallback;
  internal readonly AiServiceCoverage Expected;

  AiRoutePlan(AiRoute fallback,Dictionary<string,AiRoute> routes,AiServiceCoverage expected) {
   Fallback=fallback;
   this.routes=routes;
   Expected=expected;
  }

  internal static string GroupForHost(string host) {
   string normalized=(host??"").TrimEnd('.');
   foreach(var group in Groups)
    foreach(string domain in group.Domains)
     if(normalized.Equals(domain,StringComparison.OrdinalIgnoreCase)||
        normalized.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase))return group.Name;
   return null;
  }

  internal AiRoute RouteForHost(string host) {
   string group=GroupForHost(host);
   AiRoute route;
   return group!=null&&routes.TryGetValue(group,out route)?route:Fallback;
  }

  internal string Describe() {
   return string.Join("\r\n",Groups.Select(group=>{
    AiRoute route;
    return group.Name+" · "+BugReports.Clean((routes.TryGetValue(group.Name,out route)?route:Fallback).Name);
   }));
  }

  internal static AiRoutePlan Improve(AiRoute fallback,AiRoutePlan previous,AiServiceCoverage baseline,
   IEnumerable<AiServiceCoverage.Candidate> tested) {
   var candidates=tested.ToArray();
   var selected=previous==null?new Dictionary<string,AiRoute>():new Dictionary<string,AiRoute>(previous.routes);
   var expected=(string[])baseline.Failures.Clone();
   bool changed=false;
   foreach(var group in Groups) {
    var indexes=group.Services.Select(service=>Array.IndexOf(AutomaticAiRoute.Services,service)).ToArray();
    int count=indexes.Count(index=>expected[index]==null);
    if(count==indexes.Length)continue;
    var best=candidates.Where(candidate=>indexes.All(index=>expected[index]!=null||candidate.Coverage.Failures[index]==null))
     .OrderByDescending(candidate=>indexes.Count(index=>candidate.Coverage.Failures[index]==null)).FirstOrDefault();
    if(best==null||indexes.Count(index=>best.Coverage.Failures[index]==null)<=count)continue;
    selected[group.Name]=best.Route;
    foreach(int index in indexes)expected[index]=best.Coverage.Failures[index];
    changed=true;
   }
   return changed?new AiRoutePlan(fallback,selected,new AiServiceCoverage(expected)):null;
  }

  internal LocalProxyBridge Start(CancellationToken token) {
   var bridge=AutomaticAiRoute.StartAntigravityBridge(Fallback,token);
   if(bridge==null)throw new IOException("Не удалось запустить основной мост.");
   var workers=new Dictionary<string,LocalProxyBridge>(StringComparer.Ordinal);
   var byRoute=new Dictionary<string,LocalProxyBridge>(StringComparer.Ordinal);
   try {
    foreach(var item in routes) {
     token.ThrowIfCancellationRequested();
     if(SameWorker(item.Value,Fallback))continue;
     string key=item.Value.SearchKey+"\n"+item.Value.ProfileDns;
     LocalProxyBridge worker;
     if(!byRoute.TryGetValue(key,out worker)) {
      worker=AutomaticAiRoute.StartAntigravityBridge(item.Value,token);
      if(worker==null)throw new IOException("Не удалось открыть маршрут для "+item.Key+".");
      byRoute.Add(key,worker);
     }
     workers.Add(item.Key,worker);
    }
    bridge.SetRoutePlan(this,workers);
    return bridge;
   } catch {
    bridge.Dispose();
    foreach(var worker in byRoute.Values)worker.Dispose();
    throw;
   }
  }

  static bool SameWorker(AiRoute left,AiRoute right) {
   return left.SearchKey==right.SearchKey&&left.ProfileDns==right.ProfileDns;
  }
 }
}
