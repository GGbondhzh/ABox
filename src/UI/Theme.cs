using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Visual system. Two layers, after Apple's HIG (materials.md, liquid-glass.md):
//  - functional layer (window backdrop, sidebar, toolbar): Windows 11 Acrylic, so the user's own
//    wallpaper shows through blurred — the window is a pane of frosted glass over the desktop;
//  - content layer (detail card, preview, settings groups): near-opaque surfaces for legibility.
// Without Acrylic (Windows 10, "Transparency effects" off, high contrast) every surface is opaque.
public static class Theme {
 // Status colours that read well on both palettes. Green = on / playing (same as the switch track).
 public static readonly SolidColorBrush Ok=Hex("#34C759"),Warn=Hex("#FF9F0A"),Idle=Hex("#8E8E93"),Accent=Hex("#0071E3");
 // key, light, dark. Values may carry alpha (#AARRGGBB).
 static readonly string[,] Base={
  {"WindowBg","#ECEEF3","#1C1C1E"},{"Line","#1A000000","#24FFFFFF"},
  {"Workspace","#F6F7FA","#222225"},{"Card","#FFFFFF","#2E2E32"},{"CardLine","#0D000018","#0DFFFFFF"},
  {"SegmentTrack","#1C787880","#42787880"},{"RailSelection","#FFFFFF","#19FFFFFF"},{"FieldBack","#100A1020","#16FFFFFF"},
  {"Text","#1D1D1F","#F5F5F7"},{"Muted","#55555A","#B4B4B9"},{"Faint","#6B6B70","#98989D"},
  {"PreviewBack","#0D000000","#14FFFFFF"},{"Hover","#0F000000","#17FFFFFF"},{"Selected","#260071E3","#470A84FF"},{"SelectedLine","#00000000","#00000000"},
  {"ButtonBack","#FFFFFF","#3A3A3C"},{"ButtonLine","#1F000000","#1AFFFFFF"},{"InputBack","#FFFFFF","#3A3A3C"},
  {"TrackOff","#29787880","#5C787880"},{"KnobOff","#FFFFFF","#FFFFFF"},{"TrackOn","#34C759","#30D158"},
  {"ScrollThumb","#33000000","#40FFFFFF"},{"ScrollThumbHover","#66000000","#73FFFFFF"},{"IconFaint","#8E8E93","#636366"},{"Overlay","#000000","#FFFFFF"},
  {"Accent","#0066D6","#4DA3FF"},{"AccentFill","#0071E3","#0071E3"},{"OnAccent","#FFFFFF","#FFFFFF"},
  {"DangerFore","#D70015","#FF6961"},{"DangerBack","#14FF3B30","#1FFF453A"},{"DangerLine","#33FF3B30","#40FF453A"},
  {"Group","#08000000","#0DFFFFFF"},{"SegmentOn","#FFFFFF","#636366"},
  {"MenuBack","#F7F7F8","#2C2C2E"},{"MenuLine","#1F000000","#33FFFFFF"},
  {"VideoBack","#DDF7F2","#123A40"},{"VideoFore","#0B6E61","#5EEAD4"},{"SceneBack","#ECE8FF","#2B2558"},{"SceneFore","#5B45D6","#B3A8FF"},
  {"WebBack","#EEF0F4","#252C3C"},{"WebFore","#555D6E","#8C97AD"},{"ImageBack","#FFF3D6","#3A2F14"},{"ImageFore","#8A5A00","#F5C66B"}};
 // Overrides while Acrylic is on: the window itself is the glass; controls on it turn translucent.
 static readonly string[,] Glass={
  {"WindowBg","#A6F1F3F8","#AD1C1C20"},{"ButtonBack","#C7FFFFFF","#1FFFFFFF"},{"InputBack","#A6FFFFFF","#1AFFFFFF"}};
 public static ResourceDictionary Palette(bool dark,bool glass){
  var palette=new ResourceDictionary();int column=dark?2:1;
  for(int i=0;i<Base.GetLength(0);i++)palette[Base[i,0]]=Hex(Base[i,column]);
  if(glass)for(int i=0;i<Glass.GetLength(0);i++)palette[Glass[i,0]]=Hex(Glass[i,column]);
  return palette;
 }
 // Windows "app mode" setting; AppsUseLightTheme=0 means dark. Missing value = light (Windows default).
 public static bool SystemPrefersDark(){
  try{using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")){object value=key==null?null:key.GetValue("AppsUseLightTheme");return value is int&&(int)value==0;}}catch{return false;}
 }
 // Acrylic needs Windows 11 22H2 (build 22621) for DWMWA_SYSTEMBACKDROP_TYPE, and is skipped when the
 // user turned off "Transparency effects" (the Windows counterpart of Reduce Transparency) or uses a
 // high-contrast theme. The build comes from the registry: Environment.OSVersion is capped by the manifest.
 public static bool GlassAvailable(){
  if(SystemParameters.HighContrast)return false;
  try{using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")){object value=key==null?null:key.GetValue("EnableTransparency");if(value is int&&(int)value==0)return false;}}catch{}
  try{using(var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")){int build;if(key!=null&&int.TryParse(key.GetValue("CurrentBuildNumber") as string,out build))return build>=22621;}}catch{}
  return false;
 }
 public static SolidColorBrush Hex(string hex){var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));brush.Freeze();return brush;}
 static string AssetPath(string name){return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name);}
 public static ResourceDictionary Load(out string error){
  error=null;try{return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(Xaml);}catch(Exception e){error=e.Message;return new ResourceDictionary();}
 }
 // Window / taskbar icon: WPF picks the best frame from the multi-size ICO.
 public static ImageSource AppIcon(){
  try{string path=AssetPath("ABox.ico");if(File.Exists(path)){var f=BitmapFrame.Create(new Uri(path),BitmapCreateOptions.None,BitmapCacheOption.OnLoad);if(f.CanFreeze)f.Freeze();return f;}}catch{}
  return null;
 }
 // Notification-area icon at the exact small-icon size for the current DPI
 // (16 / 20 / 24 / 32 px) instead of the generic system application icon.
 public static System.Drawing.Icon TrayIcon(){
  try{string path=AssetPath("ABox.ico");if(File.Exists(path))return new System.Drawing.Icon(path,Forms.SystemInformation.SmallIconSize);}catch{}
  try{var embedded=System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetEntryAssembly().Location);if(embedded!=null)return embedded;}catch{}
  return System.Drawing.SystemIcons.Application;
 }
 [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int attribute,ref int value,int size);
 [StructLayout(LayoutKind.Sequential)] struct Margins {public int Left,Right,Top,Bottom;}
 [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h,ref Margins margins);
 const int ImmersiveDark=20,ImmersiveDarkOld=19,BorderColor=34,CaptionColor=35,TextColor=36,BackdropType=38;
 const int BackdropNone=1,BackdropAcrylic=3;
 // Opaque title bar matching the palette (dialogs, and the main window without glass).
 public static void TitleBar(IntPtr handle,bool dark){Backdrop(handle,dark,false);}
 // Turns Acrylic on or off for a window. Returns true only when Acrylic is now active; the caller
 // then paints the client area with the translucent palette, otherwise with the opaque one.
 public static bool Backdrop(IntPtr handle,bool dark,bool glass){
  if(handle==IntPtr.Zero)return false;
  try{
   int on=dark?1:0;if(DwmSetWindowAttribute(handle,ImmersiveDark,ref on,4)!=0)DwmSetWindowAttribute(handle,ImmersiveDarkOld,ref on,4);
   var source=HwndSource.FromHwnd(handle);
   if(glass){
    int type=BackdropAcrylic;
    if(DwmSetWindowAttribute(handle,BackdropType,ref type,4)==0){
     // The whole client area becomes "frame" so DWM draws the backdrop behind WPF's transparent pixels.
     var all=new Margins(){Left=-1,Right=-1,Top=-1,Bottom=-1};DwmExtendFrameIntoClientArea(handle,ref all);
     if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=Colors.Transparent;
     int auto=unchecked((int)0xFFFFFFFF);DwmSetWindowAttribute(handle,CaptionColor,ref auto,4);DwmSetWindowAttribute(handle,TextColor,ref auto,4);DwmSetWindowAttribute(handle,BorderColor,ref auto,4);
     return true;
    }
   }
   int none=BackdropNone;DwmSetWindowAttribute(handle,BackdropType,ref none,4);
   var zero=new Margins();DwmExtendFrameIntoClientArea(handle,ref zero);
   if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=dark?Color.FromRgb(0x1C,0x1C,0x1E):Color.FromRgb(0xF5,0xF5,0xF7);
   // COLORREF is 0x00BBGGRR.
   int caption=dark?0x001E1C1C:0x00F7F5F5;DwmSetWindowAttribute(handle,CaptionColor,ref caption,4);
   int text=dark?0x00F7F5F5:0x001F1D1D;DwmSetWindowAttribute(handle,TextColor,ref text,4);
   int border=dark?0x003C3A3A:0x00E0E0E0;DwmSetWindowAttribute(handle,BorderColor,ref border,4);
  }catch{}
  return false;
 }
 const string Xaml=@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <FontFamily x:Key='IconFont'>Segoe Fluent Icons, Segoe MDL2 Assets</FontFamily>
 <!-- Focus rings only for keyboard navigation: WPF draws FocusVisualStyle on Tab, never on a mouse click. -->
 <Style x:Key='FocusRing'><Setter Property='Control.Template'><Setter.Value><ControlTemplate><Border Margin='-3' CornerRadius='11' BorderBrush='{DynamicResource Accent}' BorderThickness='2'/></ControlTemplate></Setter.Value></Setter></Style>
 <Style x:Key='FocusRingTight'><Setter Property='Control.Template'><Setter.Value><ControlTemplate><Border Margin='-1' CornerRadius='8' BorderBrush='{DynamicResource Accent}' BorderThickness='2'/></ControlTemplate></Setter.Value></Setter></Style>
 <Style x:Key='FocusRingRow'><Setter Property='Control.Template'><Setter.Value><ControlTemplate><Border Margin='0,0,4,2' CornerRadius='10' BorderBrush='{DynamicResource Accent}' BorderThickness='2'/></ControlTemplate></Setter.Value></Setter></Style>
 <Style x:Key='BaseButton' TargetType='Button'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='Background' Value='{DynamicResource ButtonBack}'/>
  <Setter Property='BorderBrush' Value='{DynamicResource ButtonLine}'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='Padding' Value='13,6,15,7'/>
  <Setter Property='Margin' Value='0,0,8,8'/>
  <Setter Property='MinHeight' Value='32'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='Button'>
     <Grid SnapsToDevicePixels='True'>
      <Border x:Name='bd' CornerRadius='11' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'/>
      <Border x:Name='hl' CornerRadius='11' Background='{DynamicResource Overlay}' Opacity='0'/>
      <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
     </Grid>
     <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hl' Property='Opacity' Value='0.06'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='hl' Property='Opacity' Value='0.12'/></Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='SoftButton' TargetType='Button' BasedOn='{StaticResource BaseButton}'/>
 <!-- Toolbar / capsule buttons: no chrome until hovered. -->
 <Style x:Key='PlainButton' TargetType='Button' BasedOn='{StaticResource BaseButton}'>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='BorderBrush' Value='Transparent'/>
  <Setter Property='Padding' Value='8,6'/>
  <Setter Property='Margin' Value='0'/>
  <Setter Property='MinWidth' Value='32'/>
  <Setter Property='MinHeight' Value='32'/>
 </Style>
 <Style x:Key='IconButton' TargetType='Button' BasedOn='{StaticResource PlainButton}'/>
 <!-- One prominent action per view: colour the background, not the label (liquid-glass.md). -->
 <Style x:Key='PrimaryButton' TargetType='Button' BasedOn='{StaticResource BaseButton}'>
  <Setter Property='Foreground' Value='{DynamicResource OnAccent}'/>
  <Setter Property='Background' Value='{DynamicResource AccentFill}'/>
  <Setter Property='BorderThickness' Value='0'/>
  <Setter Property='FontWeight' Value='SemiBold'/>
  <Setter Property='MinHeight' Value='36'/>
  <Setter Property='Padding' Value='18,7,20,8'/>
 </Style>
 <Style x:Key='DangerButton' TargetType='Button' BasedOn='{StaticResource BaseButton}'>
  <Setter Property='Foreground' Value='{DynamicResource DangerFore}'/>
  <Setter Property='Background' Value='{DynamicResource DangerBack}'/>
  <Setter Property='BorderBrush' Value='{DynamicResource DangerLine}'/>
 </Style>
 <!-- Pop-up button: shows the current value, opens a menu of every choice. -->
 <Style x:Key='PopupButton' TargetType='Button' BasedOn='{StaticResource BaseButton}'>
  <Setter Property='Margin' Value='0'/>
  <Setter Property='Padding' Value='11,4,9,5'/>
  <Setter Property='MinHeight' Value='28'/>
  <Setter Property='MinWidth' Value='120'/>
  <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
 </Style>
 <!-- Segmented control: the selected segment is lifted on a white (dark: grey) pill. -->
 <Style x:Key='SegmentButton' TargetType='Button'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='Padding' Value='12,3,12,4'/>
  <Setter Property='MinHeight' Value='26'/>
  <Setter Property='FontSize' Value='12'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingTight}'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='Button'>
     <Grid SnapsToDevicePixels='True'>
      <Border x:Name='bd' CornerRadius='6' Background='{TemplateBinding Background}'/>
      <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
     </Grid>
     <ControlTemplate.Triggers>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <!-- Equal-width choices with a persistent selection and keyboard focus independent of hover. -->
 <Style x:Key='Segments' TargetType='ListBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='Focusable' Value='False'/>
  <Setter Property='KeyboardNavigation.TabNavigation' Value='Once'/>
  <Setter Property='ItemsPanel'>
   <Setter.Value><ItemsPanelTemplate><UniformGrid Rows='1'/></ItemsPanelTemplate></Setter.Value>
  </Setter>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='ListBox'>
     <Border CornerRadius='12' Padding='3' Background='{DynamicResource SegmentTrack}'>
      <ItemsPresenter/>
     </Border>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
  <Style.Resources>
   <Style TargetType='ListBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='MinHeight' Value='30'/>
    <Setter Property='Padding' Value='12,4'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingTight}'/>
    <Setter Property='Template'>
     <Setter.Value>
      <ControlTemplate TargetType='ListBoxItem'>
       <Grid Background='Transparent'>
        <Border x:Name='cap' CornerRadius='9'/>
        <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center' HorizontalAlignment='Center'/>
       </Grid>
       <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='cap' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
        <Trigger Property='IsSelected' Value='True'>
         <Setter Property='FontWeight' Value='SemiBold'/>
         <Setter TargetName='cap' Property='Background' Value='{DynamicResource SegmentOn}'/>
         <Setter TargetName='cap' Property='Effect'>
          <Setter.Value><DropShadowEffect BlurRadius='4' ShadowDepth='1' Direction='270' Opacity='0.16'/></Setter.Value>
         </Setter>
        </Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.48'/></Trigger>
       </ControlTemplate.Triggers>
      </ControlTemplate>
     </Setter.Value>
    </Setter>
   </Style>
  </Style.Resources>
 </Style>
 <Style x:Key='DiskUsage' TargetType='ProgressBar'>
  <Setter Property='Height' Value='6'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='ProgressBar'>
     <Border x:Name='PART_Track' CornerRadius='3' Background='{DynamicResource TrackOff}'>
      <Border x:Name='PART_Indicator' CornerRadius='3' HorizontalAlignment='Left' Background='{DynamicResource Accent}'/>
     </Border>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='SliderSide' TargetType='RepeatButton'>
  <Setter Property='Focusable' Value='False'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='RepeatButton'>
     <Grid Background='Transparent'><Border CornerRadius='3' Height='5' Background='{TemplateBinding Background}'/></Grid>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='ValueSlider' TargetType='Slider'>
  <Setter Property='MinHeight' Value='28'/>
  <Setter Property='Foreground' Value='{DynamicResource AccentFill}'/>
  <Setter Property='Background' Value='{DynamicResource TrackOff}'/>
  <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingTight}'/>
  <Setter Property='IsMoveToPointEnabled' Value='True'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='Slider'>
     <Track x:Name='PART_Track' Height='28' VerticalAlignment='Center'>
      <Track.DecreaseRepeatButton>
       <RepeatButton Style='{StaticResource SliderSide}' Background='{TemplateBinding Foreground}' Margin='0,0,-5,0' Command='Slider.DecreaseLarge'/>
      </Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton>
       <RepeatButton Style='{StaticResource SliderSide}' Background='{TemplateBinding Background}' Margin='-5,0,0,0' Command='Slider.IncreaseLarge'/>
      </Track.IncreaseRepeatButton>
      <Track.Thumb>
       <Thumb Width='18' Cursor='Hand'>
        <Thumb.Template>
         <ControlTemplate TargetType='Thumb'>
          <Border x:Name='handle' Height='22' CornerRadius='9' Background='{DynamicResource KnobOff}' BorderThickness='1' BorderBrush='#19000000'>
           <Border.Effect><DropShadowEffect BlurRadius='5' ShadowDepth='1' Direction='270' Opacity='0.25'/></Border.Effect>
          </Border>
          <ControlTemplate.Triggers>
           <Trigger Property='IsDragging' Value='True'><Setter TargetName='handle' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
         </ControlTemplate>
        </Thumb.Template>
       </Thumb>
      </Track.Thumb>
     </Track>
     <ControlTemplate.Triggers>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='Field' TargetType='TextBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='CaretBrush' Value='{DynamicResource Text}'/>
  <Setter Property='Padding' Value='9,5'/>
  <Setter Property='MinHeight' Value='30'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='TextBox'>
     <Border x:Name='field' CornerRadius='8' BorderThickness='1' BorderBrush='Transparent' Background='{DynamicResource FieldBack}'>
      <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/>
     </Border>
     <ControlTemplate.Triggers>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='field' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='SlimScrollBar' TargetType='ScrollBar'>
  <Setter Property='Width' Value='8'/>
  <Setter Property='MinWidth' Value='8'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='ScrollBar'>
     <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'>
      <Track.Thumb>
       <Thumb>
        <Thumb.Template>
         <ControlTemplate TargetType='Thumb'>
          <Border x:Name='t' CornerRadius='3' Background='{DynamicResource ScrollThumb}' Margin='2,0'/>
          <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Background' Value='{DynamicResource ScrollThumbHover}'/></Trigger></ControlTemplate.Triggers>
         </ControlTemplate>
        </Thumb.Template>
       </Thumb>
      </Track.Thumb>
     </Track>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='SlimScroll' TargetType='ScrollViewer'>
  <Style.Resources><Style TargetType='ScrollBar' BasedOn='{StaticResource SlimScrollBar}'/></Style.Resources>
 </Style>
 <Style x:Key='Library' TargetType='ListBox'>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='BorderThickness' Value='0'/>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='ScrollViewer.HorizontalScrollBarVisibility' Value='Disabled'/>
  <Setter Property='VirtualizingPanel.IsVirtualizing' Value='True'/>
  <Setter Property='VirtualizingPanel.VirtualizationMode' Value='Recycling'/>
  <Setter Property='VirtualizingPanel.ScrollUnit' Value='Pixel'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='ListBox'>
     <ScrollViewer Focusable='False' Padding='0'><ItemsPresenter/></ScrollViewer>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
  <Style.Resources>
   <Style TargetType='ScrollBar' BasedOn='{StaticResource SlimScrollBar}'/>
   <Style TargetType='ListBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Margin' Value='0,0,4,2'/>
    <Setter Property='Padding' Value='6'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingRow}'/>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Template'>
     <Setter.Value>
      <ControlTemplate TargetType='ListBoxItem'>
       <Grid>
        <Border x:Name='bd' CornerRadius='10' Background='Transparent' BorderBrush='Transparent' BorderThickness='1.5' Padding='{TemplateBinding Padding}'>
         <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/>
        </Border>
       </Grid>
       <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
        <Trigger Property='IsSelected' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource Selected}'/></Trigger>
       </ControlTemplate.Triggers>
      </ControlTemplate>
     </Setter.Value>
    </Setter>
   </Style>
  </Style.Resources>
 </Style>
 <DataTemplate x:Key='ItemTemplate'>
  <Grid>
   <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
   <Border Width='76' Height='44' CornerRadius='7' Background='{DynamicResource PreviewBack}'>
    <Grid>
     <TextBlock Text='&#xEB9F;' FontFamily='{StaticResource IconFont}' FontSize='16' Foreground='{DynamicResource IconFaint}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
     <Border CornerRadius='7'><Border.Background><ImageBrush ImageSource='{Binding Thumb}' Stretch='UniformToFill'/></Border.Background></Border>
    </Grid>
   </Border>
   <StackPanel Grid.Column='1' Margin='12,0,4,0' VerticalAlignment='Center' ToolTip='{Binding Title}'>
    <TextBlock Text='{Binding Title}' TextTrimming='CharacterEllipsis' FontSize='13'/>
    <Border x:Name='badge' Margin='0,5,0,0' HorizontalAlignment='Left' CornerRadius='4' Padding='6,0,6,1' Background='{DynamicResource WebBack}'>
     <TextBlock x:Name='badgeText' Text='{Binding Badge}' FontSize='10.5' FontWeight='SemiBold' Foreground='{DynamicResource WebFore}'/>
    </Border>
   </StackPanel>
  </Grid>
  <DataTemplate.Triggers>
   <DataTrigger Binding='{Binding Badge}' Value='MP4'><Setter TargetName='badge' Property='Background' Value='{DynamicResource VideoBack}'/><Setter TargetName='badgeText' Property='Foreground' Value='{DynamicResource VideoFore}'/></DataTrigger>
   <DataTrigger Binding='{Binding Badge}' Value='PKG'><Setter TargetName='badge' Property='Background' Value='{DynamicResource SceneBack}'/><Setter TargetName='badgeText' Property='Foreground' Value='{DynamicResource SceneFore}'/></DataTrigger>
   <DataTrigger Binding='{Binding Badge}' Value='IMG'><Setter TargetName='badge' Property='Background' Value='{DynamicResource ImageBack}'/><Setter TargetName='badgeText' Property='Foreground' Value='{DynamicResource ImageFore}'/></DataTrigger>
  </DataTemplate.Triggers>
 </DataTemplate>
 <Style x:Key='DiagnosticChoice' TargetType='ComboBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='MinHeight' Value='34'/>
  <Setter Property='ItemContainerStyle'>
   <Setter.Value>
    <Style TargetType='ComboBoxItem'>
     <Setter Property='Foreground' Value='{DynamicResource Text}'/>
     <Setter Property='Template'>
      <Setter.Value>
       <ControlTemplate TargetType='ComboBoxItem'>
        <Border x:Name='entry' Background='Transparent' CornerRadius='5' Padding='10,7'>
         <ContentPresenter/>
        </Border>
        <ControlTemplate.Triggers>
         <Trigger Property='IsSelected' Value='True'><Setter TargetName='entry' Property='Background' Value='{DynamicResource Selected}'/></Trigger>
         <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='entry' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
        </ControlTemplate.Triggers>
       </ControlTemplate>
      </Setter.Value>
     </Setter>
    </Style>
   </Setter.Value>
  </Setter>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='ComboBox'>
     <Grid>
      <ToggleButton Cursor='Hand' Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
       <ToggleButton.Template>
        <ControlTemplate TargetType='ToggleButton'>
         <Border x:Name='face' Background='{DynamicResource FieldBack}' BorderBrush='{DynamicResource Line}' BorderThickness='1' CornerRadius='8'>
          <TextBlock HorizontalAlignment='Right' Margin='12,0' FontFamily='{StaticResource IconFont}' FontSize='12' VerticalAlignment='Center' Foreground='{DynamicResource Muted}' Text='&#xE70D;'/>
         </Border>
         <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='face' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate>
       </ToggleButton.Template>
      </ToggleButton>
      <ContentPresenter Content='{TemplateBinding SelectionBoxItem}' IsHitTestVisible='False' VerticalAlignment='Center' Margin='11,5,36,5' ClipToBounds='True'/>
      <Popup x:Name='PART_Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False'>
       <Border MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='300' Background='{DynamicResource MenuBack}' BorderBrush='{DynamicResource MenuLine}' BorderThickness='1' CornerRadius='9' Padding='4'>
        <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
         <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/>
        </ScrollViewer>
       </Border>
      </Popup>
     </Grid>
     <ControlTemplate.Triggers>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.5'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='SearchBox' TargetType='TextBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='CaretBrush' Value='{DynamicResource Text}'/>
  <Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/>
  <Setter Property='Background' Value='{DynamicResource InputBack}'/>
  <Setter Property='BorderBrush' Value='{DynamicResource Line}'/>
  <Setter Property='Height' Value='32'/>
  <Setter Property='VerticalContentAlignment' Value='Center'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='TextBox'>
     <Border x:Name='bd' CornerRadius='8' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>
      <Grid>
       <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition/></Grid.ColumnDefinitions>
       <TextBlock Text='&#xE721;' FontFamily='{StaticResource IconFont}' FontSize='13' Foreground='{DynamicResource Faint}' Margin='10,0,0,0' VerticalAlignment='Center'/>
       <TextBlock x:Name='hint' Grid.Column='1' Text='搜索' Foreground='{DynamicResource Faint}' Margin='9,0,0,0' VerticalAlignment='Center' IsHitTestVisible='False' Visibility='Collapsed'/>
       <ScrollViewer x:Name='PART_ContentHost' Grid.Column='1' Margin='5,0,8,0' VerticalAlignment='Center'/>
      </Grid>
     </Border>
     <ControlTemplate.Triggers>
      <Trigger Property='Text' Value=''><Setter TargetName='hint' Property='Visibility' Value='Visible'/></Trigger>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource Accent}'/><Setter TargetName='bd' Property='BorderThickness' Value='2'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <!-- On / off switch: green track when on, white knob with a soft shadow, focus ring for keyboard use. -->
 <Style x:Key='Switch' TargetType='CheckBox'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='CheckBox'>
     <StackPanel Orientation='Horizontal' Background='Transparent'>
      <Grid Width='40' Height='24' VerticalAlignment='Center'>
       <Border x:Name='track' CornerRadius='12' Background='{DynamicResource TrackOff}'/>
       <Ellipse x:Name='knob' Width='20' Height='20' Fill='{DynamicResource KnobOff}' HorizontalAlignment='Left' Margin='2,0,0,0'>
        <Ellipse.Effect><DropShadowEffect BlurRadius='4' ShadowDepth='1' Direction='270' Opacity='0.25' Color='#000000'/></Ellipse.Effect>
       </Ellipse>
      </Grid>
      <ContentPresenter x:Name='label' Margin='10,0,0,0' VerticalAlignment='Center'/>
     </StackPanel>
     <ControlTemplate.Triggers>
      <Trigger Property='Content' Value='{x:Null}'><Setter TargetName='label' Property='Visibility' Value='Collapsed'/></Trigger>
      <Trigger Property='IsChecked' Value='True'>
       <Setter TargetName='track' Property='Background' Value='{DynamicResource TrackOn}'/>
       <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
       <Setter TargetName='knob' Property='Margin' Value='0,0,2,0'/>
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <!-- Menus opened by pop-up buttons and the + button. -->
 <Style x:Key='PopupMenu' TargetType='ContextMenu'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='HasDropShadow' Value='False'/>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='ContextMenu'>
     <Border Margin='0,4,12,14' Padding='5' CornerRadius='10' Background='{DynamicResource MenuBack}' BorderBrush='{DynamicResource MenuLine}' BorderThickness='1' MinWidth='{TemplateBinding MinWidth}'>
      <Border.Effect><DropShadowEffect BlurRadius='18' ShadowDepth='4' Direction='270' Opacity='0.22' Color='#000000'/></Border.Effect>
      <ScrollViewer Style='{StaticResource SlimScroll}' Focusable='False' MaxHeight='360' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
       <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
      </ScrollViewer>
     </Border>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='PopupMenuItem' TargetType='MenuItem'>
  <Setter Property='Foreground' Value='{DynamicResource Text}'/>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'>
   <Setter.Value>
    <ControlTemplate TargetType='MenuItem'>
     <Border x:Name='bd' CornerRadius='6' Padding='6,5,14,6' Background='Transparent'>
      <Grid>
       <Grid.ColumnDefinitions><ColumnDefinition Width='22'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
       <TextBlock x:Name='check' Text='&#xE73E;' FontFamily='{StaticResource IconFont}' FontSize='12' VerticalAlignment='Center' Visibility='Hidden'/>
       <ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center' RecognizesAccessKey='False'/>
      </Grid>
     </Border>
     <ControlTemplate.Triggers>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='check' Property='Visibility' Value='Visible'/></Trigger>
      <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource AccentFill}'/><Setter Property='Foreground' Value='{DynamicResource OnAccent}'/></Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate>
   </Setter.Value>
  </Setter>
 </Style>
 <Style x:Key='PopupMenuSeparator' TargetType='Separator'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Template'>
   <Setter.Value><ControlTemplate TargetType='Separator'><Border Height='1' Margin='8,4' Background='{DynamicResource Line}'/></ControlTemplate></Setter.Value>
  </Setter>
 </Style>
</ResourceDictionary>";
}
}
