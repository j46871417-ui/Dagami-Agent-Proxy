using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DevProxyApp {
 internal static class RouteStatistics {
  const string Endpoint="https://dns.dagami.ru/api/bug-reports/v1/route-statistics";
  static readonly string ConsentPath=Path.Combine(
   Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DagamiAgentProxy","route-statistics-consent");
  static readonly object Sync=new object();
  static bool enabled=ReadConsent();
  static HttpWebRequest inFlight;

  static bool ReadConsent() {
   try {return File.ReadAllText(ConsentPath)=="1";}
   catch(IOException) {return false;}
   catch(UnauthorizedAccessException) {return false;}
  }

  internal static bool Enabled {get {lock(Sync)return enabled;}}

  internal static void SetEnabled(bool value) {
   lock(Sync) {
    NativeUpdates.Atomic(ConsentPath,Encoding.ASCII.GetBytes(value?"1":"0"));
    enabled=value;
    if(!value&&inFlight!=null)inFlight.Abort();
   }
  }

  internal static string Transport(AiRoute route) {
   if(route==null)return "none";
   if(route.PublicProxy)return "public";
   if(ManagedAccess.IsProfile(route.Proxy))return "managed";
   if(route.UpstreamKey!="direct")return "custom";
   return route.Dns==null?"direct":"dns";
  }

  internal static void Record(string service,bool automatic,string outcome,AiRoute route,long elapsed,int applyFailures,bool passedProbe) {
   lock(Sync) {
    if(!enabled||inFlight!=null)return;
    var body=new JavaScriptSerializer().Serialize(new {
     version=Brand.Version,
     service,
     mode=automatic?"recovery":"manual",
     outcome,
     transport=Transport(route),
     duration=elapsed<5000?"under_5s":elapsed<15000?"5_15s":elapsed<30000?"15_30s":elapsed<60000?"30_60s":"over_60s",
     apply_failures=Math.Min(8,applyFailures),
     passed_probe=passedProbe
    });
    var request=(HttpWebRequest)WebRequest.Create(Endpoint);
    request.Proxy=null;
    request.AllowAutoRedirect=false;
    request.Method="POST";
    request.ContentType="application/json";
    request.Timeout=5000;
    request.ReadWriteTimeout=5000;
    request.KeepAlive=false;
    var data=Encoding.UTF8.GetBytes(body);
    request.ContentLength=data.Length;
    inFlight=request;
    Task.Run(()=>Send(request,data));
   }
  }

  static void Send(HttpWebRequest request,byte[] data) {
   try {
    using(var stream=request.GetRequestStream())stream.Write(data,0,data.Length);
    using(var response=request.GetResponse()) {}
   } catch(WebException error) {
    if(error.Response!=null)error.Response.Dispose();
   } catch(IOException) {
   } finally {
    lock(Sync)if(inFlight==request)inFlight=null;
   }
  }
 }
}
