using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 static readonly string LightKey=ControlBoard.Current.LightKey;
 string FanKey{get{return fanBoard?ControlBoard.Current.FanKey:null;}}
 // A confirmation belongs to this firmware-reported board, even if settings
 // and the same ABox revision are carried to a different PC.
 static readonly string ControlVersion=(String.IsNullOrEmpty(AppUpdate.Revision)?
  typeof(MainWindow).Module.ModuleVersionId.ToString("N"):AppUpdate.Revision)+"|"+ControlBoard.Current.Identity;
 FanSettings fanSettings;
 LightSettings lightSettings;

 void SaveControl(string key,ControlSettings settings){
  if(testMode||key==null)return;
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
                    CancellationTokenSource attempt,Func<Task> trial,Func<bool> stillValid,Func<string> feedback=null,
                    FrameworkElement guide=null,string action="开始测试"){
  var dialog=new Window{Title=guide==null?title:"ABox · "+title,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
   ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,
   Width=guide==null?452:480,FontFamily=FontFamily,UseLayoutRounding=true};
  dialog.Resources.MergedDictionaries.Add(Resources);
  dialog.SetResourceReference(BackgroundProperty,"Card");
  var content=new StackPanel{Margin=new Thickness(24,20,24,20)};
  var heading=guide==null?BoxHeading(title):BoxText(instructions,20,"Text",true);
  content.Children.Add(heading);
  if(guide!=null)content.Children.Add(guide);
  var text=BoxText(instructions,14);text.LineHeight=23;
  if(guide==null)text.MinHeight=92;
  else{text.Visibility=Visibility.Collapsed;text.Margin=new Thickness(0,10,0,0);}
  content.Children.Add(text);
  var live=BoxText("",16,"Accent",true);
  if(feedback!=null){
   live.Visibility=Visibility.Collapsed;live.Margin=new Thickness(0,16,0,0);
   content.Children.Add(live);
  }
  var timer=BoxText("",13,"Muted");timer.Margin=new Thickness(0,12,0,0);
  timer.Visibility=Visibility.Collapsed;content.Children.Add(timer);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
   Margin=new Thickness(0,22,0,0)};
  var cancel=BoxButton("取消",delegate{dialog.DialogResult=false;});
  cancel.IsCancel=true;cancel.MinWidth=80;cancel.MinHeight=36;cancel.Margin=new Thickness(0,0,10,0);
  var accept=new Button{Content=action,Margin=new Thickness(0),Style=TryFindResource("PrimaryButton") as Style};
  buttons.Children.Add(cancel);buttons.Children.Add(accept);content.Children.Add(buttons);dialog.Content=content;
  bool started=false,ready=false,confirmed=false;
  Exception error=null;
  var elapsed=new System.Diagnostics.Stopwatch();
  Func<bool> expired=()=>elapsed.Elapsed.TotalSeconds>=(ready?30:45);
  var check=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
  check.Tick+=delegate{
   if(started&&feedback!=null)live.Text=feedback();
   if(ready&&guide!=null)timer.Text=Math.Max(0,30-(int)elapsed.Elapsed.TotalSeconds)+" 秒后自动取消";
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
   if(guide!=null){
    guide.Visibility=Visibility.Collapsed;heading.Text="正在测试转速";
    text.Visibility=live.Visibility=Visibility.Visible;
   }
   elapsed.Start();
   try{
    await trial();
    if(!dialog.IsVisible||attempt.IsCancellationRequested)return;
    if(expired()||!stillValid()){dialog.DialogResult=false;return;}
    elapsed.Restart();
    if(guide!=null){
     if(feedback!=null)live.Text=feedback();
     heading.Text=question;text.Text="确认后，ABox 将在下次启动时自动恢复调速。";
     timer.Text="30 秒后自动取消";timer.Visibility=Visibility.Visible;
     cancel.Content="取消";accept.Content="确认并启用";
    }else{
     text.Text=question+"\n\n30 秒内未确认将自动取消。确认后，ABox 会在下次启动时恢复控制。点击「停用」可关闭自动恢复。";
     cancel.Content="没有变化，取消";accept.Content="已观察到变化，启用";
    }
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
