using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// --self-test, --test-library, --test-transitions. Drives the real window and players.
public partial class MainWindow {
 void RunTest(){
  var check=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(8)};Apply();
  check.Tick+=async delegate{
   check.Stop();
   try{
    if(wallpaper.Players.Count==0)throw new InvalidOperationException("未检测到运行中的壁纸播放器（请确认桌面环境可用且存在支持的素材）。");
    var p=wallpaper.Players[0];
    await p.Snapshot(Path.Combine(data,"test-frame.jpg"));
    var perf=await PerfProbe.Measure(3);
    string backend=Player.VideoBackend=="webview2"?"webview2":"native";
    System.IO.File.WriteAllText(Path.Combine(data,"selftest.txt"),"items="+items.Count+"; videos="+items.Count(x=>x.Type=="video")+"; parent="+p.ParentHandle+"; media="+await p.Stats()+"; snapshot=ok; videoBackend="+backend+"; footprint="+new JavaScriptSerializer().Serialize(PerfProbe.Footprint())+"; perf="+new JavaScriptSerializer().Serialize(perf));
   }catch(Exception e){System.IO.File.WriteAllText(Path.Combine(data,"selftest.txt"),e.ToString());}
   Exit();
  };
  check.Start();
 }
 async void TestLibrary(){
  wallpaper.StopTimers();wallpaper.SetPauseWhenCovered(false);pauseCovered.IsChecked=false;
  var results=new List<object>();string folder=Path.Combine(data,"compatibility");Directory.CreateDirectory(folder);
  // Resource use while each wallpaper plays (AWall + all child processes), plus an idle baseline.
  int perfSeconds=5;var perfArg=Environment.GetCommandLineArgs().FirstOrDefault(x=>x.StartsWith("--perf-seconds="));if(perfArg!=null&&(!int.TryParse(perfArg.Substring(15),out perfSeconds)||perfSeconds<1))perfSeconds=5;
  var footprint=PerfProbe.Footprint();await Task.Delay(1500);var idle=await PerfProbe.Measure(3);
  var perfItems=new List<KeyValuePair<string,Dictionary<string,object>>>();
  var onlyArg=Environment.GetCommandLineArgs().FirstOrDefault(x=>x.StartsWith("--only="));string only=onlyArg==null?null:onlyArg.Substring(7);foreach(var item in items.Where(x=>x.Supported&&(only==null||(only.Split(',').Contains(Path.GetFileName(Path.GetDirectoryName(x.File)))||only.Split(',').Contains(Path.GetFileNameWithoutExtension(x.File))))).ToArray()){
   library.SelectedItem=item;string id=Path.GetFileNameWithoutExtension(item.File);
   try{await ApplyAsync();
    if(WallpaperService.RouteOf(item)!=PresentRoute.LiveWindow){
     await wallpaper.WaitForTransition();
     var perfStatic=await PerfProbe.Measure(perfSeconds);
     results.Add(new{id=id,title=item.Title,type=item.Type,route=WallpaperService.RouteName(item),success=true,perf=perfStatic});
     perfItems.Add(new KeyValuePair<string,Dictionary<string,object>>(item.Type,perfStatic));
    }else{
     var player=wallpaper.Players.First();var started=DateTime.UtcNow;
     while(!player.Ready&&!player.Failed&&(DateTime.UtcNow-started).TotalSeconds<50)await Task.Delay(250);
     if(!player.Ready)throw new Exception(player.LastError);
     await Task.Delay(1500);if(player.Failed)throw new Exception(player.LastError);
     var perf=await PerfProbe.Measure(perfSeconds);if(player.Failed)throw new Exception(player.LastError);
     string frame=Path.Combine(folder,id+".jpg");await player.Snapshot(frame);
     int lo=255,hi=0;using(var bitmap=new System.Drawing.Bitmap(frame)){for(int y=0;y<bitmap.Height;y+=Math.Max(1,bitmap.Height/48))for(int x=0;x<bitmap.Width;x+=Math.Max(1,bitmap.Width/64)){var pixel=bitmap.GetPixel(x,y);lo=Math.Min(lo,Math.Min(pixel.R,Math.Min(pixel.G,pixel.B)));hi=Math.Max(hi,Math.Max(pixel.R,Math.Max(pixel.G,pixel.B)));}}if(hi-lo<8)throw new Exception("截图近似纯色，需人工排查");
     await Task.Delay(500);string second=Path.Combine(folder,id+"-next.jpg");await player.Snapshot(second);
     bool frameChanged;using(var sha=System.Security.Cryptography.SHA256.Create()){frameChanged=!sha.ComputeHash(System.IO.File.ReadAllBytes(frame)).SequenceEqual(sha.ComputeHash(System.IO.File.ReadAllBytes(second)));}
     string pauseStats="";{player.Pause(true);await Task.Delay(300);pauseStats=await player.Stats();if(!pauseStats.Contains("\"paused\":true"))throw new Exception("播放暂停未生效");player.Pause(false);await Task.Delay(300);}
     if(item.Type=="video"){
      player.Pause(true);await Task.Delay(250);
      var json=new JavaScriptSerializer();
      var before=json.Deserialize<Dictionary<string,object>>(await player.Stats());await Task.Delay(450);
      var after=json.Deserialize<Dictionary<string,object>>(await player.Stats());
      if(!Convert.ToBoolean(after["mediaPaused"])||Math.Abs(Convert.ToDouble(after["time"])-Convert.ToDouble(before["time"]))>0.1)throw new Exception("MP4 暂停后仍在播放");
      player.Pause(false);
      await player.SeekNearEnd();
      await Task.Delay(1200);
      var loop=json.Deserialize<Dictionary<string,object>>(await player.Stats());
      if(Convert.ToBoolean(loop["ended"])||Convert.ToDouble(loop["time"])>=Convert.ToDouble(loop["duration"])-0.2)throw new Exception("MP4 循环播放未生效");
     }
     string stats=await player.Stats();
     results.Add(new{id=id,title=item.Title,type=item.Type,success=true,warnings=player.Warnings,frameChanged=frameChanged,pixelRange=hi-lo,pause=pauseStats,stats=stats,perf=perf});
     perfItems.Add(new KeyValuePair<string,Dictionary<string,object>>(item.Type,perf));
    }
   }catch(Exception ex){results.Add(new{id=id,title=item.Title,type=item.Type,success=false,error=ex.ToString()});}
   // Long enough for the previous wallpaper's processes to exit before the next measurement.
   wallpaper.Stop();Native.TrimMemory(true);System.IO.File.WriteAllText(Path.Combine(folder,"results.json"),new JavaScriptSerializer().Serialize(results));await Task.Delay(1500);
  }
  try{string text;string backend=Player.VideoBackend=="webview2"?"webview2":"native";var summary=PerfProbe.Summarize(backend,Forms.Screen.AllScreens.Length,footprint,idle,perfItems,out text);
   System.IO.File.WriteAllText(Path.Combine(folder,"perf-summary.json"),new JavaScriptSerializer().Serialize(summary));
   System.IO.File.WriteAllText(Path.Combine(folder,"perf-summary.txt"),text,Encoding.UTF8);
  }catch(Exception e){System.IO.File.WriteAllText(Path.Combine(folder,"perf-summary.txt"),"性能汇总失败："+e,Encoding.UTF8);}
  Exit();
 }
 Task WaitForTransition(){return wallpaper.WaitForTransition();}
 async void TestTransitions(){
  var results=new List<string>();wallpaper.StopTimers();wallpaper.SetPauseWhenCovered(false);pauseCovered.IsChecked=false;
  string resultPath=Path.Combine(data,"transition-test.json");
  Action<bool,string> check=delegate(bool ok,string name){if(!ok)throw new Exception(name+": fail");results.Add(name+": pass");};
  Func<bool> settled=delegate{return wallpaper.Players.Count>0&&wallpaper.Players.All(x=>x.Ready)&&wallpaper.Covers.Count==0&&!wallpaper.Transitioning;};
  try{
   var video=items.First(x=>x.Type=="video");var scene=items.First(x=>x.Type=="scene"&&System.IO.File.Exists(x.File));
   library.SelectedItem=video;await ApplyAsync();await WaitForTransition();
   check(current==video&&settled()&&wallpaper.Players.All(x=>Native.GetParent(x.Handle)==DesktopHost.Parent()),"first-play/checked-parent");
   var stable=wallpaper.Players.ToArray();await ApplyAsync();check(wallpaper.Players.SequenceEqual(stable),"same-wallpaper-noop");
   library.SelectedItem=scene;var switching=ApplyAsync();await Task.Delay(60);
   check(wallpaper.Transitioning&&wallpaper.Covers.Count>=stable.Length,"cover-up-before-load");
   await switching;await WaitForTransition();
   check(current==scene&&settled()&&wallpaper.Players.SequenceEqual(stable),"video-to-scene-in-place/cleanup");
   library.SelectedItem=video;await ApplyAsync();await WaitForTransition();check(current==video&&settled(),"scene-to-video");
   library.SelectedItem=scene;await wallpaper.RebuildDesktopAsync();await WaitForTransition();check(current==video&&settled(),"host-rebuild-keeps-playing-item");
   wallpaper.SetPaused(true);wallpaper.StopPlayback(false);await wallpaper.RestoreLayoutAsync();await WaitForTransition();
   check(current!=null&&current.File==video.File&&settled(),"saved-layout-restore");
   await Task.Delay(200);check(wallpaper.Paused&&(await wallpaper.Players[0].Stats()).Contains("\"paused\":true"),"restore-keeps-pause");wallpaper.SetPaused(false);
   // Simulate loss of one desktop-owned HWND without restarting the user's shell.
   wallpaper.Players[0].Host.Dispose();library.SelectedItem=scene;await wallpaper.RebuildDesktopAsync();await WaitForTransition();check(current.File==video.File&&settled(),"destroyed-window-rebuild");
   wallpaper.StopPlayback(false);wallpaper.RecoveryPlan=WallpaperService.Uniform(video);await wallpaper.RebuildDesktopAsync();await WaitForTransition();check(current==video&&settled(),"deferred-shell-recovery-target");
   var original=wallpaper.Players.ToArray();string brokenFile=Path.Combine(data,"test-invalid.mp4");System.IO.File.WriteAllText(brokenFile,"not a video");/* exists but cannot be decoded */
   var broken=new Item(){Title="invalid transition test",Type="video",File=brokenFile,Preview=""};items.Add(broken);Bind();library.SelectedItem=broken;
   await ApplyAsync();await WaitForTransition();check(current==video&&settled()&&wallpaper.Players.SequenceEqual(original)&&SameItemShown(video),"failed-load-rollback");
   library.SelectedItem=scene;var first=ApplyAsync();library.SelectedItem=video;var latest=ApplyAsync();await Task.WhenAll(first,latest);await WaitForTransition();check(current==video&&settled(),"rapid-switch-latest-wins");
   library.SelectedItem=scene;var stopping=ApplyAsync();wallpaper.Stop();await stopping;await Task.Delay(250);check(wallpaper.Players.Count==0&&wallpaper.Covers.Count==0&&!wallpaper.Transitioning,"stop-during-switch");
   System.IO.File.WriteAllText(resultPath,new JavaScriptSerializer().Serialize(new{success=true,checks=results}));
  }catch(Exception e){System.IO.File.WriteAllText(resultPath,new JavaScriptSerializer().Serialize(new{success=false,checks=results,error=e.ToString()}));}
  Exit();
 }
 bool SameItemShown(Item item){return wallpaper.Players.All(p=>WallpaperService.SameItem(p.Item,item));}
}
}
