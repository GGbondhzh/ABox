using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AWall {
public partial class MainWindow {
 readonly TextBlock[] homeMetrics=new TextBlock[4];
 readonly TextBlock[] sceneDescriptions=new TextBlock[4];
 ImageBrush homeArt;
 string homePreview;
 TextBlock homeTitle,homeState,homeDate;
 Button homeCards;
 Button homePause,homeNext;
 void UpdateHomeMetrics(string cpu,string memory,string gpu,string disk){
  var values=new[]{cpu,memory,gpu,disk};
  for(int i=0;i<homeMetrics.Length;i++)if(homeMetrics[i]!=null)homeMetrics[i].Text=values[i];
 }
 DockPanel HomeHeading(string text,string link,string target){
  var bar=new DockPanel{Margin=new Thickness(2,12,0,6)};
  var more=BoxButton(link+"  ›",delegate{GoToPage(target);});
  more.Style=TryFindResource("PlainButton") as Style;more.Margin=new Thickness(0);Fg(more,"Accent");
  DockPanel.SetDock(more,Dock.Right);bar.Children.Add(more);
  bar.Children.Add(BoxText(text,17,"Text",true));return bar;
 }
 Button HomeTile(FrameworkElement content,string title,Action click,int index){
  var b=BoxButton("",click);b.Content=content;b.Padding=new Thickness(14,14,14,14);
  b.SetResourceReference(BackgroundProperty,"Card");b.SetResourceReference(BorderBrushProperty,"CardLine");
  AutomationProperties.SetName(b,title);
  b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
  b.Margin=new Thickness(index==0?0:6,0,index==3?0:6,0);return b;
 }
 FrameworkElement BuildHome(){
  var page=new StackPanel();
  homeDate=BoxText("",13,"Muted");
  page.Children.Add(WallpaperBanner());
  var cards=new UniformGrid{Rows=1,Columns=4};
  var icons=new[]{"\uE950","\uE964","\uE7F4","\uEDA2"};
  var colors=new[]{"Accent","SceneFore","VideoFore","ImageFore"};
  var labels=new[]{"处理器","内存","显卡","硬盘温度"};
  for(int i=0;i<4;i++){
   var cell=new DockPanel();
   var icon=BoxGlyph(icons[i],21,colors[i]);icon.Margin=new Thickness(0,0,14,0);cell.Children.Add(icon);
   var reading=new StackPanel();reading.Children.Add(BoxText(labels[i],12,"Muted"));
   homeMetrics[i]=BoxText("—",21,"Text",true);reading.Children.Add(homeMetrics[i]);cell.Children.Add(reading);
   var segment=new Border{Child=cell,Padding=new Thickness(20,0,0,0),BorderThickness=new Thickness(i==0?0:1,0,0,0)};
   segment.SetResourceReference(Border.BorderBrushProperty,"Line");cards.Children.Add(segment);
  }
  homeCards=HomeTile(cards,"查看本机硬件监控",delegate{GoToPage("hardware");},0);
  homeCards.Margin=new Thickness(0);homeCards.Padding=new Thickness(0,15,0,15);
  homeCards.ToolTip="本机 · 硬件监控";homeCards.Visibility=showHomeMetrics?Visibility.Visible:Visibility.Collapsed;
  page.Children.Add(homeCards);
  page.Children.Add(HomeHeading("常用操作","系统工具","tools"));
  var quick=new UniformGrid{Rows=1,Columns=4};
  string[] targets={"lighting","fans","tools","icons"};
  var names=new[]{"灯光控制","风扇曲线","显示器亮度","切换桌面图标"};
  var symbols=new[]{"\uEA80","\uE9CA","\uE706","\uECA5"};
  var tones=new[]{"Image","Video","Web","Scene"};
  for(int i=0;i<4;i++){
   var line=new StackPanel{Orientation=Orientation.Horizontal};string dest=targets[i];
   var ico=BoxGlyph(symbols[i],17,tones[i]+"Fore");ico.HorizontalAlignment=HorizontalAlignment.Center;
   var pad=new Border{CornerRadius=new CornerRadius(9),Width=32,Height=32,Child=ico,Margin=new Thickness(0,0,10,0)};
   pad.SetResourceReference(Border.BackgroundProperty,tones[i]+"Back");
   line.Children.Add(pad);line.Children.Add(BoxText(names[i],13,"Text",true));
   quick.Children.Add(HomeTile(line,names[i],delegate{if(dest=="icons")Run("desktop.icons");else GoToPage(dest);},i));
  }
  page.Children.Add(quick);page.Children.Add(HomeHeading("快捷场景","编辑自动化","automation"));
  var scenes=new UniformGrid{Columns=4,Rows=1};
  for(int i=0;i<SceneRule.Ids.Length;i++){
   string name=SceneRule.Ids[i];var p=new StackPanel();var line=new DockPanel();
   var start=BoxGlyph("\uE768",13);DockPanel.SetDock(start,Dock.Right);line.Children.Add(start);
   line.Children.Add(BoxText(SceneRule.Names[i],14,"Text",true));p.Children.Add(line);
   var sub=sceneDescriptions[i]=BoxText("",12,"Muted");sub.TextTrimming=TextTrimming.CharacterEllipsis;
   sub.TextWrapping=TextWrapping.NoWrap;sub.Margin=new Thickness(0,6,0,0);p.Children.Add(sub);
   scenes.Children.Add(HomeTile(p,"运行"+SceneRule.Names[i]+"场景",delegate{ApplySceneFromUi(name);},i));
  }
  page.Children.Add(scenes);RefreshSceneLabels();
  return PageLayout("首页",PageScroll(page),null,homeDate);
 }
 // An abstract cover for the idle player. The drawing brush clips cleanly to the banner at any DPI.
 static DrawingBrush IdleCover(){
  var layers=new DrawingGroup();
  using(var dc=layers.Open()){
   dc.DrawRectangle(new LinearGradientBrush(Theme.Hex("#252973").Color,Theme.Hex("#9CE8FF").Color,15),null,new Rect(0,0,920,180));
   dc.DrawGeometry(new LinearGradientBrush(Theme.Hex("#7662EF").Color,Theme.Hex("#D0C3FF").Color,65),null,
    Geometry.Parse("M190,180 C460,160 460,35 590,43 C750,55 730,125 920,15 L920,180 Z"));
   dc.DrawGeometry(new LinearGradientBrush(Theme.Hex("#3536B7").Color,Theme.Hex("#67D8FF").Color,78),null,
    Geometry.Parse("M200,180 C435,105 557,200 746,44 Q780,15 851,0 L920,0 L920,180 Z"));
   dc.DrawGeometry(new LinearGradientBrush(Theme.Hex("#7FF4FF").Color,Theme.Hex("#0C58CD").Color,85),null,
    Geometry.Parse("M430,180 C656,45 790,171 920,45 L920,180 Z"));
  }
  return new DrawingBrush(layers){Stretch=Stretch.Fill};
 }
 FrameworkElement WallpaperBanner(){
  var banner=new Grid{Height=178,Margin=new Thickness(0,0,0,14)};
  var radius=new CornerRadius(17);
  banner.Children.Add(new Border{CornerRadius=radius,Background=IdleCover()});
  homeArt=new ImageBrush{Stretch=Stretch.UniformToFill};
  banner.Children.Add(new Border{CornerRadius=radius,Background=homeArt});
  banner.Children.Add(new Border{CornerRadius=radius,Background=new LinearGradientBrush(Color.FromArgb(205,10,18,50),Color.FromArgb(0,10,18,50),0)});
  var info=new StackPanel{Margin=new Thickness(24,0,24,0),VerticalAlignment=VerticalAlignment.Center};
  homeState=new TextBlock{Foreground=Brushes.White,FontSize=12,Opacity=.88};
  homeTitle=new TextBlock{FontSize=23,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,6,0,20)};
  info.Children.Add(homeState);info.Children.Add(homeTitle);
  var actions=new StackPanel{Orientation=Orientation.Horizontal};
  var open=BoxButton("打开壁纸库",delegate{GoToPage("wallpaper");});
  open.Background=Brushes.White;open.Foreground=Theme.Hex("#18223D");open.FontWeight=FontWeights.SemiBold;
  homePause=BoxButton("暂停",delegate{Run("wallpaper.toggle-pause");});
  homeNext=BoxButton("下一张",delegate{Run("wallpaper.next");});
  foreach(var btn in new[]{open,homePause,homeNext}){btn.Margin=new Thickness(0,0,10,0);btn.MinHeight=34;actions.Children.Add(btn);}
  info.Children.Add(actions);banner.Children.Add(info);
  return banner;
 }
 void RefreshHomeWallpaper(){
  if(homeTitle==null || activePage!="home" || (!IsVisible&&!testMode))return;
  homeDate.Text=DateTime.Today.ToString("M 月 d 日   dddd",System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));
  var item=current;
  homeTitle.Text=item==null?"从素材库选择一张壁纸":NowTitle();
  homeState.Text=(item==null?"壁纸":wallpaper.Loading?"正在载入":wallpaper.Paused?"已暂停":"正在播放")+"   ·   "+items.Count+" 项素材";
  homePause.Visibility=homeNext.Visibility=item==null?Visibility.Collapsed:Visibility.Visible;
  homePause.Content=wallpaper.Paused?"继续":"暂停";
  homeNext.IsEnabled=item!=null&&wallpaper.RotationCandidates().Count>1;
  string source=item==null?null:item.Preview;
  if(source!=homePreview){homePreview=source;homeArt.ImageSource=Item.LoadImage(source,1080);}
 }
}
}
