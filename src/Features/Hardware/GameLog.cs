using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AWall {
// F03. The sampler cache can roll over or go idle independently of the recording.
internal sealed class SessionStats {
 readonly double maxGap;
 double last=-1;
 double? previous;
 public double? Peak,Mean;
 public double ValidSeconds;
 public SessionStats(double periodSeconds){
  maxGap=2*periodSeconds;
  if(double.IsInfinity(maxGap)||!(maxGap>0))throw new ArgumentOutOfRangeException("periodSeconds");
 }
 public void Add(double seconds,double? value){
  if(!(seconds>last)||seconds<0||double.IsInfinity(seconds))throw new ArgumentOutOfRangeException("seconds");
  if(value.HasValue&&(double.IsInfinity(value.Value)||double.IsNaN(value.Value)))throw new ArgumentOutOfRangeException("value");
  double dt=seconds-last;
  if(value.HasValue&&previous.HasValue&&dt<=maxGap){
   ValidSeconds+=dt;
   double weight=dt/ValidSeconds;
   Mean=Mean.GetValueOrDefault()*(1-weight)+(previous.Value/2+value.Value/2)*weight;
  }
  if(value.HasValue&&(!Peak.HasValue||value>Peak))Peak=value;
  previous=value;last=seconds;
 }
 public double? Coverage(double seconds){
  if(seconds<last||seconds<0||double.IsNaN(seconds)||double.IsInfinity(seconds))throw new ArgumentOutOfRangeException("seconds");
  return seconds==0?(double?)null:Math.Min(1,ValidSeconds/seconds);
 }
}
internal static class GameLog {
 internal sealed class Entry {
  public string Title,Fan,End;
  public long Utc;
  public double Seconds;
  public Dictionary<string,double?> Values;
 }
 internal sealed class Report {
  public Entry Start,End;
  public readonly List<Entry> Samples=new List<Entry>();
  public readonly SortedDictionary<string,SessionStats> Metrics=new SortedDictionary<string,SessionStats>();
  public double Seconds;
  public string Describe(){
   var text=new StringBuilder(Start.Title);
   text.AppendFormat("   ·   {0:yyyy-MM-dd HH:mm:ss}   ·   {1:0.0} 秒   ·   {2} 次采样   ·   {3}\r\n",
    new DateTime(Start.Utc,DateTimeKind.Utc).ToLocalTime(),Seconds,Samples.Count,End==null?"进行中或意外中断":End.End);
   foreach(string state in new[]{Start}.Concat(Samples).Select(row=>row.Fan).Distinct())text.AppendLine(state);
   foreach(var metric in Metrics){
    var s=metric.Value;
    text.AppendLine(metric.Key+"   均值 "+HardwareSampler.Value(s.Mean,"")+"   峰值 "+HardwareSampler.Value(s.Peak,"")+
     "   覆盖 "+HardwareSampler.Percent(100*s.Coverage(Seconds))+"（"+s.ValidSeconds.ToString("0.#")+" 秒）");
   }
   if(Metrics.Count==0)text.AppendLine("没有可用的采样点。");
   return text.ToString();
  }
 }
 internal static string DirectoryPath {get{return Path.Combine(AppPaths.Data,"game-logs");}}
 public static string[] Files(){
  return Directory.Exists(DirectoryPath)?Directory.GetFiles(DirectoryPath,"*.jsonl").OrderByDescending(x=>x).ToArray():new string[0];
 }
 public static string Summary(string path){return Read(path).Describe();}
 public static IEnumerable<Tuple<DateTime,double,string>> Temperatures(string path){
  foreach(var row in Read(path).Samples)foreach(var pair in row.Values)
   if(pair.Value.HasValue&&pair.Key.EndsWith("°C",StringComparison.Ordinal))
    yield return Tuple.Create(new DateTime(row.Utc,DateTimeKind.Utc),pair.Value.Value,pair.Key);
 }
 public static Report Read(string path){
  var report=new Report();var codec=new JavaScriptSerializer{MaxJsonLength=65536};
  using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
  using(var reader=new StreamReader(file)){
   if(file.Length>128*1024*1024)throw new InvalidDataException("记录过大。");
   string line;
   while((line=reader.ReadLine())!=null){
    Entry item;
    try{item=codec.Deserialize<Entry>(line);}
    catch(Exception){if(reader.EndOfStream&&report.Start!=null)break;throw;}
    if(item==null||item.Utc<=0||item.Utc>DateTime.MaxValue.Ticks||item.Seconds<report.Seconds||item.Seconds>86400)
     throw new InvalidDataException("记录时间无效。");
    if(report.Start==null){
     if(item.Title==null||item.Seconds!=0)throw new InvalidDataException("缺少记录头。");
     report.Start=item;continue;
    }
    report.Seconds=item.Seconds;
    if(item.End!=null){report.End=item;break;}
    if(item.Values==null||item.Values.Count>512||report.Samples.Count>=90000)throw new InvalidDataException("记录数据无效。");
    report.Samples.Add(item);
    foreach(var key in item.Values.Keys)if(!report.Metrics.ContainsKey(key))report.Metrics.Add(key,new SessionStats(2));
    if(report.Metrics.Count>1024)throw new InvalidDataException("指标过多。");
    foreach(var metric in report.Metrics){
     double? value;item.Values.TryGetValue(metric.Key,out value);metric.Value.Add(item.Seconds,value);
    }
   }
  }
  if(report.Start==null)throw new InvalidDataException("记录为空。");
  return report;
 }
 internal static Dictionary<string,double?> Values(HardwareSample sample){
  var result=new Dictionary<string,double?>();
  if(sample==null)return result;
  var board=sample.BoardSensors;
  string source=board==null?"本地主板读数":board.Source;
  result["CPU · Windows 负载 %"]=sample.CpuPercent;
  result["内存 · Windows 负载 %"]=sample.MemoryPercent;
  result["CPU · "+source+" "+(board==null?"":board.CpuLabel)+" °C"]=sample.CpuCelsius;
  result["主板 · "+source+" °C"]=sample.BoardCelsius;
  if(board!=null)foreach(var fan in board.Rpm)result[fan.Key+" · "+source+" RPM"]=fan.Value;
  for(int i=0;i<sample.Gpus.Count;i++){
   var g=sample.Gpus[i];if(!g.Celsius.HasValue&&!g.Watts.HasValue&&!g.Utilization.HasValue&&g.Fans.Count==0)continue;
   string identity=g.Pci??(g.Luid.HasValue?"LUID "+g.Luid.Value.ToString("X16"):"#"+(i+1));
   string key="GPU "+identity+" "+g.Name+" · NVML ";
   result[key+"负载 %"]=g.Utilization;result[key+"温度 °C"]=g.Celsius;result[key+"功耗 W"]=g.Watts;
   foreach(var f in g.Fans)result[key+"风扇 "+(f.Index+1)+" RPM"]=f.Rpm;
  }
  foreach(var d in sample.Disks){
   string identity=String.IsNullOrEmpty(d.Identity)?"#"+d.Index:d.Identity.Substring(0,12);
   result["磁盘 "+identity+" "+d.Name+" · Windows °C"]=d.Celsius;
  }
  return result;
 }
}
internal sealed class GameRecorder {
 readonly object gate=new object();
 readonly Stopwatch clock=new Stopwatch();
 readonly JavaScriptSerializer codec=new JavaScriptSerializer();
 readonly StreamWriter writer;
 public readonly int ProcessId;
 public readonly FrameCapture Frames;
 readonly long startTicks;
 public long Started {get{return startTicks;}}
 public readonly string LogPath;
 readonly Timer timer;
 public readonly string Title;
 public volatile string Fan,Status;
 public volatile bool Done;
 public double Elapsed {get{return clock.Elapsed.TotalSeconds;}}
 public GameRecorder(int processId,long start,string title,string fan,bool capture=false){
  Title=title;ProcessId=processId;startTicks=start;Fan=fan;
  Directory.CreateDirectory(GameLog.DirectoryPath);
  string path=Path.Combine(GameLog.DirectoryPath,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+ProcessId+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".jsonl");
  LogPath=path;
  writer=new StreamWriter(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(false));
  try{
   writer.WriteLine(codec.Serialize(new GameLog.Entry{Utc=DateTime.UtcNow.Ticks,Title=Title,Fan=Fan}));writer.Flush();
   clock.Start();
   timer=new Timer(Tick,null,Timeout.Infinite,Timeout.Infinite);
   if(ProcessId>0&&capture)Frames=new FrameCapture(ProcessId,startTicks);
   HardwareSampler.Changed+=Sample;timer.Change(0,2000);
  }catch{if(Frames!=null)Frames.Dispose();HardwareSampler.Changed-=Sample;writer.Dispose();throw;}
 }
 void Tick(object _){
  if(Done)return;
  if(Elapsed>=86390){Stop("已达 24 小时");return;}
  if(ProcessId>0){
   try{using(var process=Process.GetProcessById(ProcessId))
    if(process.HasExited||process.StartTime.ToUniversalTime().Ticks!=startTicks){Stop("进程已退出");return;}}
   catch(ArgumentException){Stop("进程已退出");return;}
   catch(Exception){Stop("无法继续核对进程身份");return;}
  }
  if(Frames!=null)Frames.Pulse();
  HardwareSampler.Request();
 }
 void Sample(){
  lock(gate){
   if(Done)return;
   try{
    var row=new GameLog.Entry{Seconds=Elapsed,Utc=DateTime.UtcNow.Ticks,Fan=Fan,Values=GameLog.Values(HardwareSampler.Current)};
    if(Frames!=null){
     double? ms=Frames.Interval;
     row.Values["游戏 · 提交帧率 FPS"]=1000/ms;
     row.Values["游戏 · 平均帧时间 ms"]=ms;
    }
    writer.WriteLine(codec.Serialize(row));writer.Flush();
    if(writer.BaseStream.Position>120*1024*1024)Stop("单场已达 120 MiB");
   }catch(Exception ex){Stop("写入失败 · "+ex.Message);}
  }
 }
 public void Stop(string message){
  lock(gate){
   if(Done)return;
   HardwareSampler.Changed-=Sample;timer.Dispose();clock.Stop();if(Frames!=null)Frames.Dispose();
   Status=message;
   try{
    using(writer)writer.WriteLine(codec.Serialize(new GameLog.Entry{Utc=DateTime.UtcNow.Ticks,Seconds=Elapsed,End=message}));
   }catch(Exception ex){Status="写入失败 · "+ex.Message;}
   Done=true;
  }
 }
}
}
