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
 Button fanRun,fanAll,fanWiring;
 FanLayout fanLayout;
 bool fanBoard {get{return fanLayout!=null;}}
 Button[] fanPorts;
 TextBlock[] fanSpeeds,fanDuties;
 TextBlock fanHint;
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
  fanSettings.Channel=fanBoard?FanPort.Cpu:0;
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
         rpm=p.Rpm(sample),duty=p.Duty(sample),readOnly=mismatch||p.Channel==0}).ToArray(),
        conflict=testMode||!fanBoard?null:FanConflict.Current(false),requiresElevation=!FanClient.Elevated,
        profile=fanDraft.Name,scope=fanSettings.Selected==0?"all":"selected",editable=FanEditable,activeProfile=ActiveFanProfile(active),pending=fanClient.Pending,degrees=FanCurve.Degrees,duty=fanDraft.ToString(),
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
   if(FanInUse||fanDrag!=null)return CommandResult.Fail("调速或编辑期间不能用命令切换方案。");
   fanSettings.Selected=0;
   fanSettings.Choose(next==null?"custom":next.Name);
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
 string ActiveFanProfile(FanApproval[] active){
  if(active==null)return null;
  if(fanSettings.Selected!=0){
   var selected=Array.Find(active,a=>a.Channel==fanSettings.Selected);
   return selected==null?null:selected.Curve.Name;
  }
  return active.All(a=>a.Curve.Name==active[0].Curve.Name)?active[0].Curve.Name:"custom";
 }
 string FanName(){
  return fanDraft.Name=="silent"?"静音":fanDraft.Name=="balanced"?"均衡":fanDraft.Name=="performance"?"性能":"自定义";
 }
 void UpdateFanDraft(bool live=false){
  fanFailure=null;fanDraft=fanSettings.Draft;
  if(live&&fanClient.Running)fanClient.Update(fanSettings.For,fanSettings.Selected);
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
  fanDraft=fanSettings.Draft;fanFailure=null;
  ShowFanDraft();RefreshFans();
 }
 void FanWiringMenu(Button owner,FanPort port){
  if(FanInUse||port==null||!FanPort.IsPump(port.Channel))return;
  var pump=new MenuChoice("四针 PWM 水泵",fanSettings.Role(port)==port.Channel&&!fanSettings.FixedPump(port.Channel),
   ()=>SetFanWiring(port,port.Channel,false));
  var fixedSpeed=new MenuChoice("恒速或仅测速水泵",fanSettings.Role(port)==port.Channel&&fanSettings.FixedPump(port.Channel),
   ()=>SetFanWiring(port,port.Channel,true));
  if(port.Hybrid)OpenMenu(owner,new MenuChoice("四针风扇",fanSettings.Role(port)==port.FanChannel,
   ()=>SetFanWiring(port,port.FanChannel,false)),pump,fixedSpeed);
  else OpenMenu(owner,pump,fixedSpeed);
 }
 void SetFanWiring(FanPort port,int role,bool monitor){
  if(FanInUse||!port.Matches(role))return;
  if(port.Hybrid)fanSettings.Select(port,role);
  if(FanPort.IsPump(role))fanSettings.PumpMonitorOnly(role,monitor);
  fanSettings.Selected=monitor?0:role;
  UpdateFanDraft();
 }
 FrameworkElement FanControls(){
  var panel=new StackPanel{Margin=new Thickness(0,12,0,0)};
  var top=new DockPanel{Margin=new Thickness(0,0,0,14)};
  fanRun=BoxButton("一键启用",delegate{
   if(FanInUse)Run("fan.profile",new CommandArgs().Set("name","bios"));
   else EnableFan(false);
  },true);
  fanRun.MinWidth=100;fanRun.Margin=new Thickness(12,0,0,0);
  DockPanel.SetDock(fanRun,Dock.Right);top.Children.Add(fanRun);
  fanAll=BoxButton("全部风扇",()=>SelectFanPort(0));
  fanAll.Margin=new Thickness(0,0,16,0);top.Children.Add(fanAll);
  fanWiring=BoxButton("接线类型",()=>FanWiringMenu(fanWiring,fanLayout.Find(fanSettings.Selected)));
  DockPanel.SetDock(fanWiring,Dock.Right);top.Children.Add(fanWiring);
  fanChoices=BoxSegments(new[]{"静音","均衡","性能","自定义"},Array.IndexOf(FanProfiles,fanDraft.Name),i=>{
   if(fanSync||i<0||!FanEditable)return;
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
    else SelectFanPort(ch);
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
 bool ManualOnly(FanApproval[] group){
  return group.Any(a=>FanPort.IsPump(a.Channel)||fanLayout.Find(a.Channel).Hybrid);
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
 async void EnableFan(bool automatic){
  if(testMode||FanInUse||boxStopped||exiting)return;
  var sample=BoardTelemetry.Read().Detail;
  var group=fanSettings.Plan(fanLayout,sample,automatic);
  if(group.Length==0){SetStatus("未找到可调速接口。");return;}
  fanFailure=null;
  var draft=new FanApproval(fanSettings.PreviewChannel,fanDraft);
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
    string caution=pump?"水泵必须支持 90%–100% PWM 连续运行。要求恒定全速、仅测速或三针泵请取消，点击接口选择“恒速或仅测速水泵”。":"";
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
  var focus=fanLayout.Find(fanSettings.Selected);
  fanAll.Style=TryFindResource(focus==null?"PrimaryButton":"SoftButton") as Style;
  fanAll.IsEnabled=FanEditable;
  fanWiring.Visibility=focus!=null&&FanPort.IsPump(focus.Channel)&&!FanInUse?Visibility.Visible:Visibility.Collapsed;
  for(int i=0;i<fanPorts.Length;i++){
   var item=fanLayout.Ports[i];
   bool selected=item==focus;
   var button=fanPorts[i];
   button.Visibility=mismatch&&!ControlBoard.Current.Msi?Visibility.Collapsed:Visibility.Visible;
   bool controlled=fanClient.Controls(item);
   string skip=controlled?null:fanClient.Busy?"本次未接管":fanSettings.Skip(fanLayout,item,sample);
   button.ToolTip=item.Name+" · "+(controlled?"本次调速":mismatch?"控制器不匹配":skip??"将参与调速")+
    (item.Channel==0?"":fanSettings.Role(item)==0||fanSettings.FixedPump(item.Channel)?"\n点击选择接线类型。":"\n点击单独调整此接口。")+"\n百分比为占空比，0 RPM 可能表示未接、停转或无反馈。";
   var value=item.Rpm(sample);
   fanSpeeds[i].Text=value.HasValue?value+" RPM":"—";
   fanDuties[i].Text=HardwareSampler.Percent(item.Duty(sample));
   button.SetResourceReference(Button.BorderBrushProperty,selected||controlled&&focus==null?"Accent":"ButtonLine");
   button.BorderThickness=new Thickness(selected||controlled&&focus==null?2:1);
   button.IsEnabled=!mismatch&&FanEditable&&item.Channel!=0&&(!fanClient.Busy||controlled);
   button.Opacity=selected||controlled||skip==null||item.Channel==0?1:.78;
   AutomationProperties.SetName(button,item.Name+" "+fanSpeeds[i].Text+" "+fanDuties[i].Text+
    (selected?" 已选":"")+(controlled?" 调速中":skip==null?" 将参与调速":" "+skip));
  }
  var group=fanSettings.Plan(fanLayout,r.Detail);
  string blocked=mismatch?"控制器与接口表不匹配。":group.Length==0?
   (sample==null?"请先在设置中开启主板监控。":focus!=null?focus.Name+" · "+fanSettings.Skip(fanLayout,focus,sample):
    "暂无可调速接口。请检查转速、占空比和接线类型。"):null;
  string conflict=testMode||FanInUse?null:FanConflict.Current(false);
  string info=focus!=null?"仅调整 "+focus.Name+"，点击「全部风扇」返回总览。":
   "点击接口可单独调整。只有接线和反馈正常的接口会参与调速。";
  if(focus!=null&&FanPort.IsPump(focus.Channel))info+=" 恒速泵请在「接线类型」中设为仅测速。";
  else if(fanLayout.Ports.Any(p=>p.Hybrid&&fanSettings.Role(p)==0&&p.Rpm(sample)>0))
   info+=" 点击混合接口选择风扇或水泵。";
  fanHint.Text=FanInUse||fanClient.State=="unconfirmed"?fanClient.Status:
   mismatch?blocked+r.Fans:conflict??fanFailure??blocked??info;
  var active=fanClient.Active;
  if(fanShown!=active)ShowFanDraft();
  else RefreshFanEditor();
  bool stopping=fanClient.State=="stopping";
  fanRun.Content=stopping?"停用中…":fanAttempt!=null?"取消":fanClient.Busy?(active!=null&&active.Length>1?"停用全部":"停用"):
   focus!=null?"启用 "+focus.Name:group.Length==0?"一键启用":"一键启用 "+group.Length+" 路";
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
