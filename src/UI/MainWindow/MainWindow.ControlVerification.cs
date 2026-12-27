using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 static readonly string FanKey=ControlBoard.Current.Asus?"control.fan.asus":
  ControlBoard.Current.Gigabyte?"control.fan.gigabyte":"control.fan";
 string LightKey{get{return UseAura?"control.light.asus":ControlBoard.Current.Asus?"control.light.asus.usb":
  ControlBoard.Current.Gigabyte?"control.light.gigabyte.usb":"control.light";}}
 // A confirmation belongs to this firmware-reported board, even if settings
 // and the same ABox revision are carried to a different PC.
 static readonly string ControlVersion=(String.IsNullOrEmpty(AppUpdate.Revision)?
  typeof(MainWindow).Module.ModuleVersionId.ToString("N"):AppUpdate.Revision)+"|"+ControlBoard.Current.Identity;
 FanSettings fanSettings;
 LightSettings lightSettings;

 void SaveControl(string key,ControlSettings settings){
  if(testMode)return;
  try{AppSettings.Set(key,settings.Encode());}
  catch(Exception e){SetStatus("无法保存控制设置，下次启动将沿用上次成功保存的设置。"+e.Message);}
 }
 void RestoreControls(bool manualMonitoring){
  if(testMode||boxStopped)return;
  if(fanSettings.Enabled){
   resumeMonitor=manualMonitoring&&SensorInstallation.Installed;
   EnableFan(true);
  }else StartMonitoring(manualMonitoring);
  if(lightSettings.Enabled){
   if(!views.ContainsKey("lighting"))views.Add("lighting",PageScroll(BuildLightingPage()));
   EnableLights(true);
  }
 }

 // The first action permits a bounded trial only. Neither the driver's feedback nor
 // closing the window counts as a human confirmation of a physical change.
 bool VerifyControl(string title,string instructions,string running,string question,
                    CancellationTokenSource attempt,Func<Task> trial,Func<bool> stillValid,bool resume=true,Func<string> feedback=null){
  var dialog=new Window{Title=title,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
   ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,
   Width=452,FontFamily=FontFamily,UseLayoutRounding=true};
  dialog.Resources.MergedDictionaries.Add(Resources);
  dialog.SetResourceReference(BackgroundProperty,"Card");
  var content=new StackPanel{Margin=new Thickness(24,20,24,20)};
  content.Children.Add(BoxHeading(title));
  var text=BoxText(instructions,14);text.LineHeight=23;text.MinHeight=92;content.Children.Add(text);
  var live=BoxText("",13,"Accent",true);
  if(feedback!=null)content.Children.Add(live);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
   Margin=new Thickness(0,22,0,0)};
  var cancel=BoxButton("取消",delegate{dialog.DialogResult=false;});
  cancel.IsCancel=true;cancel.Margin=new Thickness(0,0,10,0);
  var accept=new Button{Content="开始测试",Style=TryFindResource("PrimaryButton") as Style};
  buttons.Children.Add(cancel);buttons.Children.Add(accept);content.Children.Add(buttons);dialog.Content=content;
  bool started=false,ready=false,confirmed=false;
  Exception error=null;
  var elapsed=new System.Diagnostics.Stopwatch();
  Func<bool> expired=()=>elapsed.Elapsed.TotalSeconds>=(ready?30:45);
  var check=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
  check.Tick+=delegate{
   if(started&&feedback!=null)live.Text=feedback();
   if(dialog.IsVisible&&(attempt.IsCancellationRequested||boxStopped||exiting||expired()||
      (ready&&!stillValid()))){
    attempt.Cancel();
    if(dialog.IsVisible)dialog.DialogResult=false;
   }
  };
  accept.Click+=async delegate{
   if(started){
    confirmed=ready&&stillValid()&&!attempt.IsCancellationRequested&&!expired();
    dialog.DialogResult=confirmed;
    return;
   }
   started=true;accept.IsEnabled=false;accept.Content="测试中…";text.Text=running;
   elapsed.Start();
   try{
    await trial();
    if(!dialog.IsVisible||attempt.IsCancellationRequested)return;
    if(expired()||!stillValid()){dialog.DialogResult=false;return;}
    elapsed.Restart();
    text.Text=question+"\n\n30 秒内未确认将自动取消。"+(resume?"确认后，ABox 会在下次启动时恢复控制。点击「停用」可关闭自动恢复。":"本次退出后交还控制，下次启动需手动启用。");
    cancel.Content="没有变化，取消";accept.Content="已观察到变化，启用";
    ready=true;accept.IsEnabled=true;cancel.Focus();
   }catch(Exception ex){
    if(dialog.IsVisible){error=ex;dialog.DialogResult=false;}
   }
  };
  check.Start();
  try{
   bool accepted=dialog.ShowDialog()==true;
   if(error!=null)throw error;
   return accepted&&confirmed&&!attempt.IsCancellationRequested&&!expired()&&stillValid();
  }finally{check.Stop();}
 }
}
}
