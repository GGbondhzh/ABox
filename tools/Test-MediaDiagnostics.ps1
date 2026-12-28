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
   int index=0;
   foreach(var color in new[]{Color.Black,Color.White,Color.Red,Color.Lime,Color.Blue}){
    ScreenPatterns.Draw(g,512,256,index,0);
    Check(bitmap.GetPixel(0,0).ToArgb()==color.ToArgb()&&bitmap.GetPixel(511,255).ToArgb()==color.ToArgb(),"F09 solid "+color);
    index=ScreenPatterns.Step(ScreenPatterns.TestMode.Pixels,index,1);
   }
   Check(index==0&&ScreenPatterns.Step(ScreenPatterns.TestMode.Pixels,0,-1)==4,"F09 pixel cycle");
   Check(ScreenPatterns.Step(ScreenPatterns.TestMode.Bleed,0,1)==0&&ScreenPatterns.Step(ScreenPatterns.TestMode.Bleed,0,-1)==0,"F09 black lock");
   Check(ScreenPatterns.Step(ScreenPatterns.TestMode.All,0,-1)==8,"F10 full cycle");
   var panels=new[]{new Rectangle(0,0,251,256),new Rectangle(251,32,261,224)};
   ScreenPatterns.DrawPanels(g,panels,6,0);
   Check(bitmap.GetPixel(250,20).R==255&&bitmap.GetPixel(251,32).R==0&&bitmap.GetPixel(511,255).R==255,"per-screen gradients");
   ScreenPatterns.DrawPanels(g,panels,0,0);
   Check(bitmap.GetPixel(250,20).R==0&&bitmap.GetPixel(511,255).R==0,"all screens black");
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
 static void Probe(){
  Console.WriteLine("D3D11: "+VideoCapabilities.Read(1920,1080));
  var devices=StereoProbe.Enumerate();
  Console.WriteLine("WASAPI endpoints (silent): "+devices.Length+", stereo available: "+devices.Count(d=>d.Reason==null));
  using(var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
   System.Reflection.Assembly.GetExecutingAssembly().Location,"dummy"){UseShellExecute=false,CreateNoWindow=true})){
   var session=new GameRecorder(child.Id,child.StartTime.ToUniversalTime().Ticks,"Game exit","Preview");
   Check(child.WaitForExit(5000)&&SpinWait.SpinUntil(()=>session.Done,5000),"Process exit stops recorder");
   Check(GameLog.Read(session.LogPath).End.End=="进程已退出","Read exact exit report");
  }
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
   if(args.Length>0&&args[0]=="dummy"){Thread.Sleep(1000);return 0;}
   Check(GameDetector.Matches(@"D:\Steam\steamapps\common\New\New.exe",x=>false),"Steam game");
   Check(!GameDetector.Matches(@"D:\Steam\steamapps\common\New\Launcher.exe",x=>true),"Skip launcher");
   Check(!GameDetector.Matches(@"C:\Apps\Browser.exe",x=>false),"Skip unknown");
   Check(GameDetector.Matches(@"C:\Games\sample.exe",x=>x.EndsWith("UnityPlayer.dll")||x.EndsWith("globalgamemanagers")),"Unity game");
   Check(GameDetector.Matches(@"D:\Foo\Binaries\Win64\Foo-Win64-Shipping.exe",x=>false),"UE game");
   var frames=new FrameWindow(42);
   frames.Accept("Application,ProcessID,SwapChainAddress,msBetweenPresents");
   frames.Accept("game,42,A,8.5");frames.Accept("a,b,42,A,11.5");frames.Accept("game,42,B,40");
   frames.Accept("game,41,A,50");frames.Accept("game,42,A,NaN");frames.Accept("game,42,A,0");
   Check(frames.Take()==10,"FPS dominant swap chain, PID and intervals");
   Check(frames.Take()==0,"FPS stale window");
   Logs();Video();Display();
   if(args[0]=="probe")Probe();
   if(args.Length>1)Playback(args[1]);
   Console.WriteLine("PASS F03/F08/F09/F10: "+checks+" checks");
   return 0;
  }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
 }
}
'@
[IO.File]::WriteAllText($source,$test,[Text.Encoding]::UTF8)
$files=@(
 'Features\Hardware\GameDetector.cs',
 'FrameHost\FrameHost.cs','Features\Hardware\FrameCapture.cs',
 'Core\Commands\CommandBus.cs','Features\Hardware\HardwareSampler.cs','Features\Hardware\GameLog.cs',
 'Platform\Fans\BoardTelemetry.cs','Platform\Hardware\SensorPacket.cs','Platform\Hardware\SensorLink.cs',
 'Platform\Hardware\SystemSensors.cs','Platform\Hardware\NvidiaSensors.cs','Platform\Hardware\GraphicsInventory.cs',
 'Platform\Hardware\StereoProbe.cs','Platform\Hardware\VideoCapabilities.cs',
 'Platform\Native.cs','Render\VideoRun.cs','Render\MfVideoPlayer.cs','UI\ScreenPatterns.cs'
) | ForEach-Object {Join-Path (Join-Path $root 'src') $_}
$files += Join-Path $root 'src\Core\FileDigest.cs'
$files += Get-ChildItem -LiteralPath "$root\src\Features\Diagnostics" -Filter '*.cs' | ForEach-Object FullName
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /target:exe /main:MediaTests /platform:x64 /out:"$binary" /reference:System.Management.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.ServiceProcess.dll $source $files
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
