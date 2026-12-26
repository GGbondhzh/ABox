using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
 LightingSession lights;
 TextBlock lightInfo,lightMessage;
 Button lightEnable,lightRelease,lightDetect,lightApply,lightOff,lightMode,lightZone,lightBrightness;
 CheckBox lightFollow,lightLock;
 TextBox lightHex;
 Border lightPreview;
 int lightZoneIndex,lightModeId=2,lightLevel=5,lightRevision;
 string lightLastFile,lightDevice="尚未检测";
 bool lightScanning,lightStopping;
 bool LightsEnabled {get{return lights!=null && lights.Enabled;}}

 FrameworkElement BuildLightingPage() {
  var page=BoxPage("灯光","按主板接口控制机箱风扇、灯带和水冷灯效。");
  var device=new StackPanel();
  var head=new DockPanel();
  var actions=new StackPanel{Orientation=Orientation.Horizontal};
  DockPanel.SetDock(actions,Dock.Right);
  head.Children.Add(actions);
  lightDetect=BoxButton("重新检测",ScanLights);
  lightEnable=BoxButton("启用本次控制",ToggleLights,true);
  lightRelease=BoxButton("仅释放",delegate{ReleaseLights(false);});
  lightRelease.ToolTip="不发送任何指令，保留当前灯效并停止控制。";
  actions.Children.Add(lightDetect);actions.Children.Add(lightRelease);actions.Children.Add(lightEnable);
  var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  label.Children.Add(BoxText("主板灯控  ·  实验性功能",15,"Text",true));
  lightInfo=BoxText("",12,"Muted");lightInfo.TextWrapping=TextWrapping.Wrap;label.Children.Add(lightInfo);
  head.Children.Add(label);
  device.Children.Add(head);
  lightMessage=BoxText("默认只读。启用前请退出其他灯控软件，正常退出时会尝试恢复原灯效。",12,"Muted");
  lightMessage.TextWrapping=TextWrapping.Wrap;lightMessage.Margin=new Thickness(0,10,0,0);
  device.Children.Add(lightMessage);
  page.Children.Add(BoxCard(device));

  var editor=new StackPanel();
  var options=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
  lightZone=PopupButton(delegate{return MsiLightReport.Zones.Select((name,i)=>new MenuChoice(name,lightZoneIndex==i,delegate{lightZoneIndex=i;UpdateLights();})).ToList();});
  lightMode=PopupButton(delegate{return new List<MenuChoice>{
   new MenuChoice("常亮",lightModeId==2,delegate{lightModeId=2;UpdateLights();}),
   new MenuChoice("呼吸",lightModeId==4,delegate{lightModeId=4;UpdateLights();})};});
  lightBrightness=PopupButton(delegate{return Enumerable.Range(1,5).Select(i=>new MenuChoice(i*20+"%",i==lightLevel,delegate{lightLevel=i;UpdateLights();})).ToList();});
  LightingOption(options,"灯区",lightZone);
  LightingOption(options,"效果",lightMode);
  LightingOption(options,"亮度",lightBrightness);
  editor.Children.Add(options);

  var colors=new WrapPanel{Margin=new Thickness(0,16,0,14)};
  lightPreview=new Border{Width=52,Height=34,CornerRadius=new CornerRadius(8),Margin=new Thickness(0,0,9,0)};
  colors.Children.Add(lightPreview);
  lightHex=new TextBox{Width=92,MaxLength=7,Height=32,VerticalContentAlignment=VerticalAlignment.Center,
   Background=Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Center};
  lightHex.SetResourceReference(TextBox.ForegroundProperty,"Text");
  lightHex.SetResourceReference(TextBox.CaretBrushProperty,"Text");
  var hexFrame=new Border{Child=lightHex,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Margin=new Thickness(0,0,18,0)};
  hexFrame.SetResourceReference(Border.BorderBrushProperty,"Line");hexFrame.SetResourceReference(Border.BackgroundProperty,"InputBack");
  AutomationProperties.SetName(lightHex,"十六进制颜色");
  lightHex.TextChanged+=delegate{
   int rgb;
   lightPreview.Background=MsiLightReport.ParseColor(lightHex.Text,out rgb)?LightingBrush(rgb):Brushes.Transparent;
  };
  lightHex.Text="#FF8800";colors.Children.Add(hexFrame);
  foreach(int value in new[]{0xFF555A,0xFF8800,0xFFCC49,0x40C882,0x00BDD3,0x4585FF,0x9455FF,0xF257A4,0xFFF0D7,0xFFFFFF}) {
   string hex="#"+value.ToString("X6");
   var chip=new Border{Background=LightingBrush(value),Width=25,Height=25,CornerRadius=new CornerRadius(13),BorderThickness=new Thickness(1)};
   chip.SetResourceReference(Border.BorderBrushProperty,"Line");
   var swatch=new Button{Content=chip,ToolTip=hex,Style=TryFindResource("PlainButton") as Style,Padding=new Thickness(3),MinWidth=32,MinHeight=32,Margin=new Thickness(0,0,3,0)};
   AutomationProperties.SetName(swatch,"选择 "+hex);
   swatch.Click+=delegate{lightHex.Text=hex;};
   colors.Children.Add(swatch);
  }
  editor.Children.Add(colors);
  var buttons=new WrapPanel();
  lightApply=BoxButton("应用灯效",delegate{Run("lighting.color",new CommandArgs().Set("color",lightHex.Text)
   .Set("zone",lightZoneIndex.ToString()).Set("mode",lightModeId==4?"breath":"solid").Set("brightness",lightLevel.ToString()));},true);
  lightOff=BoxButton("关闭所选灯区",delegate{Run("lighting.off",new CommandArgs().Set("zone",lightZoneIndex.ToString()));});
  buttons.Children.Add(lightApply);buttons.Children.Add(lightOff);
  editor.Children.Add(buttons);
  page.Children.Add(BoxCard(editor));
  lightFollow=new CheckBox{Style=TryFindResource("Switch") as Style};
  lightLock=new CheckBox{Style=TryFindResource("Switch") as Style};
  lightFollow.Click+=delegate{lightRevision++;lightLastFile=null;LightingWallpaperChanged();};
  page.Children.Add(Group("本次联动",Footnote("主板接口需要连接支持同步的灯具。多个风扇共用一个分线器时，会一起变化。"),
   Row("跟随壁纸主色","主屏切换壁纸时为所选接口取色一次。手动改色或关灯后停止跟随。",lightFollow),
   Row("Windows 锁屏时关灯","暂停所有主板灯区，解锁后恢复锁屏前的灯效。",lightLock)));
  SystemEvents.SessionSwitch+=LightSessionSwitch;
  UpdateLights();
  return page;
 }
 static Brush LightingBrush(int value){return new SolidColorBrush(Color.FromRgb((byte)(value>>16),(byte)(value>>8),(byte)value));}
 void LightingOption(Panel parent,string text,Button button) {
  var pair=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,16,4)};
  var label=BoxText(text,13,"Muted");label.VerticalAlignment=VerticalAlignment.Center;label.Margin=new Thickness(0,0,8,0);
  AutomationProperties.SetName(button,text);
  pair.Children.Add(label);pair.Children.Add(button);parent.Children.Add(pair);
 }
 void UpdateLights() {
  if(lightInfo==null)return;
  bool enabled=LightsEnabled;
  lightInfo.Text=lightScanning?"正在只读检测…":lightDevice+(enabled?"  ·  已启用":"");
  lightDetect.Visibility=enabled?Visibility.Collapsed:Visibility.Visible;
  lightRelease.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
  lightDetect.IsEnabled=!lightScanning;
  lightEnable.IsEnabled=!testMode && lights!=null && !lightScanning;
  lightEnable.Content=enabled?"恢复并停用":"启用本次控制";
  bool ready=enabled && !lights.NeedsRecovery;
  lightApply.IsEnabled=lightOff.IsEnabled=lightLock.IsEnabled=lightFollow.IsEnabled=ready;
  lightLock.Opacity=lightFollow.Opacity=ready?1:0.45;
  SetPopupText(lightZone,MsiLightReport.Zones[lightZoneIndex]);
  SetPopupText(lightMode,lightModeId==4?"呼吸":"常亮");
  SetPopupText(lightBrightness,lightLevel*20+"%");
 }
 void LightingVisible(bool on){if(on && lights==null && lightInfo!=null)ScanLights();}
 async void ScanLights() {
  if(LightsEnabled || lightScanning || lightStopping)return;
  lightScanning=true;UpdateLights();
  try {
   var port=await Task.Run(()=>MsiLightPort.Detect());
   if(lightStopping)return;
   lights=new LightingSession(port);
   lightDevice="MSI  ·  MS-7E92  /  3 × ARGB  +  EZ Conn";
   lightMessage.Text="只读检测通过。启用前请退出其他灯控软件。临时设置不会保存到主板，正常退出时会尝试恢复。";
  } catch(Exception e){lights=null;lightDevice="无法使用直控";lightMessage.Text=e.Message;}
  finally {lightScanning=false;UpdateLights();}
 }
 void ToggleLights() {
  if(LightsEnabled){Run("lighting.restore");return;}
  if(testMode || lightStopping || lights==null || lightScanning)return;
  try {
   MsiLightPort.CheckConflicts();
   lights.Enable();
   lightMessage.Text="已记录原灯效。点击应用后才会更改灯光，本次授权同时适用于命令和自动化。";
  } catch(Exception e){lightMessage.Text=e.Message;}
  UpdateLights();
 }
 CommandResult ReleaseLights(bool restore) {
  if(!LightsEnabled)return CommandResult.Success("灯控未启用。");
  lightRevision++;lightLastFile=null;
  lightFollow.IsChecked=lightLock.IsChecked=false;
  try {
   if(restore)lights.Restore();else lights.Release();
   lightMessage.Text=restore?"主板回读与启用前一致，已停用控制。":"已停止控制，保留当前灯效。";
   return CommandResult.Success(lightMessage.Text);
  } catch(Exception e){lightMessage.Text="恢复失败。"+e.Message;return CommandResult.Fail(lightMessage.Text);}
  finally{UpdateLights();}
 }
 void StopLighting() {
  lightStopping=true;lightRevision++;
  if(lightInfo!=null)SystemEvents.SessionSwitch-=LightSessionSwitch;
  if(!LightsEnabled)return;
  var result=ReleaseLights(true);
  if(!result.Ok)AppLog.Write(Path.Combine(data,"commands.log"),DateTime.Now.ToString("s")+" lighting.restore "+result.Message);
 }
 void LightSessionSwitch(object sender,SessionSwitchEventArgs e) {
  if(Dispatcher.HasShutdownStarted)return;
  Dispatcher.BeginInvoke(new Action(delegate {
   if(!LightsEnabled || lightStopping)return;
   try {
    if(e.Reason==SessionSwitchReason.SessionLock && lightLock.IsChecked==true){
     lightRevision++;lights.Lock();
    } else if(e.Reason==SessionSwitchReason.SessionUnlock && lights.Suspended){
     lights.Unlock();LightingWallpaperChanged();
    }
   } catch(Exception err){lightMessage.Text=err.Message;UpdateLights();}
  }));
 }
 async void LightingWallpaperChanged() {
  if(!LightsEnabled || lightStopping || lights.Suspended || lightFollow.IsChecked!=true || wallpaper.Loading)return;
  var item=current;
  if(item==null){lightLastFile=null;lightRevision++;return;}
  if(lightLastFile==item.File)return;
  lightLastFile=item.File;
  int revision=++lightRevision;
  string temporary=null;
  try {
   string file=item.Type=="image"?item.File:item.Preview;
   if(!File.Exists(file)){
    temporary=Path.Combine(data,"lighting-"+Guid.NewGuid().ToString("N")+".png");
    file=await wallpaper.SnapshotToAsync(Forms.Screen.PrimaryScreen,temporary);
   }
   int rgb=await Task.Run(()=>WallpaperPalette.DominantColor(file));
   if(revision!=lightRevision || current!=item || !LightsEnabled || lightStopping || lights.Suspended || lightFollow.IsChecked!=true)return;
   lights.Apply(lightZoneIndex,lightModeId,rgb,lightLevel);
   lightHex.Text="#"+rgb.ToString("X6");
   lightMessage.Text="已跟随主屏壁纸  ·  "+lightHex.Text+"  ·  "+MsiLightReport.Zones[lightZoneIndex];
  } catch(Exception e){if(revision==lightRevision){lightMessage.Text=e.Message;UpdateLights();}}
  finally{if(temporary!=null)try{File.Delete(temporary);}catch{}}
 }
 void RegisterLightingCommands() {
  commands.Register("lighting.status","lighting.status","查看本次灯控授权和主板检测状态",delegate(CommandArgs args){
   return CommandResult.Success(LightsEnabled?"已启用灯控。":"灯控未启用。",new Dictionary<string,object>{
    {"enabled",LightsEnabled},{"device",lightScanning?"检测中":lightDevice},{"available",lights!=null},
    {"locked",LightsEnabled&&lights.Suspended},{"needsRecovery",LightsEnabled&&lights.NeedsRecovery},
    {"followWallpaper",LightsEnabled&&lightFollow.IsChecked==true},
    {"offOnLock",LightsEnabled&&lightLock.IsChecked==true}});
  });
  commands.Register("lighting.off","lighting.off [zone=0..4]","临时关闭灯区，0 为全部，4 为 EZ Conn",a=>ApplyLightingCommand(a,true));
  commands.Register("lighting.color","lighting.color color=FF8800 [zone=0..4] [mode=solid|breath] [brightness=1..5]","临时设置主板灯效，须先手动启用",a=>ApplyLightingCommand(a,false));
  commands.Register("lighting.restore","lighting.restore","恢复启用前的主板灯效并停用控制",a=>ReleaseLights(true));
 }
 CommandResult ApplyLightingCommand(CommandArgs args,bool off) {
  if(!LightsEnabled || testMode || lightStopping)return CommandResult.Fail("请先在灯光页启用本次控制。");
  int zone=0,level=5,rgb=0;
  string effect=args.Get("mode")??"solid";
  if(args.Has("zone") && (!int.TryParse(args.Get("zone"),out zone) || zone<0 || zone>4))
   return CommandResult.Fail("zone 应为 0–4，0 为全部接口。");
  if(!off && !MsiLightReport.ParseColor(args.Get("color"),out rgb))return CommandResult.Fail("请输入六位十六进制颜色，例如 FF8800。");
  if(effect!="solid" && effect!="breath")return CommandResult.Fail("mode 应为 solid 或 breath。");
  if(args.Has("brightness") && (!int.TryParse(args.Get("brightness"),out level) || level<1 || level>5))
   return CommandResult.Fail("brightness 应为 1–5。");
  int mode=effect=="breath"?4:2;
  try {
   lights.Apply(zone,off?0:mode,rgb,level);
   lightFollow.IsChecked=false;lightRevision++;lightLastFile=null;
   lightZoneIndex=zone;
   if(!off){lightHex.Text="#"+rgb.ToString("X6");lightModeId=mode;lightLevel=level;}
   lightMessage.Text="主板回读已确认  ·  "+MsiLightReport.Zones[zone]+"  ·  "+(off?"关闭":lightHex.Text+(mode==4?" 呼吸":" 常亮"));
   UpdateLights();
   return CommandResult.Success(lightMessage.Text);
  } catch(Exception e){lightMessage.Text=e.Message;UpdateLights();return CommandResult.Fail(e.Message);}
 }
}
}
