using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 DispatcherTimer hardwareTimer;
 bool hardwareVisible;
 TextBlock hardwareTime;
 StackPanel hardwareDetails;
 readonly List<HardwareTrend> hardwareTrends=new List<HardwareTrend>();
 readonly List<TextBlock> hardwareNumbers=new List<TextBlock>();
 readonly List<TextBlock> hardwareLines=new List<TextBlock>();
 readonly List<Button> sensorButtons=new List<Button>();
 readonly List<TextBlock> sensorHints=new List<TextBlock>();

 void ConnectSensors(){
  if(testMode||boxStopped||fanClient.Busy||sensorSetupBusy)return;
  if(!SensorLink.Active){StartMonitoring(true);return;}
  SensorLink.Stop();
  RefreshSensorConnection();
 }
 FrameworkElement SensorConnection(){
  var row=new DockPanel();
  var button=BoxButton("",ConnectSensors);
  button.Margin=new Thickness(10,0,0,0);
  DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);sensorButtons.Add(button);
  var hint=BoxText("",12,"Muted");sensorHints.Add(hint);row.Children.Add(hint);
  RefreshSensorConnection();return BoxCard(row);
 }
 void RefreshSensorConnection(){
  if(sensorButtons.Count==0)return;
  var active=SensorLink.Active;
  string missing=sensorInstalled?null:SensorLink.Missing();
  string note=sensorSetupBusy?"正在配置只读服务…":
   SensorLink.Connecting?(SensorLink.UsingService?"正在连接只读服务…":"等待 Windows 授权和传感器响应…"):
   active?(SensorLink.UsingService?"只读服务已连接。退出 ABox 后停止监控，风扇仍由原控制器调速。":"临时连接已建立，只读取温度、转速和占空比。退出时断开。"):
   (SensorLink.LastError??missing??(sensorInstalled?"只读服务已停止，可手动重新连接。":"单次连接需要管理员授权。可在设置中开启随 ABox 启动的只读监控。"));
  foreach(var button in sensorButtons){
   button.Content=active?"断开只读连接":"连接主板传感器";
   button.IsEnabled=!testMode&&!sensorSetupBusy&&!fanClient.Busy&&(active||missing==null);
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

 // Keep the 0-100 scale fixed across frames. Missing values interrupt the line.
 sealed class HardwareTrend : FrameworkElement {
  readonly string color;
  public double?[] Values;
  public HardwareTrend(string key){color=key;Height=40;Margin=new Thickness(0,6,0,0);}
  protected override void OnRender(DrawingContext dc){
   var grid=new Pen((Brush)FindResource("Line"),1);
   var brush=(Brush)FindResource(color);
   var pen=new Pen(brush,1.8);
   double width=Math.Max(0,ActualWidth-4),height=Math.Max(0,ActualHeight-6);
   for(int i=0;i<=2;i++)dc.DrawLine(grid,new Point(2,3+height*i/2),new Point(width+2,3+height*i/2));
   if(Values==null)return;
   Point? previous=null;
   for(int i=0;i<Values.Length;i++){
    if(!Values[i].HasValue){previous=null;continue;}
    var point=new Point(2+width*(30+i+1-Values.Length)/30,3+height*(1-Values[i].Value/100));
    if(previous.HasValue)dc.DrawLine(pen,previous.Value,point);
    if(i==Values.Length-1)dc.DrawEllipse(brush,null,point,2,2);
    previous=point;
   }
  }
 }
 FrameworkElement BuildHardwarePage(){
  var page=BoxPage("硬件监控","每 2 秒采样一次，仅在需要时读取。曲线显示最近 31 次使用率，范围为 0–100%。");
  page.Children.Add(SensorConnection());
  var charts=new UniformGrid{Columns=3,Margin=new Thickness(-5,0,-5,0)};
  string[] labels={"CPU","物理内存","GPU"},colors={"Accent","SceneFore","VideoFore"};
  for(int i=0;i<labels.Length;i++){
   var stack=new StackPanel();
   stack.Children.Add(BoxText(labels[i],13,"Muted",true));
   var metric=BoxText("—",25,colors[i],true);
   hardwareNumbers.Add(metric);stack.Children.Add(metric);
   var trend=new HardwareTrend(colors[i]);hardwareTrends.Add(trend);stack.Children.Add(trend);
   var card=BoxCard(stack);card.Margin=new Thickness(5,0,5,12);
   charts.Children.Add(card);
  }
  page.Children.Add(charts);
  hardwareDetails=new StackPanel();
  hardwareTime=BoxText("正在读取硬件…",12,"Muted");
  page.Children.Add(BoxCard(hardwareDetails));
  page.Children.Add(hardwareTime);
  var note=BoxText("— 表示暂无读数。处理器与主板温度来自可用的 LibreHardwareMonitor 传感器，显卡数据由 NVIDIA 驱动报告。",12,"Faint");
  note.TextWrapping=TextWrapping.Wrap;note.Margin=new Thickness(0,5,0,10);
  page.Children.Add(note);
  RenderHardware();
  return page;
 }
 // Reuse text elements so polling does not rebuild the visual tree or reset scroll position.
 void HardwareLine(ref int index,string label,string content){
  if(index==hardwareLines.Count){
   var row=new Grid{Margin=new Thickness(0,5,0,5)};
   row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(88)});
   row.ColumnDefinitions.Add(new ColumnDefinition());
   var title=BoxText(label,13,"Muted");
   var value=BoxText(content);
   value.TextWrapping=TextWrapping.Wrap;
   Grid.SetColumn(value,1);row.Children.Add(title);row.Children.Add(value);
   hardwareLines.Add(value);hardwareDetails.Children.Add(row);
  }else{
   var value=hardwareLines[index];
   var row=(Grid)value.Parent;
   row.Visibility=Visibility.Visible;
   ((TextBlock)row.Children[0]).Text=label;
   value.Text=content;
  }
  index++;
 }
 void RenderHardware(){
  RefreshSensorConnection();
  var s=HardwareSampler.Current;
  if(s==null){
   UpdateHomeMetrics("—","—","—","—");
   if(hardwareTime!=null){
    hardwareTime.Text=HardwareSampler.LastError??"正在读取硬件…";
    hardwareDetails.Visibility=Visibility.Collapsed;
    foreach(var number in hardwareNumbers)number.Text="—";
    foreach(var trend in hardwareTrends){trend.Values=null;trend.InvalidateVisual();}
   }
   return;
  }
  string[] metrics={HardwareSampler.Percent(s.CpuPercent),HardwareSampler.Percent(s.MemoryPercent),HardwareSampler.Percent(HardwareSampler.GpuLoad(s))};
  UpdateHomeMetrics(metrics[0],metrics[1],metrics[2],HardwareSampler.Celsius(HardwareSampler.HottestDisk(s)));
  if(hardwareTime==null)return;
  var history=HardwareSampler.History();
  for(int i=0;i<3;i++){
   hardwareNumbers[i].Text=metrics[i];
   hardwareTrends[i].Values=history.Select(p=>i==0?p.CpuPercent:i==1?p.MemoryPercent:HardwareSampler.GpuLoad(p)).ToArray();
   hardwareTrends[i].InvalidateVisual();
  }
  hardwareDetails.Visibility=Visibility.Visible;
  int line=0;
  string cpuLabel=s.BoardSensors!=null?s.BoardSensors.CpuLabel:null;
  HardwareLine(ref line,"处理器",(s.CpuName??"—")+"   ·   "+s.LogicalProcessors+" 线程   ·   "+HardwareSampler.Celsius(s.CpuCelsius)+(cpuLabel==null?"":"  "+cpuLabel));
  HardwareLine(ref line,"主板",(s.BoardName??"—")+"   ·   "+HardwareSampler.Celsius(s.BoardCelsius));
  if(s.BoardSensors!=null){
   var b=s.BoardSensors;
   if(b.Package.HasValue&&b.Core.HasValue)HardwareLine(ref line,"板载 CPU",HardwareSampler.Celsius(b.Core)+"   ·   "+b.Source);
   var fans=b.FanSummary(false);
   if(fans.Length>0)HardwareLine(ref line,"主板风扇",fans);
   else if(b.Rpm.Count>0)HardwareLine(ref line,"主板风扇","所有已检测通道均报告 0 RPM");
  }
  HardwareLine(ref line,"内存","已用 "+HardwareSampler.GiB(s.MemoryTotalBytes-s.MemoryAvailableBytes)+"   ·   可用 "+
   HardwareSampler.GiB(s.MemoryAvailableBytes)+"   ·   共 "+HardwareSampler.GiB(s.MemoryTotalBytes));
  foreach(var gpu in s.Gpus){
   string details=gpu.Name;
   if(gpu.Celsius.HasValue||gpu.Utilization.HasValue||gpu.MemoryTotalBytes.HasValue||gpu.Watts.HasValue)
    details+="   ·   "+HardwareSampler.Celsius(gpu.Celsius)+"   ·   "+HardwareSampler.Value(gpu.Watts," W")+"   ·   显存 "+
     HardwareSampler.GiB(gpu.MemoryUsedBytes)+" / "+HardwareSampler.GiB(gpu.MemoryTotalBytes);
   else details+="   ·   暂无传感器读数";
   HardwareLine(ref line,"显卡",details);
   if(gpu.Fans.Count!=0)HardwareLine(ref line,"显卡风扇",String.Join("       ",gpu.Fans.Select(f=>
    "#"+(f.Index+1)+"   "+HardwareSampler.Value(f.Rpm," RPM")+"  ("+HardwareSampler.Percent(f.Percent)+")")));
  }
  if(s.Gpus.Count==0)HardwareLine(ref line,"显卡","未检测到设备");
  foreach(var disk in s.Disks)
   HardwareLine(ref line,"磁盘 "+disk.Index,disk.Name+"   ·   "+(disk.TotalBytes>0?HardwareSampler.GiB(disk.TotalBytes):"—")+"   ·   "+HardwareSampler.Celsius(disk.Celsius));
  if(s.Disks.Count==0)HardwareLine(ref line,"物理磁盘","暂无设备信息");
  foreach(var volume in s.Volumes)
   HardwareLine(ref line,volume.Name,"可用 "+HardwareSampler.GiB(volume.FreeBytes)+"   ·   共 "+HardwareSampler.GiB(volume.TotalBytes));
  for(;line<hardwareLines.Count;line++)((Grid)hardwareLines[line].Parent).Visibility=Visibility.Collapsed;
  hardwareTime.Text="更新于 "+DateTime.Parse(s.CapturedUtc).ToLocalTime().ToString("HH:mm:ss")+"   ·   已记录 "+history.Length+" 个采样点";
 }
}
}
