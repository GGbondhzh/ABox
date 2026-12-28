using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 DispatcherTimer hardwareTimer;
 bool hardwareVisible;
 TextBlock hardwareTime;
 Border hardwareDetails;
 HardwareTable devices;
 Button copyDevices;
 TextBlock deviceSystem;
 DeviceInventory inventory=new DeviceInventory();
 DateTime inventoryUpdated;
 bool inventoryBusy;
 DeviceConfiguration configuration;
 readonly List<HardwareMetric> hardwareMetrics=new List<HardwareMetric>();
 DispatcherTimer deviceChangeTimer;
 event Action DevicesChanged;
 IntPtr InventoryMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
  if(message==0x007E||message==0x0219){ // WM_DISPLAYCHANGE / WM_DEVICECHANGE
   if(deviceChangeTimer==null){
    deviceChangeTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
    deviceChangeTimer.Tick+=delegate{
     deviceChangeTimer.Stop();
     if(boxStopped)return;
     if(inventoryBusy){deviceChangeTimer.Start();return;}
     inventoryUpdated=default(DateTime);
     inventory.VolumeDisks.Clear();
     HardwareSampler.InvalidateInventory();
     if(hardwareVisible&&activePage=="hardware")LoadInventory();
     if(DevicesChanged!=null)DevicesChanged();
    };
   }
   deviceChangeTimer.Stop();deviceChangeTimer.Start();
  }
  return IntPtr.Zero;
 }

 // Extra WMI queries run only when this pane is shown, outside the two-second sampler.
 async void LoadInventory(){
  if(inventoryBusy||(DateTime.UtcNow-inventoryUpdated).TotalMinutes<1)return;
  inventoryBusy=true;
  try{inventory=await Task.Run(()=>DeviceInventory.Read(includeVolumes:true));}
  catch(Exception ex){TransitionLog("device-inventory: "+ex.Message);}
  finally{inventoryBusy=false;}
  if(boxStopped)return;
  inventoryUpdated=DateTime.UtcNow;
  RenderHardware();
 }
 void CopyDevices(){
  if(configuration==null)return;
  try{Clipboard.SetText(configuration.ToString());SetStatus("已复制设备配置单。");}
  catch(System.Runtime.InteropServices.ExternalException){SetStatus("剪贴板正忙，请稍后再复制。");}
 }

 void RegisterHardwareCommands(){
  SourceInitialized+=delegate{HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(InventoryMessage);};
  commands.Register("hardware.status","hardware.status","读取处理器、内存、显卡、磁盘和风扇状态",a=>HardwareSampler.Status("status"));
  commands.Register("hardware.temperature","hardware.temperature","读取可用的硬件温度，单位为摄氏度",a=>HardwareSampler.Status("temperature"));
  commands.Register("hardware.history","hardware.history","读取最近 31 次硬件采样",a=>HardwareSampler.Status("history"));
 }
 void HardwareVisible(bool on){
  if(on&&activePage=="hardware")LoadInventory();
  if(on==hardwareVisible){
   if(on&&activePage=="hardware")RenderHardware();
   return;
  }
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
 void StopHardware(){HardwareVisible(false);if(deviceChangeTimer!=null)deviceChangeTimer.Stop();}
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
  var actions=new DockPanel{Margin=new Thickness(0,0,-8,5)};
  copyDevices=BoxButton("复制配置单",CopyDevices);
  copyDevices.Style=TryFindResource("PlainButton") as Style;Fg(copyDevices,"Accent");
  DockPanel.SetDock(copyDevices,Dock.Right);actions.Children.Add(copyDevices);
  var snapshots=BoxButton("导出与对比",()=>OpenDiagnostic("F01"));
  snapshots.Style=TryFindResource("PlainButton") as Style;Fg(snapshots,"Accent");
  DockPanel.SetDock(snapshots,Dock.Right);actions.Children.Add(snapshots);
  var title=BoxHeading("设备");title.Margin=new Thickness(0,0,14,0);actions.Children.Add(title);
  deviceSystem=BoxText("",12,"Muted");actions.Children.Add(deviceSystem);
  devices=new HardwareTable(this,actions);
  hardwareDetails=BoxCard(devices);
  page.Children.Add(hardwareDetails);
  RenderHardware();
  return page;
 }
 sealed class VolumeUsage : StackPanel {
  readonly TextBlock letter,percent,used;
  readonly ProgressBar bar;
  public VolumeUsage(MainWindow window){
   Orientation=Orientation.Horizontal;Height=20;
   letter=window.BoxText("",12,"Muted",true);letter.Width=24;
   bar=new ProgressBar{Width=120,VerticalAlignment=VerticalAlignment.Center,Style=window.TryFindResource("DiskUsage") as Style};
   percent=window.BoxText("",12,"Text",true);percent.Width=52;percent.TextAlignment=TextAlignment.Right;
   used=window.BoxText("",12,"Muted");used.MinWidth=112;used.TextAlignment=TextAlignment.Right;
   Children.Add(letter);Children.Add(bar);Children.Add(percent);Children.Add(used);
   Background=Brushes.Transparent;Cursor=System.Windows.Input.Cursors.Hand;
   Focusable=true;
   Action open=()=>window.OpenDiagnostic("F05",letter.Text+"\\");
   MouseLeftButtonUp+=(sender,e)=>{e.Handled=true;open();};
   KeyDown+=(sender,e)=>{if(e.Key==Key.Enter||e.Key==Key.Space){e.Handled=true;open();}};
  }
  public void Update(VolumeSample volume){
   long bytes=volume.TotalBytes-volume.FreeBytes;
   letter.Text=volume.Name.TrimEnd('\\');
   bar.Value=100.0*bytes/volume.TotalBytes;
   percent.Text=HardwareSampler.Percent(bar.Value);
   used.Text="已用 "+HardwareSampler.GiB(bytes);
   string info=letter.Text+"  "+used.Text+"  ·  可用 "+HardwareSampler.GiB(volume.FreeBytes)+"  ·  共 "+HardwareSampler.GiB(volume.TotalBytes);
   ToolTip=info+"  ·  点击分析磁盘占用";AutomationProperties.SetName(bar,info);AutomationProperties.SetName(this,ToolTip.ToString());
  }
 }
 string currentTimings;
 static string MemorySummary(MemoryModule[] modules,string timings){
  var groups=modules.GroupBy(m=>new{m.Maker,m.Kind,m.Configured,m.RateUnit,m.Profile});
  return String.Join(Environment.NewLine,groups.Select(group=>{
   var m=group.First();
   string maker=m.Maker.Contains("光威")?"光威":m.Maker;
   string sizes=String.Join("+",group.Select(x=>x.Bytes==0?"?":(x.Bytes/1073741824.0).ToString("0.##")));
   string spec=String.Join(" ",new[]{maker,sizes+" GiB",m.Kind}.Where(x=>!String.IsNullOrWhiteSpace(x)));
   return spec+"   ·   当前 "+m.Rate(m.Configured)+"   ·   时序 "+(timings??"未读取")+
    Environment.NewLine+"参考时序  "+(m.Profile.Length>0?m.Profile:"暂无资料");
  }));
 }
 // Reuse the same labeled rows between samples, including after a device is unplugged.
 sealed class HardwareTable : StackPanel {
  readonly MainWindow window;
  int count;
  public HardwareTable(MainWindow owner,FrameworkElement header){
   window=owner;
   Children.Add(header);
  }
  public void Row(string label,string detail,IEnumerable<VolumeSample> volumes=null,Action open=null,string hint=null){
   count++;
   if(count==Children.Count){
    var grid=new Grid();
    grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(86)});
    grid.ColumnDefinitions.Add(new ColumnDefinition());
    grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
    var name=window.BoxText("",13,"Muted");grid.Children.Add(name);
    var text=window.BoxText("");
    name.VerticalAlignment=text.VerticalAlignment=VerticalAlignment.Top;
    name.LineHeight=text.LineHeight=20;
    name.LineStackingStrategy=text.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
    AutomationProperties.SetLabeledBy(text,name);
    Grid.SetColumn(text,1);grid.Children.Add(text);
    var row=new Border{Child=grid,Background=Brushes.Transparent};
    row.MouseLeftButtonUp+=(sender,e)=>{
     if(row.Tag is Action){e.Handled=true;((Action)row.Tag)();}
    };
    row.KeyDown+=(sender,e)=>{
     if(row.Tag is Action&&(e.Key==Key.Enter||e.Key==Key.Space)){e.Handled=true;((Action)row.Tag)();}
    };
    row.MouseEnter+=delegate{if(row.Tag!=null)row.SetResourceReference(BackgroundProperty,"FieldBack");};
    row.MouseLeave+=delegate{row.Background=Brushes.Transparent;};
    row.SetResourceReference(Border.BorderBrushProperty,"Line");Children.Add(row);
   }
   var item=(Border)Children[count];item.Visibility=Visibility.Visible;
   item.Tag=open;item.ToolTip=hint;item.Focusable=open!=null;item.Cursor=open==null?null:Cursors.Hand;
   if(open==null)item.Background=Brushes.Transparent;
   bool continuation=volumes!=null&&label.Length==0;
   item.BorderThickness=new Thickness(0,count==1||continuation?0:1,0,0);
   item.Padding=new Thickness(0,continuation?0:3,0,3);
   var cells=((Grid)item.Child).Children;
   ((TextBlock)cells[0]).Text=label;
   ((TextBlock)cells[1]).Text=detail;
   var usage=cells.Count>2?(StackPanel)cells[2]:null;
   int n=0;
   if(volumes!=null)foreach(var volume in volumes){
    if(usage==null){
     usage=new StackPanel{Margin=new Thickness(12,0,0,0)};
     Grid.SetColumn(usage,2);cells.Add(usage);
    }
    if(n==usage.Children.Count)usage.Children.Add(new VolumeUsage(window));
    ((VolumeUsage)usage.Children[n++]).Update(volume);
   }
   if(usage==null)return;
   if(n==0)cells.Remove(usage);
   else if(n<usage.Children.Count)usage.Children.RemoveRange(n,usage.Children.Count-n);
  }
  public void ShowDevices(DeviceConfiguration sheet,HardwareSample sample,DeviceInventory inventory){
   foreach(var row in sheet.Rows){
    if(row.Key=="内存"){
     string summary=inventory.Modules.Length==0?row.Value:MemorySummary(inventory.Modules,window.currentTimings);
     Row(row.Key,summary,null,()=>window.OpenDiagnostic("F02"),"点击查看内存配置与时序");
    }else if(row.Key=="显示器"){
     Row(row.Key,row.Value,null,()=>window.OpenDiagnostic("F09"),"点击查看显示器信息、测试坏点与漏光");
    }else if(row.Key==DeviceConfiguration.DiskLabel&&sample.Disks.Count>0){
     for(int i=0;i<sample.Disks.Count;i++){
      var disk=sample.Disks[i];
      Row(i==0?row.Key:"",sheet.DiskModels[i],inventory.VolumesFor(disk.Index,sample.Volumes),
       ()=>window.OpenDiagnostic("F04",diskIdentity:disk.Identity),"点击查看磁盘健康与测速");
     }
    }else Row(row.Key,row.Value);
   }
   Finish();
  }
  public void Finish(){
   for(int i=count+1;i<Children.Count;i++)Children[i].Visibility=Visibility.Collapsed;
   count=0;
  }
 }
 void RenderHardware(){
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
  if(hardwareTime==null||(!testMode&&activePage!="hardware"))return;
  var history=HardwareSampler.History();
  hardwareMetrics[0].Update(s.CpuPercent,history.Select(p=>p.CpuPercent).ToArray());
  hardwareMetrics[1].Update(s.MemoryPercent,history.Select(p=>p.MemoryPercent).ToArray());
  hardwareMetrics[2].Update(gpuLoad,history.Select(HardwareSampler.GpuLoad).ToArray());
  hardwareTime.Text=DateTime.Parse(s.CapturedUtc).ToLocalTime().ToString("HH:mm:ss")+" 更新   ·   每 2 秒采样   ·   "+history.Length+" 个采样点";
  hardwareDetails.Visibility=Visibility.Visible;
  configuration=new DeviceConfiguration(s,inventory);
  deviceSystem.Text=inventoryBusy&&inventoryUpdated==default(DateTime)?"正在读取设备配置…":configuration.OS;
  copyDevices.IsEnabled=!inventoryBusy;
  devices.ShowDevices(configuration,s,inventory);
 }
}
}
