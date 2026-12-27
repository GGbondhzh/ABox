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
   return CommandResult.Success(updateHint.Text,new {state=updateState,revision=AppUpdate.Revision,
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
  if(testMode||boxStopped||UpdateBusy||DateTime.UtcNow-updateLast<TimeSpan.FromMinutes(10))return;
  Run("app.update.check");
 }
 async void CheckBoxUpdate(){
  updateLast=DateTime.UtcNow;updateInfo=null;
  UpdateView("checking","正在检查 GitHub 上的 main 分支…");
  try{
   var result=await Task.Run(()=>AppUpdate.Sync(null));
   if(boxStopped)return;
   updateInfo=result;
   if(result.count==0)UpdateView("current","已是最新版本   ·   "+DateTime.Now.ToString("HH:mm")+" 检查");
   else UpdateView("available","有 "+result.count+" 项更新   ·   "+AppUpdate.Short(result.latest)+(AppUpdate.CanInstall?"":"   ·   请在桌面版更新"));
  }catch(Exception e){if(!boxStopped)UpdateView("failed","检查失败   ·   "+e.GetBaseException().Message);}
 }
 void EnsureCanRestart(){
  if(memoryTimingBusy)throw new InvalidOperationException("请等待内存时序读取完成。");
  if(diskBenchmarkWork!=null)throw new InvalidOperationException("请先停止磁盘测速并等待清理完成。");
  if(sensorSetupBusy)throw new InvalidOperationException("请等待传感器服务配置完成。");
  if(GameRecordingActive)throw new InvalidOperationException("请先结束游戏监控记录。");
  if(boxStopped||exiting||FanInUse||LightsEnabled||lightAttempt!=null||hashWork!=null||catalogBusy!=0||storageHashBusy!=0)
   throw new InvalidOperationException("请先释放硬件控制并结束文件校验，再检查更新。");
 }
 async void InstallUpdate(){
  if(testMode||updateState!="available"||updateInfo==null)return;
  string expected=updateInfo.latest;
  try{
   EnsureCanRestart();
   UpdateView("updating","正在核对版本并快进本地源码…");
   await Task.Run(()=>AppUpdate.Sync(expected));
   EnsureCanRestart();
   UpdateView("updating","正在构建并验证更新包，完成后自动重启…");
   string job=await Task.Run(()=>AppUpdate.Prepare(expected));
   EnsureCanRestart();
   UpdateView("updating","正在启动安装助手…");
   await Task.Run(()=>AppUpdate.Handoff(job,expected));
   EnsureCanRestart();
   AppUpdate.Confirm(job);Exit();
  }catch(Exception e){
   if(!boxStopped)UpdateView("failed","更新未完成   ·   "+e.GetBaseException().Message);
  }
 }
}
}
