using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AWall {
internal static class StabilityResults {
 public const string Template="[ABox Stability 1]\r\nTool=TestMem5\r\nVersion=0.13.1\r\nStartUtc=2026-08-01T02:00:00Z\r\n"+
  "Completed=1,2,3\r\nErrors=0\r\nEndUtc=2026-08-01T02:15:00Z\r\n";
 static long Timestamp(string value){
  DateTimeOffset date;
  if(String.IsNullOrEmpty(value)||!Regex.IsMatch(value,@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|[-+]\d\d:\d\d)$")||
    !DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out date))
   throw new InvalidDataException("时间需要 ISO 8601 日期、时间与时区。");
  return date.UtcTicks;
 }
 public static void Interval(TestReport.Run run,string start,string end){
  if(!String.IsNullOrWhiteSpace(start))run.StartUtc=Timestamp(start);
  if(!String.IsNullOrWhiteSpace(end))run.EndUtc=Timestamp(end);
  if(run.EndUtc>0&&run.EndUtc<run.StartUtc)throw new InvalidDataException("报告结束时间早于开始时间。");
 }
 static string Config(string input){
  if(input==null)return "未附配置";
  var lines=input.Split('\n').Select(s=>s.Trim()).Where(s=>s.Length<=1024&&Regex.IsMatch(s,
    @"^(Cycles|Test Sequence|[^=]*(Window|Thread|Reserve)[^=]*|TortureMem|TortureTime)\s*=",RegexOptions.IgnoreCase));
  return "配置摘录（原单位）  "+String.Join("   ",lines.Take(24));
 }
 static string Field(Dictionary<string,string> data,string name){
  string value;return data.TryGetValue(name,out value)?value:null;
 }
 static string Time(long ticks){return ticks==0?"未知":new DateTime(ticks,DateTimeKind.Utc).ToString("u");}
 public static void Parse(TestReport report,string text){
  string[] lines=text.Split('\n').Select(s=>s.Trim()).Where(s=>s.Length!=0).ToArray();
  if(lines.Length==0)throw new InvalidDataException("空记录。");
  if(lines.Any(s=>s.Length>16384)||lines.Length>100000)throw new InvalidDataException("记录过长，请分批导入。");
  if(lines[0].Trim('=',' ').Equals("TestMem5 Log File",StringComparison.OrdinalIgnoreCase)){
   ParseTestMem(report,lines);return;
  }
  if(lines[0]!="[ABox Stability 1]"){
   ParsePrime(report,lines);return;
  }
  var data=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var line in lines.Skip(1)){
   int at=line.IndexOf('=');
   if(at<1||data.ContainsKey(line.Substring(0,at).Trim()))throw new InvalidDataException("结果行无效或包含重复字段。");
   data.Add(line.Substring(0,at).Trim(),line.Substring(at+1).Trim());
  }
  var run=new TestReport.Run();
  string version=Field(data,"Version"),tool=Field(data,"Tool"),stages=Field(data,"Completed");
  Interval(run,Field(data,"StartUtc"),Field(data,"EndUtc"));
  uint count;string errors=UInt32.TryParse(Field(data,"Errors"),out count)?count.ToString():null;
  bool complete=run.StartUtc>0&&run.EndUtc>run.StartUtc;
  if(complete)run.Key=TestReport.Key(tool,version,report.Hash("程序"),report.Hash("核心 DLL"),report.Hash("配置"),stages,
    errors==null?null:"有计数",(run.EndUtc-run.StartUtc).ToString(CultureInfo.InvariantCulture));
  run.Conditions=DiagnosticCatalog.Known(tool)+" "+DiagnosticCatalog.Known(version)+"    "+Time(run.StartUtc)+" — "+Time(run.EndUtc)+"\r\n"+Config(report.Configuration);
  run.Result=(complete?"有起止标记":"记录不完整")+"   ·   已完成阶段 "+DiagnosticCatalog.Known(stages)+"   ·   错误数 "+DiagnosticCatalog.Known(errors);
  report.Runs.Add(run);
 }
 // Recognize the English log layout only. A time of day without a date is not a UTC timestamp.
 static void ParseTestMem(TestReport report,string[] lines){
  var program=report.Files.FirstOrDefault(p=>p.Role=="程序");
  string version=program==null?null:program.FileVersion;
  string start=null,custom=null,elapsed=null,errors=null;
  var failures=new List<string>();
  Action finish=delegate{
   if(start==null)return;
   if(report.Runs.Count>=512)throw new InvalidDataException("一次最多导入 512 轮。");
   var run=new TestReport.Run();
   if(elapsed!=null&&errors!=null)
    run.Key=TestReport.Key("TestMem5",version,report.Hash("程序"),report.Hash("核心 DLL"),report.Hash("配置"),custom,elapsed);
   run.Conditions="TestMem5 英文日志   ·   所附程序 "+DiagnosticCatalog.Known(version)+"\r\n"+start+"   "+custom+"\r\n"+Config(report.Configuration);
   run.Result=(elapsed==null?"记录不完整":"结束标记   ·   用时 "+elapsed)+"   ·   错误数 "+DiagnosticCatalog.Known(errors)+
    (failures.Count==0?"":"\r\n报错的测试项与时间  "+String.Join("  ",failures.Take(100)));
   report.Runs.Add(run);start=elapsed=errors=null;failures.Clear();
  };
  foreach(var line in lines){
   if(line.Trim('=',' ').Equals("TestMem5 Log File",StringComparison.OrdinalIgnoreCase)){finish();custom=null;continue;}
   if(line.StartsWith("Customize:",StringComparison.OrdinalIgnoreCase)){custom=line;continue;}
   if(line.StartsWith("Start testing at ",StringComparison.OrdinalIgnoreCase)){finish();start=line;continue;}
   if(start==null)continue;
   var failure=Regex.Match(line,@"^Error in test #(\d+) through ([\d:.]+)",RegexOptions.IgnoreCase);
   if(failure.Success)failures.Add("#"+failure.Groups[1].Value+" @ "+failure.Groups[2].Value.TrimEnd('.'));
   var end=Regex.Match(line,@"^Test(ing|ed) is completed through ([\d:.]+)",RegexOptions.IgnoreCase);
   if(end.Success)elapsed=end.Groups[2].Value.TrimEnd('.');
   if(elapsed==null)continue;
   var total=Regex.Match(line,@"\bdetected (\d+) error",RegexOptions.IgnoreCase);
   if(total.Success)errors=total.Groups[1].Value;
   else if(failures.Count==0&&Regex.IsMatch(line,@"\b(no errors? (was |were )?detected|errors? (is |are )?not detected)\b",RegexOptions.IgnoreCase))errors="0";
  }
  finish();
 }
 // Prime95 reports are append-only. Keep each completion line separate. A self-test
 // line cannot establish the start of a run or a zero error count.
 static void ParsePrime(TestReport report,string[] lines){
  var stages=new List<string>();string lastTime=null;
  foreach(string line in lines){
   if(line.StartsWith("[")&&line.EndsWith("]")){lastTime=line;continue;}
   if(line.StartsWith("Self-test ",StringComparison.OrdinalIgnoreCase)||
     line.IndexOf("FATAL ERROR",StringComparison.OrdinalIgnoreCase)>=0||
     line.IndexOf("Hardware failure",StringComparison.OrdinalIgnoreCase)>=0)stages.Add(line);
   var match=Regex.Match(line,@"^Torture Test completed (.+?)\s*-\s*(\d+) errors?,\s*(\d+) warnings?",RegexOptions.IgnoreCase);
   if(!match.Success)continue;
   report.Runs.Add(new TestReport.Run{Conditions="Prime95  ·  英文 results.txt    "+lastTime+"   "+match.Groups[1].Value+"\r\n"+Config(report.Configuration),
    Result="结束标记   ·   错误数 "+match.Groups[2].Value+"   ·   警告 "+match.Groups[3].Value+
     "\r\n上条结束标记后报告的阶段  "+DiagnosticCatalog.Known(String.Join("  ",stages))});
   stages.Clear();lastTime=null;
   if(report.Runs.Count>512)throw new InvalidDataException("一次最多导入 512 轮。");
  }
  if(stages.Count!=0)report.Runs.Add(new TestReport.Run{Conditions="Prime95  ·  "+lastTime,
   Result="记录不完整，错误数未知。\r\n"+String.Join("\r\n",stages)});
  if(report.Runs.Count==0)throw new InvalidDataException("无法识别此日志。请选择 Prime95 英文完成记录，或按页面模板整理为 ABox Stability 1。");
 }
}
}
