#requires -Version 5.1
# Offline by default. Optional short I/O probe is confined to a new test-artifacts folder.
param([switch]$BenchmarkIoProbe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root ('test-artifacts\reports-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$src = Join-Path $root 'src'
$files = Get-ChildItem "$src\Features\Diagnostics" -Filter *.cs | ForEach-Object FullName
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
 static TestReport Import(string content,params string[] roles){
  string path=Path.Combine(AppPaths.Data,"result.txt");
  File.WriteAllText(path,content);
  var files=new Dictionary<string,string>{{"结果",path}};
  foreach(string role in roles)files[role]=typeof(ReportTests).Assembly.Location;
  return TestReport.Import(files,CancellationToken.None);
 }
 static void Reject(string text){
  try{Import(text);}
  catch(InvalidDataException){return;}
  catch(System.Xml.XmlException){return;}
  throw new Exception("Invalid input accepted");
 }
 sealed class Steps : IProgress<DiskBenchmark.Step> {
  public List<DiskBenchmark.Round> Results=new List<DiskBenchmark.Round>();
  public double Progress;
  public void Report(DiskBenchmark.Step step){
   if(step.Fraction<Progress||step.Fraction>1)throw new Exception("Progress out of order");
   Progress=step.Fraction;
   if(step.Result!=null)Results.Add(step.Result);
  }
 }
 static void Benchmark(bool probe){
  var target=new BenchVolume(@"X:\","fixture",100L<<30,80L<<30);
  var plan=new DiskBenchmark(target,false,2,1024,5,0,new[]{2,6});
  Check(plan.Profile[0].Queue=="Q8T1"&&plan.Profile[1].Queue=="Q1T1"&&
    DiskBenchmark.Nvme[1].KiB==128&&DiskBenchmark.Nvme[2].Threads==16,"F07 standard and NVMe workloads");
  int calls=0;
  var steps=new Steps();
  plan.MeasureSeries(CancellationToken.None,steps,(work,write)=>{
   if(work.Depth!=32||!work.Random||write!=(calls>=3))throw new Exception("Unexpected workload");
   int n=calls++%3;
   long ops=n==0?5000:n==1?2000:1000;
   return new DiskBenchFile.Sample{Operations=ops,Seconds=2,LatencyTicks=System.Diagnostics.Stopwatch.Frequency*ops*(n==1?200:100)/1000000};
  });
  var results=steps.Results;
  var best=DiskBenchmark.Best(results,2);
  Check(steps.Progress==1&&calls==6&&results.Count==4&&best.Number==1&&best.Iops==1000&&best.MBps==4.096&&
    best.Value(1)==0.004096&&best.Value(3)==200,"F07 excludes warm-up, uses one round for MB/s, GB/s, IOPS and latency");
  var report=plan.Report(results);
  var archive=DiagnosticHistory.Read<TestReport>(DiagnosticHistory.Save("F07","native",report));
  Check(archive.Runs.Count==4&&report.Runs[0].Key==report.Runs[1].Key&&report.Runs[0].Key!=report.Runs[2].Key&&
    !plan.Summary(results).Contains(target.Volume)&&archive.Runs[0].Value==4.096&&archive.Describe(report).Contains("4.10 MB/s"),"F07 native history and public summary");
  var other=new DiskBenchmark(new BenchVolume(@"X:\","different",100L<<30,80L<<30),false,2,1024,5,0,new[]{2});
  Check(other.Report(results).Runs[0].Key!=report.Runs[0].Key,"F07 isolate identical drive letters on different volumes");
  bool rejected=false;
  try{new DiskBenchmark(target,false,0,1024,5,0,new[]{0});}catch(ArgumentException){rejected=true;}
  Check(rejected,"F07 reject invalid count");
  if(!probe)return;
  string root=AppPaths.Data;
  var none=CancellationToken.None;
  using(var file=new DiskBenchFile(root,16)){
   int filled=0;
   file.Prepare(none,n=>filled=n);
   var seq=file.Measure(1048576,8,1,false,false,100,none);
   var rnd=file.Measure(4096,32,16,true,false,100,none);
   var write=file.Measure(4096,1,1,true,true,10,none);
   Check(filled==100&&seq.Operations>0&&rnd.Iops>0&&write.Microseconds>0,"F07 unbuffered sequential, Q32T16 random read and short Q1T1 write");
   bool cancelled=false;
   using(var stop=new CancellationTokenSource()){
    stop.CancelAfter(20);
    try{file.Measure(4096,32,1,true,false,2000,stop.Token);}catch(OperationCanceledException){cancelled=true;}
   }
   Check(cancelled,"F07 cancel active queue");
  }
  Check(!Directory.GetDirectories(root,"ABox-Bench-*").Any(),"F07 temporary directory and file cleaned");
 }
 static void Main(string[] args){
  try{Benchmark(args.Contains("--probe"));}catch(Exception e){Console.Error.WriteLine(e.Message);Environment.Exit(1);}
  var catalog=DiagnosticCatalog.Current;
  Check(catalog.features.Length==13&&catalog.features.SelectMany(catalog.Sources).Distinct().Count()==33,"13 features and 33 distinct references");
  Check(catalog.samples.Length==124&&catalog.samples.Any(s=>s.rel.EndsWith("DiskSpd64L.exe")&&String.IsNullOrEmpty(s.file)),"all metadata and unknown version");
  const string target="<TimeSpan><ThreadCount>1</ThreadCount><Duration>5</Duration><Targets><Target><BlockSize>4096</BlockSize><Random>4096</Random><RequestCount>2</RequestCount><WriteRatio>0</WriteRatio></Target></Targets></TimeSpan>";
  const string run="<TimeSpan><TestTimeSeconds>5</TestTimeSeconds><Latency><AverageTotalMilliseconds>3.2</AverageTotalMilliseconds></Latency><Thread><Target><Path>X</Path><BytesCount>50000000</BytesCount><IOCount>1000</IOCount></Target></Thread></TimeSpan>";
  var xml="<Results><System><Tool><Version>2.2</Version></Tool></System><Profile><TimeSpans>"+target+target+"</TimeSpans></Profile>"+run+run.Replace("3.2","4.2").Replace("50000000","60000000")+"</Results>";
  var disk=Import(xml,"引擎");
  Check(disk.Runs[0].Value==10&&disk.Runs[0].Result.Contains("200 IOPS")&&disk.Describe(null).Contains("中位数 11 MB/s")&&disk.Describe(null).Contains("最佳整轮 #2  12 MB/s    200 IOPS    平均延迟 4.2 ms"),"F07 throughput / IOPS / median / complete winning run");
  Check(Import(xml).Runs[0].Key==null,"missing engine excluded");
  Check(Import(xml.Replace("<Path>X</Path>",""),"引擎").Runs[0].Key==null&&
   Import(xml.Replace(">X<",">Y<"),"引擎").Runs[0].Key!=disk.Runs[0].Key,"different or missing target");
  Reject(xml.Replace(">5<",">0<"));
  Reject("<!DOCTYPE Results [<!ENTITY s 'abc'>]>"+xml);
  var program=typeof(ReportTests).Assembly.Location;
  var copy=Path.Combine(AppPaths.Data,"copy.exe");
  File.Copy(program,copy);
  var first=LocalTool.Read(copy,CancellationToken.None);
  File.AppendAllText(copy,"new data");
  var second=LocalTool.Read(copy,CancellationToken.None);
  Check(first.Parts[0].FileVersion==second.Parts[0].FileVersion&&second.Compare(first).Contains(first.Parts[0].Hash),"F14 same name and file version, new hash");
  var shortcut=LocalTool.Read(Path.Combine(AppPaths.Data,"fixture.lnk"),CancellationToken.None);
  Check(shortcut.GetPath("程序")==program&&shortcut.Arguments=="--fixture","shortcut preview without execution");
  Check(DiagnosticHistory.Read<TestReport>(DiagnosticHistory.Save("F07","disk",disk)).Describe(null)==disk.Describe(null),"saved report round trip");
 }
}
'@ | Set-Content -LiteralPath $test -Encoding UTF8
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /reference:System.Web.Extensions.dll "/resource:$src\Features\Diagnostics\Sources.json,ABox.Sources.json" "/out:$exe" "$src\Core\FileDigest.cs" "$src\Features\Storage\DiskBenchmark.cs" "$src\Platform\Storage\DiskBenchFile.cs" $files $test
if ($LASTEXITCODE) { throw 'Compilation failed' }
$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut("$dir\fixture.lnk")
$shortcut.TargetPath = $exe
$shortcut.Arguments = '--fixture'
$shortcut.Save()
if ($BenchmarkIoProbe) { & $exe --probe } else { & $exe }
if ($LASTEXITCODE) { throw 'Diagnostic report tests failed' }
