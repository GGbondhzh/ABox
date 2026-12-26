using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
 LightingSession lights;
 TextBlock lightInfo,lightMessage,lightPercent,lightCaption;
 Button lightEnable,lightRelease,lightDetect,lightApply,lightOff,lightZone;
 ListBox lightMode;
 Slider lightBrightness;
 CheckBox lightFollow,lightLock;
 TextBox lightHex;
 Border lightPreview;
 readonly Dictionary<int,Border> lightSwatches=new Dictionary<int,Border>();
 int lightZoneIndex,lightModeId=2,lightLevel=5,lightRevision;
 string lightLastFile,lightDevice="尚未检测";
 bool lightScanning,lightStopping;
 bool LightsEnabled {get{return lights!=null && lights.Enabled;}}
 bool LightsReady {get{return LightsEnabled && !lights.NeedsRecovery && !lights.Suspended;}}

 FrameworkElement BuildLightingPage() {
  var page=new StackPanel();
  var device=new StackPanel();
  var head=new DockPanel();
  var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
  DockPanel.SetDock(actions,Dock.Right);
  head.Children.Add(actions);
  lightDetect=BoxButton("重新检测",ScanLights);
  lightEnable=BoxButton("启用本次控制",ToggleLights);
  lightRelease=BoxButton("仅释放",delegate{ReleaseLights(false);});
  lightRelease.ToolTip="不发送任何指令，保留当前灯效并停止控制。";
  lightDetect.Margin=lightRelease.Margin=new Thickness(8,0,10,0);
  lightEnable.Margin=new Thickness(0);
  actions.Children.Add(lightDetect);actions.Children.Add(lightRelease);actions.Children.Add(lightEnable);
  var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  var title=new StackPanel{Orientation=Orientation.Horizontal};
  title.Children.Add(BoxText("主板灯控",16,"Text",true));
  var note=BoxText("实验性功能",12,"Muted");note.Margin=new Thickness(10,1,0,0);
  title.Children.Add(note);label.Children.Add(title);
  lightInfo=BoxText("",13,"Muted");lightInfo.Margin=new Thickness(0,3,0,0);label.Children.Add(lightInfo);
  head.Children.Add(label);
  device.Children.Add(head);
  lightMessage=BoxText("检测只读取主板信息。启用前请退出其他灯控软件，正常退出时会尝试恢复原灯效。",12,"Muted");
  lightMessage.Margin=new Thickness(0,10,0,0);
  device.Children.Add(lightMessage);
  page.Children.Add(BoxCard(device));
  page.Children.Add(BoxCard(BuildLightEditor()));

  lightFollow=new CheckBox{Style=TryFindResource("Switch") as Style};
  lightLock=new CheckBox{Style=TryFindResource("Switch") as Style};
  lightFollow.Click+=delegate{lightRevision++;lightLastFile=null;LightingWallpaperChanged();};
  var links=new StackPanel();
  links.Children.Add(BoxHeading("本次联动"));
  var follow=Row("跟随壁纸主色","主屏切换壁纸时更新所选接口。手动改色或关灯会停止跟随。",lightFollow);
  var onLock=Row("锁屏时关灯","锁定 Windows 时关闭全部接口的灯光，解锁后恢复。",lightLock);
  follow.Margin=onLock.Margin=new Thickness(0);
  links.Children.Add(follow);links.Children.Add(BoxDivider());links.Children.Add(onLock);
  page.Children.Add(BoxCard(links));
  SystemEvents.SessionSwitch+=LightSessionSwitch;
  UpdateLights();
  return page;
 }

 FrameworkElement BuildLightEditor() {
  var editor=new DockPanel();
  var preview=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,32,0)};
  var ring=new Grid{Width=144,Height=144};
  ring.Children.Add(new Border{CornerRadius=new CornerRadius(72),Background=Theme.Hex("#19191D")});
  lightPreview=new Border{CornerRadius=new CornerRadius(72)};
  ring.Children.Add(lightPreview);
  lightCaption=new TextBlock{Foreground=Brushes.White,FontSize=14,FontWeight=FontWeights.SemiBold,
   HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
  ring.Children.Add(lightCaption);
  preview.Children.Add(ring);
  lightHex=new TextBox{MaxLength=7,Height=32,Width=112,TextAlignment=TextAlignment.Center,
   Style=TryFindResource("Field") as Style,Margin=new Thickness(0,12,0,0)};
  AutomationProperties.SetName(lightHex,"十六进制颜色");
  lightHex.Text="#FF8800";
  preview.Children.Add(lightHex);
  editor.Children.Add(preview);

  var controls=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  editor.Children.Add(controls);
  var options=new UniformGrid{Columns=2};
  lightZone=PopupButton(delegate{return MsiLightReport.Zones.Select((name,i)=>new MenuChoice(name,lightZoneIndex==i,delegate{lightZoneIndex=i;UpdateLights();})).ToList();});
  lightZone.Margin=new Thickness(0,0,24,0);
  lightZone.MinHeight=32;
  lightZone.ToolTip="需连接支持同步的灯具。共用分线器的灯具会一起变化。";
  lightMode=BoxSegments(new[]{"常亮","呼吸"},0,i=>{lightModeId=i==1?4:2;UpdateLightPreview();});
  options.Children.Add(LightingOption("接口",lightZone));
  options.Children.Add(LightingOption("效果",lightMode));
  controls.Children.Add(options);

  var colors=new UniformGrid{Rows=1,Margin=new Thickness(0,12,0,12)};
  var palette=new[]{0xFF555A,0xFF8800,0xFFCC49,0x40C882,0x00BDD3,0x4585FF,0x9455FF,0xF257A4,0xFFF0D7,0xFFFFFF};
  var names=new[]{"珊瑚红","橙色","金黄","薄荷绿","湖蓝","蓝色","紫色","粉色","暖白","白色"};
  for(int i=0;i<palette.Length;i++) {
   int value=palette[i];
   string hex="#"+value.ToString("X6"),name=names[i]+" "+hex;
   var chip=new Border{Background=new SolidColorBrush(LightingColor(value)),CornerRadius=new CornerRadius(13),BorderThickness=new Thickness(1)};
   chip.SetResourceReference(Border.BorderBrushProperty,"Line");
   var outline=new Border{Child=chip,Width=34,Height=34,CornerRadius=new CornerRadius(17),Padding=new Thickness(2),BorderThickness=new Thickness(2)};
   lightSwatches.Add(value,outline);
   var swatch=new Button{Content=outline,ToolTip=name,Style=TryFindResource("PlainButton") as Style,Padding=new Thickness(2)};
   AutomationProperties.SetName(swatch,"选择"+name);
   swatch.Click+=delegate{lightHex.Text=hex;};
   colors.Children.Add(swatch);
  }
  controls.Children.Add(LightingOption("颜色",colors));
  var level=new DockPanel();
  lightPercent=BoxText("",13,"Text",true);
  lightPercent.Width=52;lightPercent.TextAlignment=TextAlignment.Right;
  DockPanel.SetDock(lightPercent,Dock.Right);level.Children.Add(lightPercent);
  lightBrightness=new Slider{Minimum=1,Maximum=5,Value=lightLevel,TickFrequency=1,SmallChange=1,LargeChange=1,
   IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center,Style=TryFindResource("ValueSlider") as Style};
  AutomationProperties.SetName(lightBrightness,"亮度档位");
  level.Children.Add(lightBrightness);
  controls.Children.Add(LightingOption("亮度",level));
  controls.Children.Add(BoxDivider());
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
  lightApply=BoxButton("应用灯效",delegate{Run("lighting.color",new CommandArgs().Set("color",lightHex.Text)
   .Set("zone",lightZoneIndex.ToString()).Set("mode",lightModeId==4?"breath":"solid").Set("brightness",lightLevel.ToString()));});
  lightOff=BoxButton("关闭所选灯光",delegate{Run("lighting.off",new CommandArgs().Set("zone",lightZoneIndex.ToString()));});
  lightOff.Margin=new Thickness(0,0,10,0);lightApply.Margin=new Thickness(0);
  buttons.Children.Add(lightOff);buttons.Children.Add(lightApply);
  controls.Children.Add(buttons);
  lightBrightness.ValueChanged+=delegate{lightLevel=(int)Math.Round(lightBrightness.Value);UpdateLightPreview();};
  lightHex.TextChanged+=delegate{UpdateLightPreview();};
  lightPreview.IsVisibleChanged+=delegate{UpdateLightPreview();};
  return editor;
 }
 DockPanel LightingOption(string text,FrameworkElement control) {
  var row=new DockPanel();
  var label=BoxText(text);label.Width=48;
  row.Children.Add(label);row.Children.Add(control);
  AutomationProperties.SetName(control,text);
  return row;
 }
 static Color LightingColor(int value){return Color.FromRgb((byte)(value>>16),(byte)(value>>8),(byte)value);}
 // The ring only previews the draft. A change to the editor never sends a report.
 void UpdateLightPreview() {
  if(lightApply==null)return;
  int rgb;
  bool valid=MsiLightReport.ParseColor(lightHex.Text,out rgb);
  lightApply.IsEnabled=valid && LightsReady;
  lightHex.SetResourceReference(TextBox.ForegroundProperty,valid?"Text":"DangerFore");
  lightCaption.Text=valid?(lightModeId==4?"呼吸预览":"常亮预览"):"输入六位色值";
  lightPercent.Text=lightLevel*20+"%";
  AutomationProperties.SetItemStatus(lightBrightness,lightPercent.Text);
  foreach(var swatch in lightSwatches){
   if(valid && swatch.Key==rgb)swatch.Value.SetResourceReference(Border.BorderBrushProperty,"Text");
   else swatch.Value.BorderBrush=Brushes.Transparent;
  }
  Color color=LightingColor(rgb),clear=Color.FromArgb(0,color.R,color.G,color.B);
  var glow=new RadialGradientBrush();
  Color halo=Color.FromArgb(90,color.R,color.G,color.B);
  glow.GradientStops.Add(new GradientStop(clear,0.55));
  glow.GradientStops.Add(new GradientStop(halo,0.71));
  glow.GradientStops.Add(new GradientStop(color,0.75));
  glow.GradientStops.Add(new GradientStop(color,0.85));
  glow.GradientStops.Add(new GradientStop(halo,0.89));
  glow.GradientStops.Add(new GradientStop(clear,1));
  lightPreview.Background=glow;
  double power=valid?lightLevel/5.0:0;
  lightPreview.Opacity=power;
  var pulse=valid && lightModeId==4 && lightPreview.IsVisible && SystemParameters.ClientAreaAnimation
   ?new DoubleAnimation(power,power*0.2,TimeSpan.FromSeconds(1.6)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever}
   :null;
  lightPreview.BeginAnimation(OpacityProperty,pulse);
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
  bool ready=LightsReady;
  lightEnable.Style=TryFindResource(ready?"SoftButton":"PrimaryButton") as Style;
  lightApply.Style=TryFindResource(ready?"PrimaryButton":"SoftButton") as Style;
  lightOff.IsEnabled=lightLock.IsEnabled=lightFollow.IsEnabled=ready;
  SetPopupText(lightZone,MsiLightReport.Zones[lightZoneIndex]);
  AutomationProperties.SetName(lightZone,"灯光接口 "+MsiLightReport.Zones[lightZoneIndex]);
  lightMode.SelectedIndex=lightModeId==4?1:0;
  lightBrightness.Value=lightLevel;
  UpdateLightPreview();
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
   } catch(Exception err){lightMessage.Text=err.Message;}
   finally{UpdateLights();}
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
  if(!LightsEnabled || testMode || lightStopping)return CommandResult.Fail("请先在“本机”的“灯光”中启用本次控制。");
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
