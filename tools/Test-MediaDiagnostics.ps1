# Offline tests. -ReadOnlyProbe also reads sensors, DXGI profiles and WASAPI endpoint formats.
# -VideoFile opens a supplied local MP4 muted on a hidden native test surface.
param([switch]$ReadOnlyProbe,[string]$VideoFile)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root 'test-artifacts\media-tests'
New-Item -Path $out -ItemType Directory -Force | Out-Null
$source=Join-Path $out 'MediaTests.cs'
$binary=Join-Path $out 'MediaTests.exe'
$test=@'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using AWall;
namespace AWall {
 public static class AppPaths {public static string Data=AppDomain.CurrentDomain.BaseDirectory;}
}
internal class MediaTests {
 static int checks;
 static void Check(bool condition,string text){
  if(!condition)throw new Exception(text);
  checks++;
 }
 static void Logs(){
  var stats=new SessionStats(2);
  var times=new[]{1,3,7,12,13,14,16};
  var values=new double?[]{-4,4,8,120,null,0,8};
  var codec=new JavaScriptSerializer();
  string path=Path.Combine(AppPaths.Data,"fixture.jsonl");
  long utc=DateTime.UtcNow.Ticks;
  string key="GPU · NVML °C";
  using(var writer=new StreamWriter(path)){
   writer.WriteLine(codec.Serialize(new GameLog.Entry{Title="Game",Fan="Preview",Utc=utc}));
   for(int i=0;i<times.Length;i++){
    stats.Add(times[i],values[i]);
    var row=new GameLog.Entry{Utc=utc+times[i]*TimeSpan.TicksPerSecond,Seconds=times[i],Fan="Preview",
     Values=new Dictionary<string,double?>{{key,values[i]}}};
    writer.WriteLine(codec.Serialize(row));
   }
  }
  Check(stats.Mean==4&&stats.Peak==120&&stats.ValidSeconds==8&&stats.Coverage(16)==0.5,"F03 sparse temperatures");
  var report=GameLog.Read(path);
  Check(report.End==null&&report.Metrics[key].Mean==4&&report.Seconds==16,"F03 interrupted record");
  Check(GameLog.Temperatures(path).Count()==6&&GameLog.Temperatures(path).Last().Item1.Ticks==utc+16*TimeSpan.TicksPerSecond,"F03 UTC");
  var test=new TestReport();
  test.Runs.Add(new TestReport.Run{StartUtc=utc,EndUtc=utc+8*TimeSpan.TicksPerSecond});
  string aligned=ReportSensors.Describe(test,path);
  Check(aligned.Contains("峰值 8")&&aligned.Contains("3 点")&&!aligned.Contains("峰值 120"),"F17/F18 trimmed UTC interval");
  test.Runs[0].EndUtc=utc+18*TimeSpan.TicksPerSecond;
  Check(ReportSensors.Describe(test,path).Contains("断档 1 处"),"F17/F18 sampling gap");
  File.AppendAllText(path,codec.Serialize(new GameLog.Entry{End="done",Seconds=18,Utc=utc+18*TimeSpan.TicksPerSecond}));
  Check(GameLog.Summary(path).Contains("done")&&GameLog.Read(path).Seconds==18,"F03 end duration");
  var sample=new HardwareSample();
  sample.Gpus.Add(new GpuSample{Name="same",Luid=10,Celsius=20});
  sample.Gpus.Add(new GpuSample{Name="same",Luid=11,Celsius=23});
  Check(GameLog.Values(sample).Count(p=>p.Key.StartsWith("GPU")&&p.Value.HasValue)==2,"F03 duplicate names");
 }
 static void Video(){
  var run=new VideoRun();run.Failed("first");run.Failed("later");run.FirstFrame("WebView2");
  Check(run.FirstError=="first"&&run.Backend=="WebView2","F08 first failure");
  var delta=new VideoDelta();
  var counters=new Dictionary<string,object>{{"paused",false},{"mediaPaused",false},{"rendered",10},{"dropped",4}};
  Check(delta.Update(run,counters).Contains("基线"),"F08 initial baseline");
  counters["rendered"]=12;counters["dropped"]=5;
  Check(delta.Update(run,counters).Contains("丢弃 1"),"F08 delta");
  counters["rendered"]=1;
  Check(delta.Update(run,counters).Contains("基线"),"F08 rolled counter");
  counters["paused"]=true;delta.Update(run,counters);counters["paused"]=false;
  Check(delta.Update(new VideoRun(),counters).Contains("基线"),"F08 new instance");
  string path=Path.Combine(AppPaths.Data,"invalid.mp4");
  File.WriteAllBytes(path,new byte[]{0,0,0,1,109,111,111,118,255});
  Check(VideoRun.ReadCodec(path)=="未知","F08 truncated MP4");
 }
 static void Display(){
  using(var bitmap=new Bitmap(512,256))
  using(var g=Graphics.FromImage(bitmap)){
   ScreenPatterns.Draw(g,512,256,7,0);
   Check(bitmap.GetPixel(32,5).R==255&&bitmap.GetPixel(33,5).R==0,"F10 1px grid");
   ScreenPatterns.Draw(g,512,256,8,0.1);
   Check(bitmap.GetPixel(95,0).G==0&&bitmap.GetPixel(96,0).G==255,"F10 motion");
   ScreenPatterns.Draw(g,512,256,5,0);
   Check(bitmap.GetPixel(511,0).R==15,"F10 near black");
   ScreenPatterns.Draw(g,512,256,6,0);
   Check(bitmap.GetPixel(511,0).R==255,"F10 gradient");
  }
  foreach(int side in new[]{0,1}){
   var tone=StereoProbe.Tone(48000,6,side);
   Check(tone.Length==24000*6&&tone.First()==0&&tone[tone.Length-6+side]==0,"F10 fade");
   Check(tone.Where((s,i)=>i%6!=side).All(s=>s==0)&&tone.Max()<=0.046&&tone.Min()<-0.04,"F10 isolated channels");
  }
  bool refused=false;
  try{StereoProbe.Tone(48000,1,0);}catch(ArgumentOutOfRangeException){refused=true;}
  Check(refused,"F10 mono");
 }
 static void Input(){
  var mouse=new MouseSequence(1000,30);var other=new MouseSequence(1000,30);
  mouse.Add(20,1,1,1);other.Add(21,1,1,1);mouse.Add(20,1,1,2);mouse.Add(22,1,1,1);
  Check(mouse.Rate==1000&&mouse.SamePercent==50&&!mouse.Events.ElementAt(1).Hz.HasValue,"F11 same timestamp");
  Check(mouse.Candidates==1&&other.Candidates==0&&other.Count==1,"F11 separate mice");
  mouse.Add(1023,1,1,1);Check(mouse.Count==1&&mouse.Segment==2,"F11 idle segment");
  var keys=new KeyState();
  int left=KeyState.Code(29,0,17),right=KeyState.Code(29,2,17);
  keys.Update(left,true,false);keys.Update(left,true,false);keys.Update(right,true,false);
  Check(left!=right&&keys.Repeats==1&&keys.Held.Count==2&&keys.Seen.Count==2&&keys.Max==2,"F12 modifiers");
  keys.Update(left,false,false);keys.Update(right,false,false);keys.Update(KeyState.Code(29,4,19),true,true);
  Check(keys.Held.Count==0&&keys.Seen.Count==3,"F12 Pause");
  Check(KeyState.Code(42,2,0)==0&&KeyState.Code(55,2,44)==0x137,"F12 Print Screen");
 }
 static void Probe(){
  Console.WriteLine("D3D11: "+VideoCapabilities.Read(1920,1080));
  var devices=StereoProbe.Enumerate();
  Console.WriteLine("WASAPI endpoints (silent): "+devices.Length+", stereo available: "+devices.Count(d=>d.Reason==null));
  var recording=new GameRecorder(0,0,"Probe","Preview");
  Thread.Sleep(5800);
  recording.Stop("done");
  var report=GameLog.Read(GameLog.Files()[0]);
  Check(report.End!=null&&report.Samples.Count>0&&report.Metrics.Count>0,"F03 sampler");
  Console.WriteLine("F03 sampler: "+report.Samples.Count+" points, "+report.Metrics.Count+" metrics");
 }
 static void Playback(string path){
  Console.WriteLine("Video: "+VideoRun.ReadCodec(path));
  using(var window=new System.Windows.Forms.Form())
  using(var player=new MfVideoPlayer(window.Handle,320,240)){
   Check(player.Open(path).Wait(18000),"F08 first frame timeout");
   Thread.Sleep(900);
   string stats=player.Stats().Result;
   Console.WriteLine("MF: "+stats);
   Check(stats.Contains("native"),"F08 native stats");
  }
 }
 [STAThread] public static int Main(string[] args){
  try{
   Logs();Video();Display();Input();
   if(args[0]=="probe")Probe();
   if(args.Length>1)Playback(args[1]);
   Console.WriteLine("PASS F03/F08/F10/F11/F12: "+checks+" checks");
   return 0;
  }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
 }
}
'@
[IO.File]::WriteAllText($source,$test,[Text.Encoding]::UTF8)
$files=@(
 'Core\Commands\CommandBus.cs','Features\Hardware\HardwareSampler.cs','Features\Hardware\GameLog.cs',
 'Platform\Fans\BoardTelemetry.cs','Platform\Hardware\SensorPacket.cs','Platform\Hardware\SensorLink.cs',
 'Platform\Hardware\SystemSensors.cs','Platform\Hardware\NvidiaSensors.cs','Platform\Hardware\GraphicsInventory.cs',
 'Platform\Hardware\StereoProbe.cs','Platform\Hardware\VideoCapabilities.cs','Platform\Hardware\DiagnosticInput.cs',
 'Platform\Native.cs','Render\VideoRun.cs','Render\MfVideoPlayer.cs','UI\ScreenPatterns.cs'
) | ForEach-Object {Join-Path (Join-Path $root 'src') $_}
$files += Join-Path $root 'src\Core\FileDigest.cs'
$files += Get-ChildItem -LiteralPath "$root\src\Features\Diagnostics" -Filter '*.cs' | ForEach-Object FullName
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /target:exe /platform:x64 /out:"$binary" /reference:System.Management.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.ServiceProcess.dll $source $files
if($LASTEXITCODE -ne 0){throw 'Media tests did not compile'}
$testArgs=@('offline')
if($ReadOnlyProbe){$testArgs=@('probe')}
if($VideoFile){
 $item=Get-Item -LiteralPath $VideoFile
 if($item.Extension -ne '.mp4' -or $item.FullName.StartsWith('\\')){throw 'Expected a local MP4'}
 $testArgs+=$item.FullName
}
& $binary @testArgs
if($LASTEXITCODE -ne 0){throw 'Media tests failed'}
