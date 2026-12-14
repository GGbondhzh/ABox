using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Wallpaper playback controller: per-display plans, covered in-place switching with rollback,
// pause & occlusion rules, power/session/shell recovery, pointer forwarding (partials: rotation,
// static/snapshot routes, saved layout).
//
// A switch, per changing display:
//   1. a cover holding the frame on screen right now goes up (PrintWindow, ~20 ms: nothing visibly changes)
//   2. the display's player loads the new item in place underneath (same decoder / same browser page)
//   3. if that takes longer than PreviewDelayMs, the new item's preview fades in over the cover
//   4. once every display is ready the cover fades out (DWM-paced ease) and is destroyed
// A failure on any display reloads the previous items under the cover before it lifts.
public partial class WallpaperService {
 const int PreviewDelayMs=120,PreviewFadeMs=200,RevealFadeMs=260;
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly string data=AppPaths.Data;

 // ---- Set by the host before Start()
 public bool TestMode;
 public Func<List<Item>> Library;
 public string LibraryRoot=AppPaths.DefaultWallpaperRoot;

 // ---- Events for the UI
 public event Action<string> Status;
 public event Action Changed,RotationChanged,DisplaysChanged,LibraryChanged;
 public event Action<Item> PreviewSaved,Restoring;

 // ---- Playback state
 List<Player> players=new List<Player>();
 readonly List<Player> loading=new List<Player>();
 List<HostWindow> covers=new List<HostWindow>();
 Dictionary<string,Item> layout=new Dictionary<string,Item>(),recoveryPlan,pendingPlan;
 bool transitioning,pendingForce,manualPause,locked,sleeping,coveredNow,overlayActive,exiting,recoveryBusy,pauseWhenCovered=true,syncLockBusy;
 int transitionVersion,recoveryAttempts;
 DateTime nextRecovery;
 Stopwatch transitionClock;
 DispatcherTimer timer,pointerTimer,trimTimer;
 string topology=ScreenTopology(),lastUiStateKey;
 Point lastCursor=new Point(int.MinValue,int.MinValue);

 // ---- Read-only state for the UI and commands
 public Item Current {get {return PrimaryItem(layout);}}
 public IReadOnlyDictionary<string,Item> Layout {get {return layout;}}
 public bool Paused {get {return manualPause;}}
 public bool Loading {get {return transitioning;}}
 public bool Active {get {return Current!=null||players.Count>0||statics.Count>0||transitioning;}}
 public bool HasPlayers {get {return players.Count>0;}}
 public bool HasVideo {get {return players.Any(p=>p.Item!=null&&p.Item.Type=="video");}}
 public bool HasScene {get {return players.Any(p=>p.Item!=null&&p.Item.Type=="scene");}}
 public bool PauseWhenCovered {get {return pauseWhenCovered;}}
 public bool OverlayActive {get {return overlayActive;}}
 public void SetOverlayActive(bool value){if(overlayActive==value)return;overlayActive=value;Tick();}

 // ---- For the self-tests (Diagnostics)
 internal List<Player> Players {get {return players;}}
 internal List<HostWindow> Covers {get {return covers;}}
 internal bool Transitioning {get {return transitioning;}}
 internal Dictionary<string,Item> RecoveryPlan {set {recoveryPlan=value;}}

 List<Item> Items {get {var source=Library;return (source==null?null:source())??new List<Item>();}}
 void Say(string message){var e=Status;if(e!=null)e(message);}
 void Notify(){var e=Changed;if(e!=null)e();}
 public void TransitionLog(string phase){AppLog.Write(Path.Combine(data,"transitions.log"),DateTime.Now.ToString("s")+" version="+transitionVersion+" phase="+phase+" elapsedMs="+(transitionClock==null?0:transitionClock.ElapsedMilliseconds));}

 // ---- Lifecycle
 public void Start(){
  SystemEvents.SessionSwitch+=SessionChanged;SystemEvents.DisplaySettingsChanged+=DisplayChanged;SystemEvents.PowerModeChanged+=PowerChanged;
  timer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(2)};timer.Tick+=delegate{Tick();RotationTick();StaticTick();};timer.Start();
  pointerTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(50)};pointerTimer.Tick+=delegate{ForwardPointer();};
  SyncPointerTimer();
 }
 public void StopTimers(){if(timer!=null)timer.Stop();if(pointerTimer!=null)pointerTimer.Stop();StopTrimTimer();}
 public void Shutdown(){
  exiting=true;StopTimers();
  SystemEvents.SessionSwitch-=SessionChanged;SystemEvents.DisplaySettingsChanged-=DisplayChanged;SystemEvents.PowerModeChanged-=PowerChanged;
  SaveLayout();StopPlayback(false);
 }

 // Pointer events go only to wallpapers that can react to them (PKG / HTML), at most 20 Hz.
 bool WantsPointer(){return !exiting&&!manualPause&&!locked&&!sleeping&&!overlayActive&&players.Any(p=>!p.IsClosed&&p.NeedsPointer);}
 void SyncPointerTimer(){if(pointerTimer==null)return;bool want=WantsPointer();if(want!=pointerTimer.IsEnabled)pointerTimer.IsEnabled=want;}
 void ForwardPointer(){
  if(!WantsPointer()){SyncPointerTimer();return;}
  var cursor=Forms.Cursor.Position;if(cursor==lastCursor)return;lastCursor=cursor;
  foreach(var p in players){var b=p.Monitor.Bounds;if(!p.IsClosed&&p.NeedsPointer&&b.Contains(cursor))p.Pointer((double)(cursor.X-b.Left)/b.Width,(double)(cursor.Y-b.Top)/b.Height);}
 }
 void ScheduleMemoryTrim(){
  if(exiting)return;StopTrimTimer();
  trimTimer=new DispatcherTimer(TimeSpan.FromMilliseconds(1200),DispatcherPriority.Background,delegate{StopTrimTimer();if(!exiting&&!transitioning)Native.TrimMemory(true);},dispatcher);
 }
 void StopTrimTimer(){if(trimTimer!=null){trimTimer.Stop();trimTimer=null;}}

 // ---- Display helpers
 public static bool SameItem(Item a,Item b){return a!=null&&b!=null&&a.Type==b.Type&&String.Equals(a.File,b.File,StringComparison.OrdinalIgnoreCase);}
 public static string ItemKey(Item item){return item==null?"":item.Type+"|"+(item.File??"").ToLowerInvariant();}
 public static Forms.Screen[] OrderedScreens(){return Forms.Screen.AllScreens.OrderBy(x=>x.Bounds.Left).ThenBy(x=>x.Bounds.Top).ToArray();}
 static string ScreenTopology(){return String.Join(";",Forms.Screen.AllScreens.Select(x=>x.DeviceName+":"+x.Bounds+":"+x.Primary));}
 static Item PrimaryItem(Dictionary<string,Item> plan){
  if(plan==null||plan.Count==0)return null;Item item;
  foreach(var s in Forms.Screen.AllScreens.OrderByDescending(x=>x.Primary).ThenBy(x=>x.Bounds.Left))if(plan.TryGetValue(s.DeviceName,out item)&&item!=null)return item;
  return plan.Values.FirstOrDefault(x=>x!=null);
 }
 // Only connected screens; when none of the planned screens exists any more, the primary item on all.
 static Dictionary<string,Item> FilterPlan(Dictionary<string,Item> plan,Forms.Screen[] screens){
  var result=new Dictionary<string,Item>();if(plan==null||plan.Count==0)return result;Item item;
  foreach(var s in screens)if(plan.TryGetValue(s.DeviceName,out item)&&item!=null)result[s.DeviceName]=item;
  var fallback=PrimaryItem(plan);
  if(result.Count==0&&fallback!=null)foreach(var s in screens)result[s.DeviceName]=fallback;
  return result;
 }
 internal static Dictionary<string,Item> Uniform(Item item){return Forms.Screen.AllScreens.ToDictionary(s=>s.DeviceName,s=>item);}
 // Target null: every screen shows `item`. Otherwise only that screen changes; the others keep what they show.
 Dictionary<string,Item> PlanFor(Item item,string target){
  var screens=Forms.Screen.AllScreens;
  if(target==null||!screens.Any(s=>s.DeviceName==target))return Uniform(item);
  var plan=new Dictionary<string,Item>(layout);plan[target]=item;return plan;
 }
 Player PlayerOn(Forms.Screen s){return players.FirstOrDefault(p=>p.Monitor.DeviceName==s.DeviceName);}
 bool Shows(Forms.Screen s,Item item){var p=PlayerOn(s);return IsLive(item)?p!=null&&p.Ready&&SameItem(p.Item,item):p==null&&StaticShows(s.DeviceName,item);}
 bool PlayingPlan(Dictionary<string,Item> plan){return plan.Count>0&&Forms.Screen.AllScreens.Where(s=>plan.ContainsKey(s.DeviceName)).All(s=>Shows(s,plan[s.DeviceName]));}
 static string PlanTitle(Dictionary<string,Item> plan){var distinct=plan.Values.GroupBy(ItemKey).Select(g=>g.First()).ToList();return distinct.Count==1?distinct[0].Title:distinct.Count+" 个壁纸";}

 // ---- Applying wallpapers
 public async Task ApplyChosenAsync(Item item,string target){if(item==null)return;recoveryPlan=null;recoveryAttempts=0;ResetRotationClock();await ApplyPlanAsync(false,PlanFor(item,target));}
 public async Task ApplyItemAsync(Item item,string target,bool force=false){if(item!=null)await ApplyPlanAsync(force,PlanFor(item,target));}
 public async Task ReloadAsync(){await ApplyPlanAsync(true,new Dictionary<string,Item>(layout));}

 async Task ApplyPlanAsync(bool force,Dictionary<string,Item> requested){
  var plan=FilterPlan(requested,Forms.Screen.AllScreens);if(plan.Count==0)return;
  foreach(var check in plan.Values.Distinct()){if(!check.Supported){Say("不支持的素材类型："+check.Type);return;}if(!File.Exists(check.File))throw new Exception("素材入口文件不存在："+check.Title);}
  // A switch requested mid-switch runs right after the current one (the latest request wins).
  if(transitioning){pendingPlan=plan;pendingForce|=force;Say("正在切换中，稍后加载："+PlanTitle(plan));return;}
  if(!force&&PlayingPlan(plan)){Say("当前壁纸已在播放。");return;}
  int version=++transitionVersion;transitioning=true;Notify();
  transitionClock=Stopwatch.StartNew();TransitionLog("begin");
  try{await Transition(plan,force,version);}
  catch{if(version==transitionVersion){pendingPlan=null;foreach(var p in loading.ToArray()){loading.Remove(p);p.Close();}}throw;}
  finally{
   if(version==transitionVersion){
    transitioning=false;CloseCovers();Tick();SyncPointerTimer();SaveLayout();Notify();ScheduleMemoryTrim();
    if(!players.Any(p=>p.Item!=null&&p.Item.Type=="scene"))Player.ClearAssetCache();
   }
  }
  var next=pendingPlan;bool nextForce=pendingForce;pendingPlan=null;pendingForce=false;
  if(next!=null&&version==transitionVersion&&!exiting)await ApplyPlanAsync(nextForce,next);
 }

 async Task Transition(Dictionary<string,Item> plan,bool force,int version){
  var screens=Forms.Screen.AllScreens;
  foreach(var p in players.ToArray())if(p.IsClosed||!Native.IsWindow(p.Handle)||!screens.Any(s=>s.DeviceName==p.Monitor.DeviceName&&s.Bounds==p.Monitor.Bounds)){players.Remove(p);p.Close();}
  var changing=screens.Where(s=>plan.ContainsKey(s.DeviceName)&&(force||!Shows(s,plan[s.DeviceName]))).ToArray();
  if(changing.Length==0){layout=plan;return;}
  bool keepPause=manualPause;

  // 1. Freeze what is on screen now.
  foreach(var s in changing){
   var p=PlayerOn(s);Bitmap frame=null;
   if(p!=null&&p.Ready)try{frame=p.Host.Capture();}catch{}
   covers.Add(NewCover(s,frame??StartupBackdrop.Capture(s),255));
  }
  TransitionLog("covered");

  // 2. Load everything at once: reused players in place, new players offscreen, static images in the background.
  var reused=new Dictionary<Player,Item>();var fresh=new Dictionary<string,Player>();var work=new List<Task>();
  var stills=new Dictionary<string,Task<string>>();
  foreach(var s in changing){
   var target=plan[s.DeviceName];
   if(!IsLive(target)){stills[s.DeviceName]=PrepareStatic(target,s);continue;}
   var p=PlayerOn(s);
   if(p==null){p=NewPlayer(s);fresh[s.DeviceName]=p;loading.Add(p);}
   else reused[p]=p.Item;
   work.Add(p.Load(target));
  }
  work.AddRange(stills.Values);
  var all=Task.WhenAll(work);
  var preview=ShowPreviews(changing,plan,all,version);
  Exception failure=null;
  try{await all;}catch(Exception e){failure=work.Where(t=>t.IsFaulted).Select(t=>t.Exception.GetBaseException()).FirstOrDefault()??e;}
  await preview;
  foreach(var p in fresh.Values)loading.Remove(p);
  if(version!=transitionVersion){foreach(var p in fresh.Values)p.Close();DeleteSnapshots(stills.Values);return;}

  if(failure!=null){
   // 3a. Roll back under the cover.
   TransitionLog("rollback "+failure.Message);
   foreach(var p in fresh.Values)p.Close();
   DeleteSnapshots(stills.Values);
   foreach(var pair in reused){
    try{if(pair.Value==null)throw new InvalidOperationException();await pair.Key.Load(pair.Value);}
    catch{players.Remove(pair.Key);pair.Key.Close();}
   }
   if(version!=transitionVersion)return;
   layout=WithStatics(players.Where(p=>p.Item!=null).ToDictionary(p=>p.Monitor.DeviceName,p=>p.Item));manualPause=keepPause;
   Say("壁纸加载失败，已保留原壁纸："+failure.Message);
  }else{
   // 3b. Commit: present new players, hand static images to Windows, retire players of now-static screens.
   TransitionLog("all-content-ready");
   foreach(var s in changing){
    Player p;
    if(fresh.TryGetValue(s.DeviceName,out p)){players.Add(p);p.Present();statics.Remove(s.DeviceName);}
    else if(stills.ContainsKey(s.DeviceName)){CommitStatic(s,plan[s.DeviceName],stills[s.DeviceName].Result);p=PlayerOn(s);if(p!=null){players.Remove(p);p.Close();}}
    else statics.Remove(s.DeviceName);
   }
   foreach(var c in covers)c.Raise();
   layout=plan;manualPause=false;recoveryPlan=null;recoveryAttempts=0;
   Tick();
  }

  // 4. Reveal.
  TransitionLog("reveal");
  await HostWindow.Fade(covers.ToArray(),255,0,RevealFadeMs);
  if(version!=transitionVersion)return;
  CloseCovers();TransitionLog("complete");
  if(failure==null){Say("壁纸切换完成。");AutoPreview();}
 }

 // After PreviewDelayMs of loading, the new item's preview fades in over the frozen frame.
 async Task ShowPreviews(Forms.Screen[] changing,Dictionary<string,Item> plan,Task loads,int version){
  // Decode while waiting, so a slow load shows its preview right at PreviewDelayMs.
  var decode=Task.WhenAll(changing.Select(s=>Task.Run(delegate{var t=plan[s.DeviceName];string f=t.Type=="image"?t.File:t.Preview;return HostWindow.Sharp(f,s.Bounds.Width,s.Bounds.Height)?HostWindow.LoadCover(f,s.Bounds.Width,s.Bounds.Height):null;})));
  var images=new Bitmap[0];
  if(await Task.WhenAny(loads,Task.Delay(PreviewDelayMs))!=loads)images=await decode;
  if(version!=transitionVersion||loads.IsCompleted){
   if(images.Length==0)images=await decode;
   foreach(var i in images)if(i!=null)i.Dispose();return;
  }
  var under=covers.ToList();var over=new List<HostWindow>();
  for(int i=0;i<changing.Length;i++)if(images[i]!=null){var c=NewCover(changing[i],images[i],0);covers.Add(c);over.Add(c);}
  TransitionLog("preview-shown "+over.Count);
  await HostWindow.Fade(over.ToArray(),0,255,PreviewFadeMs);
  if(version!=transitionVersion)return;
  // Frozen frames now hidden under an opaque preview are no longer needed.
  foreach(var c in under)if(over.Any(o=>SameScreen(o,c))){covers.Remove(c);coverScreens.Remove(c);c.Dispose();}
 }
 readonly Dictionary<HostWindow,string> coverScreens=new Dictionary<HostWindow,string>();
 bool SameScreen(HostWindow a,HostWindow b){string x,y;return coverScreens.TryGetValue(a,out x)&&coverScreens.TryGetValue(b,out y)&&x==y;}
 HostWindow NewCover(Forms.Screen s,Bitmap image,byte alpha){
  var c=new HostWindow(s.Bounds.Width,s.Bounds.Height,HostWindow.Kind.Cover);
  coverScreens[c]=s.DeviceName;c.SetImage(image);c.Attach(s,false);c.Raise();c.ShowOffscreen();c.SetAlpha(alpha); // painted before it becomes visible
  return c;
 }
 void CloseCovers(){var old=covers;covers=new List<HostWindow>();foreach(var c in old){coverScreens.Remove(c);c.Dispose();}}
 void DeleteSnapshots(IEnumerable<Task<string>> work){foreach(var t in work)if(t.Status==TaskStatus.RanToCompletion&&IsSnapshotFile(t.Result))try{File.Delete(t.Result);}catch{}}

 Player NewPlayer(Forms.Screen s){
  var p=new Player(s);
  p.Report+=Say;
  p.Broken+=delegate(Player broken){
   if(!players.Contains(broken)||transitioning)return;
   TransitionLog("player-broken "+broken.LastError);
   if(Native.IsWindow(broken.Handle)&&layout.Count>0)RebuildDesktop();else Stop();
  };
  return p;
 }

 // ---- Stop, pause
 public void Stop(){if(Current==null&&players.Count==0&&statics.Count==0&&!transitioning){Notify();return;}StopPlayback(true);}
 internal void StopPlayback(bool clearLayout){
  recoveryPlan=null;recoveryAttempts=0;++transitionVersion;transitioning=false;pendingPlan=null;
  CloseCovers();
  foreach(var p in players.Concat(loading).ToArray())p.Close();
  players=new List<Player>();loading.Clear();layout=new Dictionary<string,Item>();statics.Clear();
  Player.ClearAssetCache();SyncPointerTimer();
  if(clearLayout)try{File.Delete(LayoutPath);}catch(Exception e){Say("清除壁纸布局失败："+e.Message);}
  lastUiStateKey=null;Notify();Say("动态壁纸已停止。");ScheduleMemoryTrim();
 }
 public void SetPaused(bool value){manualPause=value;Tick();SyncPointerTimer();SaveLayout();}
 public void SetPauseWhenCovered(bool value){pauseWhenCovered=value;Tick();SaveLayout();}

 // ---- Every 2 s: pause rules, occlusion suspend, desktop health, recovery
 internal void Tick(){
  bool exclusive=false,hasFg=false;var fg=new Native.Rect();
  if(pauseWhenCovered&&(players.Count>0||statics.Count>0))hasFg=Native.TryGetForegroundCoverage(out exclusive,out fg);
  TickCore(exclusive,hasFg,fg,null);
 }
 internal void Tick(bool covered){TickCore(covered,covered,new Native.Rect(),covered);}
 void TickCore(bool exclusive,bool hasFg,Native.Rect fg,bool? forced){
  try{
   if(!transitioning&&(players.Any(p=>!Native.IsWindow(p.Handle))||(recoveryPlan!=null&&players.Count==0&&recoveryAttempts<5&&DateTime.UtcNow>=nextRecovery))){RebuildDesktop();return;}
   bool anyCovered=false;
   foreach(var p in players){
    if(p.ParentHandle!=IntPtr.Zero&&!DesktopHost.IsHealthy(p.ParentHandle))p.Attach();
    if(!p.Ready)continue;
    bool covered=forced??(pauseWhenCovered&&Native.IsScreenCovered(p.Monitor,exclusive,hasFg,fg));
    anyCovered|=covered;
    bool hidden=locked||sleeping||covered||overlayActive;
    p.Pause(manualPause||hidden);p.SetOccluded(hidden);
   }
   if(players.Count==0&&statics.Count>0)anyCovered=forced??(pauseWhenCovered&&(exclusive||(hasFg&&Native.ForegroundCoversAnyScreen())));
   foreach(var c in covers)if(!DesktopHost.IsHealthy(c.ParentHandle)){string device;Forms.Screen s;if(coverScreens.TryGetValue(c,out device)&&(s=Forms.Screen.AllScreens.FirstOrDefault(x=>x.DeviceName==device))!=null)c.Attach(s,false);c.Raise();}
   coveredNow=anyCovered;SyncPointerTimer();
   // Raise Changed only when something the UI shows changed.
   string key=ItemKey(Current)+"|"+layout.Count+"|"+players.Count+"|"+manualPause+"|"+transitioning+"|"+pauseWhenCovered;
   if(key!=lastUiStateKey){lastUiStateKey=key;Notify();}
  }catch(Exception e){Say("桌面恢复失败："+e.Message);}
 }

 public void ShellRestarted(){dispatcher.BeginInvoke(new Action(delegate{recoveryAttempts=0;nextRecovery=DateTime.MinValue;RebuildDesktop();}));}
 async void RebuildDesktop(){try{await RebuildDesktopAsync();}catch(Exception e){TransitionLog("rebuild-error "+e.Message);}}
 internal async Task RebuildDesktopAsync(){
  if(exiting||recoveryBusy)return;
  var plan=layout.Count>0?new Dictionary<string,Item>(layout):recoveryPlan;
  if(plan==null||plan.Count==0)return;
  recoveryPlan=plan;recoveryBusy=true;bool keepPause=manualPause;
  try{
   DesktopHost.Invalidate();
   await ApplyPlanAsync(true,plan);
   if(layout.Count==0)throw new InvalidOperationException("桌面尚未就绪");
   manualPause=keepPause;Tick();
  }catch(Exception e){++recoveryAttempts;nextRecovery=DateTime.UtcNow.AddSeconds(Math.Min(10,recoveryAttempts*2));Say("等待 Windows 桌面恢复："+e.Message);}
  finally{recoveryBusy=false;}
 }
 internal async Task WaitForTransition(){var clock=Stopwatch.StartNew();while(transitioning&&clock.Elapsed.TotalSeconds<65)await Task.Delay(25);if(transitioning)throw new Exception("切换未结束");}

 void SessionChanged(object s,SessionSwitchEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   var r=e.Reason;
   if(r==SessionSwitchReason.SessionLock||r==SessionSwitchReason.ConsoleDisconnect||r==SessionSwitchReason.RemoteDisconnect)locked=true;
   else if(r==SessionSwitchReason.SessionUnlock||r==SessionSwitchReason.ConsoleConnect||r==SessionSwitchReason.RemoteConnect)locked=false;
   Tick();
  }));
 }
 void PowerChanged(object s,PowerModeChangedEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   if(e.Mode==PowerModes.Suspend)sleeping=true;
   else if(e.Mode==PowerModes.Resume){sleeping=false;DesktopHost.Invalidate();}
   Tick();
  }));
 }
 void DisplayChanged(object s,EventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   string next=ScreenTopology();if(next==topology)return;topology=next;
   var h=DisplaysChanged;if(h!=null)h();
   if(Current!=null||recoveryPlan!=null)RebuildDesktop();
  }));
 }

 // ---- Things done with the playing wallpaper
 public async void SyncLock(){
  if(!CanSyncLock){Say("请先加载壁纸，再同步锁屏快照。");return;}
  if(syncLockBusy){Say("正在同步锁屏快照，请稍候。");return;}
  syncLockBusy=true;string temp=null;
  try{
   var primary=Forms.Screen.PrimaryScreen;
   string image=primary==null?null:StaticImage(primary.DeviceName);
   if(image==null){
    if(players.Count==0)image=statics.Values.First().Image;
    else{var p=players.FirstOrDefault(x=>x.Monitor.Primary)??players[0];temp=Path.Combine(data,"lock-"+Guid.NewGuid().ToString("N")+".jpg");image=await p.Snapshot(temp);}
   }
   Say("正在保存锁屏快照…");
   string result=Path.Combine(data,"lock-result.txt");
   Say(await LockScreen.Apply(image,result)==0?"锁屏静态快照已同步。Win+L 后显示图片，不播放视频。":"锁屏设置失败，详情见 "+result);
  }catch(Exception e){Say(e.Message);}
  finally{syncLockBusy=false;if(temp!=null)try{File.Delete(temp);}catch{}}
 }
 public void SetWebProperty(Item item,string name,object value){
  foreach(var p in players)if(SameItem(p.Item,item))p.SetProperty(name,value);
  // An HTML wallpaper on the snapshot route re-renders right away with the new value.
  foreach(var pair in statics.ToArray())if(SameItem(pair.Value.Item,item)&&!pair.Value.Busy)RefreshStaticInBackground(pair.Key,pair.Value);
 }
 // An HTML wallpaper from the library without a preview gets one from its first frames.
 async void AutoPreview(){
  var item=Current;if(TestMode||item==null||item.Type!="web"||players.Count==0||(!String.IsNullOrEmpty(item.Preview)&&File.Exists(item.Preview))||!InLibrary(item))return;
  try{
   await Task.Delay(1500);
   if(exiting||Current!=item||transitioning)return;
   var p=players.FirstOrDefault(x=>x.Monitor.Primary)??players[0];
   if(p.IsClosed||!p.Ready||!SameItem(p.Item,item))return;
   string target=Path.ChangeExtension(item.File,".jpg");
   await p.Snapshot(target);item.Preview=target;item.ResetThumb();
   var e=PreviewSaved;if(e!=null)e(item);
  }catch(Exception e){TransitionLog("auto-preview failed: "+e.Message);}
 }
 bool InLibrary(Item item){return Path.GetFullPath(item.File).StartsWith(LibraryRoot.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
}
}
