using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 DispatcherTimer hardwareTimer;
 bool hardwareVisible;
 TextBlock hardwareTime;
 StackPanel hardwareDetails;
 HardwareTable devices,storage;
 readonly List<HardwareMetric> hardwareMetrics=new List<HardwareMetric>();
 readonly List<Button> sensorButtons=new List<Button>();
 readonly List<TextBlock> sensorHints=new List<TextBlock>();

 FrameworkElement SensorConnection(){
  var row=new DockPanel();
  var icon=BoxGlyph("\uE9D9",21);icon.Margin=new Thickness(0,0,14,0);row.Children.Add(icon);
  var button=BoxButton("连接",delegate{StartMonitoring(true);});
  AutomationProperties.SetName(button,"连接主板传感器");
  button.MinWidth=76;
  button.Margin=new Thickness(10,0,0,0);
  DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);sensorButtons.Add(button);
  var info=new StackPanel();
  info.Children.Add(BoxText("主板传感器",14,"Text",true));
  var hint=BoxText("",12,"Muted");hint.Margin=new Thickness(0,3,0,0);
  sensorHints.Add(hint);info.Children.Add(hint);row.Children.Add(info);
  RefreshSensorConnection();return BoxCard(row);
 }
 void RefreshSensorConnection(){
  if(sensorButtons.Count==0)return;
  var active=SensorLink.Active;
  string missing=active||sensorInstalled?null:SensorLink.Missing();
  string note=sensorSetupBusy?"正在配置只读服务…":
   SensorLink.Connecting?(SensorLink.UsingService?"正在连接只读服务…":"等待 Windows 授权和传感器响应…"):
   active?(SensorLink.UsingService?"只读服务已连接":"已临时连接")+"，退出 ABox 后停止监控。":
   fanClient.Busy?"风扇控制期间由风扇助手提供读数。":
   (SensorLink.LastError??missing??(sensorInstalled?"连接后可读取处理器温度、主板温度和风扇转速。":"需要管理员授权才能临时读取温度和风扇转速。"));
  bool showConnect=!active&&!sensorSetupBusy&&!fanClient.Busy;
  foreach(var button in sensorButtons){
   button.Visibility=showConnect?Visibility.Visible:Visibility.Collapsed;
   button.IsEnabled=showConnect&&!testMode&&missing==null;
  }
  foreach(var hint in sensorHints)hint.Text=note;
 }

 void RegisterHardwareCommands(){
  commands.Register("hardware.status","hardware.status","读取处理器、内存、显卡、磁盘和风扇状态",a=>HardwareSampler.Status("status"));
  commands.Register("hardware.temperature","hardware.temperature","读取可用的硬件温度，单位为摄氏度",a=>HardwareSampler.Status("temperature"));
  commands.Register("hardware.history","hardware.history","读取最近 31 次硬件采样",a=>HardwareSampler.Status("history"));
 }
 void HardwareVisible(bool on){
  if(on==hardwareVisible)return;
  hardwareVisible=on;
  if(!on){
   HardwareSampler.Changed-=HardwareChanged;
   if(hardwareTimer!=null)hardwareTimer.Stop();
   return;
  }
  if(hardwareTimer==null){
   hardwareTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(2)};
   hardwareTimer.Tick+=delegate{HardwareSampler.Request();};
  }
  HardwareSampler.Changed+=HardwareChanged;
  hardwareTimer.Start();
  HardwareSampler.Request();
  RenderHardware();
 }
 void StopHardware(){HardwareVisible(false);}
 void HardwareChanged(){
  if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
   if(hardwareVisible)RenderHardware();
  }));
 }

 // Show the latest reading alongside the history, even on the first sample.
 sealed class HardwareMetric : StackPanel {
  readonly TextBlock number;
  readonly Path arc;
  readonly HardwareTrend trend;
  public HardwareMetric(MainWindow window,string label,string glyph,string color){
   var header=new DockPanel();
   var dial=new Grid{Width=44,Height=44,Margin=new Thickness(0,0,12,0)};
   var track=new Ellipse{StrokeThickness=4,Opacity=.13};
   track.SetResourceReference(Shape.StrokeProperty,color);dial.Children.Add(track);
   arc=new Path{StrokeThickness=4,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
   arc.SetResourceReference(Shape.StrokeProperty,color);dial.Children.Add(arc);
   var icon=window.BoxGlyph(glyph,17,color);icon.HorizontalAlignment=HorizontalAlignment.Center;
   dial.Children.Add(icon);header.Children.Add(dial);
   var values=new StackPanel();
   var title=window.BoxText(label,13,"Muted",true);values.Children.Add(title);
   number=window.BoxText("—",24,"Text",true);AutomationProperties.SetLabeledBy(number,title);
   values.Children.Add(number);header.Children.Add(values);
   Children.Add(header);
   trend=new HardwareTrend(color);Children.Add(trend);
  }
  public void Update(double? value,double?[] history){
   number.Text=HardwareSampler.Percent(value);
   if(!value.HasValue||value<=0)arc.Data=null;
   else if(value>=100)arc.Data=new EllipseGeometry(new Point(22,22),20,20);
   else{
    double angle=value.Value*Math.PI/50;
    var end=new Point(22+20*Math.Sin(angle),22-20*Math.Cos(angle));
    var segment=new ArcSegment(end,new Size(20,20),0,value>50,SweepDirection.Clockwise,true);
    arc.Data=new PathGeometry(new[]{new PathFigure(new Point(22,2),new[]{segment},false)});
   }
   trend.Values=history;trend.InvalidateVisual();
  }
 }
 // Keep the same 0–100% scale across all charts. Missing readings leave a gap.
 sealed class HardwareTrend : FrameworkElement {
  static readonly DependencyProperty Ink=DependencyProperty.Register("Ink",typeof(SolidColorBrush),typeof(HardwareTrend),
   new FrameworkPropertyMetadata(Brushes.Transparent,FrameworkPropertyMetadataOptions.AffectsRender));
  static readonly DependencyProperty GridLine=DependencyProperty.Register("GridLine",typeof(Brush),typeof(HardwareTrend),
   new FrameworkPropertyMetadata(Brushes.Transparent,FrameworkPropertyMetadataOptions.AffectsRender));
  public double?[] Values;
  public HardwareTrend(string key){
   SetResourceReference(Ink,key);SetResourceReference(GridLine,"Line");
   Height=40;Margin=new Thickness(0,10,0,0);
   ToolTip="最近 31 次使用率，范围为 0–100%";
  }
  protected override void OnRender(DrawingContext dc){
   dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
   var grid=new Pen((Brush)GetValue(GridLine),1);
   var brush=(SolidColorBrush)GetValue(Ink);
   var pen=new Pen(brush,2){LineJoin=PenLineJoin.Round};
   double width=Math.Max(0,ActualWidth-6),height=Math.Max(0,ActualHeight-6);
   for(int i=0;i<=2;i++)dc.DrawLine(grid,new Point(3,3+height*i/2),new Point(width+3,3+height*i/2));
   if(Values==null)return;
   var fill=new LinearGradientBrush(brush.Color,Color.FromArgb(0,brush.Color.R,brush.Color.G,brush.Color.B),90){Opacity=.20};
   var graph=new StreamGeometry();
   using(var path=graph.Open()){
    for(int i=0;i<Values.Length;i++){
     if(!Values[i].HasValue)continue;
     var last=new Point(3+width*(31+i-Values.Length)/30,3+height*(1-Values[i].Value/100));
     if(i==0||!Values[i-1].HasValue)path.BeginFigure(new Point(last.X,3+height),true,false);
     path.LineTo(last,i>0&&Values[i-1].HasValue,false);
     if(i+1==Values.Length||!Values[i+1].HasValue){
      path.LineTo(new Point(last.X,3+height),false,false);
      dc.DrawEllipse(brush,null,last,2.5,2.5);
     }
    }
   }
   dc.DrawGeometry(fill,pen,graph);
  }
 }
 FrameworkElement BuildHardwarePage(){
  var page=new StackPanel();
  var summary=new StackPanel();
  var header=new DockPanel();
  hardwareTime=BoxText("",12,"Muted");hardwareTime.Margin=new Thickness(0,0,0,12);
  DockPanel.SetDock(hardwareTime,Dock.Right);header.Children.Add(hardwareTime);
  header.Children.Add(BoxHeading("实时使用率"));summary.Children.Add(header);
  var charts=new UniformGrid{Columns=3,Margin=new Thickness(-18,0,-18,0)};
  string[] labels={"CPU","内存","GPU"},colors={"Accent","SceneFore","VideoFore"},icons={"\uE950","\uE964","\uE7F4"};
  for(int i=0;i<labels.Length;i++){
   var metric=new HardwareMetric(this,labels[i],icons[i],colors[i]);hardwareMetrics.Add(metric);
   var cell=new Border{Child=metric,Padding=new Thickness(18,0,18,0),BorderThickness=new Thickness(i==0?0:1,0,0,0)};
   cell.SetResourceReference(Border.BorderBrushProperty,"Line");charts.Children.Add(cell);
  }
  summary.Children.Add(charts);page.Children.Add(BoxCard(summary));
  page.Children.Add(SensorConnection());
  hardwareDetails=new StackPanel();
  devices=new HardwareTable(this,"设备");
  storage=new HardwareTable(this,"存储空间");
  hardwareDetails.Children.Add(BoxCard(devices));
  hardwareDetails.Children.Add(BoxCard(storage));
  hardwareDetails.Children.Add(BoxText("— 表示暂无读数。显卡温度、功耗和风扇转速由驱动程序报告。",12,"Muted"));
  page.Children.Add(hardwareDetails);
  RenderHardware();
  return page;
 }
 // Reuse the same labeled rows between samples, including after a device is unplugged.
 sealed class HardwareTable : StackPanel {
  readonly MainWindow window;
  int count;
  public HardwareTable(MainWindow owner,string title){
   window=owner;var header=owner.BoxHeading(title);header.Margin=new Thickness(0,0,0,4);
   Children.Add(header);
  }
  public void Row(string label,string detail,string reading=""){
   count++;
   if(count==Children.Count){
    var grid=new Grid{MinHeight=36};
    grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(86)});
    grid.ColumnDefinitions.Add(new ColumnDefinition());
    grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
    var name=window.BoxText("",13,"Muted");grid.Children.Add(name);
    var text=window.BoxText("");text.Margin=new Thickness(0,7,14,7);
    Grid.SetColumn(text,1);grid.Children.Add(text);
    var value=window.BoxText("",13,"Text",true);Grid.SetColumn(value,2);grid.Children.Add(value);
    var row=new Border{Child=grid,BorderThickness=new Thickness(0,count==1?0:1,0,0)};
    row.SetResourceReference(Border.BorderBrushProperty,"Line");Children.Add(row);
   }
   var item=(Border)Children[count];item.Visibility=Visibility.Visible;
   var cells=((Grid)item.Child).Children;
   ((TextBlock)cells[0]).Text=label;
   ((TextBlock)cells[1]).Text=detail;
   ((TextBlock)cells[2]).Text=reading;
  }
  public void Finish(){
   for(int i=count+1;i<Children.Count;i++)Children[i].Visibility=Visibility.Collapsed;
   count=0;
  }
 }
 void RenderHardware(){
  RefreshSensorConnection();
  var s=HardwareSampler.Current;
  if(s==null){
   UpdateHomeMetrics("—","—","—","—");
   if(hardwareTime!=null){
    hardwareTime.Text=HardwareSampler.LastError??"正在读取硬件…";
    hardwareDetails.Visibility=Visibility.Collapsed;
    foreach(var metric in hardwareMetrics)metric.Update(null,null);
   }
   return;
  }
  var gpuLoad=HardwareSampler.GpuLoad(s);
  UpdateHomeMetrics(HardwareSampler.Percent(s.CpuPercent),HardwareSampler.Percent(s.MemoryPercent),
   HardwareSampler.Percent(gpuLoad),HardwareSampler.Celsius(HardwareSampler.HottestDisk(s)));
  if(hardwareTime==null)return;
  var history=HardwareSampler.History();
  hardwareMetrics[0].Update(s.CpuPercent,history.Select(p=>p.CpuPercent).ToArray());
  hardwareMetrics[1].Update(s.MemoryPercent,history.Select(p=>p.MemoryPercent).ToArray());
  hardwareMetrics[2].Update(gpuLoad,history.Select(HardwareSampler.GpuLoad).ToArray());
  hardwareTime.Text=DateTime.Parse(s.CapturedUtc).ToLocalTime().ToString("HH:mm:ss")+" 更新   ·   每 2 秒采样   ·   "+history.Length+" 个采样点";
  hardwareDetails.Visibility=Visibility.Visible;
  string cpuLabel=s.BoardSensors!=null?s.BoardSensors.CpuLabel:null;
  devices.Row("处理器",(s.CpuName??"—")+"   ·   "+s.LogicalProcessors+" 线程"+(cpuLabel==null?"":"   ·   "+cpuLabel),HardwareSampler.Celsius(s.CpuCelsius));
  devices.Row("主板",s.BoardName??"—",HardwareSampler.Celsius(s.BoardCelsius));
  if(s.BoardSensors!=null){
   var b=s.BoardSensors;
   if(b.Package.HasValue&&b.Core.HasValue)devices.Row("板载 CPU",b.Source,HardwareSampler.Celsius(b.Core));
   var fans=b.FanSummary(false);
   if(fans.Length>0)devices.Row("主板风扇",fans);
   else if(b.Rpm.Count>0)devices.Row("主板风扇","所有已检测通道均报告 0 RPM");
  }
  devices.Row("内存","已用 "+HardwareSampler.GiB(s.MemoryTotalBytes-s.MemoryAvailableBytes)+"   ·   可用 "+
   HardwareSampler.GiB(s.MemoryAvailableBytes),"共 "+HardwareSampler.GiB(s.MemoryTotalBytes));
  foreach(var gpu in s.Gpus){
   string details=gpu.Name;
   if(gpu.Celsius.HasValue||gpu.Utilization.HasValue||gpu.MemoryTotalBytes.HasValue||gpu.Watts.HasValue)
    details+="   ·   "+HardwareSampler.Value(gpu.Watts," W")+"   ·   显存 "+
     HardwareSampler.GiB(gpu.MemoryUsedBytes)+" / "+HardwareSampler.GiB(gpu.MemoryTotalBytes);
   else details+="   ·   暂无传感器读数";
   devices.Row("显卡",details,HardwareSampler.Celsius(gpu.Celsius));
   if(gpu.Fans.Count!=0)devices.Row("显卡风扇",String.Join("       ",gpu.Fans.Select(f=>
    "#"+(f.Index+1)+"   "+HardwareSampler.Value(f.Rpm," RPM")+"  ("+HardwareSampler.Percent(f.Percent)+")")));
  }
  if(s.Gpus.Count==0)devices.Row("显卡","未检测到设备");
  devices.Finish();
  foreach(var disk in s.Disks)
   storage.Row("磁盘 "+disk.Index,disk.Name+"   ·   "+(disk.TotalBytes>0?HardwareSampler.GiB(disk.TotalBytes):"—"),HardwareSampler.Celsius(disk.Celsius));
  if(s.Disks.Count==0)storage.Row("物理磁盘","暂无设备信息");
  foreach(var volume in s.Volumes)
   storage.Row(volume.Name,"可用 "+HardwareSampler.GiB(volume.FreeBytes),"共 "+HardwareSampler.GiB(volume.TotalBytes));
  storage.Finish();
 }
}
}
