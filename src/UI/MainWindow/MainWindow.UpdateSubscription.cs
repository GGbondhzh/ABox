using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AWall {
internal sealed class UpdateNotice : Window {
 internal UpdateNotice(UpdateInfo info,Action install,Action skip){
  Width=Math.Min(398,SystemParameters.WorkArea.Width);
  MaxHeight=SystemParameters.WorkArea.Height;
  WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
  SizeToContent=SizeToContent.Height;ShowActivated=false;ShowInTaskbar=false;Topmost=true;
  Background=Brushes.White;Foreground=Brushes.Black;
  var body=new StackPanel{Margin=new Thickness(18,16,18,16)};
  body.Children.Add(new TextBlock{Text="ABox 有新版本",FontSize=18,FontWeight=FontWeights.SemiBold});
  body.Children.Add(new TextBlock{Text=info.count+" 项更新   ·   "+AppUpdate.Short(info.latest),
   Foreground=Brushes.DimGray,Margin=new Thickness(0,3,0,9)});
  foreach(string line in (info.summary??new string[0]).Take(3)){
   body.Children.Add(new TextBlock{Text="•  "+line,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=line,
    Margin=new Thickness(0,2,0,2),FontSize=13});
  }
  var actions=new WrapPanel{Margin=new Thickness(0,12,0,0)};
  actions.Children.Add(Choice("跳过此版",skip));
  actions.Children.Add(Choice("稍后提醒",delegate{}));
  var start=Choice("更新并重启",install);
  start.FontWeight=FontWeights.SemiBold;start.Background=Brushes.LightCyan;
  actions.Children.Add(start);body.Children.Add(actions);
  Content=new Border{BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1),Child=body};
  var area=SystemParameters.WorkArea;
  var frame=(Border)Content;frame.Measure(new Size(Width,area.Height));
  Left=Math.Max(area.Left,area.Right-Width-16);
  Top=Math.Max(area.Top,area.Bottom-frame.DesiredSize.Height-16);
 }
 Button Choice(string text,Action action){
  var button=new Button{Content=text,Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,6,0)};
  button.Click+=delegate{Close();action();};return button;
 }
}
public partial class MainWindow {
 readonly DispatcherTimer subscriptionTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
 static readonly TimeSpan SubscriptionPeriod=TimeSpan.FromMinutes(30);
 UpdateNotice notice;
 bool subscribed;
 DateTime nextNotice;
 string skippedVersion;
 void StartUpdateSubscription(){
  if(testMode||!AppUpdate.CanInstall)return;
  subscriptionTimer.Tick+=delegate{PollUpdates();};
  skippedVersion=LoadSetting("update.skipped");
  if(subscribed)subscriptionTimer.Start();
 }
 void StopUpdateSubscription(){
  subscriptionTimer.Stop();CloseNotice();
 }
 void CloseNotice(){if(notice!=null)notice.Close();}
 void PollUpdates(){
  if(!subscribed||boxStopped||exiting||UpdateBusy)return;
  if(notice!=null){
   if(Native.FullScreenAppRunning||RestartBlocker()!=null){
    CloseNotice();nextNotice=DateTime.MinValue;
   }else if(DateTime.UtcNow-updateLast>=SubscriptionPeriod){
    CloseNotice();nextNotice=DateTime.MinValue;
   }else return;
  }
  if(DateTime.UtcNow-updateLast>=SubscriptionPeriod)CheckBoxUpdate(true);
  else NotifyUpdate();
 }
 void NotifyUpdate(){
  if(!subscribed||boxStopped||notice!=null||updateState!="available"||updateInfo==null||
     !AppUpdate.CanInstall||updateInfo.latest==skippedVersion||DateTime.UtcNow<nextNotice||
     Native.FullScreenAppRunning||RestartBlocker()!=null)return;
  var expected=updateInfo.latest;
  notice=new UpdateNotice(updateInfo,delegate{
   if(boxStopped||exiting)return;
   updateLast=DateTime.UtcNow; // Opening Settings must not replace the version the user clicked.
   OpenBoxPage("settings");
   if(updateState=="available"&&updateInfo!=null&&updateInfo.latest==expected)InstallUpdate();
  },delegate{
   skippedVersion=expected;SaveSetting("update.skipped",expected);
  });
  notice.Closed+=delegate{notice=null;nextNotice=DateTime.UtcNow+SubscriptionPeriod;};
  notice.Show();
 }
 CheckBox subscriptionOption;
 void SetUpdateSubscription(bool enabled){
  subscribed=enabled;subscriptionOption.IsChecked=enabled;SaveSetting("update.subscribe",subscribed?"on":"off");
  if(subscribed){nextNotice=DateTime.MinValue;subscriptionTimer.Start();PollUpdates();}
  else StopUpdateSubscription();
 }
 CheckBox SubscriptionOption(){
  subscribed=AppUpdate.CanInstall&&!testMode&&LoadSetting("update.subscribe")=="on";
  var option=new CheckBox{Content="订阅更新通知（每 30 分钟检查，点击后才安装）",
   IsChecked=subscribed,IsEnabled=AppUpdate.CanInstall&&!testMode,Margin=new Thickness(0,10,0,0)};
  option.SetResourceReference(ForegroundProperty,"Text");
  subscriptionOption=option;
  option.Click+=delegate{SetUpdateSubscription(option.IsChecked==true);};
  return option;
 }
}
}
