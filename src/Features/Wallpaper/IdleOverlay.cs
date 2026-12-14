using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Full-screen dynamic wallpaper overlay shown after the PC has been idle for a configured duration.
// Uses pure-Win32 native windows (zero WPF 4K Window overhead) and shares the slim D3D11 / WebView2
// engines with WallpaperService, preventing double browser process trees and memory spikes.
public sealed class IdleOverlay : IDisposable {
 public static readonly int[] Choices={1,3,5,10,15,30};
 public static string Label(int minutes){return minutes+" 分钟";}

 readonly WallpaperService wallpaper;
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly DispatcherTimer idleTimer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(1)};
 readonly DispatcherTimer inputTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(80)};
 readonly DispatcherTimer stageTimer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(20)};
 readonly List<OverlayWindow> windows=new List<OverlayWindow>();

 readonly uint[] gamepadPackets=new uint[4];
 readonly bool[] gamepadKnown=new bool[4];
 DateTime lastGamepadActivityUtc=DateTime.MinValue;

 bool enabled,locked,staging,visible,manualTrigger,baselineCaptured,disposed;
 int minutes=5;
 uint triggerInputTick,baselineInputTick,dismissedInputTick;
 bool hasDismissedTick;
 System.Drawing.Point baselineCursor,lastSeenCursor;
 DateTime graceUntilUtc=DateTime.MinValue;

 public bool TestMode;
 public bool Enabled {get {return enabled;}}
 public int Minutes {get {return minutes;}}
 public bool Active {get {return visible;}}
 public bool Staging {get {return staging;}}
 public event Action Changed;
 public event Action<string> Status;

 public IdleOverlay(WallpaperService wallpaper){
  this.wallpaper=wallpaper;
  idleTimer.Tick+=delegate{CheckIdle();};
  inputTimer.Tick+=delegate{CheckInput();};
  stageTimer.Tick+=delegate{stageTimer.Stop();if(staging){Say("桌面锁屏遮罩加载超时，已取消。");Dismiss(false);}};
 }

 void Say(string message){var h=Status;if(h!=null)h(message);}
 void Notify(){var h=Changed;if(h!=null)h();}

 public void LoadSettings(){
  enabled=AppSettings.Get("idleOverlay")=="on";
  int m;if(int.TryParse(AppSettings.Get("idleOverlayMinutes"),out m)&&m>=1&&m<=1440)minutes=m;
 }

 public void Start(){
  SystemEvents.SessionSwitch+=OnSessionSwitch;
  SystemEvents.DisplaySettingsChanged+=OnDisplayChanged;
  wallpaper.Changed+=OnWallpaperChanged;
  SyncTimer();
 }

 void SyncTimer(){
  if(disposed||TestMode){idleTimer.Stop();return;}
  if(enabled){idleTimer.Interval=TimeSpan.FromSeconds(1);idleTimer.Start();}else idleTimer.Stop();
 }

 public void SetEnabled(bool on){
  if(enabled==on){SyncTimer();Notify();return;}
  enabled=on;
  SaveSetting("idleOverlay",on?"on":"off");
  if(!on&&(visible||staging))Dismiss(false);
  hasDismissedTick=false;
  SyncTimer();
  Say(on?"已开启桌面锁屏遮罩：闲置 "+Label(minutes)+"后自动盖住屏幕，动鼠标或按键退出。":"已关闭桌面锁屏遮罩。");
  Notify();
 }

 public void SetMinutes(int value){
  if(value<1||value>1440)throw new ArgumentOutOfRangeException("minutes","闲置分钟数应为 1–1440。");
  minutes=value;
  SaveSetting("idleOverlayMinutes",minutes.ToString());
  hasDismissedTick=false;
  Say("桌面锁屏遮罩闲置时间："+Label(minutes)+"。");
  Notify();
 }

 public void CycleMinutes(){
  int i=Array.IndexOf(Choices,minutes);
  SetMinutes(Choices[(i+1)%Choices.Length]);
 }

 public void Configure(bool? on,int? idleMinutes){
  if(idleMinutes.HasValue){
   minutes=idleMinutes.Value;
   SaveSetting("idleOverlayMinutes",minutes.ToString());
  }
  if(on.HasValue){
   enabled=on.Value;
   SaveSetting("idleOverlay",enabled?"on":"off");
   if(!enabled&&(visible||staging))Dismiss(false);
  }
  hasDismissedTick=false;
  SyncTimer();
  Notify();
 }

 static void SaveSetting(string key,string value){try{AppSettings.Set(key,value);}catch{}}

 public static uint LastInputTick(){
  var info=new Native.LastInputInfo(){Size=8u};
  return Native.GetLastInputInfo(ref info)?info.Time:unchecked((uint)Environment.TickCount);
 }

 // Guards against both 49.7-day uint32 wraparound and slight clock skew where GetLastInputInfo
 // reports a timestamp a few milliseconds ahead of Environment.TickCount (which would otherwise
 // underflow to ~49 days and falsely trigger the overlay right after user input).
 public static int IdleSeconds(){
  uint tick=LastInputTick();
  uint now=unchecked((uint)Environment.TickCount);
  uint elapsed=unchecked(now-tick);
  if(elapsed>0x80000000u)return 0;
  return (int)(elapsed/1000u);
 }

 bool PollGamepadActive(){
  bool active=false;
  for(uint i=0;i<4;i++){
   uint packet;bool engaged;
   if(!Native.TryGetGamepad(i,out packet,out engaged)){gamepadKnown[i]=false;continue;}
   if(engaged||(gamepadKnown[i]&&gamepadPackets[i]!=packet))active=true;
   gamepadPackets[i]=packet;
   gamepadKnown[i]=true;
  }
  if(active)lastGamepadActivityUtc=DateTime.UtcNow;
  return active;
 }

 void SetNextIdleCheck(int seconds){
  int clamped=Math.Max(1,Math.Min(15,seconds));
  if((int)idleTimer.Interval.TotalSeconds!=clamped)idleTimer.Interval=TimeSpan.FromSeconds(clamped);
 }

 void CheckIdle(){
  if(disposed||!enabled||staging||visible||locked){SetNextIdleCheck(5);return;}
  int threshold=minutes*60;
  uint tick=LastInputTick();
  if(hasDismissedTick&&tick==dismissedInputTick){SetNextIdleCheck(5);return;}
  int inputIdle=IdleSeconds();
  int gamepadIdle=lastGamepadActivityUtc==DateTime.MinValue?int.MaxValue:(int)(DateTime.UtcNow-lastGamepadActivityUtc).TotalSeconds;
  int idle=Math.Min(inputIdle,gamepadIdle);
  int remaining=threshold-idle;
  // Establish gamepad packet baselines once within 30s of threshold so discrete presses are never missed.
  if(remaining>30){SetNextIdleCheck(remaining-25);return;}
  if(PollGamepadActive()){SetNextIdleCheck(15);return;}
  if(remaining>0){SetNextIdleCheck(Math.Min(5,remaining));return;}
  // Idle threshold reached: avoid interrupting video playback, games, or fullscreen apps.
  if(wallpaper.Layout.Count==0||wallpaper.Loading||wallpaper.Paused){SetNextIdleCheck(5);return;}
  if(Native.FullScreenAppRunning||Native.ForegroundCoversAnyScreen()||Native.DisplayRequired){SetNextIdleCheck(3);return;}
  hasDismissedTick=false;
  SetNextIdleCheck(5);
  ShowInternal(false);
 }

 public bool ShowNow(out string error){
  error=null;
  if(disposed){error="遮罩服务已关闭。";return false;}
  if(visible||staging)return true;
  if(wallpaper.Layout.Count==0){error="当前没有正在播放的壁纸。";return false;}
  if(wallpaper.Loading){error="壁纸正在切换，请稍后再试。";return false;}
  ShowInternal(true);
  return true;
 }

 void ShowInternal(bool manual){
  CloseWindows();
  var screens=Forms.Screen.AllScreens;
  if(screens.Length==0)return;
  var layout=wallpaper.Layout;
  var fallback=wallpaper.Current;
  if(fallback==null)return;

  staging=true;visible=false;manualTrigger=manual;baselineCaptured=false;
  triggerInputTick=LastInputTick();
  graceUntilUtc=manual?DateTime.UtcNow.AddMilliseconds(600):DateTime.MinValue;

  try{
   foreach(var screen in screens){
    Item item;
    if(!layout.TryGetValue(screen.DeviceName,out item)||item==null)item=fallback;
    string staticImage=ResolveStaticImage(item,screen.DeviceName);
    var win=new OverlayWindow(screen,item,staticImage);
    win.ReadyChanged+=delegate{OnWindowStateChanged();};
    win.UserActivity+=delegate{if(visible&&DateTime.UtcNow>=graceUntilUtc)Dismiss(false);};
    windows.Add(win);
    win.Show();
   }
  }catch(Exception e){
   Say("桌面锁屏遮罩启动失败："+e.Message);
   Dismiss(false);
   return;
  }

  stageTimer.Stop();stageTimer.Start();
  inputTimer.Start();
  OnWindowStateChanged();
  Notify();
 }

 string ResolveStaticImage(Item item,string device){
  if(item==null)return null;
  if(item.Type=="image"&&File.Exists(item.File))return item.File;
  if(WallpaperService.RouteOf(item)==PresentRoute.SnapshotToSystemWallpaper){
   string snap=wallpaper.StaticImage(device);
   if(!String.IsNullOrEmpty(snap)&&File.Exists(snap))return snap;
  }
  return null;
 }

 void OnWindowStateChanged(){
  if(!staging)return;
  if(windows.Any(w=>w.Failed)){
   var failed=windows.First(w=>w.Failed);
   Say("桌面锁屏遮罩加载失败："+failed.LastError);
   Dismiss(false);
   return;
  }
  if(windows.Count==0||!windows.All(w=>w.Ready))return;
  if(!manualTrigger&&LastInputTick()!=triggerInputTick){
   Dismiss(false);
   return;
  }
  stageTimer.Stop();
  staging=false;visible=true;
  foreach(var w in windows)w.Present();
  wallpaper.SetOverlayActive(true);
  if(!manualTrigger){
   baselineInputTick=LastInputTick();
   baselineCursor=Forms.Cursor.Position;
   lastSeenCursor=baselineCursor;
   baselineCaptured=true;
  }
  Notify();
 }

 void CheckInput(){
  if(disposed||(!staging&&!visible)){inputTimer.Stop();return;}
  if(staging){
   if(!manualTrigger&&LastInputTick()!=triggerInputTick)Dismiss(false);
   return;
  }
  if(DateTime.UtcNow<graceUntilUtc)return;
  if(!baselineCaptured){
   baselineInputTick=LastInputTick();
   baselineCursor=Forms.Cursor.Position;
   lastSeenCursor=baselineCursor;
   baselineCaptured=true;
   return;
  }
  uint nowTick=LastInputTick();
  if(nowTick==baselineInputTick)return;
  var nowCursor=Forms.Cursor.Position;
  int dx=Math.Abs(nowCursor.X-baselineCursor.X),dy=Math.Abs(nowCursor.Y-baselineCursor.Y);
  if(dx>=8||dy>=8||nowCursor==lastSeenCursor){
   Dismiss(false);
   return;
  }
  baselineInputTick=nowTick;
  lastSeenCursor=nowCursor;
 }

 public void Dismiss(bool recordDismissTick){
  if(recordDismissTick){
   dismissedInputTick=LastInputTick();
   hasDismissedTick=true;
  }
  bool wasActive=visible||staging;
  staging=false;visible=false;baselineCaptured=false;
  stageTimer.Stop();
  inputTimer.Stop();
  wallpaper.SetOverlayActive(false);
  CloseWindows();
  if(wasActive){
   Notify();
   Native.TrimMemory(false);
  }
 }

 void CloseWindows(){
  var list=windows.ToArray();
  windows.Clear();
  foreach(var w in list){try{w.Close();}catch{}}
 }

 void OnSessionSwitch(object s,SessionSwitchEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   if(e.Reason==SessionSwitchReason.SessionLock||e.Reason==SessionSwitchReason.ConsoleDisconnect||e.Reason==SessionSwitchReason.RemoteDisconnect){
    locked=true;if(visible||staging)Dismiss(false);
   }else if(e.Reason==SessionSwitchReason.SessionUnlock||e.Reason==SessionSwitchReason.ConsoleConnect||e.Reason==SessionSwitchReason.RemoteConnect){
    locked=false;hasDismissedTick=false;
   }
  }));
 }

 void OnDisplayChanged(object s,EventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{if(visible||staging)Dismiss(false);}));
 }

 void OnWallpaperChanged(){
  if((visible||staging)&&(!wallpaper.Active||wallpaper.Loading))Dismiss(false);
 }

 public void Dispose(){
  if(disposed)return;
  disposed=true;
  idleTimer.Stop();
  SystemEvents.SessionSwitch-=OnSessionSwitch;
  SystemEvents.DisplaySettingsChanged-=OnDisplayChanged;
  wallpaper.Changed-=OnWallpaperChanged;
  Dismiss(false);
 }

 // One topmost full-screen window per display: the static image itself, or a Player showing the wallpaper.
 sealed class OverlayWindow : IDisposable {
  readonly Forms.Screen monitor;
  readonly HostWindow image;
  readonly Player player;
  readonly Item item;
  bool closed;
  public bool Ready {get {return image!=null||(player!=null&&player.Ready);}}
  public bool Failed;
  public string LastError="";
  public event Action ReadyChanged,UserActivity;

  public OverlayWindow(Forms.Screen screen,Item item,string staticImage){
   monitor=screen;this.item=item;var b=screen.Bounds;
   var frame=String.IsNullOrEmpty(staticImage)?null:HostWindow.LoadCover(staticImage,b.Width,b.Height);
   if(frame!=null){image=new HostWindow(b.Width,b.Height,HostWindow.Kind.Overlay);image.SetImage(frame);image.UserActivity+=Activity;}
   else{player=new Player(screen,true);player.Host.UserActivity+=Activity;}
  }
  void Activity(){var h=UserActivity;if(h!=null)h();}

  public async void Show(){
   if(player==null)return;
   try{await player.Load(item);}catch(Exception e){if(closed)return;Failed=true;LastError=e.Message;}
   if(!closed){var h=ReadyChanged;if(h!=null)h();}
  }
  public void Present(){if(closed)return;if(image!=null)image.Present(monitor);else player.Present();}
  public void Close(){Dispose();}
  public void Dispose(){
   if(closed)return;closed=true;ReadyChanged=UserActivity=null;
   if(player!=null)player.Close();if(image!=null)image.Dispose();
  }
 }
}
}
