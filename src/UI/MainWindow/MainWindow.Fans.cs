using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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
 bool fanPageActive,fanSync,resumeMonitor;
 CancellationTokenSource fanAttempt;
 bool FanInUse {get{return fanAttempt!=null||fanClient.Busy;}}
 TextBlock fanPreset,fanEstimate,fanTemperature;
 readonly TextBlock[] fanMetrics=new TextBlock[4],fanPointLabels=new TextBlock[FanCurve.Degrees.Length];
 readonly Slider[] fanDials=new Slider[FanCurve.Degrees.Length-1];
 static readonly string[] FanProfiles={"silent","balanced","performance"};
 Slider fanSim;
 Canvas fanGraph;
 ListBox fanChoices;
 Button fanSelect,fanRun;

 void RegisterFanCommands(){
  string saved=testMode?null:LoadSetting(FanKey);
  fanSettings=ControlSettings.Read<FanSettings>(saved,ControlVersion);
  if(!testMode&&saved==null)try{
   var file=FanPath.Combine(data,"fan-curve.ini");
   if(File.Exists(file)){
    var legacy=File.ReadAllText(file).Trim();
    if((FanCurve.Preset(legacy)??FanCurve.Parse(legacy))!=null)fanSettings.Curve=legacy;
   }
  }catch(IOException){}catch(UnauthorizedAccessException){}
  fanDraft=fanSettings.Draft;
  commands.Register("fan.status",null,"查看风扇控制状态、温度、转速与待用曲线",delegate{
   var r=BoardTelemetry.Read();
   return CommandResult.Success((fanClient.State=="bios"?"ABox 未接管":fanClient.Status)+" · "+r.Source,
    new{mode=fanClient.State,channel=fanSettings.Channel,confirmed=fanSettings.Confirmed,resume=fanSettings.Enabled,
        profile=fanDraft.Name,degrees=FanCurve.Degrees,duty=fanDraft.ToString(),
        cpuC=r.Cpu,boardC=r.Board,rpm=r.Fans,sensors=r.Detail,source=r.Source,detail=fanClient.Status,missing=FanClient.Missing(),
        reading=SensorLink.Active,readerError=SensorLink.LastError,usingService=SensorLink.UsingService});
  });
  commands.Register("fan.profile","fan.profile name=silent|balanced|performance|bios","选择预览曲线或交回原控制器。命令不会接管风扇",delegate(CommandArgs args){
   string name=(args.Get("name")??"").Trim().ToLowerInvariant();
   if(name=="bios"){
    bool wasActive=FanInUse;
    if(fanAttempt!=null)fanAttempt.Cancel();
    if(fanSettings.Enabled){fanSettings.Enabled=false;SaveControl(FanKey,fanSettings);}
    fanClient.Stop();RefreshFans();
    return CommandResult.Success(wasActive?"已请求释放风扇控制。":fanClient.State=="bios"?"ABox 未接管风扇。":fanClient.Status);
   }
   var next=FanCurve.Preset(name);
   if(next==null)return CommandResult.Fail("支持 silent、quiet、balanced、performance 和 bios。");
   if(FanInUse)return CommandResult.Fail("请先交回 BIOS 调速。");
   ApplyFanDraft(next);
   return CommandResult.Success("已选择"+FanName()+"曲线，仅供预览。");
  });
  fanTick.Tick+=delegate{
   bool wasBusy=fanClient.Busy;
   fanClient.Pulse();
   if(wasBusy&&!fanClient.Busy){
    if(fanSettings.Enabled){
     fanSettings.Enabled=false;
     SaveControl(FanKey,fanSettings);
    }
    SetStatus(fanClient.Status);
    ResumeMonitoring();
   }
   if(fanPageActive){HardwareSampler.Request();RefreshFans();}
   if(!fanPageActive&&!fanClient.Busy)fanTick.Stop();
  };
 }
 string FanName(){
  return fanDraft.Name=="silent"?"静音":fanDraft.Name=="balanced"?"均衡":fanDraft.Name=="performance"?"性能":"自定义";
 }
 void ApplyFanDraft(FanCurve next){
  fanDraft=next;
  fanSettings.Curve=next.Name=="custom"?next.ToString():next.Name;
  SaveControl(FanKey,fanSettings);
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
  var header=new DockPanel();
  var controls=FanControls();
  DockPanel.SetDock(controls,Dock.Right);header.Children.Add(controls);
  header.Children.Add(FanReadings());
  page.Children.Add(BoxCard(header));
  page.Children.Add(BoxCard(FanEditor()));
  ShowFanDraft();RefreshFans();
  return page;
 }
 FrameworkElement FanReadings(){
  var metrics=new UniformGrid{Columns=4,Rows=1};
  var labels=new[]{"CPU 温度","主板温度","GPU 温度","显卡风扇"};
  for(int i=0;i<labels.Length;i++){
   var cell=new StackPanel();
   cell.Children.Add(BoxText(labels[i],13,"Muted"));
   fanMetrics[i]=BoxText("—",22,"Text",true);
   fanMetrics[i].Margin=new Thickness(0,3,0,0);
   cell.Children.Add(fanMetrics[i]);metrics.Children.Add(cell);
  }
  return metrics;
 }
 FrameworkElement FanEditor(){
  var editor=new StackPanel();
  var header=new DockPanel{Margin=new Thickness(0,0,0,12)};
  fanChoices=BoxSegments(new[]{"静音","均衡","性能"},Array.IndexOf(FanProfiles,fanDraft.Name),i=>{
   if(!fanSync&&i>=0&&!FanInUse)Run("fan.profile",new CommandArgs().Set("name",FanProfiles[i]));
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
     if(!fanSync&&!FanInUse)ApplyFanDraft(fanDraft.Edit(point,(int)dial.Value));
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
  var top=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
  fanRun=BoxButton("启用",delegate{
   if(FanInUse)Run("fan.profile",new CommandArgs().Set("name","bios"));
   else EnableFan(false);
  },true);
  fanRun.MinWidth=84;
  fanSelect=PopupButton(delegate{
   var choices=new List<MenuChoice>();
   for(int i=1;i<=4;i++){
    int channel=i;
    choices.Add(new MenuChoice("SYS_FAN"+channel,fanSettings.Channel==channel,delegate{
     if(FanInUse)return;
     fanSettings.Channel=channel;SaveControl(FanKey,fanSettings);RefreshFans();
    }));
   }
   return choices;
  });
  fanSelect.Margin=new Thickness(0,0,10,0);fanSelect.MinHeight=32;fanSelect.Height=36;
  top.Children.Add(fanSelect);top.Children.Add(fanRun);
  return top;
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
 bool FanContext(FanApproval approved,bool automatic,bool pwmConfirmed){
  return approved.Valid(fanSettings.Channel,fanDraft,pwmConfirmed,
   exiting||boxStopped||Dispatcher.HasShutdownStarted||(!automatic&&!fanPageActive)||testMode||
   sensorSetupBusy||updateState=="updating");
 }
 async Task StartFanTrial(FanApproval approved,bool automatic,bool pwmConfirmed,CancellationToken token){
  token.ThrowIfCancellationRequested();
  if(!FanContext(approved,automatic,pwmConfirmed)||fanClient.Busy)throw new OperationCanceledException();
  if(SensorLink.Connecting&&!SensorLink.UsingService)throw new InvalidOperationException("请等待临时监控授权完成。");
  if(SensorLink.Active){
   resumeMonitor=SensorLink.UsingService;
   SensorLink.Stop();
  }
  // Wait for our reader to relinquish the chip. Never terminate a driver or another app.
  for(int n=0;FanClient.ReaderRunning();n++){
   if(n==50)throw new InvalidOperationException("主板监控尚未退出，请稍后再试。");
   await Task.Delay(160,token);
  }
  token.ThrowIfCancellationRequested();
  if(!FanContext(approved,automatic,pwmConfirmed)||SensorLink.Active||fanClient.Busy)throw new OperationCanceledException();
  fanClient.Begin(approved,pwmConfirmed);fanTick.Start();
  for(int n=0;!fanClient.Running;n++){
   if(!fanClient.Busy||fanClient.State=="stopping")throw new InvalidOperationException(fanClient.Status);
   if(n==100)throw new TimeoutException("风扇校准超时。");
   await Task.Delay(160,token);
  }
 }
 async void EnableFan(bool automatic){
  if(testMode||FanInUse||boxStopped||exiting)return;
  if(fanSettings.Channel==0){SetStatus("请先选择机箱风扇接口。");return;}
  var approved=new FanApproval(fanSettings.Channel,fanDraft);
  var attempt=fanAttempt=new CancellationTokenSource();
  var token=attempt.Token;
  bool accepted=false;
  RefreshFans();
  try{
   string missing=FanClient.Missing();
   if(missing!="")throw new InvalidOperationException(missing);
   if(automatic&&(!fanSettings.Enabled||!fanSettings.Confirmed))return;
   bool pwmConfirmed=fanSettings.Confirmed;
   Func<Task> start=()=>StartFanTrial(approved,automatic,pwmConfirmed,token);
   Func<bool> ready=()=>!token.IsCancellationRequested&&fanClient.Running&&FanContext(approved,automatic,pwmConfirmed);
   if(pwmConfirmed)await start();
   else{
    string channel="SYS_FAN"+approved.Channel;
    if(!VerifyControl("验证风扇调速",
     "请确认 "+channel+" 只接了一把四针机箱风扇，BIOS 已设为 PWM，并已退出其他调速软件。水泵、CPU 风扇、集线器或接线不明时请取消。\n\n开始测试会暂停主板监控，风扇全速运行约 5 秒后切换到"+FanName()+"曲线。",
     "正在校准 "+channel+"，请观察机箱风扇转速。","你观察到 "+channel+" 的风扇转速发生变化了吗？",
     attempt,delegate{pwmConfirmed=true;return start();},ready)){SetStatus("已取消风扇调速。");return;}
   }
   if(!ready())throw new OperationCanceledException();
   accepted=true;fanSettings.Accept();
   SetStatus("已启用 SYS_FAN"+approved.Channel+" 调速。");
   SaveControl(FanKey,fanSettings);
  }catch(OperationCanceledException){SetStatus("已取消风扇调速。");}
  catch(Exception ex){SetStatus("无法启用风扇。"+ex.GetBaseException().Message);}
  finally{
   attempt.Cancel();attempt.Dispose();fanAttempt=null;
   if(!accepted){
    fanClient.Stop();
    if(fanSettings.Enabled){fanSettings.Enabled=false;SaveControl(FanKey,fanSettings);}
    ResumeMonitoring();
   }
   RefreshFans();
  }
 }
 void ResumeMonitoring(){
  if(FanInUse||boxStopped||exiting)return;
  bool manual=resumeMonitor;resumeMonitor=false;
  StartMonitoring(manual);
  if(activePage=="settings")RefreshStartupCard();
 }
 void RefreshFans(){
  if(fanRun==null)return;
  var r=BoardTelemetry.Read();
  fanMetrics[0].Text=HardwareSampler.Celsius(r.Cpu);
  fanMetrics[1].Text=HardwareSampler.Celsius(r.Board);
  fanMetrics[2].Text=HardwareSampler.Celsius(HardwareSampler.LastGpuTemperature);
  fanMetrics[3].Text=HardwareSampler.Value(HardwareSampler.LastGpuFanRpm," RPM");
  string label=fanSettings.Channel>0?"SYS_FAN"+fanSettings.Channel:"机箱风扇接口";
  SetPopupText(fanSelect,label);AutomationProperties.SetName(fanSelect,fanSettings.Channel>0?"机箱风扇接口 "+label:label);
  fanSelect.IsEnabled=fanChoices.IsEnabled=!FanInUse;
  foreach(var dial in fanDials)dial.IsEnabled=!FanInUse;
  bool stopping=fanClient.State=="stopping";
  fanRun.Content=stopping?"停用中…":fanAttempt!=null?"取消":fanClient.Busy?"停用":"启用";
  fanRun.Style=TryFindResource(FanInUse?"SoftButton":"PrimaryButton") as Style;
  fanRun.IsEnabled=!testMode&&!stopping&&(FanInUse||(!sensorSetupBusy&&fanSettings.Channel>0));
  fanRun.ToolTip=FanInUse?fanClient.Status:fanSettings.Channel==0?"请先选择接口":"启用机箱风扇调速";
  ToolTipService.SetShowOnDisabled(fanRun,true);
 }
 void FansVisible(bool on){
  fanPageActive=on;
  if(on){HardwareSampler.Request();RefreshFans();fanTick.Start();}
  else if(!fanClient.Busy)fanTick.Stop();
 }
 void StopFans(){if(fanAttempt!=null)fanAttempt.Cancel();fanTick.Stop();fanClient.Close();}
}
}
