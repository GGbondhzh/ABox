using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Full-screen wallpaper overlay shown after the PC has been idle for the configured time.
// One topmost HostWindow per display (the static image itself, or a Player showing the wallpaper);
// the desktop players pause while it is up, so nothing decodes twice.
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
 DateTime lastGamepadUtc=DateTime.MinValue,graceUntilUtc=DateTime.MinValue;
 bool enabled,locked,staging,visible,manual,baselineCaptured,disposed,hasDismissedTick;
 int minutes=5;
 uint triggerTick,baselineTick,dismissedTick;
 System.Drawing.Point baselineCursor,lastCursor;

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
 static void Save(string key,string value){try{AppSettings.Set(key,value);}catch{}}

 public void LoadSettings(){
  enabled=AppSettings.Get("idleOverlay")=="on";
  int m;if(int.TryParse(AppSettings.Get("idleOverlayMinutes"),out m)&&m>=1&&m<=1440)minutes=m;
 }
 public void Start(){
  SystemEvents.SessionSwitch+=OnSessionSwitch;SystemEvents.DisplaySettingsChanged+=OnDisplayChanged;wallpaper.Changed+=OnWallpaperChanged;
  SyncTimer();
 }
 void SyncTimer(){
  if(enabled&&!disposed&&!TestMode){idleTimer.Interval=TimeSpan.FromSeconds(1);idleTimer.Start();}else idleTimer.Stop();
 }

 // Settings: on/off and idle minutes (null leaves a value as it is).
 public void Configure(bool? on,int? idleMinutes){
  if(idleMinutes.HasValue){minutes=idleMinutes.Value;Save("idleOverlayMinutes",minutes.ToString());}
  if(on.HasValue){enabled=on.Value;Save("idleOverlay",enabled?"on":"off");if(!enabled&&(visible||staging))Dismiss(false);}
  hasDismissedTick=false;SyncTimer();Notify();
 }
 public void SetEnabled(bool on){
  if(enabled==on){SyncTimer();Notify();return;}
  Configure(on,null);
  Say(on?"已开启桌面锁屏遮罩：闲置 "+Label(minutes)+"后自动盖住屏幕，动鼠标或按键退出。":"已关闭桌面锁屏遮罩。");
 }
 public void SetMinutes(int value){
  if(value<1||value>1440)throw new ArgumentOutOfRangeException("minutes","闲置分钟数应为 1–1440。");
  Configure(null,value);Say("桌面锁屏遮罩闲置时间："+Label(minutes)+"。");
 }

 public static uint LastInputTick(){
  var info=new Native.LastInputInfo(){Size=8u};
  return Native.GetLastInputInfo(ref info)?info.Time:unchecked((uint)Environment.TickCount);
 }
 // Survives the 49.7-day tick wraparound and GetLastInputInfo running a few ms ahead of TickCount.
 public static int IdleSeconds(){
  uint elapsed=unchecked((uint)Environment.TickCount-LastInputTick());
  return elapsed>0x80000000u?0:(int)(elapsed/1000u);
 }
 bool PollGamepad(){
  bool active=false;
  for(uint i=0;i<4;i++){
   uint packet;bool engaged;
   if(!Native.TryGetGamepad(i,out packet,out engaged)){gamepadKnown[i]=false;continue;}
   if(engaged||(gamepadKnown[i]&&gamepadPackets[i]!=packet))active=true;
   gamepadPackets[i]=packet;gamepadKnown[i]=true;
  }
  if(active)lastGamepadUtc=DateTime.UtcNow;
  return active;
 }
 void NextCheck(int seconds){
  int s=Math.Max(1,Math.Min(15,seconds));
  if((int)idleTimer.Interval.TotalSeconds!=s)idleTimer.Interval=TimeSpan.FromSeconds(s);
 }
 void CheckIdle(){
  if(disposed||!enabled||staging||visible||locked||(hasDismissedTick&&LastInputTick()==dismissedTick)){NextCheck(5);return;}
  int gamepadIdle=lastGamepadUtc==DateTime.MinValue?int.MaxValue:(int)(DateTime.UtcNow-lastGamepadUtc).TotalSeconds;
  int remaining=minutes*60-Math.Min(IdleSeconds(),gamepadIdle);
  // Gamepad packets are sampled from 30 s before the threshold so discrete presses are never missed.
  if(remaining>30){NextCheck(remaining-25);return;}
  if(PollGamepad()){NextCheck(15);return;}
  if(remaining>0){NextCheck(Math.Min(5,remaining));return;}
  // Threshold reached; never interrupt videos, games or fullscreen apps.
  if(wallpaper.Layout.Count==0||wallpaper.Loading||wallpaper.Paused){NextCheck(5);return;}
  if(Native.FullScreenAppRunning||Native.ForegroundCoversAnyScreen()||Native.DisplayRequired){NextCheck(3);return;}
  hasDismissedTick=false;NextCheck(5);
  Show(false);
 }

 public bool ShowNow(out string error){
  error=disposed?"遮罩服务已关闭。":visible||staging?null:wallpaper.Layout.Count==0?"当前没有正在播放的壁纸。":wallpaper.Loading?"壁纸正在切换，请稍后再试。":null;
  if(error!=null)return false;
  if(!visible&&!staging)Show(true);
  return true;
 }
 void Show(bool byHand){
  CloseWindows();
  var layout=wallpaper.Layout;var fallback=wallpaper.Current;
  if(Forms.Screen.AllScreens.Length==0||fallback==null)return;
  staging=true;visible=false;manual=byHand;baselineCaptured=false;
  triggerTick=LastInputTick();
  graceUntilUtc=byHand?DateTime.UtcNow.AddMilliseconds(600):DateTime.MinValue;
  try{
   foreach(var screen in Forms.Screen.AllScreens){
    Item item;if(!layout.TryGetValue(screen.DeviceName,out item)||item==null)item=fallback;
    var win=new OverlayWindow(screen,item,StaticImage(item,screen.DeviceName));
    win.ReadyChanged+=OnWindowState;
    win.UserActivity+=delegate{if(visible&&DateTime.UtcNow>=graceUntilUtc)Dismiss(false);};
    windows.Add(win);win.Show();
   }
  }catch(Exception e){Say("桌面锁屏遮罩启动失败："+e.Message);Dismiss(false);return;}
  stageTimer.Stop();stageTimer.Start();inputTimer.Start();
  OnWindowState();Notify();
 }
 string StaticImage(Item item,string device){
  if(item.Type=="image"&&File.Exists(item.File))return item.File;
  if(WallpaperService.RouteOf(item)!=PresentRoute.SnapshotToSystemWallpaper)return null;
  string snap=wallpaper.StaticImage(device);
  return !String.IsNullOrEmpty(snap)&&File.Exists(snap)?snap:null;
 }
 void OnWindowState(){
  if(!staging)return;
  var failed=windows.FirstOrDefault(w=>w.Failed);
  if(failed!=null){Say("桌面锁屏遮罩加载失败："+failed.LastError);Dismiss(false);return;}
  if(windows.Count==0||!windows.All(w=>w.Ready))return;
  if(!manual&&LastInputTick()!=triggerTick){Dismiss(false);return;}
  stageTimer.Stop();staging=false;visible=true;
  foreach(var w in windows)w.Present();
  wallpaper.SetOverlayActive(true);
  if(!manual)CaptureBaseline();
  Notify();
 }
 void CaptureBaseline(){baselineTick=LastInputTick();baselineCursor=lastCursor=Forms.Cursor.Position;baselineCaptured=true;}
 // Dismiss on any key, click or wheel, or once the mouse has moved 8 px; tiny jitter alone does not count.
 void CheckInput(){
  if(disposed||(!staging&&!visible)){inputTimer.Stop();return;}
  if(staging){if(!manual&&LastInputTick()!=triggerTick)Dismiss(false);return;}
  if(DateTime.UtcNow<graceUntilUtc)return;
  if(!baselineCaptured){CaptureBaseline();return;}
  uint tick=LastInputTick();if(tick==baselineTick)return;
  var cursor=Forms.Cursor.Position;
  if(Math.Abs(cursor.X-baselineCursor.X)>=8||Math.Abs(cursor.Y-baselineCursor.Y)>=8||cursor==lastCursor){Dismiss(false);return;}
  baselineTick=tick;lastCursor=cursor;
 }
 public void Dismiss(bool recordDismissTick){
  if(recordDismissTick){dismissedTick=LastInputTick();hasDismissedTick=true;}
  bool wasActive=visible||staging;
  staging=visible=baselineCaptured=false;
  stageTimer.Stop();inputTimer.Stop();
  wallpaper.SetOverlayActive(false);
  CloseWindows();
  if(wasActive){Notify();Native.TrimMemory(false);}
 }
 void CloseWindows(){var list=windows.ToArray();windows.Clear();foreach(var w in list)try{w.Dispose();}catch{}}

 void OnSessionSwitch(object s,SessionSwitchEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   var r=e.Reason;
   if(r==SessionSwitchReason.SessionLock||r==SessionSwitchReason.ConsoleDisconnect||r==SessionSwitchReason.RemoteDisconnect){locked=true;if(visible||staging)Dismiss(false);}
   else if(r==SessionSwitchReason.SessionUnlock||r==SessionSwitchReason.ConsoleConnect||r==SessionSwitchReason.RemoteConnect){locked=false;hasDismissedTick=false;}
  }));
 }
 void OnDisplayChanged(object s,EventArgs e){dispatcher.BeginInvoke(new Action(delegate{if(visible||staging)Dismiss(false);}));}
 void OnWallpaperChanged(){if((visible||staging)&&(!wallpaper.Active||wallpaper.Loading))Dismiss(false);}

 public void Dispose(){
  if(disposed)return;disposed=true;idleTimer.Stop();
  SystemEvents.SessionSwitch-=OnSessionSwitch;SystemEvents.DisplaySettingsChanged-=OnDisplayChanged;wallpaper.Changed-=OnWallpaperChanged;
  Dismiss(false);
 }

 sealed class OverlayWindow : IDisposable {
  readonly Forms.Screen monitor;readonly Item item;
  readonly HostWindow image;readonly Player player;
  bool closed;
  public bool Ready {get {return image!=null||(player!=null&&player.Ready);}}
  public bool Failed;public string LastError="";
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
  public void Dispose(){
   if(closed)return;closed=true;ReadyChanged=UserActivity=null;
   if(player!=null)player.Close();if(image!=null)image.Dispose();
  }
 }
}
}
