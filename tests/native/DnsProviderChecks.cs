using System;
using System.IO;
using System.Text;
using System.Reflection;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using DevProxyApp;
class DnsProviderChecks {
 static int checks;static void Assert(bool value,string message){checks++;if(!value)throw new Exception(message);}
 sealed class TrackingStream:MemoryStream {public int Writes;public override void Write(byte[] data,int offset,int count){if(count>0)Writes++;base.Write(data,offset,count);}}
 static void Reject(Action action,string message){bool failed=false;try{action();}catch{failed=true;}Assert(failed,message);}
 static void CheckSharedCatalogue(string root) {
  var shared=typeof(DnsProviders).Assembly.GetType("DevProxyApp.DnsCatalogue");
  const BindingFlags methods=BindingFlags.Static|BindingFlags.NonPublic;
  var parse=shared.GetMethod("Parse",methods);
  var refresh=shared.GetMethod("Refresh",methods);
  string cache=Path.Combine(root,"shared.json"),url="https://resolver.fixture.net/query";
  shared.GetMethod("Initialize",methods).Invoke(null,new object[]{cache});
  string json="{\"Version\":1,\"Providers\":[{\"Id\":\"test\",\"Name\":\"Fixture\",\"Url\":\""+url+
   "\",\"Addresses\":[\"1.1.1.1\",\"8.8.8.8\"],\"VerifiedAt\":null}]}";
  Action<string,Func<DnsEndpoint,bool>> update=(source,verify)=>refresh.Invoke(null,
   new object[]{new Func<byte[]>(()=>Encoding.UTF8.GetBytes(source)),verify});
  foreach(string value in new[]{"127.0.0.1","192.0.2.1","100.64.0.1","192.168.50.1"})
   Reject(()=>parse.Invoke(null,new object[]{Encoding.UTF8.GetBytes(json.Replace("8.8.8.8",value))}),"Shared catalogue accepted a reserved address");
  update(json,ep=>ep.Address=="1.1.1.1");
  var current=DnsProviders.ForServer(url);
  Assert(current.Length==1&&current[0].Address=="1.1.1.1"&&current[0].Host=="resolver.fixture.net"&&current[0].Path=="/query"&&
   current[0].Provider=="catalogue/test","Only locally verified DoH addresses should enter the catalogue");
  var serviceSpec=shared.GetMethod("ServiceSpec",methods);
  var sameSpec=shared.GetMethod("SameServiceSpec",methods);
  string pinned=(string)serviceSpec.Invoke(null,new object[]{url});
  Assert(pinned==url+"#1.1.1.1"&&DnsProviders.ForServer(pinned)[0].Host=="resolver.fixture.net",
   "Windows service loses the verified bootstrap or TLS authority outside the user's catalogue");
  Assert((bool)sameSpec.Invoke(null,new object[]{url,pinned}),"Installed encrypted DNS could not be reused");
  string saved=File.ReadAllText(cache);
  update("{\"Version\":2}",ep=>true);
  Assert(File.ReadAllText(cache)==saved,"An invalid update overwrote the last verified copy");
  update(json,ep=>false);
  Assert(DnsProviders.ForServer(url)[0].Address=="1.1.1.1","Temporary outage erased the last verified address");
  string changed=json.Replace("https://resolver.fixture.net/query","tls://resolver.fixture.net:853");
  update(changed,ep=>false);
  var pending=DnsBenchmarkEngine.GetDefaultProfiles().Find(profile=>profile.Id=="catalogue/test");
  Assert(pending!=null&&pending.Template==new Uri("tls://resolver.fixture.net:853").AbsoluteUri&&pending.Servers.Length==0,
   "A published DoT profile without verified addresses is missing from the benchmark");
  update(changed,ep=>ep.Address=="8.8.8.8");
  var dot=DnsProviders.ForServer("tls://resolver.fixture.net:853");
  Assert(dot.Length==1&&dot[0].Port==853&&dot[0].Protocol=="TLS"&&dot[0].Address=="8.8.8.8","DoT changed authority or ignored the updated address");
  var ready=DnsBenchmarkEngine.GetDefaultProfiles().Find(profile=>profile.Id=="catalogue/test");
  Assert(ready.Endpoints.Length==1&&ready.Endpoints[0].Protocol=="TLS"&&ready.Servers[0]=="8.8.8.8",
   "The DNS benchmark did not pick up the new transport and verified address");
  update("{\"Version\":1,\"Providers\":[]}",ep=>true);
  var options=(Array)shared.GetMethod("Options",methods).Invoke(null,null);
  Assert(options.Length==0,"A removed DNS provider remained available for selection");
  Assert(!DnsBenchmarkEngine.GetDefaultProfiles().Exists(profile=>profile.Id=="catalogue/test"),
   "A removed DNS provider remained in the benchmark");
 }
 static byte[] Profile(string provider,params string[] addresses){var values=new StringBuilder();foreach(string address in addresses)values.Append("<string>"+address+"</string>");string path=provider=="magicdns"?"/rpc":"/dns-query";return Encoding.UTF8.GetBytes("<?xml version='1.0'?><!DOCTYPE plist PUBLIC '-//Apple//DTD PLIST 1.0//EN' 'http://www.apple.com/DTDs/PropertyList-1.0.dtd'><plist><dict><key>PayloadContent</key><array><dict><key>DNSSettings</key><dict><key>DNSProtocol</key><string>HTTPS</string><key>ServerURL</key><string>https://"+DnsProviders.HostFor(provider)+path+"</string><key>ServerAddresses</key><array>"+values+"</array></dict></dict></array></dict></plist>");}
 static byte[] ReadHttp(string response){try{return (byte[])typeof(DnsHttpsTransport).GetMethod("ReadResponse",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{new MemoryStream(Encoding.ASCII.GetBytes(response)),32,"application/dns-message",Stopwatch.StartNew(),1000,false});}catch(TargetInvocationException error){throw error.InnerException;}}
 static uint Checksum(uint sum,byte[] b,int offset,int length){for(int i=0;i<length;i+=2)sum+=(uint)(b[offset+i]<<8)|(uint)(i+1<length?b[offset+i+1]:0);while((sum>>16)!=0)sum=(sum&65535)+(sum>>16);return sum;}
 static void CheckPacketSplit(byte[] hello,bool ipv6){
  int ip=ipv6?40:20,tcp=ip,data=ip+20;byte[] packet=new byte[data+hello.Length];
  if(ipv6){packet[0]=0x60;packet[4]=(byte)((packet.Length-40)>>8);packet[5]=(byte)(packet.Length-40);packet[6]=6;packet[7]=64;packet[8]=0x20;packet[9]=1;packet[24]=0x20;packet[25]=1;packet[39]=2;}
  else {packet[0]=0x45;packet[2]=(byte)(packet.Length>>8);packet[3]=(byte)packet.Length;packet[8]=64;packet[9]=6;packet[12]=192;packet[15]=1;packet[16]=192;packet[19]=2;}
  packet[tcp+2]=1;packet[tcp+3]=187;packet[tcp+4]=0xff;packet[tcp+5]=0xff;packet[tcp+6]=0xff;packet[tcp+7]=0xfe;packet[tcp+12]=0x50;packet[tcp+13]=0x18;Array.Copy(hello,0,packet,data,hello.Length);
  byte[][] parts;Assert(DpiPacketSplitter.TrySplit(packet,443,"cloudcode-pa.googleapis.com",out parts)&&parts.Length==3,"Packet split failed");var joined=new MemoryStream();int offset=0;
  for(int i=0;i<parts.Length;i++){byte[] b=parts[i];uint seq=((uint)b[tcp+4]<<24)|((uint)b[tcp+5]<<16)|((uint)b[tcp+6]<<8)|b[tcp+7];Assert(seq==unchecked(0xfffffffeu+(uint)offset),"Sequence was not adjusted");
   Assert((b[tcp+13]&8)==(i==2?8:0),"PSH flags invalid");int n=b.Length-data;joined.Write(b,data,n);offset+=n;
   uint sum=ipv6?Checksum(0,b,8,32):Checksum(0,b,12,8);sum+=(uint)(b.Length-tcp)+6;sum=Checksum(sum,b,tcp,b.Length-tcp);Assert(sum==65535,"TCP checksum invalid");if(!ipv6)Assert(Checksum(0,b,0,ip)==65535,"IPv4 checksum invalid");
  }
  Assert(Convert.ToBase64String(joined.ToArray())==Convert.ToBase64String(hello),"Split changed TLS byte stream");byte[][] again;Assert(DpiPacketSplitter.TrySplit(packet,443,"cloudcode-pa.googleapis.com",out again)&&Convert.ToBase64String(parts[1])==Convert.ToBase64String(again[1]),"Retransmission not deterministic");
  Assert(!DpiPacketSplitter.TrySplit(packet,8443,"cloudcode-pa.googleapis.com",out again),"Wrong destination port accepted");
  Assert(!DpiPacketSplitter.TrySplit(packet,443,"other.googleapis.com",out again),"Wrong SNI accepted");
  packet[tcp+13]=0x12;Assert(!DpiPacketSplitter.TrySplit(packet,443,"cloudcode-pa.googleapis.com",out again),"SYN packet modified");if(!ipv6){packet[tcp+13]=0x18;packet[6]=0x20;Assert(!DpiPacketSplitter.TrySplit(packet,443,"cloudcode-pa.googleapis.com",out again),"IP fragment modified");}
 }
 static int Main(){string root=Path.Combine(Path.GetTempPath(),"Dagami-provider-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);try{
  typeof(Logger).GetField("_logFilePath",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,Path.Combine(root,"proxy.log"));
  CheckSharedCatalogue(root);
  var freshConfig=new ConfigManager();
  Assert(freshConfig.DnsHost=="api.magicinfo.art"&&!freshConfig.UseDagamiDns,"A new profile must select MagicDNS without activating it");
  var parseConfig=typeof(ConfigManager).GetMethod("ParseJsonConfig",BindingFlags.Instance|BindingFlags.NonPublic);
  foreach(string savedServer in new[]{"dns.dagami.ru","tls://dns.google:853"}){
   var existing=new ConfigManager();
   parseConfig.Invoke(existing,new object[]{"{\"dns_host\":\""+savedServer+"\",\"use_dagami_dns\":true}"});
   Assert(existing.DnsHost==savedServer&&existing.UseDagamiDns,"An upgrade changed the saved DNS");
  }
  Assert(DnsProviders.ParseProfile("dagami",Profile("dagami","8.8.8.8","8.8.8.8","1.1.1.1")).Length==2,"Profile addresses not deduplicated");
  var publicProfile=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Profile("dagami","8.8.4.4")).Replace("doh.dagami.ru","dns.dagami.ru"));
  Assert(DnsProviders.ParseProfile("dagami",publicProfile)[0]=="8.8.4.4","Current public Dagami profile ignored");
  foreach(string address in new[]{"127.0.0.1","10.1.2.3","192.168.0.1","169.254.1.2","100.64.0.1","224.1.1.1","0.0.0.0"})Reject(()=>DnsProviders.ParseProfile("dagami",Profile("dagami",address)),"Non-public address accepted: "+address);
  Reject(()=>DnsProviders.ParseProfile("magicdns",Profile("dagami","8.8.8.8")),"Profile changed TLS authority");
  Reject(()=>DnsProviders.ParseProfile("dagami",new byte[131073]),"Oversized profile accepted");
  Reject(()=>DnsProviders.ParseProfile("dagami",new byte[]{0x30,0x82,0,0}),"Malformed signed profile accepted");
  string cache=Path.Combine(root,"cache.json");
  File.WriteAllText(cache,"{\"Version\":1,\"dagami\":[\"31.76.61.24\"],\"magicdns\":[\"9.9.9.9\"]}");
  DnsProviders.Initialize(cache,false);
  var migrated=DnsProviders.ForServer("31.76.61.24");
  Assert(migrated[0].Address=="48.102.213.179"&&migrated[0].Host=="dns.dagami.ru","Public DoH bootstrap has the wrong TLS authority");
  Assert(migrated[1].Address=="31.76.52.235"&&migrated[1].Host=="doh.dagami.ru","Stale DoH address remained in the cached catalogue");
  var magic=DnsProviders.ForServer("dns.magicdns.ru");
  Assert(magic.Length==2&&Array.TrueForAll(magic,ep=>ep.Host=="api.magicinfo.art"&&ep.Path=="/rpc")
   &&Array.Exists(magic,ep=>ep.Address=="109.120.187.249")&&Array.Exists(magic,ep=>ep.Address=="217.144.190.216"),
   "Legacy MagicDNS setting or cache did not migrate to the current DoH endpoint");
  var formerMagic=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Profile("magicdns","8.8.8.8")).Replace("api.magicinfo.art/rpc","dns.magicdns.ru/dns-query"));
  Reject(()=>DnsProviders.ParseProfile("magicdns",formerMagic),"Legacy MagicDNS profile was accepted");
  DnsProviders.Refresh(provider=>Profile(provider,provider=="dagami"?"8.8.4.4":"9.9.9.9"),endpoint=>endpoint.Address=="8.8.4.4"||endpoint.Address=="9.9.9.9");
  Assert(DnsProviders.LastError==null,"Verified update failed");var current=DnsProviders.Snapshot();Assert(current.Length==2&&current[0].Provider=="dagami"&&current[1].Provider=="magicdns","Provider priority lost");
  Assert(DnsProviders.ForServer("45.147.31.32")[0].Address=="8.8.4.4","Old configured provider IP did not adopt current addresses");
  Assert(DnsProviders.Addresses("192.0.2.53").Length==1&&DnsProviders.Addresses("192.0.2.53")[0]=="192.0.2.53","Custom DNS replaced");
  DnsProviders.Refresh(provider=>{throw new IOException("Fixture source down");},endpoint=>true);
  Assert(DnsProviders.Snapshot()[0].Address=="8.8.4.4"&&DnsProviders.LastError!=null,"Last good list lost when sources failed");
  DnsProviders.Refresh(provider=>Profile(provider,provider=="dagami"?"8.8.4.4":"9.9.9.9"),endpoint=>endpoint.Address=="8.8.4.4"||endpoint.Address=="9.9.9.9"||(endpoint.Address=="48.102.213.179"&&endpoint.Host=="dns.dagami.ru"));
  Assert(Array.Exists(DnsProviders.Snapshot(),x=>x.Provider=="dagami"&&x.Address=="48.102.213.179"),"Verified reserve missing from updated official profile");
  DnsProviders.Refresh(provider=>Profile(provider,"1.0.0.1"),endpoint=>false);
  Assert(DnsProviders.Snapshot()[0].Address=="48.102.213.179","Unverified endpoints adopted");
  DnsProviders.Refresh(provider=>provider=="dagami"?Profile(provider,"8.8.1.1","8.8.1.2","8.8.1.3","8.8.1.4","8.8.1.5","8.8.1.6","8.8.1.7","8.8.1.8"):Profile(provider,"9.9.9.9"),endpoint=>true);
  current=DnsProviders.Snapshot();Assert(Array.FindAll(current,x=>x.Provider=="dagami").Length==8&&Array.Exists(current,x=>x.Address=="31.76.52.235")&&Array.Exists(current,x=>x.Address=="48.102.213.179"),"Large profile lost reserved nodes or exceeded provider limit");
  Assert(File.Exists(Path.Combine(root,"cache.json"))&&Directory.GetFiles(root,"*.tmp").Length==0,"Cache write not atomic/clean");
  DnsProviders.Initialize(cache,false);
  Assert(DnsProviders.ForServer("api.magicinfo.art")[0].Address=="9.9.9.9","Catalogue did not persist addresses for the current MagicDNS endpoint");
  Assert(Encoding.ASCII.GetString(ReadHttp("HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\nContent-Length: 3\r\n\r\nabc"))=="abc","DoH length body failed");
  Assert(Encoding.ASCII.GetString(ReadHttp("HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\nTransfer-Encoding: chunked\r\n\r\n1\r\na\r\n2\r\nbc\r\n0\r\n\r\n"))=="abc","DoH chunked body failed");
  foreach(string header in new[]{"Content-Length: 50","Content-Length: 3\r\nTransfer-Encoding: chunked","Content-Length: 3\r\nContent-Length: 3","Transfer-Encoding: gzip"})Reject(()=>ReadHttp("HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\n"+header+"\r\n\r\nabc"),"Unsafe HTTP framing accepted");
  Reject(()=>ReadHttp("HTTP/1.1 302 Redirect\r\nContent-Type: application/dns-message\r\nContent-Length: 0\r\n\r\n"),"DoH redirect accepted");
  byte[] question=DnsHttpsTransport.Question("www.googleapis.com"),same=(byte[])question.Clone();same[13]=(byte)'W';Assert(DnsHttpsTransport.SameQuestion(question,same),"DNS question case rejected");Assert(!DnsHttpsTransport.SameQuestion(question,DnsHttpsTransport.Question("other.googleapis.com")),"Wrong DNS question accepted");
  byte[] padded=EdnsPadding.PadQuery(question,128);Assert(padded.Length%128==0&&padded[11]==1&&DnsHttpsTransport.SameQuestion(question,padded)&&DnsHttpsTransport.QuestionName(padded)=="www.googleapis.com","EDNS0 RFC 8467 padding damaged question");
  var customDoh=DnsProviders.ParseCustomSpec("https://cloudflare-dns.com/dns-query");Assert(customDoh!=null&&customDoh.Length>=2&&customDoh[0].Protocol=="HTTPS"&&customDoh[0].Address=="1.1.1.1","Well-known DoH spec not parsed");
  Assert(DnsProviders.ForServer("dns.comss.one")!=null&&DnsProviders.ForServer("dns.comss.one")[0].Provider=="comss","Built-in Comss.one DNS missing");
  Assert(DnsProviders.ForServer("dns.geohide.ru")!=null&&DnsProviders.ForServer("dns.geohide.ru")[0].Provider=="geohide","Built-in GeoHide DNS missing");
  var refreshNames=typeof(DnsProviders).GetMethod("RefreshNamedEndpoints",BindingFlags.NonPublic|BindingFlags.Static);
  Func<string,IEnumerable<string>> lookup=host=>host=="dns.geohide.ru"?new[]{"9.9.9.10","10.0.0.1","9.9.9.11"}:new string[0];
  Func<DnsEndpoint,bool> approve=ep=>ep.Provider=="geohide"&&ep.Host=="dns.geohide.ru"&&ep.Address=="9.9.9.10";
  refreshNames.Invoke(null,new object[]{lookup,approve});
  Assert(DnsProviders.ForServer("dns.geohide.ru")[0].Address=="9.9.9.10","A verified provider DNS change was ignored");
  refreshNames.Invoke(null,new object[]{lookup,new Func<DnsEndpoint,bool>(ep=>false)});
  Assert(DnsProviders.ForServer("dns.geohide.ru")[0].Address=="9.9.9.10","Temporary outage removed the last working DNS list");
  Assert(!Array.Exists(DnsProviders.AllBuiltInEndpoints(),ep=>ep.Provider=="geohide"&&(ep.Address=="9.9.9.11"||ep.Address=="10.0.0.1")),"Unverified address entered the catalogue");
  Assert(DnsProviders.ForServer("dns.malw.link")!=null&&DnsProviders.ForServer("dns.malw.link")[0].Provider=="malw"&&DnsProviders.ForServer("dns.malw.link")[0].Protocol=="TLS","Built-in Malw.link DoT DNS missing");
  Assert(Array.TrueForAll(DnsProviders.ExtendedPool("dns.dagami.ru"),ep=>ep.Provider=="dagami"||ep.Provider=="magicdns"),"Unselected provider silently added to Dagami/MagicDNS");
  var budget=typeof(DnsProviders).GetMethod("AttemptTimeout",BindingFlags.NonPublic|BindingFlags.Static);int remainingBudget=12000,attempts=6;for(int i=0;i<6;i++){int allowed=(int)budget.Invoke(null,new object[]{remainingBudget,attempts--,2400});Assert(allowed>0&&allowed<=2400,"Invalid DNS time budget");remainingBudget-=allowed;if(i==2)Assert(remainingBudget>=6000,"Primary consumed reserve DNS budget");}
  var ordered=DnsProviders.ExtendedPool("dns.dagami.ru");int lastDagami=Array.FindLastIndex(ordered,x=>x.Provider=="dagami"),firstMagic=Array.FindIndex(ordered,x=>x.Provider=="magicdns");
  Assert(lastDagami>=0&&firstMagic>lastDagami,"Dagami must precede all MagicDNS fallback nodes");
  Assert(DnsProviders.ExtendedPool("dns.magicdns.ru")[0].Provider=="magicdns","Explicitly selected provider must stay first");
  var probeMethod=typeof(DnsProviders).GetMethod("ProbeEndpoints",BindingFlags.Static|BindingFlags.NonPublic);
  var probeEp=DnsProviders.Snapshot()[0];var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);var finished=new ManualResetEvent(false);
  Func<DnsEndpoint,string> delayed=ep=>{entered.Set();release.WaitOne();finished.Set();return "late-fixture";};
  string incomplete=(string)probeMethod.Invoke(null,new object[]{new[]{probeEp},delayed,100});
  Assert(entered.WaitOne(1000)&&incomplete.Contains("Тайм-аутов проверки: 1"),"Delayed DNS probe did not time out safely");
  Func<DnsEndpoint,string> immediate=ep=>"current-fixture";
  probeMethod.Invoke(null,new object[]{new[]{probeEp},immediate,2000});string expectedSummary=DnsProviders.LastProbeSummary;
  release.Set();Assert(finished.WaitOne(2000),"Delayed probe did not finish");Thread.Sleep(100);
  Assert(DnsProviders.LastProbeSummary==expectedSummary&&DnsProviders.FormatPoolStatus("dns.dagami.ru").Contains("current-fixture")&&!DnsProviders.FormatPoolStatus("dns.dagami.ru").Contains("late-fixture"),"Late probe overwrote a newer result");
  var emptyWatch=Stopwatch.StartNew();probeMethod.Invoke(null,new object[]{new DnsEndpoint[0],immediate,1000});Assert(emptyWatch.ElapsedMilliseconds<500,"Empty DNS probe waited for a nonexistent worker");
  entered.Close();release.Close();finished.Close();
  var customBoot=DnsProviders.ParseCustomSpec("https://dns.example.com:8443/custom-query#9.9.9.9,8.8.8.8");Assert(customBoot!=null&&customBoot.Length==2&&customBoot[0].Port==8443&&customBoot[0].Path=="/custom-query"&&customBoot[1].Address=="8.8.8.8","Custom DoH bootstrap spec failed");
  var customDot=DnsProviders.ParseCustomSpec("tls://dns.google:853");Assert(customDot!=null&&customDot[0].Protocol=="TLS"&&customDot[0].Port==853&&customDot[0].Address=="8.8.8.8","DoT spec failed");
  var customPort=DnsProviders.ParseCustomSpec("9.9.9.9:5353");Assert(customPort!=null&&customPort[0].Protocol=="UDP"&&customPort[0].Port==5353,"Custom UDP port spec failed");
  byte[] customProfile=Encoding.UTF8.GetBytes("<?xml version='1.0'?><plist><dict><key>PayloadContent</key><array><dict><key>DNSSettings</key><dict><key>DNSProtocol</key><string>HTTPS</string><key>ServerURL</key><string>https://dns.quad9.net/dns-query</string><key>ServerAddresses</key><array><string>9.9.9.9</string></dict></dict></array></dict></plist>".Replace("</string></dict>","</string></array></dict>"));
  var parsedCustom=DnsProviders.ParseCustomProfile(customProfile);Assert(parsedCustom!=null&&parsedCustom.Length==1&&parsedCustom[0].Host=="dns.quad9.net"&&parsedCustom[0].Address=="9.9.9.9","Third-party .mobileconfig profile rejected");
  byte[] sniName=Encoding.ASCII.GetBytes("cloudcode-pa.googleapis.com");
  var chBody=new List<byte>();chBody.AddRange(new byte[]{0x03,0x03});chBody.AddRange(new byte[32]);chBody.Add(0);chBody.AddRange(new byte[]{0x00,0x02,0x13,0x01,0x01,0x00});
  var ext=new List<byte>();int sniListLen=sniName.Length+3;int extLen=sniListLen+2;
  ext.AddRange(new byte[]{0x00,0x00,(byte)(extLen>>8),(byte)extLen,(byte)(sniListLen>>8),(byte)sniListLen,0x00,(byte)(sniName.Length>>8),(byte)sniName.Length});ext.AddRange(sniName);
  chBody.AddRange(new byte[]{(byte)(ext.Count>>8),(byte)ext.Count});chBody.AddRange(ext);
  var hs=new List<byte>{0x01,(byte)(chBody.Count>>16),(byte)(chBody.Count>>8),(byte)chBody.Count};hs.AddRange(chBody);
  var record=new List<byte>{0x16,0x03,0x01,(byte)(hs.Count>>8),(byte)hs.Count};record.AddRange(hs);
  byte[] clientHello=record.ToArray();string parsedHost;int sniOff,sniMid;
  CheckPacketSplit(clientHello,false);CheckPacketSplit(clientHello,true);
  Assert(TlsClientHelloInspector.TryFindSni(clientHello,0,clientHello.Length,out parsedHost,out sniOff,out sniMid)&&parsedHost=="cloudcode-pa.googleapis.com","TLS ClientHello SNI parser failed");
  byte[] badLength=(byte[])clientHello.Clone();badLength[8]--;
  Assert(!TlsClientHelloInspector.TryFindSni(badLength,0,badLength.Length,out parsedHost,out sniOff,out sniMid),"SNI outside the declared handshake was accepted");
  Assert(!TlsClientHelloInspector.TryFindSni(clientHello,int.MaxValue,clientHello.Length,out parsedHost,out sniOff,out sniMid),"Overflowing offset was accepted");
  byte[] splitRecords=TlsClientHelloInspector.SplitTlsRecordAtSni(clientHello,0,clientHello.Length);
  int rec1Len=(splitRecords[3]<<8)|splitRecords[4];int rec2Off=5+rec1Len;int rec2Len=(splitRecords[rec2Off+3]<<8)|splitRecords[rec2Off+4];
  Assert(splitRecords[0]==0x16&&splitRecords[rec2Off]==0x16&&rec1Len+rec2Len==hs.Count,"TLS Record Splitting produced invalid records");
  var external=new TrackingStream();using(var wrapped=new DpiDesyncStream(external,null,DpiDesyncMode.ExternalEngine)){wrapped.Write(clientHello,0,clientHello.Length);Assert(external.Writes==1,"External DPI mode unexpectedly split data");}
  byte[] combined=new byte[clientHello.Length+1];Array.Copy(clientHello,combined,clientHello.Length);combined[combined.Length-1]=0x17;
  var recordOnly=new TrackingStream();using(var wrapped=new DpiDesyncStream(recordOnly,null,DpiDesyncMode.TlsRecordSplit)){wrapped.Write(combined,0,combined.Length);Assert(recordOnly.Writes==1,"TLS-only mode unexpectedly fell back to TCP splitting");}
  var fragmented=new TrackingStream();using(var wrapped=new DpiDesyncStream(fragmented,null,DpiDesyncMode.TlsRecordSplit)){wrapped.Write(clientHello,0,2);wrapped.Write(clientHello,2,3);wrapped.Write(clientHello,5,clientHello.Length-5);byte[] actual=fragmented.ToArray();Assert(actual.Length==clientHello.Length+5&&actual[rec2Off]==0x16,"Fragmented ClientHello was not split into TLS records");}
  var incompleteStream=new TrackingStream();using(var wrapped=new DpiDesyncStream(incompleteStream,null,DpiDesyncMode.TlsRecordSplit)){wrapped.Write(clientHello,0,3);wrapped.Flush();Assert(incompleteStream.ToArray().Length==3,"Flush must pass incomplete TLS data through");}
  byte[] splitCombined=TlsClientHelloInspector.SplitTlsRecordAtSni(combined,0,combined.Length);Assert(splitCombined.Length==combined.Length+5&&splitCombined[splitCombined.Length-1]==0x17,"Trailing bytes were lost when splitting TLS record");
  var plain=new TrackingStream();using(var wrapped=new DpiDesyncStream(plain,null,DpiDesyncMode.TlsRecordSplit)){byte[] message=Encoding.ASCII.GetBytes("GET /");wrapped.Write(message,0,message.Length);Assert(plain.Length==message.Length,"Non-TLS data was buffered");}
  Assert(DpiEngineManager.ChooseVerifiedMode(false,false,false)==null,"Unverified DPI strategy recommended");
  Assert(DpiEngineManager.ChooseVerifiedMode(true,true,true)=="Off","Working direct TLS was not preferred");
  Assert(DpiEngineManager.ChooseVerifiedMode(false,true,true)=="TlsRecordSplit","Verified minimal TLS split was not preferred");
  Assert(DpiEngineManager.ChooseVerifiedMode(false,true,false)=="AutoSplit","Verified fallback not selected");
  var zeroFirst=new TrackingStream();using(var wrapped=new DpiDesyncStream(zeroFirst,null,DpiDesyncMode.TcpMultiSplit)){wrapped.Write(clientHello,0,0);wrapped.Write(clientHello,0,clientHello.Length);Assert(zeroFirst.Writes>1,"Empty write disabled later TLS handling");}
  Console.WriteLine("PASS "+checks+" official profile schema, fixed TLS identities, provider priority, verified updates/last-good cache and DoH framing checks (no external network)");return 0;
 }catch(Exception error){Console.Error.WriteLine(error);return 1;}finally{string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;if(!Path.GetFullPath(root).StartsWith(temp,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(root).StartsWith("Dagami-provider-check-"))throw new IOException("Unsafe fixture cleanup");Directory.Delete(root,true);}}
}

