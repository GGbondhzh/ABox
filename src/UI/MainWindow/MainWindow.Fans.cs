using System;
using System.Linq;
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
 TextBlock fanPreset;
 readonly TextBlock[] fanMetrics=new TextBlock[4],fanPointLabels=new TextBlock[FanCurve.Degrees.Length];
 readonly Slider[] fanDials=new Slider[FanCurve.Degrees.Length-1];
 static readonly string[] FanProfiles={"silent","balanced","performance"};
 Canvas fanGraph;
 ListBox fanChoices;
 Button fanRun;
 FanLayout fanLayout;
 bool fanBoard {get{return fanLayout!=null;}}
 Button[] fanPorts;
 TextBlock[] fanSpeeds,fanDuties;
 TextBlock fanHint,fanSelection;
 string fanFailure;

 void RegisterFanCommands(){
  fanLayout=testMode?FanLayout.Mortar:FanLayout.Current;
  string saved=testMode||FanKey==null?null:LoadSetting(FanKey);
  fanSettings=ControlSettings.Read<FanSettings>(saved,ControlVersion);
  if(!testMode&&fanBoard&&saved==null&&ControlBoard.Current.Msi)try{
   var file=FanPath.Combine(data,"fan-curve.ini");
   if(File.Exists(file)){
    var legacy=File.ReadAllText(file).Trim();
    if((FanCurve.Preset(legacy)??FanCurve.Parse(legacy))!=null)fanSettings.Curve=legacy;
   }
  }catch(IOException){}catch(UnauthorizedAccessException){}
  var restored=fanBoard?fanLayout.Find(fanSettings.Channel):null;
  if(restored==null)fanSettings.Channel=0;
  if(restored==null||restored.Hybrid||!fanSettings.Confirmed||!FanClient.Elevated||FanPort.IsPump(fanSettings.Channel))fanSettings.Enabled=false;
  fanDraft=fanSettings.Draft;
  commands.Register("fan.status",null,"查看风扇控制状态、温度、转速与待用曲线",delegate{
   var r=BoardTelemetry.Read();
   bool mismatch=fanBoard&&fanLayout.Mismatch(r.Detail);
   bool list=fanBoard&&(!mismatch||ControlBoard.Current.Msi);
   var sample=mismatch?null:r.Detail;
   return CommandResult.Success((fanClient.State=="bios"?"ABox 未接管":fanClient.Status)+" · "+r.Source,
    new{mode=fanClient.State,channel=fanSettings.Channel,confirmed=fanSettings.Confirmed,resume=fanSettings.Enabled,
        vendor=ControlBoard.Current.Vendor,board=ControlBoard.Current.Product,expectedChip=fanBoard?fanLayout.Chip:null,
        boardVersion=ControlBoard.Current.Version,portCount=list?(int?)fanLayout.Ports.Length:null,
        controllerMismatch=mismatch,ports=!list?null:fanLayout.Ports.Select(p=>new{name=p.Name,
         channel=p.Matches(fanSettings.Channel)?fanSettings.Channel:p.Channel,controller=p.Controller,hybrid=p.Hybrid,
         fanChannel=p.Hybrid?p.FanChannel:FanPort.IsPump(p.Channel)?0:p.Channel,pumpChannel=FanPort.IsPump(p.Channel)?p.Channel:0,
         rpm=p.Rpm(sample),duty=p.Duty(sample),readOnly=mismatch||p.Channel==0}).ToArray(),
        conflict=testMode||!fanBoard?null:FanConflict.Current(false),requiresElevation=!FanClient.Elevated,
        profile=fanDraft.Name,degrees=FanCurve.Degrees,duty=fanDraft.ToString(),
        cpuC=r.Cpu,boardC=r.Board,rpm=r.Fans,sensors=r.Detail,source=r.Source,detail=fanFailure??fanClient.Status,missing=FanClient.Missing(),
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
   if(!fanBoard)return CommandResult.Fail("此主板仅支持风扇监测。");
   var next=FanCurve.Preset(name,fanSettings.Channel);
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
    fanFailure=fanClient.Status;
    SetStatus(fanFailure);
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
  fanSettings.SetDraft(next);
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
    if(i<fanDials.Length){
     fanDials[i].Minimum=FanCurve.MinimumFor(fanSettings.Channel);
     fanDials[i].Value=fanDraft[i];
    }
   }
  }finally{fanSync=false;}
  fanPreset.Text=(FanPort.IsPump(fanSettings.Channel)?"水泵 · 90–100%  ":"")+(fanDraft.Name=="custom"?"自定义曲线":"调速曲线");
  DrawFans();
 }
 Slider FanSlider(string name,int min,int max,int value){
  var s=new Slider{Minimum=min,Maximum=max,Value=value,TickFrequency=1,SmallChange=1,LargeChange=5,
   IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Style=TryFindResource("ValueSlider") as Style};
  AutomationProperties.SetName(s,name);return s;
 }
 FrameworkElement BuildFansPage(){
  var page=new StackPanel();
  var hardware=new StackPanel();
  hardware.Children.Add(FanReadings());
  if(fanBoard)hardware.Children.Add(FanControls());
  else hardware.Children.Add(fanHint=BoxText("",13,"Muted"));
  var readout=BoxCard(hardware);
  readout.Padding=new Thickness(18,12,18,12);
  page.Children.Add(readout);
  if(fanBoard){
   var editor=BoxCard(FanEditor());editor.Padding=readout.Padding;
   page.Children.Add(editor);
  }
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
  fanGraph=new Canvas{Height=134,Margin=new Thickness(0,0,24,0),ClipToBounds=true};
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
  editor.Children.Add(chart);
  return editor;
 }
 void SelectFanPort(int channel){
  if(FanInUse||!fanBoard||fanLayout.Find(channel)==null)return;
  fanSettings.Channel=channel;fanDraft=fanSettings.Draft;fanFailure=null;
  SaveControl(FanKey,fanSettings);ShowFanDraft();RefreshFans();
 }
 FrameworkElement FanControls(){
  var panel=new StackPanel{Margin=new Thickness(0,12,0,0)};
  int count=fanLayout.Ports.Length;
  fanPorts=new Button[count];fanSpeeds=new TextBlock[count];fanDuties=new TextBlock[count];
  var row=new UniformGrid{Columns=count>7?(count+1)/2:count,Margin=new Thickness(-3,0,-3,8)};
  panel.Children.Add(row);
  for(int i=0;i<fanPorts.Length;i++){
   var port=fanLayout.Ports[i];
   Button button=null;
   button=fanPorts[i]=BoxButton("",delegate{
    if(FanInUse||port.Channel==0)return;
    if(!port.Hybrid){SelectFanPort(port.Channel);return;}
    OpenMenu(button,
     new MenuChoice("连接四针风扇",fanSettings.Channel==port.FanChannel,()=>SelectFanPort(port.FanChannel)),
     new MenuChoice("连接四针水泵（90–100%）",fanSettings.Channel==port.Channel,()=>SelectFanPort(port.Channel)));
   });
   button.Margin=new Thickness(3,0,3,4);button.Padding=new Thickness(0,7,0,7);
   var cell=new StackPanel();
   var name=BoxText(port.Name,12,"Muted");
   if(port.Hybrid&&port.Name.Length>10)name.FontSize=11;
   var speed=fanSpeeds[i]=BoxText("",14,"Text",true);
   speed.Margin=new Thickness(0,3,0,2);
   var duty=fanDuties[i]=BoxText("",12,"Muted");
   foreach(var label in new[]{name,speed,duty}){
    label.TextAlignment=TextAlignment.Center;label.TextWrapping=TextWrapping.NoWrap;cell.Children.Add(label);
   }
   button.Content=cell;
   button.ToolTip=(port.RpmId==null?port.Name+" 暂无对应传感器，仅列出接口":port.Channel==0?port.Name+" 仅监测":port.Hybrid?"按 "+port.Name+" 实际接线选择风扇或水泵":"选择 "+port.Name+" 调速")+
    "\n百分比为占空比，0 RPM 可能表示未接、停转或无反馈。";
   ToolTipService.SetShowOnDisabled(button,true);
   row.Children.Add(button);
  }
  var top=new DockPanel();
  fanRun=BoxButton("启用",delegate{
   if(FanInUse)Run("fan.profile",new CommandArgs().Set("name","bios"));
   else EnableFan(false);
  },true);
  fanRun.MinWidth=84;fanRun.Margin=new Thickness(12,0,0,0);
  DockPanel.SetDock(fanRun,Dock.Right);top.Children.Add(fanRun);
  fanSelection=BoxText("",14,"Text",true);fanSelection.Margin=new Thickness(0,0,12,0);
  top.Children.Add(fanSelection);
  fanHint=BoxText("",12,"Muted");top.Children.Add(fanHint);
  panel.Children.Add(top);
  return panel;
 }
 void DrawFans(){
  if(fanGraph==null)return;
  double w=fanGraph.ActualWidth;
  if(w<100)return;
  fanGraph.Children.Clear();
  double minTemp=FanCurve.Degrees[0]-5,maxTemp=FanCurve.FullSpeedCelsius+5;
  Func<double,double> x=t=>44+(w-54)*(t-minTemp)/(maxTemp-minTemp);
  int min=FanPort.IsPump(fanSettings.Channel)?88:40;
  Func<double,double> y=v=>fanGraph.Height-28-(v-min)*(fanGraph.Height-40)/(100-min);
  for(int level=min;level<=100;level+=(100-min)/3){
   var label=BoxText(level+"%",12,"Muted");Canvas.SetTop(label,y(level)-8);fanGraph.Children.Add(label);
   var line=new Line{X1=x(minTemp),X2=x(maxTemp),Y1=y(level),Y2=y(level),StrokeThickness=1};
   line.SetResourceReference(Shape.StrokeProperty,"Line");fanGraph.Children.Add(line);
  }
  var plot=new Polyline{StrokeThickness=2.5,StrokeLineJoin=PenLineJoin.Round};
  plot.SetResourceReference(Shape.StrokeProperty,"Accent");
  plot.Points.Add(new Point(x(minTemp),y(fanDraft[0])));
  for(int i=0;i<FanCurve.Degrees.Length;i++)plot.Points.Add(new Point(x(FanCurve.Degrees[i]),y(fanDraft[i])));
  plot.Points.Add(new Point(x(maxTemp),y(100)));
  var area=new Polygon{Points=new PointCollection(plot.Points),Opacity=.12};
  area.Points.Add(new Point(x(maxTemp),y(min)));area.Points.Add(new Point(x(minTemp),y(min)));
  area.SetResourceReference(Shape.FillProperty,"Accent");fanGraph.Children.Add(area);fanGraph.Children.Add(plot);
  for(int i=0;i<FanCurve.Degrees.Length;i++){
   int t=FanCurve.Degrees[i];
   var label=BoxText(t+" °C",12,"Muted");label.Width=50;label.TextAlignment=TextAlignment.Center;
   Canvas.SetLeft(label,x(t)-25);Canvas.SetTop(label,y(min)+8);fanGraph.Children.Add(label);
   var dot=new Ellipse{Width=10,Height=10,StrokeThickness=2,ToolTip=t+" °C  ·  "+fanDraft[i]+"%"};
   dot.SetResourceReference(Shape.FillProperty,"ButtonBack");dot.SetResourceReference(Shape.StrokeProperty,"Accent");
   Canvas.SetLeft(dot,x(t)-5);Canvas.SetTop(dot,y(fanDraft[i])-5);fanGraph.Children.Add(dot);
  }
 }
 bool FanContext(FanApproval approved,bool automatic,bool pwmConfirmed){
  return approved.Valid(fanSettings.Channel,fanDraft,pwmConfirmed,
   exiting||boxStopped||Dispatcher.HasShutdownStarted||(!automatic&&!fanPageActive)||testMode||
   sensorSetupBusy||updateState=="updating");
 }
 async Task StartFanTrial(FanApproval approved,bool automatic,bool pwmConfirmed,CancellationToken token){
  token.ThrowIfCancellationRequested();
  if(!FanContext(approved,automatic,pwmConfirmed)||fanClient.Busy)throw new OperationCanceledException();
  FanConflict.Check(false);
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
   if(n==270)throw new TimeoutException("风扇授权或校准超时。");
   await Task.Delay(160,token);
  }
 }
 async void EnableFan(bool automatic){
  if(testMode||FanInUse||boxStopped||exiting)return;
  var port=fanBoard?fanLayout.Find(fanSettings.Channel):null;
  if(!fanBoard||port==null){SetStatus("请先选择支持调速的主板接口。");return;}
  fanFailure=null;
  var approved=new FanApproval(fanSettings.Channel,fanDraft);
  var attempt=fanAttempt=new CancellationTokenSource();
  var token=attempt.Token;
  bool accepted=false;
  RefreshFans();
  try{
   if(fanLayout.Mismatch(BoardTelemetry.Read().Detail))throw new InvalidOperationException("风扇控制器与当前主板接口表不匹配。");
   string missing=FanClient.Missing();
   if(missing!="")throw new InvalidOperationException(missing);
   FanConflict.Check(false);
   bool pump=FanPort.IsPump(approved.Channel);
   bool manualOnly=pump||port.Hybrid;
   if(automatic&&(manualOnly||!fanSettings.Enabled||!fanSettings.Confirmed))return;
   bool pwmConfirmed=fanSettings.Confirmed&&!manualOnly;
   Func<Task> start=()=>StartFanTrial(approved,automatic,pwmConfirmed,token);
   Func<bool> ready=()=>!token.IsCancellationRequested&&fanClient.Running&&FanContext(approved,automatic,pwmConfirmed);
   if(pwmConfirmed)await start();
   else{
    string device=pump?"水泵":FanPort.IsCpu(approved.Channel)?"CPU 风扇":"机箱风扇";
    string caution=pump?"请核对水泵说明书，须明确支持 90%–100% PWM 连续运行。三针、仅测速、要求恒定全速或型号不明时请取消。":"接有水泵、集线器或接线不明时请取消。";
    if(port.Controller==fanLayout.Secondary)caution+="\n调速期间，技嘉可能暂停同一辅助芯片上其他接口的自动调速。请同时留意 SYS_FAN4–6 的转速。";
    string trial=pump?"先全速，再以 90% 运行约 4 秒，回到全速后":"全速约 5 秒后";
    if(!VerifyControl("验证风扇调速",
     "请确认 "+port.Name+" 仅直连一个四针 "+device+"，BIOS 已设为 PWM，其他调速已关闭。"+caution+
     "\n\n测试会暂停只读监控，授权后"+trial+"切换到"+FanName()+"曲线。",
     "请按 Windows 提示授权，观察 "+port.Name+" 的转速。","你观察到 "+port.Name+" 的转速发生变化了吗？",
     attempt,delegate{pwmConfirmed=true;return start();},ready,!manualOnly&&FanClient.Elevated,
     ()=>fanClient.Busy?fanClient.Status:"等待调速助手…")){SetStatus("已取消风扇调速。");return;}
   }
   if(!ready())throw new OperationCanceledException();
   accepted=true;fanSettings.Accept();
   fanSettings.Enabled=!manualOnly&&FanClient.Elevated;
   SetStatus("已启用 "+port.Name+" 调速。");
   SaveControl(FanKey,fanSettings);
  }catch(OperationCanceledException){SetStatus("已取消风扇调速。");}
  catch(Exception ex){fanFailure=ex.GetBaseException().Message;SetStatus("无法启用风扇。"+fanFailure);}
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
  if(fanHint==null)return;
  var r=BoardTelemetry.Read();
  fanMetrics[0].Text=HardwareSampler.Celsius(r.Cpu);
  fanMetrics[1].Text=HardwareSampler.Celsius(r.Board);
  fanMetrics[2].Text=HardwareSampler.Celsius(HardwareSampler.LastGpuTemperature);
  fanMetrics[3].Text=HardwareSampler.Value(HardwareSampler.LastGpuFanRpm," RPM");
  if(!fanBoard){fanHint.Text="此主板仅支持风扇监测。"+r.Fans;return;}
  bool mismatch=fanLayout.Mismatch(r.Detail);
  var sample=mismatch?null:r.Detail;
  for(int i=0;i<fanPorts.Length;i++){
   var item=fanLayout.Ports[i];
   var button=fanPorts[i];
   button.Visibility=mismatch&&!ControlBoard.Current.Msi?Visibility.Collapsed:Visibility.Visible;
   bool selected=item.Matches(fanSettings.Channel);
   var value=item.Rpm(sample);
   fanSpeeds[i].Text=value.HasValue?value+" RPM":"—";
   fanDuties[i].Text=HardwareSampler.Percent(item.Duty(sample));
   button.SetResourceReference(Button.BorderBrushProperty,selected?"Accent":"ButtonLine");
   button.BorderThickness=new Thickness(selected?2:1);
   button.IsEnabled=!mismatch&&!FanInUse&&item.Channel>0;
   button.Opacity=button.IsEnabled||selected||item.Channel==0?1:.68;
   AutomationProperties.SetName(button,item.Name+" "+fanSpeeds[i].Text+" "+fanDuties[i].Text+
    (selected?" 已选择":item.Channel==0?" 仅监测":""));
  }
  var port=fanLayout.Find(fanSettings.Channel);
  var rpm=port==null?null:port.Rpm(r.Detail);
  fanSelection.Text=mismatch?"主板风扇":port==null?"选择接口（共 "+fanPorts.Length+" 路）":port.Name+
   (port.Hybrid?(FanPort.IsPump(fanSettings.Channel)?" · 水泵":" · 风扇"):"");
  string blocked=mismatch?"控制器与接口表不匹配，仅显示原始读数。":port==null?"请选择调速接口。":
   r.Detail!=null&&(!rpm.HasValue||(!fanLayout.Ite&&!port.Duty(r.Detail).HasValue))?"缺少匹配的转速或占空比反馈。":
   rpm.HasValue&&rpm.Value<250?"转速过低，无法校准。":null;
  string conflict=testMode||FanInUse?null:FanConflict.Current(false);
  fanHint.Text=FanInUse||fanClient.State=="unconfirmed"?fanClient.Status:
   mismatch?blocked+r.Fans:
   conflict??fanFailure??(r.Detail==null?r.Source:blocked??(fanLayout.Ite&&!port.Duty(r.Detail).HasValue?
    "自动调速可能不报告占空比。启用后将核对全速反馈。":"0 RPM 表示未接、停转或无反馈。百分比为占空比。"));
  fanChoices.IsEnabled=!FanInUse;
  foreach(var dial in fanDials)dial.IsEnabled=!FanInUse;
  bool stopping=fanClient.State=="stopping";
  fanRun.Content=stopping?"停用中…":fanAttempt!=null?"取消":fanClient.Busy?"停用":"启用";
  fanRun.Style=TryFindResource(FanInUse?"SoftButton":"PrimaryButton") as Style;
  fanRun.IsEnabled=!testMode&&!stopping&&(FanInUse||(!sensorSetupBusy&&blocked==null&&conflict==null));
  fanRun.ToolTip=FanInUse?fanClient.Status:blocked??conflict??"启用所选接口的 PWM 调速";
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
