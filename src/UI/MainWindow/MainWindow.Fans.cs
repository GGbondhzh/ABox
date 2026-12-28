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
 readonly TextBlock[] fanMetrics=new TextBlock[4];
 static readonly string[] FanProfiles={"silent","balanced","performance","custom"};
 ListBox fanChoices;
 Button fanRun,fanWiring;
 FanLayout fanLayout;
 bool fanBoard {get{return fanLayout!=null;}}
 Button[] fanPorts;
 TextBlock[] fanSpeeds,fanDuties;
 TextBlock fanHint;
 string fanFailure;
 int fanRefreshPending;

 void RegisterFanCommands(){
  fanLayout=testMode?FanLayout.Mortar:FanLayout.Current;
  string saved=testMode||FanKey==null?null:LoadSetting(FanKey);
  fanSettings=ControlSettings.Read<FanSettings>(saved,ControlBoard.Current.Identity);
  if(!testMode&&fanBoard&&saved==null&&ControlBoard.Current.Msi)try{
   var file=FanPath.Combine(data,"fan-curve.ini");
   if(File.Exists(file)){
    var legacy=File.ReadAllText(file).Trim();
    if((FanCurve.Preset(legacy)??FanCurve.Parse(legacy))!=null)fanSettings.Curve=legacy;
   }
  }catch(IOException){}catch(UnauthorizedAccessException){}
  fanSettings.Profile=fanSettings.Mode;
  fanSettings.Channel=fanBoard?FanPort.Cpu:0;
  fanDraft=fanSettings.Draft;
  fanClient.Changed+=delegate{
   if(Dispatcher.HasShutdownStarted||Interlocked.Exchange(ref fanRefreshPending,1)!=0)return;
   Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
    Interlocked.Exchange(ref fanRefreshPending,0);
    if(fanPageActive&&!boxStopped)RefreshFans();
   }));
  };
  commands.Register("fan.status",null,"查看风扇控制状态、温度、转速与待用曲线",delegate{
   var r=BoardTelemetry.Read();
   bool mismatch=fanBoard&&fanLayout.Mismatch(r.Detail);
   bool list=fanBoard&&(!mismatch||ControlBoard.Current.Msi);
   var sample=mismatch?null:r.Detail;
   var active=fanClient.Active;
   var plan=active??fanSettings.Plan(fanLayout,r.Detail);
   bool verified=FanInUse?fanSettings.Confirmed:plan.Length>0&&plan.All(a=>fanSettings.Verified(a.Channel));
   return CommandResult.Success((fanClient.State=="bios"?"ABox 未接管":fanClient.Status)+" · "+r.Source,
    new{mode=fanClient.State,channel=fanSettings.Selected,confirmed=verified,resume=fanSettings.Enabled,
        vendor=ControlBoard.Current.Vendor,board=ControlBoard.Current.Product,expectedChip=fanBoard?fanLayout.Chip:null,
        boardVersion=ControlBoard.Current.Version,portCount=list?(int?)fanLayout.Ports.Length:null,
        controllerMismatch=mismatch,ports=!list?null:fanLayout.Ports.Select(p=>new{name=p.Name,
         channel=fanSettings.Role(p),controller=p.Controller,hybrid=p.Hybrid,
         curve=fanSettings.Role(p)==0?null:fanSettings.For(fanSettings.Role(p)).ToString(),
         activeCurve=active==null?null:active.Where(a=>p.Matches(a.Channel)).Select(a=>a.Curve.ToString()).FirstOrDefault(),
         active=fanClient.Controls(p),skip=fanClient.Controls(p)?null:mismatch?"控制器不匹配":fanSettings.Skip(fanLayout,p,sample),
         fanChannel=p.Hybrid?p.FanChannel:FanPort.IsPump(p.Channel)?0:p.Channel,pumpChannel=FanPort.IsPump(p.Channel)?p.Channel:0,
         rpm=p.Rpm(sample),duty=p.Duty(sample),target=fanClient.Target(p),floor=fanClient.Floor(p),
         readOnly=mismatch||p.Channel==0}).ToArray(),serviceUpdateRequired=FanInstallation.NeedsUpdate,
        conflict=testMode||!fanBoard?null:FanConflict.Current(false),requiresElevation=!FanClient.Elevated&&(!FanClient.Authorized(plan)||FanInstallation.NeedsUpdate),
        profile=fanDraft.Name,scope=fanSettings.Selected==0?"all":"selected",editable=FanEditable,activeProfile=ActiveFanProfile(active),pending=fanClient.Pending,degrees=FanCurve.Degrees,duty=fanDraft.ToString(),
        cpuC=r.Cpu,boardC=r.Board,rpm=r.Fans,sensors=r.Detail,source=r.Source,detail=fanFailure??fanClient.Status,missing=FanClient.Missing(),
        reading=SensorLink.Active,readerError=SensorLink.LastError,usingService=SensorLink.UsingService});
  });
  commands.Register("fan.profile","fan.profile name=silent|balanced|performance|custom|bios","选择预览曲线或交回原控制器。命令不会接管风扇",delegate(CommandArgs args){
   string name=(args.Get("name")??"").Trim().ToLowerInvariant();
   if(name=="bios"){
    bool wasActive=FanInUse;
    if(fanAttempt!=null)fanAttempt.Cancel();
    if(fanSettings.Enabled){fanSettings.Enabled=false;fanFailure=null;SaveControl(FanKey,fanSettings);}
    fanClient.Stop();RefreshFans();
    return CommandResult.Success(wasActive?"已请求释放风扇控制。":fanClient.State=="bios"?"ABox 未接管风扇。":fanClient.Status);
   }
   if(!fanBoard)return CommandResult.Fail("此主板仅支持风扇监测。");
   var next=FanCurve.Preset(name,fanSettings.Channel);
   if(next==null&&name!="custom")return CommandResult.Fail("支持 silent、quiet、balanced、performance、custom 和 bios。");
   if(FanInUse||fanDrag!=null)return CommandResult.Fail("调速或编辑期间不能用命令切换方案。");
   fanSettings.Choose(next==null?"custom":next.Name);
   UpdateFanDraft();
   return CommandResult.Success("已选择"+FanName()+"曲线，仅供预览。");
  });
  fanTick.Tick+=delegate{
   bool wasBusy=fanClient.Busy;
   fanClient.Pulse();
   if(wasBusy&&!fanClient.Busy){
    fanFailure=fanClient.Status;
    SetStatus(fanFailure);
    ResumeMonitoring();
   }
   if(fanPageActive){HardwareSampler.Request();RefreshFans();}
   if(!fanPageActive&&!fanClient.Busy)fanTick.Stop();
  };
 }
 string ActiveFanProfile(FanApproval[] active){
  if(active==null)return null;
  return active.All(a=>a.Curve.Name==active[0].Curve.Name)?active[0].Curve.Name:"custom";
 }
 string FanName(){
  return fanDraft.Name=="silent"?"静音":fanDraft.Name=="balanced"?"均衡":fanDraft.Name=="performance"?"性能":"自定义";
 }
 void QueueFanDraft(){
  if(fanClient.Running)fanClient.Update(fanSettings.For,fanSettings.Selected);
 }
 void UpdateFanDraft(bool live=false){
  if(!fanSettings.Enabled)fanFailure=null;
  fanDraft=fanSettings.Draft;
  if(live)QueueFanDraft();
  SaveControl(FanKey,fanSettings);
  ShowFanDraft();RefreshFans();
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
 void SelectFanPort(int ch){
  if(!FanEditable||fanDrag!=null)return;
  if(ch!=0){
   var port=fanLayout.Find(ch);
   if(port==null||fanSettings.Role(port)!=ch||fanSettings.FixedPump(ch)||(fanClient.Busy&&!fanClient.Controls(port)))return;
  }
  fanSettings.Selected=ch;
  fanDraft=fanSettings.Draft;
  ShowFanDraft();RefreshFans();
 }
 void FanWiringMenu(Button owner,FanPort port){
  if(!FanEditable||FanInUse||fanSettings.Enabled||port==null||!FanPort.IsPump(port.Channel))return;
  var pump=new MenuChoice("四针 PWM 水泵",fanSettings.Role(port)==port.Channel&&!fanSettings.FixedPump(port.Channel),
   ()=>SetFanWiring(port,port.Channel,false));
  var fixedSpeed=new MenuChoice("恒速或仅测速水泵",fanSettings.Role(port)==port.Channel&&fanSettings.FixedPump(port.Channel),
   ()=>SetFanWiring(port,port.Channel,true));
  if(port.Hybrid)OpenMenu(owner,new MenuChoice("四针风扇",fanSettings.Role(port)==port.FanChannel,
   ()=>SetFanWiring(port,port.FanChannel,false)),pump,fixedSpeed);
  else OpenMenu(owner,pump,fixedSpeed);
 }
 void SetFanWiring(FanPort port,int role,bool monitor){
  if(!FanEditable||FanInUse||fanSettings.Enabled||!port.Matches(role))return;
  if(port.Hybrid)fanSettings.Select(port,role);
  if(FanPort.IsPump(role))fanSettings.PumpMonitorOnly(role,monitor);
  fanSettings.Selected=monitor?0:role;
  UpdateFanDraft();
 }
 FrameworkElement FanControls(){
  var panel=new StackPanel{Margin=new Thickness(0,12,0,0)};
  var top=new DockPanel{Margin=new Thickness(0,0,0,14)};
  fanRun=BoxButton("启用",delegate{
   if(FanInUse||fanSettings.Enabled)Run("fan.profile",new CommandArgs().Set("name","bios"));
   else EnableFan(false);
  },true);
  fanRun.MinWidth=100;fanRun.Margin=new Thickness(12,0,0,0);
  DockPanel.SetDock(fanRun,Dock.Right);top.Children.Add(fanRun);
  fanWiring=BoxButton("接线类型",()=>FanWiringMenu(fanWiring,fanLayout.Find(fanSettings.Selected)));
  DockPanel.SetDock(fanWiring,Dock.Right);top.Children.Add(fanWiring);
  fanChoices=BoxSegments(new[]{"静音","均衡","性能","自定义"},Array.IndexOf(FanProfiles,fanDraft.Name),i=>{
   if(fanSync||i<0||!FanModeSelectable)return;
   if(fanGraph.IsMouseCaptured)fanGraph.ReleaseMouseCapture();
   fanSettings.Choose(FanProfiles[i]);
   UpdateFanDraft(true);
  });
  AutomationProperties.SetName(fanChoices,"风扇调速模式");
  fanChoices.HorizontalAlignment=HorizontalAlignment.Left;top.Children.Add(fanChoices);
  panel.Children.Add(top);
  int count=fanLayout.Ports.Length;
  fanPorts=new Button[count];fanSpeeds=new TextBlock[count];fanDuties=new TextBlock[count];
  var row=new UniformGrid{Columns=count>7?(count+1)/2:count,Margin=new Thickness(-3,0,-3,8)};
  panel.Children.Add(row);
  for(int i=0;i<fanPorts.Length;i++){
   var port=fanLayout.Ports[i];
   Button button=null;
   button=fanPorts[i]=BoxButton("",delegate{
    if(!FanEditable||port.Channel==0)return;
    int ch=fanSettings.Role(port);
    if(ch==0||fanSettings.FixedPump(ch))FanWiringMenu(button,port);
    else SelectFanPort(fanSettings.Selected==ch?0:ch);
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
  fanHint=BoxText("",12,"Muted");panel.Children.Add(fanHint);
  return panel;
 }
 bool FanContext(FanApproval draft,bool automatic,bool pwmConfirmed){
  // Every edit, wiring and profile change replaces the preview object.
  return draft.Valid(fanSettings.PreviewChannel,fanDraft,pwmConfirmed,exiting||boxStopped||Dispatcher.HasShutdownStarted||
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
 StackPanel FanGuide(int count,string profile,bool authorized,bool pump,bool newFan,bool newPump,bool secondary){
  var guide=new StackPanel();
  var summary=BoxText(count+" 路设备  ·  "+profile+"模式",13,"Muted");
  summary.Margin=new Thickness(0,4,0,18);guide.Children.Add(summary);
  var rows=new StackPanel();
  var panel=new Border{CornerRadius=new CornerRadius(12),Padding=new Thickness(16,14,16,14),Child=rows};
  panel.SetResourceReference(Border.BackgroundProperty,"Workspace");guide.Children.Add(panel);
  Action<string,string,string> row=(icon,label,body)=>{
   if(rows.Children.Count>0)rows.Children.Add(BoxDivider());
   var line=new DockPanel();
   var glyph=BoxGlyph(icon,16);glyph.VerticalAlignment=VerticalAlignment.Top;glyph.Margin=new Thickness(0,2,12,0);
   line.Children.Add(glyph);
   var copy=new StackPanel();
   copy.Children.Add(BoxText(label,14,"Text",true));
   var detail=BoxText(body,13,"Muted");detail.LineHeight=21;detail.Margin=new Thickness(0,3,0,0);
   copy.Children.Add(detail);line.Children.Add(copy);rows.Children.Add(line);
  };
  row("\uE73E","检查接线","每路直连一台四针设备，BIOS 设为 PWM。请关闭其他调速软件。使用集线器或接线不明时请取消。"+
   (secondary?"辅助芯片的其他接口可能暂停自动调速。":""));
  if(pump)row("\uE7BA","确认水泵支持调速","水泵需支持 90%–100% PWM 连续运行。若为三针、恒速或仅测速泵，请取消并在自定义中设为仅测速。");
  row("\uE9D9","测试转速",(newFan?"新风扇会全速校准约 5 秒。":"")+
   (newPump?"新水泵会短暂降至 90%，再恢复全速。":"")+"已验证的设备直接按曲线调速。");
  if(!authorized){
   var note=BoxText("Windows 将请求授权，以安装或更新调速服务。可在设置中卸载。",12,"Muted");
   note.Margin=new Thickness(0,14,0,0);guide.Children.Add(note);
  }
  return guide;
 }
 // A chat restart must match the previously accepted group, including each wiring role.
 void RequireFanRestart(FanApproval[] group){
  if(!fanSettings.Confirmed||group.Length==0||FanApproval.Mask(group)!=fanSettings.ResumeMask||group.Any(a=>!a.Calibrated))
   throw new InvalidOperationException("当前读数未能匹配上次已验证的全部接口，请在风扇页核对接线、转速和校准状态。");
  if(!FanClient.Authorized(group)||!FanClient.UseInstalledService(group))
   throw new InvalidOperationException("请在风扇页手动完成调速服务授权。");
 }
 async void EnableFan(bool automatic,bool verifiedRestart=false){
  if(verifiedRestart&&!automatic)return;
  if(testMode||FanInUse||boxStopped||exiting||sensorSetupBusy)return;
  if(fanSettings.Selected!=0)SelectFanPort(0);
  var sample=BoardTelemetry.Read().Detail;
  var group=fanSettings.Plan(fanLayout,sample,automatic&&!verifiedRestart);
  fanFailure=null;
  var draft=new FanApproval(fanSettings.PreviewChannel,fanDraft);
  var attempt=fanAttempt=new CancellationTokenSource();
  var token=attempt.Token;
  bool accepted=false;
  RefreshFans();
  try{
   if(verifiedRestart)RequireFanRestart(group);
   if(fanLayout.Mismatch(sample))throw new InvalidOperationException("风扇控制器与当前主板接口表不匹配。");
   if(group.Length==0)throw new InvalidOperationException(automatic?"上次确认的接口与当前接线不匹配，请停用后重新启用。":"未找到可调速接口。");
   string missing=FanClient.Missing();
   if(missing!="")throw new InvalidOperationException(missing);
   FanConflict.Check(false);
   bool pump=group.Any(a=>FanPort.IsPump(a.Channel));
   bool authorized=automatic?FanClient.UseInstalledService(group):FanClient.Authorized(group);
   if(verifiedRestart&&!authorized)throw new InvalidOperationException("调速服务授权已失效。");
   bool pwmConfirmed=group.All(a=>a.Calibrated);
   Func<Task> start=()=>StartFanTrial(group,draft,automatic,pwmConfirmed,token);
   Func<bool> ready=()=>!token.IsCancellationRequested&&fanClient.Running&&FanContext(draft,automatic,pwmConfirmed);
   // Automatic startup never enters the setup or confirmation dialog.
   if(automatic||authorized&&pwmConfirmed){
    if(!automatic&&FanInstallation.NeedsUpdate)await ConfigureFanService(0,true);
    await start();
   }
   else{
    bool newFan=group.Any(a=>!a.Calibrated&&!FanPort.IsPump(a.Channel));
    bool newPump=group.Any(a=>!a.Calibrated&&FanPort.IsPump(a.Channel));
    bool secondary=group.Any(a=>fanLayout.Find(a.Channel).Controller==fanLayout.Secondary);
    var guide=FanGuide(group.Length,FanName(),authorized,pump,newFan,newPump,secondary);
    if(!VerifyControl("风扇调速","启用风扇调速",
     (authorized?"":"请按 Windows 提示完成授权。")+"请观察设备转速。",group.Length+" 路设备的转速都符合预期吗？",
     attempt,async delegate{
      if(!authorized)await ConfigureFanService(FanApproval.Mask(group));
      else if(FanInstallation.NeedsUpdate)await ConfigureFanService(0,true);
      pwmConfirmed=true;await start();
     },ready,
     ()=>{
      if(!fanClient.Busy)return "等待调速助手…";
      if(!fanClient.Running)return "正在检测设备…";
      var sampleNow=BoardTelemetry.Read().Detail;
      var speeds=group.Select(a=>fanLayout.Find(a.Channel).Rpm(sampleNow));
      return String.Join("  ·  ",speeds.Select(rpm=>rpm.HasValue?rpm.ToString():"—"))+" RPM";
     },guide,authorized?"开始测试":"授权并测试")){SetStatus("已取消风扇调速。");return;}
   }
   if(!ready())throw new OperationCanceledException();
   accepted=true;fanSettings.Accept(group);
   SetStatus("已启用"+FanName()+"模式，共 "+group.Length+" 路。");
   SaveControl(FanKey,fanSettings);
  }catch(OperationCanceledException){SetStatus("已取消风扇调速。");}
  catch(Exception ex){fanFailure=ex.GetBaseException().Message;SetStatus("无法启用风扇。"+fanFailure);}
  finally{
   attempt.Cancel();attempt.Dispose();fanAttempt=null;
   if(!accepted){
    fanClient.Stop();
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
  var focus=fanLayout.Find(fanSettings.Selected);
  bool enabled=FanInUse||fanSettings.Enabled;
  fanWiring.Visibility=FanEditable&&focus!=null&&FanPort.IsPump(focus.Channel)&&!enabled?Visibility.Visible:Visibility.Collapsed;
  for(int i=0;i<fanPorts.Length;i++){
   var item=fanLayout.Ports[i];
   bool selected=item==focus;
   var button=fanPorts[i];
   button.Visibility=mismatch&&!ControlBoard.Current.Msi?Visibility.Collapsed:Visibility.Visible;
   bool controlled=fanClient.Controls(item);
   string skip=controlled?null:fanClient.Busy?"本次未接管":fanSettings.Skip(fanLayout,item,sample);
   int role=fanSettings.Role(item);
   bool wiring=role==0||fanSettings.FixedPump(role);
   button.IsEnabled=!mismatch&&FanEditable&&item.Channel!=0&&(!fanClient.Busy||controlled)&&(!wiring||!enabled);
   var value=item.Rpm(sample);
   fanSpeeds[i].Text=value.HasValue?value+" RPM":"—";
   var target=fanClient.Target(item);
   string duty=HardwareSampler.Percent(item.Duty(sample));
   fanDuties[i].Text=target.HasValue?duty+" → "+target+"%":duty;
   string status=target.HasValue?"反馈 "+duty+" · 目标 "+target+"% · 下限 "+fanClient.Floor(item)+"%":
    controlled?"本次调速":mismatch?"控制器不匹配":skip??"将参与调速";
   button.ToolTip=item.Name+" · "+status+
    (!button.IsEnabled?"":wiring?"\n点击选择接线类型。":selected?"\n再次点击返回总览。":"\n点击编辑此接口的曲线。")+"\n百分比为占空比，0 RPM 可能表示未接、停转或无反馈。";
   button.SetResourceReference(Button.BorderBrushProperty,selected||controlled&&focus==null?"Accent":"ButtonLine");
   button.BorderThickness=new Thickness(selected||controlled&&focus==null?2:1);
   button.Opacity=selected||controlled||skip==null||item.Channel==0?1:.78;
   AutomationProperties.SetName(button,item.Name+" "+fanSpeeds[i].Text+" "+fanDuties[i].Text+
    (selected?" 已选":"")+(controlled?" 调速中":skip==null?" 将参与调速":" "+skip));
  }
  var group=fanSettings.Plan(fanLayout,r.Detail);
  string blocked=mismatch?"控制器与接口表不匹配。":group.Length==0?
   (sample==null?"请先在设置中开启主板监控。":"暂无可调速接口。请检查转速、占空比或在自定义中选择接线类型。"):null;
  string conflict=testMode||FanInUse?null:FanConflict.Current(false);
  string info="启用后接管全部可调速接口（"+group.Length+" 路）。";
  if(focus!=null)info+=" 正在编辑 "+focus.Name+"，再次点击返回总览。";
  else if(FanEditable)info+=" 点击接口可单独编辑曲线。";
  if(focus!=null&&FanPort.IsPump(focus.Channel))info+=" 恒速泵请在「接线类型」中设为仅测速。";
  else if(fanLayout.Ports.Any(p=>p.Hybrid&&fanSettings.Role(p)==0&&p.Rpm(sample)>0))
   info+=" 请在自定义中选择混合接口的接线类型。";
  fanHint.Text=fanClient.Running&&fanAttempt==null?ActiveFanSummary(focus):
   FanInUse||fanClient.State=="unconfirmed"?fanClient.Status:
   enabled?"未接管，自动恢复仍开启。"+(fanFailure??conflict??blocked):mismatch?blocked+r.Fans:conflict??fanFailure??blocked??info;
  var active=fanClient.Active;
  if(fanShown!=active)ShowFanDraft();
  else RefreshFanEditor();
  bool stopping=fanClient.State=="stopping";
  fanRun.Content=stopping?"停用中…":fanAttempt!=null?"取消":fanClient.Busy?"停用":enabled?"关闭自动接管":"启用";
  fanRun.Style=TryFindResource(enabled?"SoftButton":"PrimaryButton") as Style;
  fanRun.IsEnabled=!testMode&&!stopping&&(enabled||(!sensorSetupBusy&&blocked==null&&conflict==null));
  fanRun.ToolTip=enabled?"停止本次调速并关闭下次自动接管":blocked??conflict??(FanName()+" · "+
   String.Join("、",group.Select(a=>fanLayout.Find(a.Channel).Name)));
  ToolTipService.SetShowOnDisabled(fanRun,true);
 }
 string ActiveFanSummary(FanPort focus){
  return (fanClient.Pending?"正在应用…":"调速中")+"   ·   反馈 → 目标 PWM   ·   "+
   (focus==null?"按当前 CPU 温度计算，转速以实测为准。":"正在编辑 "+focus.Name+"，再次点击返回总览。");
 }
 void FansVisible(bool on){
  fanPageActive=on;
  if(on){HardwareSampler.Request();RefreshFans();fanTick.Start();}
  else if(!fanClient.Busy)fanTick.Stop();
 }
 void StopFans(){if(fanAttempt!=null)fanAttempt.Cancel();fanTick.Stop();fanClient.Close();}
}
}
