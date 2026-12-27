using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace AWall {
// One drawing for the whole map. Hit testing runs from the innermost rectangle outwards.
internal sealed class SpaceMap : FrameworkElement {
 static readonly Typeface Normal=new Typeface("Microsoft YaHei UI");
 static readonly Typeface Bold=new Typeface(Normal.FontFamily,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
 static readonly Brush Ink=Theme.Hex("#17283B");
 static readonly Brush[] Folder={Ramp("#FFE1A9","#E8A952"),Ramp("#FFEBBF","#F0B967"),Ramp("#FFE0A4","#EFB362")};
 static readonly Brush[] File={Ramp("#B6E6FE","#72B9EF"),Ramp("#B2DAFF","#7CAAE5"),Ramp("#B6E9F4","#72C3DC")};
 static readonly Brush[] Tags={Ramp("#E4E9F0","#B6C3D1"),Ramp("#FFB8B3","#F17370"),Ramp("#FFF68A","#E7C345"),
  Ramp("#B7F4BA","#60CE8A"),Ramp("#9CB6FF","#698AEB")};
 static readonly Pen Edge=new Pen(Theme.Hex("#56334451"),1),FocusLine=new Pen(Theme.Hex("#124CB4"),2.5);
 static Brush Ramp(string top,string bottom){
  var brush=new LinearGradientBrush(Theme.Hex(top).Color,Theme.Hex(bottom).Color,90);
  brush.Freeze();return brush;
 }
 readonly Dictionary<string,int> tags;
 List<SpaceTile> tiles=new List<SpaceTile>();
 DiskEntry root,selected,expanded,hover,firstClick;
 DrawingGroup picture;
 int depth=3;
 bool logical;
 public Action<DiskEntry,bool> Pick;
 public Action<DiskEntry> Menu;
 public Action<int> Navigate;
 public DiskEntry Hover {get{return hover;}}
 public SpaceMap(Dictionary<string,int> marks){
  tags=marks;Focusable=true;ClipToBounds=true;Cursor=Cursors.Hand;
  AutomationProperties.SetName(this,"磁盘占用矩形图");
 }
 public void Show(DiskEntry dir,int levels,bool byLength){
  root=dir;depth=levels;logical=byLength;
  selected=expanded=firstClick=hover=null;ToolTip=null;tiles.Clear();
  Redraw();
 }
 public void Redraw(){picture=null;InvalidateVisual();}
 public void Select(DiskEntry entry){
  selected=entry;
  if(entry!=null&&entry.Folder&&entry!=expanded){expanded=entry;picture=null;}
  InvalidateVisual();
 }
 protected override void OnRenderSizeChanged(SizeChangedInfo size){base.OnRenderSizeChanged(size);Redraw();}
 static Rect Bounds(SpaceTile tile){
  return new Rect(tile.X+0.65,tile.Y+0.65,Math.Max(0,tile.Width-1.3),Math.Max(0,tile.Height-1.3));
 }
 static void Label(DrawingContext dc,string text,Rect box,double size,bool bold,bool center){
  if(box.Width<19||box.Height<14)return;
  var line=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,bold?Bold:Normal,size,Ink,1){
   MaxTextWidth=box.Width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis,
   TextAlignment=center?TextAlignment.Center:TextAlignment.Left};
  dc.DrawText(line,new Point(box.Left,box.Top+(box.Height-line.Height)/2));
 }
 void DrawTile(DrawingContext dc,SpaceTile tile){
  var rect=Bounds(tile);if(rect.Width<0.5||rect.Height<0.5)return;
  var entry=tile.Entry;
  int tag;
  Brush brush=entry.GroupStart>=0?Tags[0]:tags.TryGetValue(entry.FullName,out tag)?Tags[tag]:
   entry.Folder?Folder[tile.Level%3]:File[Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(entry.FullName)%3)];
  dc.DrawRoundedRectangle(brush,Edge,rect,3,3);
  if(rect.Width<31||rect.Height<16)return;
  var box=new Rect(rect.X+4,rect.Y,rect.Width-8,tile.Open?19:rect.Height);
  string size=entry.Size(logical);
  if(tile.Open){
   double reserve=box.Width>=137?78:0;
   if(reserve>0)Label(dc,size,new Rect(box.Right-reserve,box.Y,reserve,19),11,false,true);
   box.Width-=reserve;
   Label(dc,entry.Name,box,12,true,false);
  }else if(box.Height>=40&&box.Width>=51){
   double font=box.Height>75&&box.Width>138?14:12;
   Label(dc,entry.Name,new Rect(box.X,box.Y+box.Height/2-20,box.Width,20),font,true,true);
   Label(dc,size,new Rect(box.X,box.Y+box.Height/2,box.Width,19),12,false,true);
  }else Label(dc,entry.Name,box,11,false,true);
 }
 protected override void OnRender(DrawingContext dc){
  dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
  if(picture==null){
   picture=new DrawingGroup();tiles.Clear();
   using(var draw=picture.Open()){
    if(root!=null&&root.Bytes(logical)>0){
     tiles=SpaceTile.Tree(root,ActualWidth,ActualHeight,depth,logical,expanded).ToList();
     foreach(var tile in tiles)DrawTile(draw,tile);
    }
   }
   picture.Freeze();
  }
  dc.DrawDrawing(picture);
  foreach(var tile in tiles){
   bool active=tile.Entry==selected;
   if(!active&&tile.Entry!=hover)continue;
   var box=Bounds(tile);
   if(box.Width<4||box.Height<4)continue;
   box.Inflate(-1,-1);
   dc.DrawRoundedRectangle(null,active?FocusLine:new Pen(Brushes.White,2),box,3,3);
  }
 }
 DiskEntry Hit(Point p){
  for(int i=tiles.Count-1;i>=0;i--)if(Bounds(tiles[i]).Contains(p))return tiles[i].Entry;
  return null;
 }
 protected override void OnMouseMove(MouseEventArgs e){
  var target=Hit(e.GetPosition(this));
  if(target==hover)return;
  hover=target;
  if(target==null)ToolTip=null;
  else if(target.GroupStart>=0)ToolTip="较小项目合计 "+target.Size(logical)+"，单击查看列表。";
  else{
   string ratio=(100.0*target.Bytes(logical)/root.Bytes(logical)).ToString("0.##")+"%";
   ToolTip=target.FullName+"\n分配空间 "+target.Allocated+"   ·   逻辑大小 "+target.Logical+"   ·   占当前视图 "+ratio+
    (target.Folder?"\n单击展开，双击放大。":"\n"+new DateTime(target.WriteTime,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm")+" 修改　·　右键标记或定位");
  }
  InvalidateVisual();
 }
 protected override void OnMouseLeave(MouseEventArgs e){hover=null;ToolTip=null;InvalidateVisual();}
 protected override void OnMouseDown(MouseButtonEventArgs e){
  Focus();
  if(e.ChangedButton==MouseButton.XButton1||e.ChangedButton==MouseButton.XButton2){
   Navigate(e.ChangedButton==MouseButton.XButton1?-1:1);e.Handled=true;return;
  }
  // The first click can expose another tile or a narrow gap under the pointer.
  if(e.ChangedButton==MouseButton.Left&&e.ClickCount==2&&firstClick!=null){
   Pick(firstClick,true);e.Handled=true;return;
  }
  var item=Hit(e.GetPosition(this));
  if(item==null)return;
  if(e.ChangedButton==MouseButton.Right){Menu(item);e.Handled=true;}
  if(e.ChangedButton!=MouseButton.Left)return;
  firstClick=item;Pick(item,false);
  e.Handled=true;
 }
}
}
