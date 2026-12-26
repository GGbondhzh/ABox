using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AWall {
internal static class ScoreResults {
 // Quoted cells may contain delimiters, CR/LF and doubled quotes.
 static IEnumerable<string[]> Rows(string text){
  var sep=text.TakeWhile(c=>c!='\n'&&c!='\r').FirstOrDefault(c=>c==','||c==';'||c=='\t');
  if(sep==0)throw new InvalidDataException("请导入带表头的 CSV。");
  var row=new List<string>();var field=new StringBuilder();
  bool quoted=false,closed=false;
  for(int i=0;i<=text.Length;i++){
   char c=i<text.Length?text[i]:'\n';
   if(quoted){
    if(c!='"')field.Append(c);
    else if(i+1<text.Length&&text[i+1]=='"'){field.Append('"');i++;}
    else{quoted=false;closed=true;}
   }else if(c==sep||c=='\r'||c=='\n'){
    row.Add(field.ToString().Trim());field.Clear();closed=false;
    if(row.Count>192)throw new InvalidDataException("CSV 列数过多。");
    if(c!=sep){
     if(row.Any(s=>s!=""))yield return row.ToArray();
     row.Clear();
    }
   }else if(c=='"'&&!closed&&field.Length==0)quoted=true;
   else if(c=='"'||closed&&!Char.IsWhiteSpace(c))throw new InvalidDataException("CSV 引号格式错误。");
   else field.Append(c);
   if(field.Length>16384)throw new InvalidDataException("CSV 字段过长。");
  }
  if(quoted)throw new InvalidDataException("CSV 引号未闭合。");
 }
 static string Positive(string value){return TestReport.Number(value)>0?value:null;}
 public static void Parse(TestReport report,string text){
  string[] headers=null;
  foreach(var row in Rows(text.TrimStart('\ufeff'))){
   if(headers==null){
    headers=row.Select(s=>s.ToLowerInvariant()).ToArray();
    if(headers.Distinct().Count()!=headers.Length||!headers.Contains("renderer")||!headers.Contains("demo")||!headers.Contains("score"))
     throw new InvalidDataException("未找到 FurMark 表头 demo、renderer、score，或列名重复。");
    continue;
   }
   if(row.Length!=headers.Length)throw new InvalidDataException("CSV 列数与表头不符。");
   if(report.Runs.Count>=2000)throw new InvalidDataException("一次最多导入 2,000 条成绩。");
   Func<string,string> get=name=>{int i=Array.IndexOf(headers,name);return i<0?null:row[i];};
   Func<string,string> v=name=>DiagnosticCatalog.Known(get(name));
   var version=get("furmark_version")??get("version")??get("app_version");
   var gui=report.Files.FirstOrDefault(f=>f.Role=="界面");
   bool attached=String.IsNullOrEmpty(version)&&gui!=null;
   if(attached)version=gui.FileVersion;
   string api=get("api")??get("graphics_api");
   string apiVersion=get("api_version");
   bool explicitApi=Regex.IsMatch(apiVersion??"",@"\b(OpenGL|GL|Vulkan|VK|D3D|DirectX)",RegexOptions.IgnoreCase);
   var score=TestReport.Number(get("score"));
   if(score<0)score=null;
   var fps=headers.Where(s=>s.Contains("fps")).Select(s=>s+" "+v(s)).ToArray();
   string key=TestReport.Key("FurMark",version,get("renderer"),get("demo"),get("api_version"),Positive(get("width")),
    Positive(get("height")),get("antialiasing"),get("fullscreen"),Positive(get("duration")),explicitApi?apiVersion:api,
    report.Hash("界面")??"未附界面",report.Hash("命令行")??"未附命令行",report.Hash("渲染组件")??"未附渲染组件");
   var run=new TestReport.Run{
    Key=score.HasValue?key:null,Value=score,Unit="分",
    Conditions="FurMark "+DiagnosticCatalog.Known(version)+(attached?"（CSV 缺版本，采用所附界面版本）":"")+"  ·  "+v("renderer")+"  ·  "+v("demo")+"  ·  "+
     (explicitApi?"":DiagnosticCatalog.Known(api)+" ")+v("api_version")+"\r\n"+v("width")+" × "+v("height")+"   全屏 "+v("fullscreen")+
     "   抗锯齿 "+v("antialiasing")+"   duration "+v("duration")+"（原单位）",
    Result="得分 "+TestReport.Format(score)+"   ·   工具最高温度 "+v("max_gpu_temp")+" °C    "+
     (fps.Length==0?"FPS 未知":String.Join("   ",fps))
   };
   var date=get("date");var time=get("time");
   if(date!=null||time!=null)run.Conditions+="   ·   "+date+" "+time;
   StabilityResults.Interval(run,get("start_utc"),get("end_utc"));
   report.Runs.Add(run);
  }
 }
}
}
