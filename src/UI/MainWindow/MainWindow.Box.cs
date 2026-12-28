using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AWall {
public partial class MainWindow {
 // A page may be detached without stopping its work (playback, lighting or fan supervision).
 static readonly string[] PageIds={"home","wallpaper","local","tools","automation","ai","settings"};
 static readonly string[] PageLabels={"首页","壁纸","本机","系统工具","自动化","AI 助手","设置"};
 static readonly string[] PageIcons={"\uE80F","\uE91B","\uE7F4","\uE90F","\uE945","\uE8BD","\uE713"};
 readonly Dictionary<string,Button> navigation=new Dictionary<string,Button>();
 readonly Dictionary<string,CheckBox> navigationOptions=new Dictionary<string,CheckBox>();
 CheckBox metricsOption;
 Button startOption;
 readonly Dictionary<string,FrameworkElement> views=new Dictionary<string,FrameworkElement>();
 readonly ContentControl workspace=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
 string activePage,previousPage="home",lastLightSource;
 bool boxStopped,showHomeMetrics=true;
 void RegisterBoxCommands(){
  commands.Register("app.page","app.page name="+String.Join("|",PageIds.Concat(LocalIds)),"打开工具箱页面或本机中的指定功能",delegate(CommandArgs a){
   var name=(a.Get("name")??"").ToLowerInvariant();
   int page=Array.IndexOf(PageIds,name),section=Array.IndexOf(LocalIds,name);
   if(page<0&&section<0)return CommandResult.Fail("找不到这个页面。");
   GoToPage(name);if(!testMode)ShowMain();
   return CommandResult.Success("已打开"+(page>=0?PageLabels[page]:"本机 · "+LocalLabels[section])+"。");
  });
  RegisterHardwareCommands();RegisterLightingCommands();RegisterFanCommands();
  RegisterTools();RegisterScenes();RegisterUpdateCommands();RegisterDiagnostics();
 }
 void OpenBoxPage(string name){Run("app.page",new CommandArgs().Set("name",name));}
 readonly Grid shellLayers=new Grid();
 void BuildBoxShell(FrameworkElement wall){
  views.Add("wallpaper",wall);views.Add("settings",BuildSettings());
  var shell=new DockPanel();shellLayers.Children.Add(shell);Content=shellLayers;
  var rail=new DockPanel{Width=150,Margin=new Thickness(12,0,12,16)};
  DockPanel.SetDock(rail,Dock.Left);shell.Children.Add(rail);
  var brand=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(12,23,0,25)};
  brand.Children.Add(new Image{Source=Icon,Width=32,Height=32});
  var title=BoxText("ABox",21,"Text",true);title.Margin=new Thickness(9,0,0,0);brand.Children.Add(title);
  DockPanel.SetDock(brand,Dock.Top);rail.Children.Add(brand);
  var column=new StackPanel();
  for(int i=0;i<PageIds.Length;i++){
   string key=PageIds[i];var row=new StackPanel{Orientation=Orientation.Horizontal};
   var glyph=BoxGlyph(PageIcons[i],18);glyph.Width=22;glyph.TextAlignment=TextAlignment.Center;row.Children.Add(glyph);
   var label=BoxText(PageLabels[i],14);label.Margin=new Thickness(11,0,0,0);row.Children.Add(label);
   var b=new Button{Content=row,Style=TryFindResource("PlainButton") as Style,HorizontalContentAlignment=HorizontalAlignment.Left,
     Padding=new Thickness(12,0,0,0),Height=42,Margin=new Thickness(0,0,0,3)};
   AutomationProperties.SetName(b,PageLabels[i]);b.Click+=delegate{GoToPage(key);};
   navigation.Add(key,b);
   if(key=="settings"){DockPanel.SetDock(b,Dock.Bottom);rail.Children.Add(b);}
   else column.Children.Add(b);
  }
  rail.Children.Add(column);
  var content=new DockPanel{Margin=new Thickness(0,12,12,6)};shell.Children.Add(content);
  var bottom=new DockPanel{Margin=new Thickness(5,8,5,2)};
  DockPanel.SetDock(bottom,Dock.Bottom);content.Children.Add(bottom);
  var note=BoxGlyph("\uE946",13,"Faint");note.Margin=new Thickness(0,0,8,0);bottom.Children.Add(note);
  status.Text="就绪";status.FontSize=12;status.TextTrimming=TextTrimming.CharacterEllipsis;bottom.Children.Add(Fg(status,"Muted"));
  var frame=new Border{CornerRadius=new CornerRadius(20),BorderThickness=new Thickness(1),Child=workspace};
  frame.SetResourceReference(Border.BackgroundProperty,"Workspace");frame.SetResourceReference(Border.BorderBrushProperty,"CardLine");
  content.Children.Add(frame);
  RefreshNavigation();
  GoToPage(testMode||LoadSetting("startPage")=="wallpaper"?"wallpaper":"home");
  IsVisibleChanged+=delegate{RefreshPageActivity();};
  StateChanged+=delegate{RefreshPageActivity();};
 }
 void SetHomeMetrics(bool enabled){
  showHomeMetrics=enabled;metricsOption.IsChecked=enabled;
  SaveSetting("home.metrics",enabled?"on":"off");
  if(homeCards!=null)homeCards.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
  RefreshPageActivity();
 }
 void SetStartPage(string page){
  SaveSetting("startPage",page);
  SetPopupText(startOption,page=="wallpaper"?"壁纸":"首页");
 }
 void SetNavigation(string id,bool enabled){
  SaveSetting("nav."+id,enabled?"on":"off");
  navigationOptions[id].IsChecked=PageEnabled(id);
  RefreshNavigation();
 }
 FrameworkElement BuildBoxPreferences(){
  showHomeMetrics=testMode||LoadSetting("home.metrics")!="off";
  metricsOption=new CheckBox{IsChecked=showHomeMetrics,Style=TryFindResource("Switch") as Style};
  metricsOption.Click+=delegate{SetHomeMetrics(metricsOption.IsChecked==true);};
  startOption=PopupButton(()=>new List<MenuChoice>{
   new MenuChoice("首页",LoadSetting("startPage")!="wallpaper",()=>SetStartPage("home")),
   new MenuChoice("壁纸",LoadSetting("startPage")=="wallpaper",()=>SetStartPage("wallpaper"))});
  startOption.MinWidth=128;SetPopupText(startOption,LoadSetting("startPage")=="wallpaper"?"壁纸":"首页");
  var toggles=new WrapPanel();
  for(int i=1;i<PageIds.Length-1;i++){
   string id=PageIds[i];
   var toggle=new CheckBox{Content=PageLabels[i],Style=TryFindResource("Switch") as Style,Margin=new Thickness(20,0,0,0),IsChecked=PageEnabled(id)};
   navigationOptions[id]=toggle;
   toggle.Click+=delegate{SetNavigation(id,toggle.IsChecked==true);};
   toggles.Children.Add(toggle);
  }
  return Group("工具箱",Footnote("隐藏侧栏入口后，已启动的功能会继续运行，也可通过命令行打开。"),
   Row("启动页面",null,startOption),Row("在首页显示硬件读数","关闭后，停留在首页时不再定时采样。",metricsOption),Row("侧栏显示",null,toggles));
 }
 bool PageEnabled(string id){
  if(id=="home"||id=="settings")return true;
  string value=LoadSetting("nav."+id);
  if(id=="local"&&value==null)return LocalIds.Take(3).Any(key=>LoadSetting("nav."+key)!="off");
  return value!="off";
 }
 void RefreshNavigation(){
  foreach(var pair in navigation)pair.Value.Visibility=PageEnabled(pair.Key)?Visibility.Visible:Visibility.Collapsed;
 }
 void GoToPage(string key){
  if(key=="local")key=localSection;
  if(activePage==key)return;
  int section=Array.IndexOf(LocalIds,key);
  FrameworkElement view;
  if(!views.TryGetValue(key,out view)){
   FrameworkElement page;
   switch(key){
    case "home":page=BuildHome();break;
    case "hardware":page=BuildHardwarePage();break;
    case "diagnostics":page=BuildDiagnosticHub();break;
    case "lighting":page=BuildLightingPage();break;
    case "fans":page=BuildFansPage();break;
    case "tools":page=BuildTools();break;
    case "automation":page=BuildAutomation();break;
    case "ai":aiPane=new AiPane(this);page=aiPane.View;break;
    default:return;
   }
   view=section<0?page:PageScroll(page);
   views.Add(key,view);
  }
  if(activePage=="diagnostics")CloseDiagnostic();
  if(key=="settings")previousPage=activePage??"home";
  activePage=key;
  workspace.Content=section<0?view:ShowLocalSection(section,view);
  foreach(var pair in navigation){
   var b=pair.Value;bool selected=pair.Key==(section<0?key:"local");
   if(selected)b.SetResourceReference(BackgroundProperty,"RailSelection");else b.Background=Brushes.Transparent;
   AutomationProperties.SetItemStatus(b,selected?"当前页面":"");
   var row=(Panel)b.Content;
   var label=Fg((TextBlock)row.Children[1],selected?"Accent":"Text");
   label.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
  }
  RefreshPageActivity();
 }
 void RefreshPageActivity(){
  if(boxStopped || testMode || activePage==null)return;
  string page=IsVisible&&WindowState!=WindowState.Minimized?activePage:null;
  if(aiPane!=null)aiPane.SetVisible(page=="ai");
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
  if(aiPane!=null)aiPane.Close();
  foreach(Action stop in new Action[]{StopUpdateSubscription,CloseDiagnostic,()=>StopGameRecording(),StopFans,StopAutomation,StopLighting,StopHardware,SensorLink.Stop}){
   try{stop();}catch(Exception e){TransitionLog("shutdown: "+e.Message);}
  }
 }
 // Shared desktop controls. The heading stays in view while the content scrolls.
 FrameworkElement PageLayout(string title,FrameworkElement content,FrameworkElement center=null,FrameworkElement trailing=null){
  var layout=new DockPanel();
  var bar=new Grid{Margin=new Thickness(26,19,26,18),MinHeight=38};
  DockPanel.SetDock(bar,Dock.Top);layout.Children.Add(bar);
  var heading=BoxText(title,26,"Text",true);heading.HorizontalAlignment=HorizontalAlignment.Left;bar.Children.Add(heading);
  if(center!=null){center.HorizontalAlignment=HorizontalAlignment.Center;bar.Children.Add(center);}
  if(trailing!=null){trailing.HorizontalAlignment=HorizontalAlignment.Right;bar.Children.Add(trailing);}
  layout.Children.Add(content);return layout;
 }
 ScrollViewer PageScroll(FrameworkElement page){
  return new ScrollViewer{Content=page,Style=TryFindResource("SlimScroll") as Style,
   HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
   Padding=new Thickness(26,0,26,14),Focusable=false};
 }
 ListBox BoxSegments(string[] labels,int selected,Action<int> changed){
  var list=new ListBox{Style=TryFindResource("Segments") as Style,SelectionMode=SelectionMode.Single,
   VerticalAlignment=VerticalAlignment.Center};
  foreach(string label in labels){
   var item=new ListBoxItem{Content=label,ToolTip=label};
   // A Ctrl-click on the active item must not clear the selection. Only a custom fan
   // curve can intentionally clear its preset through SelectedIndex.
   item.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
    if(item.IsSelected&&(Keyboard.Modifiers&ModifierKeys.Control)!=0){item.Focus();e.Handled=true;}
   };
   list.Items.Add(item);
  }
  list.SelectedIndex=selected;
  list.SelectionChanged+=delegate{if(list.SelectedIndex>=0)changed(list.SelectedIndex);};
  // UniformGrid has no intrinsic navigation axis. Always select on left/right, even at the ends.
  list.PreviewKeyDown+=delegate(object sender,KeyEventArgs args){
   if(args.Key==Key.Space&&(Keyboard.Modifiers&ModifierKeys.Control)!=0){args.Handled=true;return;}
   if(args.Key!=Key.Left&&args.Key!=Key.Right)return;
   int next=Math.Max(0,Math.Min(labels.Length-1,list.SelectedIndex+(args.Key==Key.Right?1:-1)));
   list.SelectedIndex=next;((ListBoxItem)list.Items[next]).Focus();args.Handled=true;
  };
  return list;
 }
 Border BoxCard(UIElement content){
  var card=new Border{Child=content,CornerRadius=new CornerRadius(16),Padding=new Thickness(18,16,18,16),
   BorderThickness=new Thickness(1),Margin=new Thickness(0,0,0,14)};
  card.SetResourceReference(Border.BackgroundProperty,"Card");
  card.SetResourceReference(Border.BorderBrushProperty,"CardLine");return card;
 }
 TextBlock BoxHeading(string title){
  var text=BoxText(title,16,"Text",true);text.Margin=new Thickness(0,0,0,12);return text;
 }
 Border BoxDivider(){
  var line=new Border{Height=1,Margin=new Thickness(0,12,0,12)};
  line.SetResourceReference(Border.BackgroundProperty,"Line");return line;
 }
 // Common WPF controls for toolbox pages. Use dynamic brushes so all open pages follow theme changes.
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
