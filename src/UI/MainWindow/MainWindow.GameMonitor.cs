using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 bool residentOsd,discoverGames,gameSummary,autoFrames,checkingGame;
 int candidatePid,candidateAge;
 GameRecorder pendingGame;
 FrameCapture liveFrames;
 int livePid;
 long liveStart;
 bool automaticSession;
 void StartGameMonitor(){
  residentOsd=LoadSetting("game.resident")=="on";
  discoverGames=LoadSetting("game.discover")=="on";
  gameSummary=LoadSetting("game.summary")=="on";
  autoFrames=LoadSetting("game.frames")=="on";
  gameWatch=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
  gameWatch.Tick+=delegate{MonitorGame();};
  ConfigureMonitor();
 }
 void ConfigureMonitor(){
  if(gameWatch==null||boxStopped)return;
  candidateAge=0;
  if(!residentOsd||!autoFrames)EndLiveFrames();
  if(residentOsd||discoverGames||pendingGame!=null)gameWatch.Start();
  else gameWatch.Stop();
  DrawMonitor();
 }
 void EndLiveFrames(){
  if(liveFrames!=null)liveFrames.Dispose();
  liveFrames=null;livePid=0;
 }
 OsdStyle osdStyle=OsdStyle.Decode(AppSettings.Get("game.style"));
 OsdEditor osdEditor;
 void SaveOsdStyle(OsdStyle style){
  AppSettings.Set("game.style",style.Encode());osdStyle=style;
 }
 void SetGameDiscovery(bool enabled){
  discoverGames=enabled;
  if(!enabled&&automaticSession&&GameRecordingActive)gameRecorder.Stop("已关闭自动记录");
 }
 void EditOverlay(){
  if(osdEditor!=null){osdEditor.Activate();return;}
  if(gameOverlay!=null)gameOverlay.Hide();
  osdEditor=new OsdEditor(osdStyle,SaveOsdStyle){Owner=this};
  osdEditor.Closed+=delegate{osdEditor=null;if(!boxStopped)DrawMonitor();};
  osdEditor.Show();
 }
 void DrawMonitor(){
  if(osdEditor!=null)return;
  var active=GameRecordingActive?gameRecorder:null;
  if(residentOsd||(active!=null&&active.ProcessId>0&&LoadSetting("game.osd")=="on")){
   if(gameOverlay==null)gameOverlay=new GameOverlay();
   if(residentOsd)HardwareSampler.Request();
   gameOverlay.StyleData=osdStyle;
   gameOverlay.Refresh(active,residentOsd,liveFrames);
  }else if(gameOverlay!=null){gameOverlay.Close();gameOverlay=null;}
 }
 async void MonitorGame(){
  if(boxStopped)return;
  if(pendingGame!=null){
   if(pendingGame.Done){
    var ended=pendingGame;pendingGame=null;
    SetStatus("监控记录结束 · "+ended.Status);
    if(gameSummary&&ended.Status=="进程已退出")ShowGameSummary(ended.LogPath);
    ConfigureMonitor();
   }else pendingGame.Fan=GameFans();
  }
  if(liveFrames!=null){
   try{using(var p=Process.GetProcessById(livePid)){
    if(p.HasExited||p.StartTime.ToUniversalTime().Ticks!=liveStart)EndLiveFrames();
    else liveFrames.Pulse();
   }}catch(Exception){EndLiveFrames();}
  }
  DrawMonitor();
  if(GameRecordingActive||checkingGame||(!discoverGames&&(!residentOsd||!autoFrames||liveFrames!=null)))return;
  int id=SceneTriggers.ForegroundId();
  if(candidatePid!=id){candidatePid=id;candidateAge=0;}
  if(id<=0||candidateAge>=3||++candidateAge!=3)return;
  checkingGame=true;
  try{
   var match=await Task.Run(()=>GameDetector.Inspect(id));
   if(match==null||boxStopped||GameRecordingActive||candidateAge!=3||SceneTriggers.ForegroundId()!=id)return;
   using(var currentGame=Process.GetProcessById(id)){
    if(currentGame.HasExited||currentGame.StartTime.ToUniversalTime().Ticks!=match.Item1)return;
   }
   if(discoverGames&&gameRecorder!=null&&gameRecorder.ProcessId==id&&gameRecorder.Started==match.Item1)return;
   if(discoverGames){
    BeginGameLog(id,match.Item1,match.Item2,autoFrames,true);
   }else if(residentOsd&&autoFrames&&liveFrames==null){
    liveFrames=new FrameCapture(id,match.Item1);livePid=id;liveStart=match.Item1;
   }
  }catch(Exception ex){SetStatus("游戏监控未启动 · "+ex.Message);}
  finally{checkingGame=false;}
 }
 async void ShowGameSummary(string path){
  try{
   string text=await Task.Run(()=>GameLog.Summary(path));
   if(boxStopped||!gameSummary)return;
   var report=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(16),
    VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
   new Window{Title="本场游戏监控报告",Content=report,Width=680,Height=460,
    WindowStartupLocation=WindowStartupLocation.CenterScreen,ShowActivated=false}.Show();
  }catch(Exception ex){SetStatus("读取游戏报告失败 · "+ex.Message);}
 }
 CheckBox MonitorOption(DiagnosticPage p,string label,string key,bool initial,Action<bool> change){
  var option=new CheckBox{Content=label,IsChecked=initial,Margin=new Thickness(0,4,0,5)};
  option.SetResourceReference(ForegroundProperty,"Text");
  option.Click+=delegate{
   bool enabled=option.IsChecked==true;
   SaveSetting(key,enabled?"on":"off");change(enabled);ConfigureMonitor();
  };
  p.Body.Children.Add(option);return option;
 }
 void BuildMonitorOptions(DiagnosticPage p){
  p.Body.Children.Add(BoxButton("自定义监控浮窗",EditOverlay));
  MonitorOption(p,"常驻桌面监控浮窗（单独开启不保存记录）","game.resident",residentOsd,x=>residentOsd=x);
  MonitorOption(p,"自动识别并记录新游戏与已安装游戏","game.discover",discoverGames,SetGameDiscovery);
  MonitorOption(p,"识别到游戏时采集 FPS（常驻或自动记录开启时，每场需授权）","game.frames",autoFrames,x=>autoFrames=x);
  MonitorOption(p,"游戏进程退出后弹出本场报告","game.summary",gameSummary,x=>gameSummary=x);
  p.Note("按游戏平台目录和引擎文件识别，需前台停留约 3 秒。切出游戏继续记录，退出后保存。仅显示时请关闭自动识别记录和下方的指定应用记录。");
 }
}
}
