#requires -Version 5.1
# Offline fixtures only. No installed utility or benchmark is executed.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root ('test-artifacts\reports-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$src = Join-Path $root 'src'
$files = Get-ChildItem "$src\Features\Diagnostics" -Filter *.cs | Where-Object Name -ne 'ReportSensors.cs' | ForEach-Object FullName
$exe = Join-Path $dir 'ReportTests.exe'
$test = Join-Path $dir 'ReportTests.cs'
@'
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using AWall;
namespace AWall { internal static class AppPaths { public static string Data=AppDomain.CurrentDomain.BaseDirectory; } }
class ReportTests {
 static void Check(bool ok,string name){
  if(!ok)throw new Exception(name);
  Console.WriteLine("PASS "+name);
 }
 static TestReport Import(string id,string content,params string[] roles){
  string path=Path.Combine(AppPaths.Data,"result.txt");
  File.WriteAllText(path,content);
  var files=new Dictionary<string,string>{{"结果",path}};
  foreach(string role in roles)files[role]=role=="配置"?Path.Combine(AppPaths.Data,"fixture.cfg"):typeof(ReportTests).Assembly.Location;
  return TestReport.Import(id,files,CancellationToken.None);
 }
 static void Reject(string id,string text){
  try{Import(id,text);}
  catch(InvalidDataException){return;}
  catch(System.Xml.XmlException){return;}
  throw new Exception("Invalid input accepted");
 }
 static void Main(){
  var catalog=DiagnosticCatalog.Current;
  Check(catalog.features.Length==19&&catalog.features.SelectMany(catalog.Sources).Distinct().Count()==56,"19 features and 56 distinct references");
  Check(catalog.samples.Length==124&&catalog.samples.Any(s=>s.rel.EndsWith("DiskSpd64L.exe")&&String.IsNullOrEmpty(s.file)),"all metadata and unknown version");
  const string target="<TimeSpan><ThreadCount>1</ThreadCount><Duration>5</Duration><Targets><Target><BlockSize>4096</BlockSize><Random>4096</Random><RequestCount>2</RequestCount><WriteRatio>0</WriteRatio></Target></Targets></TimeSpan>";
  const string run="<TimeSpan><TestTimeSeconds>5</TestTimeSeconds><Latency><AverageTotalMilliseconds>3.2</AverageTotalMilliseconds></Latency><Thread><Target><Path>X</Path><BytesCount>50000000</BytesCount><IOCount>1000</IOCount></Target></Thread></TimeSpan>";
  var xml="<Results><System><Tool><Version>2.2</Version></Tool></System><Profile><TimeSpans>"+target+target+"</TimeSpans></Profile>"+run+run.Replace("3.2","4.2").Replace("50000000","60000000")+"</Results>";
  var disk=Import("F07",xml,"引擎");
  Check(disk.Runs[0].Value==10&&disk.Runs[0].Result.Contains("200 IOPS")&&disk.Describe(null).Contains("中位数 11 MB/s")&&disk.Describe(null).Contains("最佳整轮 #2  12 MB/s    200 IOPS    平均延迟 4.2 ms"),"F07 throughput / IOPS / median / complete winning run");
  Check(Import("F07",xml).Runs[0].Key==null,"missing engine excluded");
  Check(Import("F07",xml.Replace("<Path>X</Path>",""),"引擎").Runs[0].Key==null&&
   Import("F07",xml.Replace(">X<",">Y<"),"引擎").Runs[0].Key!=disk.Runs[0].Key,"different or missing target");
  Reject("F07",xml.Replace(">5<",">0<"));
  Reject("F07","<!DOCTYPE Results [<!ENTITY s 'abc'>]>"+xml);
  const string header="score,demo,renderer,api,api_version,width,height,antialiasing,fullscreen,duration,version,fps_avg,max_gpu_temp\r\n";
  const string csv=header+"90,\"test,\"\"A\"\"\",card,GL,4.1,1920,1080,0,0,10,2.1,30,\r\n";
  var gpu=Import("F18",csv);
  Check(gpu.Runs[0].Conditions.Contains("test,\"A\"")&&gpu.Runs[0].Result.Contains("fps_avg 30")&&gpu.Runs[0].Result.Contains("温度 未知"),"F18 reordered CSV, quotes and missing temperature");
  Check(gpu.Runs[0].Key!=null&&Import("F18",csv.Replace("1920","1280")).Describe(gpu).Contains("未比较"),"different resolution");
  Check(Import("F18",csv.Replace(",GL,",",,")).Runs[0].Key==null,"unknown graphics API");
  Reject("F18",header+"\"unterminated");
  string config=Path.Combine(AppPaths.Data,"fixture.cfg");
  File.WriteAllText(config,"Cycles=0\nUnknown=keep\nTest Sequence=1,3");
  var roles=new[]{"程序","核心 DLL","配置"};
  var tm=Import("F17",StabilityResults.Template,roles);
  Check(tm.Runs[0].Key!=Import("F17",StabilityResults.Template.Replace("02:15","03:15"),roles).Runs[0].Key,"stability run length");
  File.AppendAllText(config,"\nThreads=8");
  Check(tm.Runs[0].Key!=null&&tm.Describe(null).Contains("Cycles=0")&&tm.Describe(null).Contains("Unknown=keep")&&
    tm.Runs[0].Key!=Import("F17",StabilityResults.Template,roles).Runs[0].Key,"F17 config identity and unknown fields");
  Check(Import("F17","[ABox Stability 1]\nVersion=0.13.1").Describe(null).Contains("记录不完整   ·   已完成阶段 未知   ·   错误数 未知"),"incomplete and missing errors");
  Check(Import("F17","Self-test 8K passed!\nTorture Test completed 1 hours, 2 minutes - 3 errors, 0 warnings.").Runs[0].Result.Contains("错误数 3"),"Prime95 summary");
  Check(Import("F17","Torture Test completed 5 minutes - 0 errors, 0 warnings.\n[12:34]\nFATAL ERROR: mismatch").Runs[1].Result.Contains("记录不完整"),"interrupted Prime95 tail");
  var tm5=Import("F17","=== TestMem5 Log File ===\nStart testing at 12:00\nError in test #6 through 0:02.50.\nTesting is completed through 0:05.50,\ndetected 2 error(s).\nStart testing at 12:45");
  Check(tm5.Runs.Count==2&&tm5.Runs[0].Result.Contains("#6")&&tm5.Runs[0].Result.Contains("错误数 2")&&tm5.Runs[1].Result.Contains("记录不完整"),"TM5 complete and interrupted sessions");
  var program=typeof(ReportTests).Assembly.Location;
  var path=Path.Combine(AppPaths.Data,"sample.img");
  File.WriteAllText(path,"one");
  var before=LocalTool.Read(program,null,path,CancellationToken.None);
  var saved=DiagnosticHistory.Save("F19","fixture",before);
  File.WriteAllText(path,"two");
  var after=LocalTool.Read(program,null,path,CancellationToken.None);
  Check(after.Compare(DiagnosticHistory.Read<LocalTool>(saved)).Contains("镜像")&&after.Compare(before).Contains("待复核")&&after.GetPath("版本清单")==null,"F19 image-only replacement / absent manifest");
  var copy=Path.Combine(AppPaths.Data,"copy.exe");
  File.Copy(program,copy);
  var first=LocalTool.Read(copy,null,null,CancellationToken.None);
  File.AppendAllText(copy,"new data");
  var second=LocalTool.Read(copy,null,null,CancellationToken.None);
  Check(first.Parts[0].FileVersion==second.Parts[0].FileVersion&&second.Compare(first).Contains(first.Parts[0].Hash),"F14 same name and file version, new hash");
  var shortcut=LocalTool.Read(Path.Combine(AppPaths.Data,"fixture.lnk"),null,null,CancellationToken.None);
  Check(shortcut.GetPath("程序")==program&&shortcut.Arguments=="--fixture","shortcut preview without execution");
  Check(DiagnosticHistory.Read<TestReport>(DiagnosticHistory.Save("F18","gpu",gpu)).Describe(null)==gpu.Describe(null),"saved report round trip");
 }
}
'@ | Set-Content -LiteralPath $test -Encoding UTF8
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /reference:System.Web.Extensions.dll "/resource:$src\Features\Diagnostics\Sources.json,ABox.Sources.json" "/out:$exe" "$src\Core\FileDigest.cs" $files $test
if ($LASTEXITCODE) { throw 'Compilation failed' }
$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut("$dir\fixture.lnk")
$shortcut.TargetPath = $exe
$shortcut.Arguments = '--fixture'
$shortcut.Save()
& $exe
if ($LASTEXITCODE) { throw 'Diagnostic report tests failed' }
