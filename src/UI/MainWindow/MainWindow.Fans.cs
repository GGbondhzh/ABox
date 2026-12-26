using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FanPath=System.IO.Path;

namespace AWall {
public partial class MainWindow {
 readonly FanClient fanClient=new FanClient();
 readonly DispatcherTimer fanTick=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
 FanCurve fanDraft=FanCurve.Preset("balanced");
 string fanFile;
 bool fanPageActive,fanSync;
 TextBlock fanData,fanSource,fanState,fanPreset,fanEstimate,fanNote,fanIdle,fanTemperature;
 readonly TextBlock[] fanMetrics=new TextBlock[4],fanPointLabels=new TextBlock[FanCurve.Degrees.Length];
 readonly Slider[] fanDials=new Slider[FanCurve.Degrees.Length-1];
 static readonly string[] FanProfiles={"silent","balanced","performance"};
 Slider fanSim;
 Canvas fanGraph;
 ListBox fanChoices;
 int fanChannel;
 CheckBox fanPwm;
 Button fanSelect,fanRun,fanOff;

 void RegisterFanCommands(){
  fanFile=FanPath.Combine(data,"fan-curve.ini");
  if(!testMode&&File.Exists(fanFile))try{
   string saved=File.ReadAllText(fanFile).Trim();
   fanDraft=FanCurve.Preset(saved)??FanCurve.Parse(saved)??fanDraft;
  }catch(IOException){}catch(UnauthorizedAccessException){}
  commands.Register("fan.status",null,"查看风扇控制状态、温度、转速与待用曲线",delegate{
   var r=BoardTelemetry.Read();
   return CommandResult.Success((fanClient.State=="bios"?"ABox 未接管":fanClient.Status)+" · "+r.Source,
    new{mode=fanClient.State,profile=fanDraft.Name,degrees=FanCurve.Degrees,duty=fanDraft.ToString(),
        cpuC=r.Cpu,boardC=r.Board,rpm=r.Fans,sensors=r.Detail,source=r.Source,detail=fanClient.Status,missing=FanClient.Missing(),
        reading=SensorLink.Active,readerError=SensorLink.LastError,usingService=SensorLink.UsingService});
  });
  commands.Register("fan.profile","fan.profile name=silent|balanced|performance|bios","选择预览曲线或交回原控制器。命令不会接管风扇",delegate(CommandArgs args){
   string name=(args.Get("name")??"").Trim().ToLowerInvariant();
   if(name=="bios"){
    if(fanPwm!=null)fanPwm.IsChecked=false;
    bool wasActive=fanClient.Busy;fanClient.Stop();RefreshFans();
    return CommandResult.Success(wasActive?"已请求释放风扇控制。":fanClient.State=="bios"?"ABox 未接管风扇。":fanClient.Status);
   }
   var next=FanCurve.Preset(name);
   if(next==null)return CommandResult.Fail("支持 silent、quiet、balanced、performance 和 bios。");
   if(fanClient.Busy)return CommandResult.Fail("请先交回 BIOS 调速。");
   ApplyFanDraft(next);
   return CommandResult.Success("已选择"+FanName()+"曲线，仅供预览。");
  });
  fanTick.Tick+=delegate{
   bool wasBusy=fanClient.Busy;
   fanClient.Pulse();
   if(wasBusy&&!fanClient.Busy&&activePage=="settings")RefreshMonitorStatus();
   if(fanPageActive){HardwareSampler.Request();RefreshFans();}
   if(!fanPageActive&&!fanClient.Busy)fanTick.Stop();
  };
 }
 string FanName(){
  return fanDraft.Name=="silent"?"静音":fanDraft.Name=="balanced"?"均衡":fanDraft.Name=="performance"?"性能":"自定义";
 }
 void ApplyFanDraft(FanCurve next){
  fanDraft=next;
  if(!testMode)try{File.WriteAllText(fanFile,next.Name=="custom"?next.ToString():next.Name);}
  catch(Exception e){SetStatus("曲线仅保留到本次退出 · "+e.Message);}
  ShowFanDraft();
 }
 void ShowFanDraft(){
  if(fanGraph==null)return;
  fanSync=true;
  try{
   fanChoices.SelectedIndex=Array.IndexOf(FanProfiles,fanDraft.Name);
   for(int i=0;i<fanPointLabels.Length;i++){
    fanPointLabels[i].Text=fanDraft[i]+"%";
    if(i<fanDials.Length)fanDials[i].Value=fanDraft[i];
   }
  }finally{fanSync=false;}
  fanPreset.Text=fanDraft.Name=="custom"?"自定义曲线":"调速曲线";
  DrawFans();
 }
 Slider FanSlider(string name,int min,int max,int value){
  var s=new Slider{Minimum=min,Maximum=max,Value=value,TickFrequency=1,SmallChange=1,LargeChange=5,
   IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Style=TryFindResource("ValueSlider") as Style};
  AutomationProperties.SetName(s,name);return s;
 }
 FrameworkElement BuildFansPage(){
  var page=new StackPanel();
  page.Children.Add(BoxCard(FanReadings()));
  page.Children.Add(BoxCard(FanEditor()));
  page.Children.Add(BoxCard(FanControls()));
  ShowFanDraft();RefreshFans();
  return page;
 }
 FrameworkElement FanReadings(){
  var live=new StackPanel();
  var metrics=new UniformGrid{Columns=4,Rows=1};
  var labels=new[]{"CPU 温度","主板温度","GPU 温度","显卡风扇"};
  for(int i=0;i<labels.Length;i++){
   var cell=new StackPanel();
   cell.Children.Add(BoxText(labels[i],13,"Muted"));
   fanMetrics[i]=BoxText("—",22,"Text",true);
   fanMetrics[i].Margin=new Thickness(0,3,0,0);
   cell.Children.Add(fanMetrics[i]);metrics.Children.Add(cell);
  }
  live.Children.Add(metrics);
  live.Children.Add(fanData=BoxText(""));
  live.Children.Add(fanIdle=BoxText("",12,"Muted"));
  fanIdle.ToolTip="零转速可能表示已停转或未连接。请实际核对接线和调速模式。";
  var footer=new DockPanel{Margin=new Thickness(0,8,0,0)};
  fanState=BoxText("",12,"Text",true);fanState.Margin=new Thickness(0,0,16,0);fanState.MaxWidth=410;
  footer.Children.Add(fanState);
  footer.Children.Add(fanSource=BoxText("",12,"Muted"));fanSource.TextAlignment=TextAlignment.Right;
  live.Children.Add(footer);
  fanData.Margin=fanIdle.Margin=new Thickness(0,6,0,0);
  return live;
 }
 FrameworkElement FanEditor(){
  var editor=new StackPanel();
  var header=new DockPanel{Margin=new Thickness(0,0,0,12)};
  fanChoices=BoxSegments(new[]{"静音","均衡","性能"},Array.IndexOf(FanProfiles,fanDraft.Name),i=>{
   if(!fanSync&&i>=0&&!fanClient.Busy)Run("fan.profile",new CommandArgs().Set("name",FanProfiles[i]));
  });
  AutomationProperties.SetName(fanChoices,"调速曲线预设");
  DockPanel.SetDock(fanChoices,Dock.Right);header.Children.Add(fanChoices);
  fanPreset=BoxHeading("");fanPreset.Margin=new Thickness(0);header.Children.Add(fanPreset);
  editor.Children.Add(header);
  var chart=new Grid();
  chart.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
  chart.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star),MinWidth=240});
  fanGraph=new Canvas{Height=146,Margin=new Thickness(0,0,24,0),ClipToBounds=true};
  fanGraph.SizeChanged+=delegate{DrawFans();};
  chart.Children.Add(fanGraph);
  var inputs=new UniformGrid{Rows=4,Columns=1};
  Grid.SetColumn(inputs,1);chart.Children.Add(inputs);
  for(int i=0;i<FanCurve.Degrees.Length;i++){
   int point=i;
   var row=new DockPanel();
   var degrees=BoxText(FanCurve.Degrees[i]+" °C");degrees.Width=50;row.Children.Add(degrees);
   var duty=fanPointLabels[i]=BoxText("",13,"Text",true);duty.Width=51;duty.TextAlignment=TextAlignment.Right;
   DockPanel.SetDock(duty,Dock.Right);row.Children.Add(duty);
   if(i<fanDials.Length){
    var dial=FanSlider("CPU "+FanCurve.Degrees[i]+" 度时的占空比百分数",FanCurve.Minimum,100,fanDraft[i]);
    dial.ValueChanged+=delegate{
     if(!fanSync&&!fanClient.Busy)ApplyFanDraft(fanDraft.Edit(point,(int)dial.Value));
    };
    row.Children.Add(fanDials[i]=dial);
   }else{
    var fixedPoint=BoxText("固定上限",12,"Muted");
    fixedPoint.HorizontalAlignment=HorizontalAlignment.Center;row.Children.Add(fixedPoint);
   }
   inputs.Children.Add(row);
  }
  editor.Children.Add(chart);editor.Children.Add(BoxDivider());
  var simulation=new DockPanel();
  fanTemperature=BoxText("",13,"Text",true);fanTemperature.Width=148;simulation.Children.Add(fanTemperature);
  fanEstimate=BoxText("",13,"Accent",true);fanEstimate.Width=128;fanEstimate.TextAlignment=TextAlignment.Right;
  DockPanel.SetDock(fanEstimate,Dock.Right);simulation.Children.Add(fanEstimate);
  simulation.Children.Add(fanSim=FanSlider("模拟 CPU 温度",30,90,60));
  fanSim.ValueChanged+=delegate{DrawFans();};
  editor.Children.Add(simulation);
  var caption=BoxText("模拟仅供预览。调速下限取 "+FanCurve.Minimum+"% 和启动时占空比中的较高值。CPU 达到 "+FanCurve.MaxCpu+" °C 时尝试交还控制。",12,"Muted");
  caption.Margin=new Thickness(0,6,0,0);editor.Children.Add(caption);
  return editor;
 }
 FrameworkElement FanControls(){
  var control=new StackPanel();
  var top=new DockPanel();
  fanSelect=PopupButton(delegate{
   var choices=new List<MenuChoice>();
   for(int i=1;i<=4;i++){
    int channel=i;
    choices.Add(new MenuChoice("SYS_FAN"+channel,fanChannel==channel,delegate{
     if(fanClient.Busy)return;
     fanPwm.IsChecked=false;fanChannel=channel;SetPopupText(fanSelect,"SYS_FAN"+channel);
     AutomationProperties.SetName(fanSelect,"机箱风扇接口 SYS_FAN"+channel);RefreshFans();
    }));
   }
   return choices;
  });
  SetPopupText(fanSelect,"选择接口");AutomationProperties.SetName(fanSelect,"选择机箱风扇接口");
  fanSelect.MinHeight=32;
  fanRun=BoxButton("校准并启用",BeginFanControl);
  fanOff=BoxButton("释放控制",delegate{Run("fan.profile",new CommandArgs().Set("name","bios"));});
  foreach(var button in new[]{fanRun,fanOff,fanSelect}){
   button.Margin=new Thickness(10,0,0,0);button.VerticalAlignment=VerticalAlignment.Center;
   DockPanel.SetDock(button,Dock.Right);top.Children.Add(button);
  }
  var title=BoxHeading("机箱风扇控制");title.Margin=new Thickness(0);top.Children.Add(title);
  control.Children.Add(top);
  control.Children.Add(BoxDivider());
  fanPwm=new CheckBox{Style=TryFindResource("Switch") as Style};
  fanPwm.Checked+=delegate{RefreshFans();};fanPwm.Unchecked+=delegate{RefreshFans();};
  var confirm=Row("已核对所选接口仅连接一把四针机箱风扇，且 BIOS 已设为 PWM 模式",null,fanPwm);
  confirm.Margin=new Thickness(0,0,0,6);
  control.Children.Add(confirm);control.Children.Add(fanNote=BoxText("",12,"Muted"));
  return control;
 }
 void DrawFans(){
  if(fanGraph==null||fanSim==null)return;
  int temp=(int)fanSim.Value;
  fanTemperature.Text="模拟 CPU    "+temp+" °C";
  fanEstimate.Text=temp>=FanCurve.MaxCpu?"尝试交还控制":"目标占空比   "+fanDraft.Target(temp)+"%";
  Fg(fanEstimate,temp>=FanCurve.MaxCpu?"DangerFore":"Accent");
  AutomationProperties.SetItemStatus(fanSim,fanEstimate.Text);
  double w=fanGraph.ActualWidth;
  if(w<100)return;
  fanGraph.Children.Clear();
  Func<double,double> x=t=>44+(w-54)*(t-fanSim.Minimum)/(fanSim.Maximum-fanSim.Minimum);
  Func<double,double> y=v=>fanGraph.Height-28-(v-40)*(fanGraph.Height-40)/60;
  foreach(int level in new[]{40,60,80,100}){
   var label=BoxText(level+"%",12,"Muted");Canvas.SetTop(label,y(level)-8);fanGraph.Children.Add(label);
   var line=new Line{X1=x(fanSim.Minimum),X2=x(fanSim.Maximum),Y1=y(level),Y2=y(level),StrokeThickness=1};
   line.SetResourceReference(Shape.StrokeProperty,"Line");fanGraph.Children.Add(line);
  }
  var plot=new Polyline{StrokeThickness=2.5,StrokeLineJoin=PenLineJoin.Round};
  plot.SetResourceReference(Shape.StrokeProperty,"Accent");
  plot.Points.Add(new Point(x(fanSim.Minimum),y(fanDraft[0])));
  for(int i=0;i<FanCurve.Degrees.Length;i++)plot.Points.Add(new Point(x(FanCurve.Degrees[i]),y(fanDraft[i])));
  plot.Points.Add(new Point(x(fanSim.Maximum),y(100)));
  var area=new Polygon{Points=new PointCollection(plot.Points),Opacity=.12};
  area.Points.Add(new Point(x(fanSim.Maximum),y(40)));area.Points.Add(new Point(x(fanSim.Minimum),y(40)));
  area.SetResourceReference(Shape.FillProperty,"Accent");fanGraph.Children.Add(area);fanGraph.Children.Add(plot);
  for(int i=0;i<FanCurve.Degrees.Length;i++){
   int t=FanCurve.Degrees[i];
   var label=BoxText(t+" °C",12,"Muted");label.Width=50;label.TextAlignment=TextAlignment.Center;
   Canvas.SetLeft(label,x(t)-25);Canvas.SetTop(label,y(40)+8);fanGraph.Children.Add(label);
   var dot=new Ellipse{Width=10,Height=10,StrokeThickness=2,ToolTip=t+" °C  ·  "+fanDraft[i]+"%"};
   dot.SetResourceReference(Shape.FillProperty,"ButtonBack");dot.SetResourceReference(Shape.StrokeProperty,"Accent");
   Canvas.SetLeft(dot,x(t)-5);Canvas.SetTop(dot,y(fanDraft[i])-5);fanGraph.Children.Add(dot);
  }
  var marker=new Line{X1=x(temp),X2=x(temp),Y1=y(100),Y2=y(40),StrokeThickness=1.5,StrokeDashArray=new DoubleCollection{3,2}};
  marker.SetResourceReference(Shape.StrokeProperty,"Muted");fanGraph.Children.Add(marker);
  var point=new Ellipse{Width=14,Height=14,StrokeThickness=2,ToolTip=fanTemperature.Text+"  ·  "+fanEstimate.Text};
  point.SetResourceReference(Shape.FillProperty,temp>=FanCurve.MaxCpu?"DangerFore":"Accent");
  point.SetResourceReference(Shape.StrokeProperty,"ButtonBack");
  Canvas.SetLeft(point,x(temp)-7);Canvas.SetTop(point,y(fanDraft.Target(temp))-7);fanGraph.Children.Add(point);
 }
 bool FanReady(FanApproval approved){
  return approved.Valid(fanChannel,fanDraft,fanPwm.IsChecked==true,
   exiting||boxStopped||Dispatcher.HasShutdownStarted||!fanPageActive||testMode||fanClient.Busy||sensorSetupBusy||SensorLink.Active||FanClient.Missing()!="");
 }
 void BeginFanControl(){
  var approved=new FanApproval(fanChannel,fanDraft);
  if(!FanReady(approved))return;
  string prompt="请确认 SYS_FAN"+approved.Channel+" 已设为 PWM 模式，仅连接单个四针机箱风扇，未连接水泵、集线器或 CPU 风扇，已退出其他调速程序。DC 或模式不明时请取消。"+
   "\n\n助手将加载本地 lhm 目录中的库和已配置的硬件驱动。请确认来源可信。风扇会全速运行约 5 秒，反馈正常后采用"+FanName()+"曲线（"+approved.Curve+" %）。"+
   "\n\n请勿强制结束助手。确认校准并启用？";
  if(MessageBox.Show(this,prompt,"核对风扇接口",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  if(!FanReady(approved)){fanPwm.IsChecked=false;SetStatus("曲线、通道或窗口状态已变更，已取消本次启用。");return;}
  try{fanClient.Begin(approved,fanPwm.IsChecked==true);fanTick.Start();}
  catch(Exception ex){MessageBox.Show(this,ex.Message,"未能启动风扇助手");}
  fanPwm.IsChecked=false;
  RefreshFans();
 }
 void RefreshFans(){
  if(fanNote==null)return;
  var r=BoardTelemetry.Read();
  bool active=fanClient.Busy;
  fanState.Text=active?"SYS_FAN"+fanChannel+"   ·   "+fanClient.Status:
   String.IsNullOrEmpty(fanClient.Status)?"ABox 未接管风扇":fanClient.Status;
  Fg(fanState,fanClient.State=="unconfirmed"?"DangerFore":active?"Accent":"Text");
  fanMetrics[0].Text=HardwareSampler.Celsius(r.Cpu);
  fanMetrics[1].Text=HardwareSampler.Celsius(r.Board);
  fanMetrics[2].Text=HardwareSampler.Celsius(HardwareSampler.LastGpuTemperature);
  fanMetrics[3].Text=HardwareSampler.Value(HardwareSampler.LastGpuFanRpm," RPM");
  string spinning=r.Detail!=null?r.Detail.FanSummary(true):r.Fans;
  string idle=r.Detail!=null?r.Detail.ZeroChannels():"";
  fanData.Text=spinning;fanData.Visibility=spinning.Length>0?Visibility.Visible:Visibility.Collapsed;
  fanIdle.Visibility=idle.Length>0?Visibility.Visible:Visibility.Collapsed;
  fanIdle.Text="0 RPM    "+idle;
  fanSource.Text=r.Source;
  string missing;
  if(sensorSetupBusy)missing="正在配置主板监控，暂时无法校准。";
  else if(SensorLink.Active)missing=monitorSwitch.IsChecked==true?
   "监控期间无法校准。请在“设置 → 启动与监控”中关闭“启动 ABox 时监控主板”。":
   "本次监控期间无法校准。请从托盘退出 ABox 后重新启动。";
  else missing=FanClient.Missing();
  fanNote.Text=(missing!=""?missing:"仅支持 MS-7E92（SMBIOS 主板版本 2.0）的 NCT6687DR。请先关闭其他监测及调速软件。")+
   "\n无法自动识别接线。DC 或模式不明时请勿启用。失联或反馈异常时尝试交还控制。";
  fanSelect.IsEnabled=fanChoices.IsEnabled=!active;
  foreach(var dial in fanDials)dial.IsEnabled=!active;
  fanPwm.IsEnabled=!active&&!testMode&&missing==""&&fanChannel>0;
  fanRun.IsEnabled=fanPwm.IsEnabled&&fanPwm.IsChecked==true;
  fanRun.Visibility=active?Visibility.Collapsed:Visibility.Visible;
  fanOff.Visibility=active?Visibility.Visible:Visibility.Collapsed;
  fanOff.IsEnabled=active&&fanClient.State!="stopping";
 }
 void FansVisible(bool on){
  fanPageActive=on;
  if(on){HardwareSampler.Request();RefreshFans();fanTick.Start();}
  else if(!fanClient.Busy)fanTick.Stop();
 }
 void StopFans(){fanTick.Stop();fanClient.Close();}
}
}
