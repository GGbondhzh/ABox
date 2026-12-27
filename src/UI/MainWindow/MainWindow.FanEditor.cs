using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AWall {
public partial class MainWindow {
 sealed class FanLine {
  public int Channel;
  public string Label,Color,Ports;
  public TextBox[] Fields;
 }
 FanLine[] fanLines=new FanLine[0];
 Grid fanTable;
 TextBlock fanPreset,fanEditorHint;
 Canvas fanGraph;
 FanApproval[] fanShown;
 int shownSelection;
 int fanDragPoint,fanDragStart;
 double fanDragY;
 FanLine fanDrag;
 bool fanChanged;
 const int FanAxisFloor=FanCurve.Minimum/20*20;
 double FanPixelsPerPercent {get{return (fanGraph.Height-40)/(100-FanAxisFloor);}}
 double FanPointY(int duty){return fanGraph.Height-28-(duty-FanAxisFloor)*FanPixelsPerPercent;}
 bool FanModeSelectable {get{return fanBoard&&fanAttempt==null&&(!fanClient.Busy||fanClient.Running);}}
 bool FanEditable {get{return FanModeSelectable&&fanSettings.Mode=="custom";}}
 static readonly string[] FanColors={"Accent","SceneFore","VideoFore"};
 static readonly string[] ExtraFanColors={"ImageFore","WebFore","Text"};
 static readonly string[] FanKinds={"CPU","水泵","系统"};
 FrameworkElement FanEditor(){
  var panel=new StackPanel();
  var head=new DockPanel{Margin=new Thickness(0,0,0,10)};
  fanPreset=BoxHeading("");fanPreset.Margin=new Thickness(0,0,16,0);
  head.Children.Add(fanPreset);
  fanEditorHint=BoxText("",12,"Muted");fanEditorHint.TextAlignment=TextAlignment.Right;
  head.Children.Add(fanEditorHint);panel.Children.Add(head);
  var chart=new Grid();
  chart.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.25,GridUnitType.Star)});
  chart.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=284});
  fanGraph=new Canvas{Height=164,Margin=new Thickness(0,0,20,0),ClipToBounds=true,Background=Brushes.Transparent,Focusable=true};
  fanGraph.SizeChanged+=delegate{DrawFans();};
  fanGraph.MouseMove+=delegate(object sender,MouseEventArgs e){
   if(fanDrag!=null&&fanGraph.IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)
    MoveFanPoint(e.GetPosition(fanGraph).Y);
  };
  fanGraph.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
   if(!fanGraph.IsMouseCaptured)return;
   MoveFanPoint(e.GetPosition(fanGraph).Y);
   fanGraph.ReleaseMouseCapture();
  };
  fanGraph.LostMouseCapture+=delegate{FinishFanDrag();};
  chart.Children.Add(fanGraph);
  fanTable=new Grid{VerticalAlignment=VerticalAlignment.Center};
  Grid.SetColumn(fanTable,1);chart.Children.Add(fanTable);
  panel.Children.Add(chart);
  return panel;
 }
 void MoveFanPoint(double y){
  if(!FanEditable||fanDrag==null)return;
  int value=fanDragStart+(int)Math.Round((fanDragY-y)/FanPixelsPerPercent);
  if(!fanSettings.Edit(fanDrag.Channel,fanDragPoint,value))return;
  fanChanged=true;fanDraft=fanSettings.Draft;
  QueueFanDraft();
  ShowFanDraft();
 }
 void FinishFanDrag(){
  fanDrag=null;
  if(!fanChanged){RefreshFanEditor();return;}
  fanChanged=false;
  UpdateFanDraft();
 }
 void EditFanNumber(FanLine line,int point,bool commit){
  if(fanSync||!FanEditable||!fanLines.Contains(line))return;
  var field=line.Fields[point];
  int value;
  if(Int32.TryParse(field.Text,out value)&&value>=FanCurve.MinimumFor(line.Channel)&&value<=100&&
     fanSettings.Edit(line.Channel,point,value))UpdateFanDraft(true);
  if(commit)field.Text=fanSettings.For(line.Channel)[point].ToString();
 }
 TextBox FanNumber(FanLine line,int point){
  var field=new TextBox{Style=TryFindResource("Field") as Style,Margin=new Thickness(3,3,3,3),
   Padding=new Thickness(2,3,2,3),MaxLength=3,TextAlignment=TextAlignment.Center,IsUndoEnabled=false,FontSize=13};
  field.SetResourceReference(Control.ForegroundProperty,line.Color);
  AutomationProperties.SetName(field,line.Label+" "+FanCurve.Degrees[point]+" °C 占空比百分数");
  field.GotKeyboardFocus+=delegate{field.SelectAll();};
  field.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
   if(!field.IsKeyboardFocusWithin){field.Focus();e.Handled=true;}
  };
  field.TextChanged+=delegate{EditFanNumber(line,point,false);};
  field.LostKeyboardFocus+=delegate{EditFanNumber(line,point,true);};
  field.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
   if(!FanEditable)return;
   if(e.Key==Key.Up||e.Key==Key.Down)
    field.Text=(fanSettings.For(line.Channel)[point]+(e.Key==Key.Up?1:-1)).ToString();
   else if(e.Key!=Key.Enter&&e.Key!=Key.Escape)return;
   EditFanNumber(line,point,true);field.SelectAll();e.Handled=true;
  };
  return field;
 }
 void FanCell(FrameworkElement cell,int row,int col){
  Grid.SetRow(cell,row);Grid.SetColumn(cell,col);fanTable.Children.Add(cell);
 }
 void BuildFanTable(int[] channels){
  bool custom=fanSettings.Mode=="custom";
  var groups=channels.GroupBy(ch=>new{Kind=FanSettings.Kind(ch),Points=fanSettings.For(ch).ToString()})
   .OrderBy(g=>g.Key.Kind).ToArray();
  int extra=0;
  fanLines=groups.Select(g=>{
   int kind=g.Key.Kind;
   bool split=groups.Count(h=>h.Key.Kind==kind)>1;
   string label=!split?FanKinds[kind]:g.Count()==1?fanLayout.Find(g.First()).Name:FanKinds[kind]+" × "+g.Count();
   return new FanLine{
    Channel=g.First(),Label=label,Fields=new TextBox[custom?3:0],
    Color=groups.First(h=>h.Key.Kind==kind)==g?FanColors[kind]:ExtraFanColors[extra++%ExtraFanColors.Length],
    Ports=String.Join("、",g.Select(ch=>fanLayout.Find(ch).Name))
   };
  }).ToArray();
  fanTable.Children.Clear();fanTable.RowDefinitions.Clear();fanTable.ColumnDefinitions.Clear();
  fanTable.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
  for(int i=0;i<=fanLines.Length;i++)fanTable.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
  FanCell(BoxText("PWM %",12,"Muted"),0,0);
  for(int i=0;i<4;i++){
   fanTable.ColumnDefinitions.Add(new ColumnDefinition());
   var temp=BoxText(FanCurve.Degrees[i]+" °C",12,"Muted");
   temp.TextAlignment=TextAlignment.Center;temp.Margin=new Thickness(0,0,0,5);FanCell(temp,0,i+1);
  }
  for(int r=0;r<fanLines.Length;r++){
   var line=fanLines[r];
   var name=BoxText("●  "+line.Label,12,line.Color,true);name.ToolTip=line.Ports;
   name.Margin=new Thickness(0,0,9,0);FanCell(name,r+1,0);
   for(int i=0;i<line.Fields.Length;i++)FanCell(line.Fields[i]=FanNumber(line,i),r+1,i+1);
   var curve=fanSettings.For(line.Channel);
   for(int i=line.Fields.Length;i<4;i++){
    var value=BoxText(curve[i].ToString(),13,i==3?"Muted":line.Color,true);
    value.TextAlignment=TextAlignment.Center;value.Margin=new Thickness(3,8,3,8);
    value.ToolTip=i==3?"85 °C 固定全速":line.Ports;FanCell(value,r+1,i+1);
   }
  }
 }
 void ShowFanDraft(){
  if(fanGraph==null)return;
  fanSync=true;
  try{
   fanChoices.SelectedIndex=Array.IndexOf(FanProfiles,fanDraft.Name);
   var active=fanClient.Active;
   int[] channels=active!=null?active.Select(a=>a.Channel).ToArray():
    fanLayout.Ports.Select(fanSettings.Role).Where(ch=>ch!=0&&!fanSettings.FixedPump(ch)).ToArray();
   if(fanSettings.Selected!=0)channels=channels.Where(ch=>ch==fanSettings.Selected).ToArray();
   bool changedGroup=(active==null)!=(fanShown==null)||shownSelection!=fanSettings.Selected;
   fanShown=active;shownSelection=fanSettings.Selected;
   if(fanSettings.Mode!="custom"||fanDrag==null&&(changedGroup||!fanTable.IsKeyboardFocusWithin))BuildFanTable(channels);
   foreach(var line in fanLines){
    if(line.Fields.Length==0)continue;
    var curve=fanSettings.For(line.Channel);
    for(int i=0;i<line.Fields.Length;i++){
     var field=line.Fields[i];
     if(!field.IsKeyboardFocusWithin)field.Text=curve[i].ToString();
     int min=i==0?FanCurve.MinimumFor(line.Channel):curve[i-1];
     field.ToolTip=line.Ports+" · "+min+"%–"+curve[i+1]+"%\n曲线随温度持平或上升，降速可从 35 °C 开始调整。";
    }
   }
   RefreshFanEditor();
   DrawFans();
  }finally{fanSync=false;}
 }
 void RefreshFanEditor(){
  fanChoices.IsEnabled=FanModeSelectable&&fanDrag==null;
  fanTable.IsEnabled=fanGraph.IsEnabled=FanModeSelectable;
  fanGraph.Focusable=FanEditable;
  var selected=fanLayout.Find(fanSettings.Selected);
  fanPreset.Text=(selected==null?"":selected.Name+" · ")+FanName()+" · "+
   (fanChanged?"编辑中":fanClient.Pending?"正在应用":fanClient.Running?"当前方案":fanClient.Busy?"调速中":"方案预览");
  fanEditorHint.Text=!FanModeSelectable?"校准或停用期间暂不可编辑":
   !FanEditable?"预设曲线只读，切换到自定义可编辑":
   fanClient.Running?"拖动或输入后实时应用，85 °C 固定全速":"拖动曲线点或修改数字，85 °C 固定全速";
 }
 void DrawFans(){
  if(fanGraph==null||fanGraph.ActualWidth<100)return;
  fanGraph.Children.Clear();
  Func<double,double> x=t=>42+(fanGraph.ActualWidth-58)*(t-30)/60;
  for(int level=FanAxisFloor;level<=100;level+=20){
   var label=BoxText(level+"%",12,"Muted");Canvas.SetTop(label,FanPointY(level)-8);fanGraph.Children.Add(label);
   var rule=new Line{X1=x(30),X2=x(90),Y1=FanPointY(level),Y2=FanPointY(level),StrokeThickness=1};
   rule.SetResourceReference(Shape.StrokeProperty,"Line");fanGraph.Children.Add(rule);
  }
  foreach(int t in FanCurve.Degrees){
   var label=BoxText(t+" °C",12,"Muted");label.Width=50;label.TextAlignment=TextAlignment.Center;
   Canvas.SetLeft(label,x(t)-25);Canvas.SetTop(label,FanPointY(FanAxisFloor)+8);fanGraph.Children.Add(label);
  }
  foreach(var line in fanLines){
   // Acknowledgements can lag a drag or keystroke. The editor always shows the latest request.
   var curve=fanSettings.For(line.Channel);
   var plot=new Polyline{StrokeThickness=2.4,StrokeLineJoin=PenLineJoin.Round,ToolTip=line.Ports};
   plot.SetResourceReference(Shape.StrokeProperty,line.Color);
   plot.Points.Add(new Point(x(30),FanPointY(curve[0])));
   for(int i=0;i<4;i++)plot.Points.Add(new Point(x(FanCurve.Degrees[i]),FanPointY(curve[i])));
   plot.Points.Add(new Point(x(90),FanPointY(100)));fanGraph.Children.Add(plot);
   for(int i=0;i<4;i++){
    int point=i,t=FanCurve.Degrees[i];
    var dot=new Ellipse{Width=11,Height=11,StrokeThickness=2,ToolTip=line.Label+" · "+t+" °C · "+curve[i]+"%"};
    dot.SetResourceReference(Shape.FillProperty,"Card");dot.SetResourceReference(Shape.StrokeProperty,line.Color);
    if(i<3&&fanSettings.Mode=="custom"){
     dot.Cursor=Cursors.SizeNS;
     dot.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
      if(!FanEditable)return;
      fanGraph.Focus();
      if(!fanGraph.CaptureMouse())return;
      fanDrag=line;fanDragPoint=point;fanDragStart=curve[point];fanDragY=e.GetPosition(fanGraph).Y;e.Handled=true;
      RefreshFanEditor();
     };
    }
    Canvas.SetLeft(dot,x(t)-5.5);Canvas.SetTop(dot,FanPointY(curve[i])-5.5);Panel.SetZIndex(dot,1);fanGraph.Children.Add(dot);
   }
  }
 }
}
}
