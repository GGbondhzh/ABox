using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace AWall {
// DiskSpd XML output, distinct from the XML input profile and CrystalDiskMark UI indices.
internal static class DiskResults {
 static string Field(XmlNode node,string key){
  XmlNode value=node==null?null:node.SelectSingleNode(key);
  return value==null?null:value.InnerText.Trim();
 }
 static string Unsigned(XmlNode node,string key,bool allowZero=false){
  ulong value;
  return UInt64.TryParse(Field(node,key),NumberStyles.None,CultureInfo.InvariantCulture,out value)&&(value>0||allowZero)?
   value.ToString(CultureInfo.InvariantCulture):null;
 }
 static string Enabled(XmlNode node,string field){
  string value=Field(node,field);
  return value=="true"||value=="1"?"开":value==null||value=="false"||value=="0"?"关":null;
 }
 public static void Parse(TestReport report,Stream stream){
  var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8*1024*1024};
  var doc=new XmlDocument{XmlResolver=null};
  using(var reader=XmlReader.Create(stream,settings)){
   int nodes=0;
   while(reader.Read())if(reader.Depth>48||++nodes>500000)throw new InvalidDataException("XML 结构过于复杂。");
  }
  stream.Position=0;
  using(var reader=XmlReader.Create(stream,settings))doc.Load(reader);
  var profiles=doc.SelectNodes("/Results/Profile/TimeSpans/TimeSpan");
  var spans=doc.SelectNodes("/Results/TimeSpan");
  if(spans.Count>512)throw new InvalidDataException("一次最多导入 512 轮。");
  string version=Field(doc,"/Results/System/Tool/Version")??Field(doc,"/Results/Tool/Version");
  var engine=report.Files.FirstOrDefault(f=>f.Role=="引擎");
  bool supplied=String.IsNullOrEmpty(version)&&engine!=null;
  if(supplied)version=engine.FileVersion;
  Func<string,string> v=DiagnosticCatalog.Known;
  for(int i=0;i<spans.Count;i++){
   var span=spans[i];
   var profile=profiles.Count==spans.Count?profiles[i]:null;
   var targets=span.SelectNodes("Thread/Target");
   var seconds=TestReport.Number(Field(span,"TestTimeSeconds"));
   if(targets.Count==0||!seconds.HasValue||seconds<=0||seconds<0.000001)
    throw new InvalidDataException("缺少 DiskSpd 线程结果或有效秒数。");
   decimal bytes=0,operations=0;
   foreach(XmlNode node in targets){
    ulong b,o;
    if(!UInt64.TryParse(Unsigned(node,"BytesCount",true),out b)||!UInt64.TryParse(Unsigned(node,"IOCount",true),out o))
     throw new InvalidDataException("结果缺少有效的 BytesCount 或 IOCount。");
    bytes+=b;operations+=o;
   }
   var conditions=new List<string>();string key=null;
   var paths=targets.Cast<XmlNode>().Select(n=>Field(n,"Path")).Distinct().ToArray();
   string path=paths.Length==1?paths[0]:null;
   string threads=Unsigned(span,"ThreadCount")??Unsigned(profile,"ThreadCount");
   string duration=Unsigned(profile,"Duration");
   if(profile!=null)foreach(XmlNode t in profile.SelectNodes("Targets/Target")){
    string block=Unsigned(t,"BlockSize"),random=Unsigned(t,"Random"),stride=Unsigned(t,"StrideSize",true);
    string mode=random!=null?"随机 "+random+" B"+(Field(t,"RandomRatio")==null?"":" · "+Field(t,"RandomRatio")+"%"):
     stride==null?null:"顺序 "+stride+" B";
    string depth=Unsigned(profile,"RequestCount")??Unsigned(t,"RequestCount");
    string ratio=Unsigned(t,"WriteRatio",true);
    if(ratio!=null&&Double.Parse(ratio,CultureInfo.InvariantCulture)>100)ratio=null;
    string os=Enabled(t,"DisableOSCache"),local=Enabled(t,"DisableLocalCache"),write=Enabled(t,"WriteThrough");
    conditions.Add("块 "+v(block)+" B   ·   "+v(mode)+"   ·   队列深度 "+v(depth)+"   ·   写 "+v(ratio)+"%"+
     "\r\n禁用系统缓存 "+v(os)+"   ·   禁用本地缓存 "+v(local)+"   ·   写穿 "+v(write)+"（缺省按标准配置）");
    // Multiple targets share the aggregate result. Don't rank them as a single device.
    if(conditions.Count==1)
     key=TestReport.Key("DiskSpd",report.Hash("引擎"),version,path,block,mode,threads,depth,ratio,os,local,write,duration,profile.OuterXml);
    else key=null;
   }
   var latency=TestReport.Number(Field(span,"Latency/AverageTotalMilliseconds")??Field(span,"Latency/AverageLatencyMilliseconds")??Field(span,"AverageLatencyMilliseconds"));
   if(!latency.HasValue&&targets.Count==1)latency=TestReport.Number(Field(targets[0],"AverageLatencyMilliseconds"));
   if(latency<0)latency=null;
   double rate=(double)bytes/seconds.Value/1000000.0;
   report.Runs.Add(new TestReport.Run{Key=key,Value=rate,Unit="MB/s",
    Conditions="DiskSpd "+v(version)+(supplied?"（所附引擎）":"")+"   ·   目标 "+String.Join("、",paths.Select(v))+
     "\r\n线程 "+v(threads)+"   ·   设定 "+v(duration)+" s   ·   实测 "+
     TestReport.Format(seconds)+" s\r\n"+(conditions.Count==0?"未提供完整配置":String.Join("\r\n",conditions)),
    Result=TestReport.Format(rate)+" MB/s    "+TestReport.Format((double)operations/seconds)+" IOPS    平均延迟 "+TestReport.Format(latency)+" ms"});
  }
 }
}
}
