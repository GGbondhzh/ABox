using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AWall {
public partial class MainWindow {
 Button updateCheck,updateInstall;
 TextBlock updateHint,updateSummary;
 DateTime updateLast;
 string updateState="idle";
 UpdateInfo updateInfo;
 bool UpdateBusy{get{return updateState=="checking"||updateState=="updating";}}
 void RegisterUpdateCommands(){
  commands.Register("app.update.status",null,"读取安装版本、最近一次检查结果和可更新的提交",delegate{
   return CommandResult.Success(updateHint.Text,new {state=updateState,subscribed=subscribed,notificationVisible=notice!=null,revision=AppUpdate.Revision,restartBlocker=RestartBlocker(),
    configuringService=sensorSetupBusy,readingTimings=memoryTimingBusy,hardwareControl=FanInUse||LightsEnabled||lightAttempt!=null,
    verifyingFiles=hashWork!=null||catalogBusy!=0||storageHashBusy!=0,recording=GameRecordingActive,benchmarking=diskBenchmarkWork!=null,
    latest=updateInfo==null?null:updateInfo.latest,count=updateInfo==null?0:updateInfo.count,
    summary=updateInfo==null?null:updateInfo.summary});
  });
  commands.Register("app.update.check",null,"在后台检查 GitHub main 的新提交，不执行安装",delegate{
   if(testMode||boxStopped)return CommandResult.Fail("当前不能检查更新。");
   if(UpdateBusy)return CommandResult.Fail("正在检查或安装更新。");
   CheckBoxUpdate();return CommandResult.Success("正在检查更新，可用 app.update.status 查看结果。");
  });
 }
 FrameworkElement BuildUpdateCard(){
  var row=new DockPanel{Margin=new Thickness(18,12,10,12)};
  var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
  updateCheck=BoxButton("检查更新",delegate{Run("app.update.check");});
  updateInstall=BoxButton("更新并重启",InstallUpdate,true);updateInstall.Visibility=Visibility.Collapsed;
  updateCheck.Margin=updateInstall.Margin=new Thickness(0,0,8,0);
  actions.Children.Add(updateCheck);actions.Children.Add(updateInstall);
  DockPanel.SetDock(actions,Dock.Right);row.Children.Add(actions);
  var labels=new StackPanel{Margin=new Thickness(0,0,12,0)};
  labels.Children.Add(BoxText("ABox   ·   "+AppUpdate.Short(AppUpdate.Revision),14,"Text",true));
  updateHint=BoxText("GitHub  ·  GGbondhzh/ABox  ·  main",12,"Muted");
  updateHint.Margin=new Thickness(0,4,0,0);labels.Children.Add(updateHint);
  updateSummary=BoxText("",12,"Muted");updateSummary.Visibility=Visibility.Collapsed;
  updateSummary.Margin=new Thickness(0,8,0,0);labels.Children.Add(updateSummary);
  labels.Children.Add(SubscriptionOption());
  row.Children.Add(labels);
  return Group("应用更新",null,row);
 }
 void UpdateView(string state,string message){
  updateState=state;updateHint.Text=message;
  updateCheck.IsEnabled=updateInstall.IsEnabled=!UpdateBusy;
  updateCheck.Content=state=="checking"?"检查中…":"检查更新";
  bool available=state=="available";
  updateInstall.Visibility=available&&AppUpdate.CanInstall?Visibility.Visible:Visibility.Collapsed;
  updateSummary.Visibility=available?Visibility.Visible:Visibility.Collapsed;
  if(available)updateSummary.Text=String.Join("\n",(updateInfo.summary??new string[0]).Take(5).Select(x=>"•  "+x));
 }
 void CheckUpdateIfStale(){
  if(testMode||boxStopped||notice!=null||UpdateBusy||DateTime.UtcNow-updateLast<TimeSpan.FromMinutes(10))return;
  Run("app.update.check");
 }
 async void CheckBoxUpdate(bool background=false){
  CloseNotice();
  updateLast=DateTime.UtcNow;updateInfo=null;
  UpdateView("checking","正在检查 GitHub 上的 main 分支…");
  try{
   var result=await Task.Run(()=>AppUpdate.Sync(null));
   if(boxStopped)return;
   updateInfo=result;
   if(result.count==0)UpdateView("current","已是最新版本   ·   "+DateTime.Now.ToString("HH:mm")+" 检查");
   else UpdateView("available","有 "+result.count+" 项更新   ·   "+AppUpdate.Short(result.latest)+(AppUpdate.CanInstall?"":"   ·   请在桌面版更新"));
   if(background)NotifyUpdate();
  }catch(Exception e){if(!boxStopped)UpdateView("failed","检查失败   ·   "+e.GetBaseException().Message);}
 }
 string RestartBlocker(){
  if(boxStopped||exiting)return "程序正在退出。";
  if(aiPane!=null&&aiPane.Busy)return "请等待 AI 助手完成当前操作，或停止生成。";
  if(memoryTimingBusy)return "请等待读取内存时序完成。";
  if(diskBenchmarkWork!=null)return "请先停止磁盘测速并等待清理完成。";
  if(sensorSetupBusy)return "请等待服务配置完成。";
  if(GameRecordingActive)return "请先结束游戏监控记录。";
  if(hashWork!=null||catalogBusy!=0||storageHashBusy!=0)return "请等待文件校验或目录扫描完成。";
  if(lightAttempt!=null)return "请等待灯控验证完成。";
  if(LightsEnabled&&(!LightsReady||!lightSettings.Enabled||!lightSettings.Confirmed))return "灯控未就绪，请先解锁、恢复或停用灯控。";
  if(fanAttempt!=null)return "请等待风扇授权或校准完成。";
  return fanClient.RestartBlocker(fanSettings.Enabled);
 }
 bool CanRestartForUpdate(){
  string reason=RestartBlocker();
  if(reason==null)return true;
  if(!boxStopped)UpdateView("available","暂不能重启   ·   "+reason);
  return false;
 }
 async void InstallUpdate(){
  if(testMode||updateState!="available"||updateInfo==null)return;
  CloseNotice();
  string expected=updateInfo.latest;
  try{
   if(!CanRestartForUpdate())return;
   UpdateView("updating","正在核对版本并快进本地源码…");
   await Task.Run(()=>AppUpdate.Sync(expected));
   if(!CanRestartForUpdate())return;
   UpdateView("updating",(fanClient.Running||LightsEnabled)?"正在验证更新包。重启时释放硬件控制，启动后按原设置恢复。":"正在构建并验证更新包，完成后自动重启…");
   string job=await Task.Run(()=>AppUpdate.Prepare(expected));
   if(!CanRestartForUpdate())return;
   UpdateView("updating","正在启动安装助手…");
   await Task.Run(()=>AppUpdate.Handoff(job,expected));
   if(!CanRestartForUpdate())return;
   // Release only after the installer is ready. Keep the saved startup preference.
   bool resumeLights=LightsEnabled;
   if(resumeLights){
    var release=RestoreLights();
    if(!release.Ok){UpdateView("available",release.Message);return;}
   }
   try{AppUpdate.Confirm(job);}
   catch{
    UpdateView("available","安装确认失败，请重试。");
    if(resumeLights)EnableLights(true);
    throw;
   }
   Exit();
  }catch(Exception e){
   if(!boxStopped)UpdateView("failed","更新未完成   ·   "+e.GetBaseException().Message);
  }
 }
}
}
