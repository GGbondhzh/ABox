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
 static readonly string[] FanProfiles={"silent","balanced","performance","custom"};
 CheckBox fanInclude,fanSolo;
 UniformGrid fanInputs,fanTable;
 readonly TextBlock[,] fanValues=new TextBlock[3,4];
 readonly int[] fanRoles={FanPort.Cpu,FanPort.Pump,1};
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
  fanSettings.Profile=fanSettings.Mode;
  var restored=fanBoard?fanLayout.Find(fanSettings.Channel):null;
  if(restored==null||restored.Hybrid)fanSettings.Channel=fanBoard?FanPort.Cpu:0;
  if(fanSettings.Enabled){
   var savedGroup=fanSettings.Plan(fanLayout,null,true);
   if(!FanClient.Elevated||FanSettings.Mask(savedGroup)!=fanSettings.ResumeMask||ManualOnly(savedGroup))
    fanSettings.Enabled=false;
  }
  fanDraft=fanSettings.Draft;
  commands.Register("fan.status",null,"查看风扇控制状态、温度、转速与待用曲线",delegate{
   var r=BoardTelemetry.Read();
   bool mismatch=fanBoard&&fanLayout.Mismatch(r.Detail);
   bool list=fanBoard&&(!mismatch||ControlBoard.Current.Msi);
   var sample=mismatch?null:r.Detail;
   var plan=fanSettings.Plan(fanLayout,r.Detail);
   bool verified=FanInUse?fanSettings.Confirmed:plan.Length>0&&plan.All(a=>fanSettings.Verified(a.Channel));
   return CommandResult.Success((fanClient.State=="bios"?"ABox 未接管":fanClient.Status)+" · "+r.Source,
    new{mode=fanClient.State,channel=fanSettings.Channel,confirmed=verified,resume=fanSettings.Enabled,
        vendor=ControlBoard.Current.Vendor,board=ControlBoard.Current.Product,expectedChip=fanBoard?fanLayout.Chip:null,
        boardVersion=ControlBoard.Current.Version,portCount=list?(int?)fanLayout.Ports.Length:null,
        controllerMismatch=mismatch,ports=!list?null:fanLayout.Ports.Select(p=>new{name=p.Name,
         channel=fanSettings.Role(p),controller=p.Controller,hybrid=p.Hybrid,
         curve=fanSettings.Role(p)==0?null:fanSettings.For(fanSettings.Role(p)).ToString(),
         active=fanClient.Controls(p),skip=fanClient.Controls(p)?null:mismatch?"控制器不匹配":fanSettings.Skip(fanLayout,p,sample),
         fanChannel=p.Hybrid?p.FanChannel:FanPort.IsPump(p.Channel)?0:p.Channel,pumpChannel=FanPort.IsPump(p.Channel)?p.Channel:0,
         rpm=p.Rpm(sample),duty=p.Duty(sample),readOnly=mismatch||p.Channel==0}).ToArray(),
        conflict=testMode||!fanBoard?null:FanConflict.Current(false),requiresElevation=!FanClient.Elevated,
        profile=fanDraft.Name,scope=fanSettings.One?"selected":"all",editable=fanBoard&&fanDraft.Name=="custom"&&!FanInUse,degrees=FanCurve.Degrees,duty=fanDraft.ToString(),
        cpuC=r.Cpu,boardC=r.Board,rpm=r.Fans,sensors=r.Detail,source=r.Source,detail=fanFailure??fanClient.Status,missing=FanClient.Missing(),
        reading=SensorLink.Active,readerError=SensorLink.LastError,usingService=SensorLink.UsingService});
  });
  commands.Register("fan.profile","fan.profile name=silent|balanced|performance|custom|bios","选择预览曲线或交回原控制器。命令不会接管风扇",delegate(CommandArgs args){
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
   if(next==null&&name!="custom")return CommandResult.Fail("支持 silent、quiet、balanced、performance、custom 和 bios。");
   if(FanInUse)return CommandResult.Fail("请先交回 BIOS 调速。");
   fanSettings.Profile=next==null?"custom":next.Name;
   UpdateFanDraft();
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
 void UpdateFanDraft(){
  fanFailure=null;fanDraft=fanSettings.Draft;
  SaveControl(FanKey,fanSettings);
  ShowFanDraft();RefreshFans();
 }
 void ShowFanDraft(){
  if(fanGraph==null)return;
  fanSync=true;
  try{
   bool custom=fanDraft.Name=="custom";
   fanInputs.Visibility=fanSolo.Visibility=custom?Visibility.Visible:Visibility.Collapsed;
   fanTable.Visibility=custom?Visibility.Collapsed:Visibility.Visible;
   fanSolo.IsChecked=fanSettings.One;
   fanInclude.Visibility=fanSettings.One?Visibility.Collapsed:Visibility.Visible;
   fanInclude.IsChecked=fanSettings.Included(fanSettings.Channel);
   if(!custom)for(int role=0;role<fanRoles.Length;role++){
    var curve=FanCurve.Preset(fanDraft.Name,fanRoles[role]);
    bool selected=FanPort.IsPump(fanSettings.Channel)?role==1:FanPort.IsCpu(fanSettings.Channel)?role==0:role==2;
    for(int i=0;i<4;i++){
     fanValues[role,i].Text=curve[i]+"%";
     fanValues[role,i].SetResourceReference(TextBlock.ForegroundProperty,selected?"Accent":"Text");
    }
   }
   fanChoices.SelectedIndex=Array.IndexOf(FanProfiles,fanDraft.Name);
   for(int i=0;i<fanPointLabels.Length;i++){
    fanPointLabels[i].Text=fanDraft[i]+"%";
    if(i<fanDials.Length){
     fanDials[i].Minimum=FanCurve.MinimumFor(fanSettings.Channel);
     fanDials[i].Value=fanDraft[i];
    }
   }
  }finally{fanSync=false;}
  fanPreset.Text=fanLayout.Find(fanSettings.Channel).Name+" · "+(fanDraft.Name=="custom"?"自定义曲线":"固定曲线");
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
  fanChoices=BoxSegments(new[]{"静音","均衡","性能","自定义"},Array.IndexOf(FanProfiles,fanDraft.Name),i=>{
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
  fanTable=new UniformGrid{Rows=5,Columns=4};
  foreach(var label in new[]{"温度","CPU","水泵","系统"})fanTable.Children.Add(BoxText(label,12,"Muted"));
  for(int i=0;i<4;i++){
   fanTable.Children.Add(BoxText(FanCurve.Degrees[i]+" °C",12,"Muted"));
   for(int role=0;role<3;role++)fanTable.Children.Add(fanValues[role,i]=BoxText("",13,"Text",true));
  }
  Grid.SetColumn(fanTable,1);chart.Children.Add(fanTable);
  var inputs=fanInputs=new UniformGrid{Rows=4,Columns=1};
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
     if(fanSync||FanInUse||fanDraft.Name!="custom")return;
     fanSettings.SetDraft(fanDraft.Edit(point,(int)dial.Value,fanSettings.Channel));UpdateFanDraft();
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
  fanSettings.Select(fanLayout.Find(channel),channel);
  UpdateFanDraft();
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
  fanInclude=new CheckBox{Content="加入一键调速",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,16,0)};
  fanInclude.Click+=delegate{
   if(!fanSync&&!FanInUse){fanSettings.Include(fanSettings.Channel,fanInclude.IsChecked==true);UpdateFanDraft();}
  };
  fanSolo=new CheckBox{Content="仅调此接口",VerticalAlignment=VerticalAlignment.Center};
  fanSolo.Click+=delegate{
   if(!fanSync&&!FanInUse){fanSettings.Single=fanSolo.IsChecked==true;UpdateFanDraft();}
  };
  top.Children.Add(fanInclude);top.Children.Add(fanSolo);
  panel.Children.Add(top);
  fanHint=BoxText("",12,"Muted");fanHint.Margin=new Thickness(0,6,0,0);panel.Children.Add(fanHint);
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
 bool ManualOnly(FanApproval[] group){
  return group.Any(a=>FanPort.IsPump(a.Channel)||fanLayout.Find(a.Channel).Hybrid);
 }
 bool FanContext(FanApproval draft,bool automatic,bool pwmConfirmed){
  // Every edit, role, inclusion and profile change replaces the preview object.
  return draft.Valid(fanSettings.Channel,fanDraft,pwmConfirmed,exiting||boxStopped||Dispatcher.HasShutdownStarted||
   (!automatic&&!fanPageActive)||testMode||sensorSetupBusy||updateState=="updating");
 }
 async Task StartFanTrial(FanApproval[] group,FanApproval draft,bool automatic,bool pwmConfirmed,CancellationToken token){
  token.ThrowIfCancellationRequested();
  if(!FanContext(draft,automatic,pwmConfirmed)||fanClient.Busy)throw new OperationCanceledException();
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
  if(!FanContext(draft,automatic,pwmConfirmed)||SensorLink.Active||fanClient.Busy)throw new OperationCanceledException();
  fanClient.Begin(group,pwmConfirmed);fanTick.Start();
  for(int n=0;!fanClient.Running;n++){
   if(!fanClient.Busy||fanClient.State=="stopping")throw new InvalidOperationException(fanClient.Status);
   if(n==270)throw new TimeoutException("风扇授权或校准超时。");
   await Task.Delay(160,token);
  }
 }
 async void EnableFan(bool automatic){
  if(testMode||FanInUse||boxStopped||exiting)return;
  var sample=BoardTelemetry.Read().Detail;
  var group=fanSettings.Plan(fanLayout,sample,automatic);
  if(group.Length==0){SetStatus("未找到可调速接口。");return;}
  fanFailure=null;
  var draft=new FanApproval(fanSettings.Channel,fanDraft);
  var attempt=fanAttempt=new CancellationTokenSource();
  var token=attempt.Token;
  bool accepted=false;
  RefreshFans();
  try{
   if(fanLayout.Mismatch(BoardTelemetry.Read().Detail))throw new InvalidOperationException("风扇控制器与当前主板接口表不匹配。");
   string missing=FanClient.Missing();
   if(missing!="")throw new InvalidOperationException(missing);
   FanConflict.Check(false);
   bool pump=group.Any(a=>FanPort.IsPump(a.Channel));
   bool manualOnly=ManualOnly(group);
   if(automatic&&(manualOnly||!fanSettings.Enabled||!fanSettings.Confirmed||FanSettings.Mask(group)!=fanSettings.ResumeMask))return;
   bool pwmConfirmed=!manualOnly&&group.All(a=>fanSettings.Verified(a.Channel));
   Func<Task> start=()=>StartFanTrial(group,draft,automatic,pwmConfirmed,token);
   Func<bool> ready=()=>!token.IsCancellationRequested&&fanClient.Running&&FanContext(draft,automatic,pwmConfirmed);
   if(pwmConfirmed)await start();
   else{
    string names=String.Join("、",group.Select(a=>fanLayout.Find(a.Channel).Name+
     (FanPort.IsPump(a.Channel)?"（水泵）":FanPort.IsCpu(a.Channel)?"（CPU）":"（系统）")));
    string caution=pump?"水泵必须支持 90%–100% PWM 连续运行。要求恒定全速、仅测速或三针泵请取消并排除该接口。":"";
    if(group.Any(a=>fanLayout.Find(a.Channel).Controller==fanLayout.Secondary))
     caution+="技嘉辅助芯片的其他接口可能暂停自动调速，请留意 SYS_FAN4–6。";
    if(!VerifyControl("验证风扇调速",
     FanName()+" · "+names+"\n\n请确认每路仅直连一台匹配的四针设备，BIOS 已设 PWM，其他调速已关闭。接线不明或使用集线器请取消。"+caution+
     "\n\n将暂停监控并全速校准。"+(pump?"水泵会短暂降至 90%，再恢复全速。":"风扇全速约 5 秒。"),
     "请按 Windows 提示授权，观察各路转速。","上述 "+group.Length+" 路设备的转速都按预期变化了吗？",
     attempt,delegate{pwmConfirmed=true;return start();},ready,!manualOnly&&FanClient.Elevated,
     ()=>fanClient.Busy?fanClient.Status:"等待调速助手…")){SetStatus("已取消风扇调速。");return;}
   }
   if(!ready())throw new OperationCanceledException();
   accepted=true;fanSettings.Accept(group,!manualOnly&&FanClient.Elevated);
   SetStatus("已启用"+FanName()+"模式，共 "+group.Length+" 路。");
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
   bool controlled=fanClient.Controls(item);
   string skip=controlled?null:fanClient.Busy?"本次未接管":fanSettings.Skip(fanLayout,item,sample);
   button.ToolTip=item.Name+" · "+(controlled?"本次调速":mismatch?"控制器不匹配":skip??"将参与调速")+
    (item.Hybrid?"\n点击选择四针风扇或水泵。":"")+"\n百分比为占空比，0 RPM 可能表示未接、停转或无反馈。";
   var value=item.Rpm(sample);
   fanSpeeds[i].Text=value.HasValue?value+" RPM":"—";
   fanDuties[i].Text=HardwareSampler.Percent(item.Duty(sample));
   button.SetResourceReference(Button.BorderBrushProperty,selected||controlled?"Accent":"ButtonLine");
   button.BorderThickness=new Thickness(selected?2:1);
   button.IsEnabled=!mismatch&&!FanInUse&&item.Channel>0;
   button.Opacity=controlled||selected||skip==null||item.Channel==0?1:.68;
   AutomationProperties.SetName(button,item.Name+" "+fanSpeeds[i].Text+" "+fanDuties[i].Text+
    (selected?" 已选择":item.Channel==0?" 仅监测":""));
  }
  var port=fanLayout.Find(fanSettings.Channel);
  var group=fanSettings.Plan(fanLayout,r.Detail);
  string skipped=fanSettings.Skip(fanLayout,port,sample);
  fanSelection.Text=port.Name+(port.Hybrid?(FanPort.IsPump(fanSettings.Channel)?" · 水泵":" · 风扇"):"");
  string blocked=mismatch?"控制器与接口表不匹配。":group.Length==0?
   (sample==null?"请先在设置中开启主板监控。":"暂无可调速接口。"+skipped):null;
  string conflict=testMode||FanInUse?null:FanConflict.Current(false);
  string info=(skipped==null?"":port.Name+" · "+skipped+"。")+
   (fanSettings.One?"仅应用到所选接口。":"只调节有反馈的可控接口。空接口和只读接口会跳过。");
  if(!fanSettings.One&&fanLayout.Ports.Any(p=>p.Hybrid&&fanSettings.Role(p)==0&&p.Rpm(sample)>0))
   info+=" 请点击混合接口选择风扇或水泵。";
  fanHint.Text=FanInUse||fanClient.State=="unconfirmed"?fanClient.Status:
   mismatch?blocked+r.Fans:conflict??fanFailure??blocked??info;
  fanChoices.IsEnabled=fanInclude.IsEnabled=fanSolo.IsEnabled=!FanInUse;
  foreach(var dial in fanDials)dial.IsEnabled=!FanInUse&&fanSettings.Mode=="custom";
  bool stopping=fanClient.State=="stopping";
  fanRun.Content=stopping?"停用中…":fanAttempt!=null?"取消":fanClient.Busy?"停用":
   fanSettings.One?"启用此接口":group.Length==0?"一键启用":"一键启用 "+group.Length+" 路";
  fanRun.Style=TryFindResource(FanInUse?"SoftButton":"PrimaryButton") as Style;
  fanRun.IsEnabled=!testMode&&!stopping&&(FanInUse||(!sensorSetupBusy&&blocked==null&&conflict==null));
  fanRun.ToolTip=FanInUse?fanClient.Status:blocked??conflict??(FanName()+" · "+
   String.Join("、",group.Select(a=>fanLayout.Find(a.Channel).Name)));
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
