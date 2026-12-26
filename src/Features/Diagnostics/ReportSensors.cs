using System;
using System.IO;
using System.Linq;
using System.Text;

namespace AWall {
internal static class ReportSensors {
 public static string Describe(TestReport report,string path){
  var points=GameLog.Temperatures(path).ToArray();
  var text=new StringBuilder("ABox 独立温度记录   ·   "+Path.GetFileName(path)+"\r\n");
  if(points.Length==0)return text+"该时段无温度样本。";
  var valid=report.Runs.Where(r=>r.StartUtc!=0&&r.EndUtc>r.StartUtc).ToArray();
  if(valid.Length!=1||report.Runs.Count!=1)
   text.AppendLine("手动选取的整场记录，无法与单轮时间自动对齐。");
  else{
   var run=valid[0];
   points=points.Where(p=>p.Item1.Ticks>=run.StartUtc&&p.Item1.Ticks<=run.EndUtc).ToArray();
   if(points.Length==0)return text+"所选记录与报告时段没有重叠样本。";
   text.AppendLine("按报告起止 UTC 截取。时间误差按首尾采样点与报告边界的差值计算。");
  }
  foreach(var group in points.GroupBy(p=>p.Item3)){
   var series=group.OrderBy(p=>p.Item1).ToArray();
   var start=series.First().Item1;var end=series.Last().Item1;
   var gaps=series.Zip(series.Skip(1),(a,b)=>(b.Item1-a.Item1).TotalSeconds).Where(s=>s>4).ToArray();
   text.AppendFormat("{0}   峰值 {1:0.#}   {2} 点   {3:u} — {4:u}\r\n",group.Key,series.Max(p=>p.Item2),series.Length,start,end);
   if(valid.Length==1&&report.Runs.Count==1)
    text.AppendFormat("首尾偏差 {0:0.##} / {1:0.##} s    ",TimeSpan.FromTicks(start.Ticks-valid[0].StartUtc).TotalSeconds,
     TimeSpan.FromTicks(valid[0].EndUtc-end.Ticks).TotalSeconds);
   text.AppendFormat("超过 4 秒的断档 {0} 处，最长 {1:0.#} s\r\n",gaps.Length,gaps.DefaultIfEmpty().Max());
   text.AppendLine("时间序列（最多 60 点，秒 / °C）");
   for(int i=0;i<series.Length;i+=Math.Max(1,(int)Math.Ceiling(series.Length/60.0)))
    text.AppendFormat("{0:0.#}s/{1:0.#}    ",(series[i].Item1-start).TotalSeconds,series[i].Item2);
   text.AppendLine();
  }
  return text.ToString();
 }
}
}
