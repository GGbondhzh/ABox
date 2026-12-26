using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AWall {
// Preserve each measurement intact. Only compare rows with complete, identical conditions.
internal sealed class TestReport {
 public sealed class Run {
  public string Conditions,Result,Key,Unit;
  public double? Value;
  public long StartUtc,EndUtc;
 }
 public List<Run> Runs=new List<Run>();
 public List<ToolPart> Files=new List<ToolPart>();
 public string Configuration;
 public string Temperatures {get;set;}
 public string Hash(string role){
  var part=Files.FirstOrDefault(f=>f.Role==role);
  return part==null?null:part.Hash;
 }
 public static string Key(params string[] parts){
  if(parts.Any(s=>String.IsNullOrWhiteSpace(s)||s=="未知"||s=="—"||s=="N/A"))return null;
  return String.Concat(parts.Select(s=>s.Length+":"+s));
 }
 public static double? Number(string s){
  double value;
  return Double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&
   !Double.IsNaN(value)&&!Double.IsInfinity(value)?value:(double?)null;
 }
 public static string Format(double? value){return value.HasValue?value.Value.ToString("0.###",CultureInfo.InvariantCulture):"未知";}
 public static TestReport Import(string id,Dictionary<string,string> paths,CancellationToken token){
  var report=new TestReport();
  string path=ToolPart.LocalPath(paths["结果"]);
  using(var guard=File.OpenRead(path)){
   if(guard.Length>8*1024*1024)throw new InvalidDataException("结果文件超过 8 MiB，请分批导入。");
   report.Files.Add(ToolPart.Read("结果",path,token));
   foreach(var pair in paths.Where(p=>p.Key!="结果"&&p.Value!=null)){
    if(pair.Key=="配置"){
     using(var config=File.OpenRead(ToolPart.LocalPath(pair.Value))){
      if(config.Length>256*1024)throw new InvalidDataException("配置文件超过 256 KiB。");
      report.Configuration=File.ReadAllText(pair.Value);
      if(report.Configuration.Contains("\0"))throw new InvalidDataException("配置应为文本。");
      report.Files.Add(ToolPart.Read(pair.Key,pair.Value,token));
     }
    }else report.Files.Add(ToolPart.Read(pair.Key,pair.Value,token));
   }
   token.ThrowIfCancellationRequested();
   if(id=="F07")DiskResults.Parse(report,guard);
   else{
    string text=File.ReadAllText(path);
    if(text.Contains("\0"))throw new InvalidDataException("结果应为文本。");
    if(id=="F18")ScoreResults.Parse(report,text);
    else StabilityResults.Parse(report,text);
   }
   if(report.Runs.Count==0)throw new InvalidDataException("未识别到可用的测试记录。");
   token.ThrowIfCancellationRequested();
   return report;
  }
 }
 public string Describe(TestReport baseline){
  var text=new StringBuilder();
  if(Files.Count!=0)text.AppendLine("当前记录  "+Path.GetFileName(Files[0].PathName));
  if(baseline!=null&&baseline.Files.Count!=0)
   text.AppendLine("对照档案  "+Path.GetFileName(baseline.Files[0].PathName));
  var known=baseline==null?null:baseline.Runs.Where(r=>r.Key!=null).ToLookup(r=>r.Key);
  int count=0;
  foreach(var run in Runs){
   text.AppendLine("第 "+(++count)+" 轮    "+run.Conditions).AppendLine(run.Result);
   if(run.Key==null)text.AppendLine("条件不全或结果不完整，仅保留原始记录。");
   else if(known!=null){
    var matches=known[run.Key].ToArray();
    if(matches.Length==0)text.AppendLine("对照档案中无相同条件，未比较。");
    else{
     text.AppendLine("相同条件的历史结果（"+matches.Length+" 轮）");
     foreach(var old in matches.Take(3))text.AppendLine(old.Result);
     if(matches.Length>3)text.AppendLine("仅显示前三轮。");
    }
   }
   text.AppendLine();
   if(text.Length>400000){text.AppendLine("预览较长，省略后续轮次。");break;}
  }
  foreach(var group in Runs.Where(r=>r.Key!=null&&r.Value.HasValue).GroupBy(r=>r.Key).Where(g=>g.Count()>1)){
   var sorted=group.OrderBy(r=>r.Value).ToArray();int n=sorted.Length;
   double median=sorted[n/2].Value.Value/2+sorted[(n-1)/2].Value.Value/2;
   var best=sorted[n-1];
   text.AppendLine("同条件 "+n+" 轮   ·   "+best.Conditions);
   text.AppendLine("中位数 "+Format(median)+" "+best.Unit+"   ·   最佳整轮 #"+(Runs.IndexOf(best)+1)+"  "+best.Result);
  }
  if(!String.IsNullOrEmpty(Temperatures))text.AppendLine().AppendLine(Temperatures);
  if(baseline!=null&&!String.IsNullOrEmpty(baseline.Temperatures))
   text.AppendLine().AppendLine("对照档案的独立温度记录").AppendLine(baseline.Temperatures);
  if(Configuration!=null)text.AppendLine().AppendLine("配置原文（含未识别字段）").AppendLine(Configuration);
  foreach(var file in Files)text.AppendLine().AppendLine(file.ToString());
  return text.ToString();
 }
}
}
