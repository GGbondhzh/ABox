using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AWall {
public partial class MainWindow {
 const string MonitorSetting="sensors.auto";
 bool sensorInstalled,sensorSetupBusy;
 CheckBox monitorSwitch;
 Button monitorOnce,removeSensors;
 TextBlock startupHint;

 FrameworkElement BuildStartupCard(){
  monitorSwitch=new CheckBox{Style=TryFindResource("Switch") as Style};
  monitorSwitch.Click+=delegate{SetMonitorStartup(monitorSwitch.IsChecked==true);};
  monitorOnce=BoxButton("仅本次监控",delegate{StartMonitoring(monitorSwitch.IsChecked!=true);});
  monitorOnce.Style=TryFindResource("PlainButton") as Style;Fg(monitorOnce,"Accent");
  monitorOnce.Margin=new Thickness(0,0,10,0);
  removeSensors=BoxButton("卸载服务",ConfirmRemoveSensors);
  var actions=new StackPanel{Orientation=Orientation.Horizontal};
  removeSensors.Margin=new Thickness(0,0,14,0);
  actions.Children.Add(monitorOnce);actions.Children.Add(removeSensors);actions.Children.Add(monitorSwitch);
  System.Windows.Automation.AutomationProperties.SetName(monitorSwitch,"启动 ABox 时监控主板");
  startupHint=Footnote("");
  startupHint.IsVisibleChanged+=delegate{
   if(startupHint.IsVisible){
    SensorLink.StateChanged+=MonitorStateChanged;
    RefreshMonitorStatus();
   }else SensorLink.StateChanged-=MonitorStateChanged;
  };
  RefreshStartupCard();
  return Group("启动与监控",startupHint,
   Row("开机自动启动","登录 Windows 后在托盘启动 ABox，并恢复上次的壁纸。",autostartSwitch),
   Row("启动 ABox 时监控主板","读取 CPU 和主板温度、风扇转速。监控期间无法校准风扇。",actions));
 }
 void RefreshStartupCard(){
  sensorInstalled=SensorInstallation.Installed;
  autostartSwitch.IsChecked=Autostart.Enabled;
  monitorSwitch.IsChecked=SensorInstallation.AutoConnect(sensorInstalled,LoadSetting(MonitorSetting));
  removeSensors.Visibility=sensorInstalled?Visibility.Visible:Visibility.Collapsed;
  RefreshMonitorStatus();
 }
 // The reader reports the first sample and connection failures on a worker thread.
 void MonitorStateChanged(){
  if(Dispatcher.HasShutdownStarted)return;
  Dispatcher.BeginInvoke(new Action(delegate{
   if(!boxStopped&&startupHint.IsVisible)RefreshMonitorStatus();
  }));
 }
 void RefreshMonitorStatus(){
  bool active=SensorLink.Active,automatic=monitorSwitch.IsChecked==true;
  string missing=active||automatic||sensorInstalled?null:SensorLink.Missing();
  bool available=!sensorSetupBusy&&!testMode&&!fanClient.Busy;
  monitorSwitch.IsEnabled=removeSensors.IsEnabled=available;
  bool retry=automatic&&SensorLink.LastError!=null;
  monitorOnce.Content=retry?"重试监控":"仅本次监控";
  bool showAction=!active&&!sensorSetupBusy&&(!automatic||retry);
  monitorOnce.Visibility=showAction?Visibility.Visible:Visibility.Collapsed;
  monitorOnce.IsEnabled=available&&showAction&&missing==null;
  if(sensorSetupBusy)startupHint.Text="正在等待 Windows 授权和服务配置…";
  else if(fanClient.Busy)startupHint.Text="风扇助手正在提供读数。释放控制后可开启主板监控。";
  else if(SensorLink.Connecting)startupHint.Text=SensorLink.UsingService?"正在连接只读服务…":"等待 Windows 授权和传感器响应…";
  else if(active)startupHint.Text=automatic?"关闭窗口后继续监控，从托盘退出 ABox 后停止。":
   "本次监控已开启。退出 ABox 后停止，下次启动时不会自动开启。";
  else startupHint.Text=SensorLink.LastError??missing??(automatic?"自动监控已开启。":
   sensorInstalled?"仅本次监控使用已安装的只读服务，不改变启动设置。":
   "仅本次监控需要临时授权。开启自动监控时，需授权安装只读服务。");
 }
 void StartMonitoring(bool manual){
  if(testMode||boxStopped||exiting||fanClient.Busy||SensorLink.Active||sensorSetupBusy)return;
  if(updateState=="updating"){SetStatus("请等待应用更新完成。");return;}
  try{
   sensorInstalled=SensorInstallation.Installed;
   if(sensorInstalled){
    if(manual||SensorInstallation.AutoConnect(true,LoadSetting(MonitorSetting)))SensorLink.StartService();
   }else if(manual)SensorLink.Start();
  }catch(Exception ex){SetStatus(ex.Message);}
  RefreshMonitorStatus();
 }
 void SetMonitorStartup(bool on){
  if(testMode||boxStopped||sensorSetupBusy)return;
  if(fanClient.Busy||updateState=="updating"){
   SetStatus("请先结束调速或等待更新完成。");RefreshStartupCard();return;
  }
  if(on&&!SensorInstallation.Installed){ConfigureSensors(true);return;}
  try{
   AppSettings.Set(MonitorSetting,on?"on":"off");
   SetStatus(on?"已开启随 ABox 启动的只读监控。":"已停止主板监控，保留只读服务。");
   if(on){
    if(SensorLink.Active&&!SensorLink.UsingService)SensorLink.Stop();
    StartMonitoring(false);
   }else SensorLink.Stop();
  }catch(Exception e){SetStatus("无法保存监控设置。"+e.Message);}
  RefreshStartupCard();
 }
 void ConfirmRemoveSensors(){
  if(testMode||boxStopped||sensorSetupBusy||!SensorInstallation.Installed)return;
  if(MessageBox.Show(this,"停止主板监控并卸载只读服务？之后仍可手动授权临时读取。","卸载只读服务",
    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)ConfigureSensors(false);
 }
 static void RunSensorSetup(bool install){
  string setup=AppPaths.InBase(SensorInstallation.Setup);
  if(!File.Exists(setup))throw new FileNotFoundException("缺少只读服务安装程序，请更新 ABox。");
  var start=new ProcessStartInfo(setup,(install?"--install ":"--remove ")+SensorInstallation.Owner){
   UseShellExecute=true,Verb="runas",WorkingDirectory=AppPaths.BaseDir,WindowStyle=ProcessWindowStyle.Hidden};
  using(var child=Process.Start(start)){
   child.WaitForExit();
   if(child.ExitCode==5)throw new InvalidOperationException("请使用当前本机管理员账户进行授权。");
   if(child.ExitCode==13)throw new InvalidDataException("传感器依赖校验失败，请重新打包。");
   if(child.ExitCode!=0||SensorInstallation.Installed!=install)
    throw new InvalidOperationException("服务配置失败，错误码 "+child.ExitCode+"。请检查现有服务和安装目录。");
  }
 }
 async void ConfigureSensors(bool install){
  if(testMode||boxStopped||sensorSetupBusy)return;
  if(fanClient.Busy||updateState=="updating"){
   SetStatus("请先结束调速或等待更新完成。");RefreshStartupCard();return;
  }
  sensorSetupBusy=true;RefreshStartupCard();
  bool reconnect=SensorLink.UsingService;
  if(!install&&reconnect)SensorLink.Stop();
  try{
   await Task.Run(()=>RunSensorSetup(install));
   if(boxStopped)return;
   SensorLink.Stop();
   AppSettings.Set(MonitorSetting,install?"on":"off");
   reconnect=install;
   SetStatus(install?"只读服务已安装，正在连接主板传感器。":"只读服务已卸载。");
  }catch(Win32Exception ex){SetStatus(ex.NativeErrorCode==1223?"已取消管理员授权。":ex.Message);}
  catch(Exception ex){SetStatus(ex.GetBaseException().Message);}
  finally{
   sensorSetupBusy=false;
   if(!boxStopped){
    RefreshStartupCard();
    if(reconnect&&sensorInstalled)StartMonitoring(true);
   }
  }
 }
}
}
