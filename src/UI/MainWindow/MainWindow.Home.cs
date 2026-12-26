using System;
using System.Windows;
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
 UniformGrid homeCards;
 Button homePause,homeNext;
 void UpdateHomeMetrics(string cpu,string memory,string gpu,string disk){
  var values=new[]{cpu,memory,gpu,disk};
  for(int i=0;i<homeMetrics.Length;i++)if(homeMetrics[i]!=null)homeMetrics[i].Text=values[i];
 }
 DockPanel HomeHeading(string text,string link,string target){
  var bar=new DockPanel{Margin=new Thickness(0,6,0,10)};
  var more=BoxButton(link+"  ›",delegate{GoToPage(target);});
  more.Style=TryFindResource("PlainButton") as Style;more.Margin=new Thickness(0);Fg(more,"Accent");
  DockPanel.SetDock(more,Dock.Right);bar.Children.Add(more);
  bar.Children.Add(BoxText(text,17,"Text",true));return bar;
 }
 Button HomeTile(FrameworkElement content,Action click,int index){
  var b=BoxButton("",click);b.Content=content;b.Padding=new Thickness(15,13,15,14);
  b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
  b.Margin=new Thickness(index==0?0:6,0,index==3?0:6,0);return b;
 }
 FrameworkElement BuildHome(){
  var page=new StackPanel();
  var head=new DockPanel{Margin=new Thickness(0,0,0,16)};
  homeDate=BoxText("",13,"Muted");
  DockPanel.SetDock(homeDate,Dock.Right);head.Children.Add(homeDate);head.Children.Add(BoxText("首页",24,"Text",true));page.Children.Add(head);
  var cards=homeCards=new UniformGrid{Rows=1,Columns=4,Margin=new Thickness(0,0,0,18),Visibility=showHomeMetrics?Visibility.Visible:Visibility.Collapsed};
  var icons=new[]{"\uE950","\uE964","\uE7F4","\uEDA2"};
  var labels=new[]{"处理器","内存","显卡","硬盘温度"};
  for(int i=0;i<4;i++){
   var cell=new StackPanel();var row=new StackPanel{Orientation=Orientation.Horizontal};
   var icon=BoxGlyph(icons[i],16);icon.Margin=new Thickness(0,0,8,0);
   row.Children.Add(icon);row.Children.Add(BoxText(labels[i],13,"Muted"));cell.Children.Add(row);
   homeMetrics[i]=BoxText("—",23,"Text",true);homeMetrics[i].Margin=new Thickness(0,6,0,0);cell.Children.Add(homeMetrics[i]);
   var b=HomeTile(cell,delegate{GoToPage("hardware");},i);
   b.ToolTip="查看硬件监控";cards.Children.Add(b);
  }
  page.Children.Add(cards);
  page.Children.Add(WallpaperBanner());
  page.Children.Add(HomeHeading("常用操作","系统工具","tools"));
  var quick=new UniformGrid{Rows=1,Columns=4,Margin=new Thickness(0,0,0,12)};
  string[] targets={"lighting","fans","tools","icons"};
  var names=new[]{"灯光控制","风扇曲线","显示器亮度","切换桌面图标"};
  for(int i=0;i<4;i++){
   var line=new StackPanel{Orientation=Orientation.Horizontal};string dest=targets[i];
   var ico=BoxGlyph(i==3?"\uECA5":i==2?"\uE706":PageIcons[i+3]);ico.Margin=new Thickness(0,0,10,0);
   line.Children.Add(ico);line.Children.Add(BoxText(names[i],13,"Text",true));
   quick.Children.Add(HomeTile(line,delegate{if(dest=="icons")Run("desktop.icons");else GoToPage(dest);},i));
  }
  page.Children.Add(quick);page.Children.Add(HomeHeading("快捷场景","编辑自动化","automation"));
  var scenes=new UniformGrid{Columns=4,Rows=1};
  for(int i=0;i<SceneRule.Ids.Length;i++){
   string name=SceneRule.Ids[i];var p=new StackPanel();var line=new DockPanel();
   var start=BoxGlyph("\uE768",13);DockPanel.SetDock(start,Dock.Right);line.Children.Add(start);
   line.Children.Add(BoxText(SceneRule.Names[i],14,"Text",true));p.Children.Add(line);
   var sub=sceneDescriptions[i]=BoxText("",12,"Muted");sub.TextTrimming=TextTrimming.CharacterEllipsis;
   sub.TextWrapping=TextWrapping.NoWrap;sub.Margin=new Thickness(0,6,0,0);p.Children.Add(sub);
   scenes.Children.Add(HomeTile(p,delegate{ApplySceneFromUi(name);},i));
  }
  page.Children.Add(scenes);RefreshSceneLabels();
  return page;
 }
 FrameworkElement WallpaperBanner(){
  var banner=new Grid{Height=178,Margin=new Thickness(0,0,0,10)};
  var radius=new CornerRadius(12);
  var art=new LinearGradientBrush(Colors.MidnightBlue,Colors.Teal,18);
  art.GradientStops.Add(new GradientStop(Color.FromRgb(54,95,196),.54));
  banner.Children.Add(new Border{CornerRadius=radius,Background=art});
  // Vector ribbons remain sharp at any DPI, including when no wallpaper has a cover.
  var motif=new Viewbox{Stretch=Stretch.Fill,Margin=new Thickness(0,0,0,0)};
  var curves=new Canvas{Width=920,Height=178,ClipToBounds=true};
  for(int i=0;i<22;i++){
   var curve=new PathGeometry();var line=new PathFigure{StartPoint=new Point(140,193+i*2)};
   line.Segments.Add(new BezierSegment(new Point(565,178-i*4),new Point(510,-55+i*8),new Point(737,55+i*5),true));
   line.Segments.Add(new BezierSegment(new Point(809,88+i*4),new Point(866,56+i*6),new Point(925,21+i*6),true));
   curve.Figures.Add(line);
   curves.Children.Add(new System.Windows.Shapes.Path{Data=curve,Stroke=Brushes.LightCyan,StrokeThickness=1.4,Opacity=.38-i*.011});
  }
  motif.Child=curves;banner.Children.Add(motif);
  homeArt=new ImageBrush{Stretch=Stretch.UniformToFill};
  banner.Children.Add(new Border{CornerRadius=radius,Background=homeArt});
  banner.Children.Add(new Border{CornerRadius=radius,Background=new LinearGradientBrush(Color.FromArgb(217,12,25,58),Color.FromArgb(18,12,25,58),0)});
  var info=new StackPanel{Margin=new Thickness(24,0,24,0),VerticalAlignment=VerticalAlignment.Center};
  homeState=new TextBlock{Foreground=Brushes.White,FontSize=12,Opacity=.88};
  homeTitle=new TextBlock{FontSize=23,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,6,0,20)};
  info.Children.Add(homeState);info.Children.Add(homeTitle);
  var actions=new StackPanel{Orientation=Orientation.Horizontal};
  var open=BoxButton("打开壁纸库",delegate{GoToPage("wallpaper");},true);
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
  homeState.Text="壁纸   /   "+(item==null?"未播放":wallpaper.Loading?"载入中":wallpaper.Paused?"已暂停":"播放中")+"   ·   "+items.Count+" 项素材";
  homePause.Content=wallpaper.Paused?"继续":"暂停";homePause.IsEnabled=item!=null;
  homeNext.IsEnabled=item!=null&&wallpaper.RotationCandidates().Count>1;
  string source=item==null?null:item.Preview;
  if(source!=homePreview){homePreview=source;homeArt.ImageSource=Item.LoadImage(source,1080);}
 }
}
}
