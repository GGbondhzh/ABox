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
 Button removeSensors;
 TextBlock startupHint;

 FrameworkElement BuildStartupCard(){
  monitorSwitch=new CheckBox{Style=TryFindResource("Switch") as Style};
  monitorSwitch.Click+=delegate{SetMonitorStartup(monitorSwitch.IsChecked==true);};
  removeSensors=BoxButton("卸载服务",ConfirmRemoveSensors);
  var actions=new StackPanel{Orientation=Orientation.Horizontal};
  removeSensors.Margin=new Thickness(0,0,14,0);
  actions.Children.Add(removeSensors);actions.Children.Add(monitorSwitch);
  System.Windows.Automation.AutomationProperties.SetName(monitorSwitch,"启动 ABox 时监控主板");
  startupHint=Footnote("");
  RefreshStartupCard();
  return Group("启动与监控",startupHint,
   Row("开机自动启动","登录 Windows 后在托盘启动 ABox，并恢复上次的壁纸。",autostartSwitch),
   Row("启动 ABox 时监控主板","读取 CPU、主板温度和风扇转速。退出 ABox 后停止。",actions));
 }
 void RefreshStartupCard(){
  sensorInstalled=SensorInstallation.Installed;
  autostartSwitch.IsChecked=Autostart.Enabled;
  monitorSwitch.IsEnabled=removeSensors.IsEnabled=!sensorSetupBusy&&!testMode;
  monitorSwitch.IsChecked=SensorInstallation.AutoConnect(sensorInstalled,LoadSetting(MonitorSetting));
  removeSensors.Visibility=sensorInstalled?Visibility.Visible:Visibility.Collapsed;
  startupHint.Text=sensorSetupBusy?"正在等待 Windows 授权和服务配置…":
   !sensorInstalled?"首次开启监控需授权安装只读服务。以后随 ABox 启动，不接管风扇。":
   monitorSwitch.IsChecked==true?"只读服务已安装。关闭窗口后仍在托盘监控，从托盘退出可停止监控。":
   "自动监控已关闭。需要时可在“本机”的硬件监控中手动连接。";
 }
 void StartMonitoring(bool manual){
  if(testMode||boxStopped||exiting||fanClient.Busy||SensorLink.Active||sensorSetupBusy)return;
  try{
   sensorInstalled=SensorInstallation.Installed;
   if(sensorInstalled){
    if(manual||SensorInstallation.AutoConnect(true,LoadSetting(MonitorSetting)))SensorLink.StartService();
   }else if(manual)SensorLink.Start();
  }catch(Exception ex){SetStatus(ex.Message);}
  RefreshSensorConnection();
 }
 void SetMonitorStartup(bool on){
  if(testMode||boxStopped||sensorSetupBusy)return;
  if(fanClient.Busy||updateState=="updating"){
   SetStatus("请先结束调速或等待更新完成。");RefreshStartupCard();return;
  }
  if(on&&!SensorInstallation.Installed){ConfigureSensors(true);return;}
  try{
   AppSettings.Set(MonitorSetting,on?"on":"off");
   if(on){
    if(SensorLink.Active&&!SensorLink.UsingService)SensorLink.Stop();
    StartMonitoring(false);
   }else SensorLink.Stop();
   SetStatus(on?"已开启随 ABox 启动的只读监控。":"已停止主板监控，保留只读服务。");
  }catch(Exception e){SetStatus("无法保存监控设置。"+e.Message);}
  RefreshStartupCard();RefreshSensorConnection();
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
  RefreshSensorConnection();
  try{
   await Task.Run(()=>RunSensorSetup(install));
   if(boxStopped)return;
   if(install&&SensorLink.Active)SensorLink.Stop();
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
    RefreshSensorConnection();
   }
  }
 }
}
}
