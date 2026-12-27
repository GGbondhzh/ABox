using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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
 ILightControl lights;
 bool UseAura;
 bool UseUsb {get{return !testMode&&!UseAura&&(ControlBoard.Current.Asus||ControlBoard.Current.Gigabyte);}}
 string LightBackend {get{return UseAura?"Aura SDK":UseUsb?(ControlBoard.Current.Asus?"ASUS Aura USB":"GIGABYTE RGB Fusion USB"):
  ControlBoard.Current.Msi?"MSI HID 0x50":null;}}
 static readonly string[] NoLightZones={"主板暂未适配"};
 string[] LightZones {get{return UseAura?AsusAuraSession.Zones:UseUsb?
  (ControlBoard.Current.Asus?UsbLightSession.AuraZones:UsbLightSession.FusionZones):
  testMode||ControlBoard.Current.Msi?MsiLightReport.Zones:NoLightZones;}}
 TextBlock lightPercent,lightCaption;
 Button lightEnable,lightApply,lightOff,lightZone;
 CancellationTokenSource lightAttempt;
 bool lightReleaseOnly;
 ListBox lightMode;
 Slider lightBrightness;
 CheckBox lightFollow,lightLock,lightSdk;
 TextBlock lightUsbNote;
 TextBox lightHex;
 Border lightPreview;
 readonly Dictionary<int,Border> lightSwatches=new Dictionary<int,Border>();
 int lightZoneIndex,lightModeId=2,lightLevel=5,lightRevision;
 string lightLastFile,lightDevice="尚未检测";
 bool lightScanning,lightStopping;
 bool LightsEnabled {get{return lights!=null && lights.Enabled;}}
 int UsbMask{get{return lights is UsbLightSession?((UsbLightSession)lights).AvailableMask:0;}}
 int LightMask{get{return UseUsb?UsbMask:UseAura?3:15;}}
 bool LightsReady {get{return LightsEnabled&&lightAttempt==null&&!lightReleaseOnly&&!lights.NeedsRecovery&&!lights.Suspended;}}

 FrameworkElement BuildLightingPage() {
  var page=new StackPanel();
  page.Children.Add(BoxCard(BuildLightEditor()));
  lightFollow=new CheckBox{Style=TryFindResource("Switch") as Style};
  lightLock=new CheckBox{Style=TryFindResource("Switch") as Style};
  lightFollow.IsChecked=lightSettings.Follow;lightLock.IsChecked=lightSettings.OnLock;
  lightLock.Click+=delegate{lightSettings.OnLock=lightLock.IsChecked==true;SaveControl(LightKey,lightSettings);};
  lightFollow.Click+=delegate{
   lightSettings.Follow=lightFollow.IsChecked==true;StoreLightDraft();
   lightRevision++;lightLastFile=null;LightingWallpaperChanged();
  };
  var links=new StackPanel();
  if(!testMode&&ControlBoard.Current.Asus){
   lightSdk=new CheckBox{Style=TryFindResource("Switch") as Style,IsChecked=UseAura};
   lightSdk.Click+=delegate{
    if(LightsEnabled||lightScanning||lightAttempt!=null||lightStopping){lightSdk.IsChecked=UseAura;return;}
    UseAura=lightSdk.IsChecked==true;
    SaveSetting("lighting.asus.backend",UseAura?"sdk":"usb");
    lights=null;lightLastFile=null;lightDevice="尚未检测";lightRevision++;
    LoadLightSettings();
    lightSettings.Enabled=false;
    lightFollow.IsChecked=lightSettings.Follow;lightLock.IsChecked=lightSettings.OnLock;
    lightHex.Text="#"+lightSettings.Preview.Color.ToString("X6");
    UpdateLights();ScanLights();
   };
   links.Children.Add(Row("使用 Aura SDK","默认使用 USB 直控。开启此项需要华硕 Lighting Service 和主板 HAL。",lightSdk));
   links.Children.Add(BoxDivider());
  }
  if(!testMode&&(ControlBoard.Current.Asus||ControlBoard.Current.Gigabyte)){
   lightUsbNote=BoxText("",13,"Muted");
   lightUsbNote.Margin=new Thickness(0,0,0,12);
   links.Children.Add(lightUsbNote);
  }
  links.Children.Add(BoxHeading("灯光联动"));
  var follow=Row("跟随壁纸主色","主屏切换壁纸时更新所选接口。手动改色或关灯会停止跟随。",lightFollow);
  var onLock=Row("锁屏时关灯","锁定 Windows 时关闭受控接口的灯光，解锁后恢复。",lightLock);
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
  lightHex.Text="#"+lightSettings.Preview.Color.ToString("X6");
  preview.Children.Add(lightHex);
  editor.Children.Add(preview);

  var controls=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  editor.Children.Add(controls);
  var options=new UniformGrid{Columns=2};
  lightZone=PopupButton(delegate{return Enumerable.Range(0,LightZones.Length)
   .Where(i=>i==0||UsbMask==0||(UsbMask&(1<<(i-1)))!=0)
   .Select(i=>new MenuChoice(LightZones[i],lightZoneIndex==i,delegate{
   lightZoneIndex=i;StoreLightDraft();UpdateLights();
  })).ToList();});
  lightZone.Margin=new Thickness(0,0,24,0);
  lightZone.MinHeight=32;
  lightZone.ToolTip="需连接支持同步的灯具。共用分线器的灯具会一起变化。";
  lightMode=BoxSegments(new[]{"常亮","呼吸"},lightModeId==4?1:0,i=>{
   lightModeId=i==1?4:2;StoreLightDraft();UpdateLightPreview();
  });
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
   swatch.Click+=delegate{lightHex.Text=hex;StoreLightDraft();};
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
  lightEnable=BoxButton("启用",ToggleLights,true);lightEnable.MinWidth=84;
  lightOff.Margin=lightApply.Margin=new Thickness(0,0,10,0);
  buttons.Children.Add(lightOff);buttons.Children.Add(lightApply);buttons.Children.Add(lightEnable);
  controls.Children.Add(buttons);
  lightBrightness.ValueChanged+=delegate{lightLevel=(int)Math.Round(lightBrightness.Value);StoreLightDraft();UpdateLightPreview();};
  lightHex.LostFocus+=delegate{StoreLightDraft();};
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
 LightEffect LightDraft(){
  int rgb;
  return MsiLightReport.ParseColor(lightHex.Text,out rgb)?new LightEffect{Color=rgb,Mode=lightModeId,Level=lightLevel}:null;
 }
 void StoreLightDraft(){
  if(lightHex==null||lightStopping||lightAttempt!=null)return;
  var draft=LightDraft();
  if(draft==null)return;
  lightSettings.Preview=draft;lightSettings.Zone=lightZoneIndex;
  SaveControl(LightKey,lightSettings);
 }
 void UpdateLights() {
  if(lightEnable==null)return;
  bool enabled=LightsEnabled;
  bool ready=LightsReady;
  if(lightSdk!=null)lightSdk.IsEnabled=!enabled&&!lightScanning&&lightAttempt==null;
  if(lightUsbNote!=null){
   lightUsbNote.Visibility=UseUsb?Visibility.Visible:Visibility.Collapsed;
   lightUsbNote.Text=(lightScanning?"正在检测 "+LightBackend+"…":lightDevice)+
    (lights!=null&&lights.NeedsRecovery?"\n通信中断，请停用后重试。":"\n停用后释放设备，灯光可能保留最后一次设置。");
  }
  lightEnable.IsEnabled=!testMode&&!lightScanning&&LightZones!=NoLightZones;
  lightEnable.Content=lightScanning?"检测中…":lightAttempt!=null?"取消":lightReleaseOnly?"仅释放":enabled?"停用":"启用";
  lightEnable.Style=TryFindResource(enabled?"SoftButton":"PrimaryButton") as Style;
  lightApply.Style=TryFindResource(ready?"PrimaryButton":"SoftButton") as Style;
  lightOff.Visibility=lightApply.Visibility=enabled&&lightAttempt==null?Visibility.Visible:Visibility.Collapsed;
  lightOff.IsEnabled=lightLock.IsEnabled=lightFollow.IsEnabled=ready;
  SetPopupText(lightZone,LightZones[lightZoneIndex]);
  AutomationProperties.SetName(lightZone,"灯光接口 "+LightZones[lightZoneIndex]);
  lightEnable.ToolTip=lightDevice;
  lightMode.SelectedIndex=lightModeId==4?1:0;
  lightBrightness.Value=lightLevel;
  UpdateLightPreview();
 }
 void LightingVisible(bool on){if(on&&!testMode&&lights==null&&lightEnable!=null)ScanLights();}
 async void ScanLights(){
  if(lightScanning||lightStopping||lightAttempt!=null||LightsEnabled)return;
  try{await DetectLights();}
  catch(Exception e){lightDevice=e.GetBaseException().Message;UpdateLights();}
 }
 async Task DetectLights(){
  lightScanning=true;UpdateLights();
  try{
   if(UseUsb){
    var usb=await Task.Run(()=>UsbLightPort.Detect());
    if(lightStopping)throw new OperationCanceledException();
    lights=new UsbLightSession(usb);
    lightDevice=usb.Name;
   }else if(UseAura){
    await Task.Run(()=>AsusAuraSession.Detect());
    if(lightStopping)throw new OperationCanceledException();
    lights=new AsusAuraSession(message=>{SetStatus(message);UpdateLights();});
    lightDevice="ASUS Aura · "+ControlBoard.Current.Product;
   }else{
    var port=await Task.Run(()=>MsiLightPort.Detect());
    if(lightStopping)throw new OperationCanceledException();
    lights=new LightingSession(port);
    lightDevice="MSI · MS-"+ControlBoard.Current.MsiCode+" · HID 0x50";
   }
  }finally{lightScanning=false;UpdateLights();}
 }
 void ToggleLights(){
  if(lightAttempt!=null){lightAttempt.Cancel();return;}
  if(LightsEnabled){Run("lighting.restore");return;}
  EnableLights(false);
 }
 async void EnableLights(bool automatic){
  if(testMode||lightStopping||boxStopped||exiting||lightAttempt!=null||LightsEnabled||lightScanning)return;
  if(automatic&&(!lightSettings.Enabled||!lightSettings.Confirmed))return;
  int zone=lightZoneIndex;
  var draft=LightDraft();
  if(draft==null){SetStatus("请输入六位十六进制颜色。");return;}
  bool accepted=false;
  var attempt=lightAttempt=new CancellationTokenSource();
  var token=attempt.Token;
  Func<bool> valid=()=>!token.IsCancellationRequested&&!lightStopping&&!exiting&&!boxStopped&&
   updateState!="updating"&&(automatic||(IsVisible&&activePage=="lighting"&&zone==lightZoneIndex));
  UpdateLights();
  try{
   if(lights==null)await DetectLights();
   if(!valid())throw new OperationCanceledException();
   MsiLightPort.CheckConflicts();
   lights.Enable();
   if(!lightSettings.Confirmed){
    string name=LightZones[zone];
    if(!VerifyControl("验证灯光控制",
     (UseUsb?"请退出其他灯控。USB 直控无法回读原灯效，取消、停用或退出后可能保留最后的颜色。":
      UseAura?"请保留 Lighting Service，退出其他灯控。Aura SDK 接管同步时可能影响其他同步设备。":"请先退出其他灯控软件。")+
     "开始测试后，所选灯光（"+name+"）会先变蓝，再变橙。取消后会尝试交还控制。\n\n启用后，场景和命令行也可以调整灯光。",
     "请观察灯光（"+name+"）。","你看到灯光从蓝色变成橙色了吗？",attempt,async delegate{
      if(!valid())throw new OperationCanceledException();
      lights.Apply(zone,2,0x307DFF,2);
      await Task.Delay(1400,token);
      if(!valid())throw new OperationCanceledException();
      lights.Apply(zone,2,0xFF8800,2);
     },()=>valid()&&LightsEnabled&&!lights.NeedsRecovery&&!lights.Suspended)){
     SetStatus("已取消灯光控制。");return;
    }
   }
   if(!valid()||!LightsEnabled)throw new OperationCanceledException();
   var effects=(LightEffect[])lightSettings.Applied.Clone();
   if(!automatic)for(int i=0;i<LightZones.Length-1;i++)if(zone==0||zone==i+1)effects[i]=draft;
   lights.ApplySaved(effects,automatic?0:zone);
   if(!automatic)lightSettings.Remember(zone,draft,LightMask);
   accepted=true;lightSettings.Verified=lightSettings.Enabled=true;
   SetStatus("已启用灯光控制。");SaveControl(LightKey,lightSettings);
  }catch(OperationCanceledException){SetStatus("已取消灯光控制。");}
  catch(Exception e){
   string reason=e.GetBaseException().Message;
   if(UseUsb){lightDevice=reason;if(!LightsEnabled)lights=null;}
   SetStatus("无法启用灯光。"+reason);
  }
  finally{
   attempt.Cancel();attempt.Dispose();lightAttempt=null;
   if(!accepted&&!lightStopping){
    if(lightSettings.Enabled){lightSettings.Enabled=false;SaveControl(LightKey,lightSettings);}
    if(LightsEnabled&&!lightReleaseOnly)RestoreLights();
   }
   UpdateLights();
   if(accepted)LightingWallpaperChanged();
  }
 }
 CommandResult RestoreLights(){
  lightRevision++;lightLastFile=null;
  try{
   if(lightReleaseOnly&&!lightStopping)lights.Release();else lights.Restore();
   if(UseUsb)lights=null;
   lightReleaseOnly=false;
   return CommandResult.Success(UseUsb?"已释放 USB 灯控，灯光可能保留最后的设置。":"已停用灯光控制。");
  }catch(Exception e){
   if(UseAura||UseUsb){
    lightReleaseOnly=false;
    string problem="无法确认灯控已释放。"+e.GetBaseException().Message;
    SetStatus(problem);return CommandResult.Fail(problem);
   }
   lightReleaseOnly=true;
   string message="无法恢复原灯效。"+e.Message+" 点击「仅释放」可停止控制，保留当前灯效。";
   SetStatus(message);return CommandResult.Fail(message);
  }finally{UpdateLights();}
 }
 CommandResult DisableLights(){
  if(lightAttempt!=null)lightAttempt.Cancel();
  if(lightSettings.Enabled){lightSettings.Enabled=false;SaveControl(LightKey,lightSettings);}
  if(!LightsEnabled)return CommandResult.Success("灯控未启用。");
  return RestoreLights();
 }
 void StopLighting(){
  if(lightHex!=null&&lightHex.IsKeyboardFocusWithin)StoreLightDraft();
  lightStopping=true;lightRevision++;
  if(lightAttempt!=null)lightAttempt.Cancel();
  if(lightEnable!=null)SystemEvents.SessionSwitch-=LightSessionSwitch;
  if(!LightsEnabled)return;
  var result=RestoreLights();
  if(!result.Ok)AppLog.Write(Path.Combine(data,"commands.log"),DateTime.Now.ToString("s")+" lighting.restore "+result.Message);
 }
 void LightSessionSwitch(object sender,SessionSwitchEventArgs e) {
  if(Dispatcher.HasShutdownStarted)return;
  Dispatcher.BeginInvoke(new Action(delegate {
   if(lightAttempt!=null){if(e.Reason==SessionSwitchReason.SessionLock)lightAttempt.Cancel();return;}
   if(!LightsEnabled||lightStopping||lightReleaseOnly)return;
   try {
    if(e.Reason==SessionSwitchReason.SessionLock && lightLock.IsChecked==true){
     lightRevision++;lights.Lock();
    } else if(e.Reason==SessionSwitchReason.SessionUnlock && lights.Suspended){
     lights.Unlock();LightingWallpaperChanged();
    }
   } catch(Exception err){SetStatus(err.Message);}
   finally{UpdateLights();}
  }));
 }
 async void LightingWallpaperChanged() {
  if(!LightsReady || lightStopping || lights.Suspended || lightFollow.IsChecked!=true || wallpaper.Loading)return;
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
   if(revision!=lightRevision || current!=item || !LightsReady || lightStopping || lights.Suspended || lightFollow.IsChecked!=true)return;
   lights.Apply(lightZoneIndex,lightModeId,rgb,lightLevel);
   lightHex.Text="#"+rgb.ToString("X6");
   lightSettings.Remember(lightZoneIndex,new LightEffect{Mode=lightModeId,Color=rgb,Level=lightLevel},LightMask);
   SaveControl(LightKey,lightSettings);
  } catch(Exception e){if(revision==lightRevision){SetStatus(e.Message);UpdateLights();}}
  finally{if(temporary!=null)try{File.Delete(temporary);}catch{}}
 }
 void LoadLightSettings(){
  lightSettings=LightSettings.ForBackend(testMode?null:LoadSetting(LightKey),ControlVersion+"|"+LightKey,
   UseUsb&&ControlBoard.Current.Gigabyte?8:4);
  if(lightSettings.Zone>=LightZones.Length)lightSettings.Zone=0;
  lightZoneIndex=lightSettings.Zone;lightLevel=lightSettings.Preview.Level;lightModeId=lightSettings.Preview.Mode;
 }
 void RegisterLightingCommands() {
  UseAura=!testMode&&ControlBoard.Current.Asus&&LoadSetting("lighting.asus.backend")=="sdk";
  LoadLightSettings();
  commands.Register("lighting.status","lighting.status","查看灯控授权和主板检测状态",delegate(CommandArgs args){
   return CommandResult.Success(LightsReady?"已启用灯控。":"灯控未就绪。",new Dictionary<string,object>{
    {"confirmed",lightSettings.Confirmed},{"resume",lightSettings.Enabled},{"verifying",lightAttempt!=null},
    {"enabled",LightsEnabled},{"device",lightScanning?"检测中":lightDevice},{"available",lights!=null},
    {"vendor",ControlBoard.Current.Vendor},{"board",ControlBoard.Current.Product},
    {"backend",LightBackend},{"zones",LightZones},{"usbZoneMask",UsbMask},
    {"locked",LightsEnabled&&lights.Suspended},{"needsRecovery",LightsEnabled&&lights.NeedsRecovery},
    {"followWallpaper",LightsEnabled&&lightFollow.IsChecked==true},
    {"offOnLock",LightsEnabled&&lightLock.IsChecked==true}});
  });
  string zoneArg=" [zone=N]";
  commands.Register("lighting.off","lighting.off"+zoneArg,"临时关闭灯区，0 为全部，接口见 lighting.status",a=>ApplyLightingCommand(a,true));
  commands.Register("lighting.color","lighting.color color=FF8800"+zoneArg+" [mode=solid|breath] [brightness=1..5]","临时设置主板灯效，须先手动启用",a=>ApplyLightingCommand(a,false));
  commands.Register("lighting.restore","lighting.restore","停用灯控并释放设备，微星会尝试恢复原灯效",a=>DisableLights());
 }
 CommandResult ApplyLightingCommand(CommandArgs args,bool off) {
  if(!LightsReady || testMode || lightStopping)return CommandResult.Fail("请先在“本机”的“灯光”中启用控制。");
  int zone=0,level=5,rgb=0;
  string effect=args.Get("mode")??"solid";
  if(args.Has("zone") && (!int.TryParse(args.Get("zone"),out zone) || zone<0 || zone>=LightZones.Length))
   return CommandResult.Fail("zone 应为 0–"+(LightZones.Length-1)+"，0 为全部接口。");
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
   lightSettings.Follow=false;
   lightSettings.Remember(zone,new LightEffect{Mode=off?0:mode,Color=rgb,Level=level},LightMask);
   SaveControl(LightKey,lightSettings);
   UpdateLights();
   return CommandResult.Success((UseUsb?"已发送 USB 灯效":UseAura?"已提交 Aura 设置":"主板回读已确认")+"  ·  "+LightZones[zone]+"  ·  "+(off?"关闭":lightHex.Text+(mode==4?" 呼吸":" 常亮")));
  } catch(Exception e){UpdateLights();return CommandResult.Fail(e.Message);}
 }
}
}
