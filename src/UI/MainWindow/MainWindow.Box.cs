using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 // A page may be detached without stopping its work (playback, lighting or fan supervision).
 static readonly string[] PageIds={"home","wallpaper","hardware","lighting","fans","tools","automation","settings"};
 static readonly string[] PageLabels={"首页","壁纸","硬件监控","灯光","风扇","系统工具","自动化","设置"};
 static readonly string[] PageIcons={"\uE80F","\uE91B","\uE9D9","\uEA80","\uE9CA","\uE90F","\uE945","\uE713"};
 readonly Dictionary<string,Button> navigation=new Dictionary<string,Button>();
 readonly Dictionary<string,FrameworkElement> views=new Dictionary<string,FrameworkElement>();
 readonly ContentControl workspace=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
 string activePage,previousPage="home",lastLightSource;
 bool boxStopped,showHomeMetrics=true;
 void RegisterBoxCommands(){
  commands.Register("app.page","app.page name=home|wallpaper|hardware|lighting|fans|tools|automation|settings","打开工具箱中的页面",delegate(CommandArgs a){
   var name=(a.Get("name")??"").ToLowerInvariant();
   if(!PageIds.Contains(name))return CommandResult.Fail("找不到这个页面。");
   GoToPage(name);ShowMain();return CommandResult.Success("已打开"+PageLabels[Array.IndexOf(PageIds,name)]+"。");
  });
  RegisterHardwareCommands();RegisterLightingCommands();RegisterFanCommands();
  RegisterTools();RegisterScenes();RegisterUpdateCommands();
 }
 void OpenBoxPage(string name){Run("app.page",new CommandArgs().Set("name",name));}
 void BuildBoxShell(Grid wall){
  views.Add("wallpaper",wall);views.Add("settings",settingsPage);
  var shell=new DockPanel();Content=shell;
  var rail=new DockPanel{Width=154,Margin=new Thickness(10,0,10,14)};
  DockPanel.SetDock(rail,Dock.Left);shell.Children.Add(rail);
  var brand=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(12,23,0,30)};
  brand.Children.Add(new Image{Source=Icon,Width=33,Height=33});
  var title=BoxText("ABox",23,"Text",true);title.Margin=new Thickness(9,0,0,0);brand.Children.Add(title);
  DockPanel.SetDock(brand,Dock.Top);rail.Children.Add(brand);
  var column=new StackPanel();
  for(int i=0;i<PageIds.Length;i++){
   string key=PageIds[i];var row=new StackPanel{Orientation=Orientation.Horizontal};
   var glyph=BoxGlyph(PageIcons[i],17,"Muted");row.Children.Add(glyph);
   var label=BoxText(PageLabels[i],14);label.Margin=new Thickness(14,0,0,0);row.Children.Add(label);
   var b=new Button{Content=row,Style=TryFindResource("PlainButton") as Style,HorizontalContentAlignment=HorizontalAlignment.Left,
     Padding=new Thickness(14,0,0,0),Height=42,Margin=new Thickness(0,0,0,4)};
   AutomationProperties.SetName(b,PageLabels[i]);b.Click+=delegate{GoToPage(key);};
   navigation.Add(key,b);
   if(key=="settings"){DockPanel.SetDock(b,Dock.Bottom);rail.Children.Add(b);}
   else{
    if(key=="tools"){var line=new Border{Height=1,Margin=new Thickness(12,10,12,16)};line.SetResourceReference(Border.BackgroundProperty,"Line");column.Children.Add(line);}
    column.Children.Add(b);
   }
  }
  rail.Children.Add(column);
  var content=new DockPanel{Margin=new Thickness(0,12,12,6)};shell.Children.Add(content);
  var bottom=new DockPanel{Margin=new Thickness(5,8,5,2)};
  DockPanel.SetDock(bottom,Dock.Bottom);content.Children.Add(bottom);
  var note=BoxGlyph("\uE946",13,"Faint");note.Margin=new Thickness(0,0,8,0);bottom.Children.Add(note);
  status.Text="就绪";status.FontSize=12;status.TextTrimming=TextTrimming.CharacterEllipsis;bottom.Children.Add(Fg(status,"Muted"));
  var frame=new Border{CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(1),Child=workspace};
  frame.SetResourceReference(Border.BackgroundProperty,"Surface");frame.SetResourceReference(Border.BorderBrushProperty,"Line");
  content.Children.Add(frame);
  RefreshNavigation();
  GoToPage(testMode||LoadSetting("startPage")=="wallpaper"?"wallpaper":"home");
  IsVisibleChanged+=delegate{RefreshPageActivity();};
  StateChanged+=delegate{RefreshPageActivity();};
 }
 FrameworkElement BuildBoxPreferences(){
  showHomeMetrics=testMode||LoadSetting("home.metrics")!="off";
  var metrics=Fg(new CheckBox{IsChecked=showHomeMetrics},"Text");
  metrics.Click+=delegate{
   showHomeMetrics=metrics.IsChecked==true;
   SaveSetting("home.metrics",showHomeMetrics?"on":"off");
   if(homeCards!=null)homeCards.Visibility=showHomeMetrics?Visibility.Visible:Visibility.Collapsed;
   RefreshPageActivity();
  };
  var startup=SceneSelect(new[]{"首页","壁纸"},LoadSetting("startPage")=="wallpaper"?1:0,
   i=>SaveSetting("startPage",i==1?"wallpaper":"home"));
  var toggles=new WrapPanel{Margin=new Thickness(14,12,12,6)};
  for(int i=1;i<PageIds.Length-1;i++){
   string id=PageIds[i];
   var toggle=Fg(new CheckBox{Content=PageLabels[i],Margin=new Thickness(0,3,21,8),IsChecked=PageEnabled(id)},"Text");
   toggle.Click+=delegate{SaveSetting("nav."+id,toggle.IsChecked==true?"on":"off");RefreshNavigation();};
   toggles.Children.Add(toggle);
  }
  return Group("工具箱",Footnote("勾选要显示的导航入口。隐藏入口不会停止已启动的功能，仍可通过命令行打开。"),
   Row("启动页面",null,startup),Row("在首页显示硬件读数","关闭后，停留在首页时不再定时采样。",metrics),toggles);
 }
 bool PageEnabled(string id){return id=="home"||id=="settings"||LoadSetting("nav."+id)!="off";}
 void RefreshNavigation(){
  foreach(var pair in navigation)pair.Value.Visibility=PageEnabled(pair.Key)?Visibility.Visible:Visibility.Collapsed;
 }
 void GoToPage(string key){
  if(activePage==key)return;
  FrameworkElement view;
  if(!views.TryGetValue(key,out view)){
   FrameworkElement page;
   switch(key){
    case "home":page=BuildHome();break;
    case "hardware":page=BuildHardwarePage();break;
    case "lighting":page=BuildLightingPage();break;
    case "fans":page=BuildFansPage();break;
    case "tools":page=BuildTools();break;
    case "automation":page=BuildAutomation();break;
    default:return;
   }
   view=new ScrollViewer{Content=page,Style=TryFindResource("SlimScroll") as Style,
    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
    Padding=new Thickness(26,21,26,18),Focusable=false};
   views.Add(key,view);
  }
  if(key=="settings")previousPage=activePage??"home";
  activePage=key;workspace.Content=view;
  foreach(var pair in navigation){
   var b=pair.Value;bool selected=pair.Key==key;
   if(selected)b.SetResourceReference(BackgroundProperty,"Selected");else b.Background=Brushes.Transparent;
   var row=(Panel)b.Content;
   Fg((TextBlock)row.Children[0],selected?"Accent":"Muted");
   var label=Fg((TextBlock)row.Children[1],selected?"Accent":"Text");
   label.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
  }
  RefreshPageActivity();
 }
 void RefreshPageActivity(){
  if(boxStopped || testMode || activePage==null)return;
  string page=IsVisible&&WindowState!=WindowState.Minimized?activePage:null;
  HardwareVisible((page=="home"&&showHomeMetrics)||page=="hardware");LightingVisible(page=="lighting");FansVisible(page=="fans");
  if(page=="home")RefreshHomeWallpaper();
  else if(homeArt!=null){homeArt.ImageSource=null;homePreview=null;}
  if(page=="settings"){RefreshStartupCard();CheckUpdateIfStale();}
 }
 void OnBoxWallpaperChange(){
  if(testMode||boxStopped||wallpaper.Loading)return;
  var now=current==null?null:current.File;
  if(now==lastLightSource)return;
  lastLightSource=now;LightingWallpaperChanged();
 }
 internal void ShutdownBox(){
  if(boxStopped)return;boxStopped=true;
  foreach(Action stop in new Action[]{StopFans,StopAutomation,StopLighting,StopHardware,SensorLink.Stop}){
   try{stop();}catch(Exception e){TransitionLog("shutdown: "+e.Message);}
  }
 }
 // Common WPF controls for toolbox pages. Use dynamic brushes so all open pages follow theme changes.
 StackPanel BoxPage(string title,string subtitle){
  var p=new StackPanel();
  p.Children.Add(BoxText(title,24,"Text",true));
  var sub=BoxText(subtitle,13,"Muted");sub.Margin=new Thickness(0,5,0,21);p.Children.Add(sub);
  return p;
 }
 Border BoxCard(UIElement content){
  var b=new Border{Child=content,CornerRadius=new CornerRadius(12),Padding=new Thickness(14),
   BorderThickness=new Thickness(1),Margin=new Thickness(0,0,0,12)};
  b.SetResourceReference(Border.BackgroundProperty,"ButtonBack");b.SetResourceReference(Border.BorderBrushProperty,"Line");
  return b;
 }
 TextBlock BoxText(string text,double size=13,string color="Text",bool bold=false){
  return Fg(new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,
    FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal},color);
 }
 TextBlock BoxGlyph(string glyph,double size=16,string color="Accent"){
  var t=BoxText(glyph,size,color);t.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");return t;
 }
 Button BoxButton(string label,Action action,bool primary=false){
  var b=new Button{Content=label,Style=TryFindResource(primary?"PrimaryButton":"SoftButton") as Style};
  b.Click+=delegate{try{action();}catch(Exception e){SetStatus(e.Message);}};
  return b;
 }
}
}
