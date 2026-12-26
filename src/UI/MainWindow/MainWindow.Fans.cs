using System;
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
 TextBlock fanData,fanSource,fanState,fanPreset,fanEstimate,fanNote,fanIdle;
 TextBlock[] fanPointLabels=new TextBlock[4];
 Slider[] fanDials=new Slider[4];
 Slider fanSim;
 Canvas fanGraph;
 WrapPanel fanChoices;
 ComboBox fanSelect;
 CheckBox fanPwm;
 Button fanRun,fanOff;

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
   fanClient.Pulse();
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
  for(int i=0;i<4;i++){
   fanPointLabels[i].Text=FanCurve.Degrees[i]+"°C    "+fanDraft[i]+"%";
   fanDials[i].Value=fanDraft[i];
  }
  fanSync=false;
  fanPreset.Text=FanName()+" · CPU 温度曲线";
  DrawFans();
 }
 Slider FanSlider(string name,int min,int max,int value){
  var s=new Slider{Minimum=min,Maximum=max,Value=value,TickFrequency=1,SmallChange=1,LargeChange=5,
   IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,12,4)};
  AutomationProperties.SetName(s,name);return s;
 }
 FrameworkElement BuildFansPage(){
  var page=BoxPage("风扇","默认沿用 BIOS 或原控制器。可以先模拟不同温度下的风扇输出。");
  var live=new StackPanel();
  live.Children.Add(fanState=BoxText("",14,"Text",true));
  live.Children.Add(fanData=BoxText("",13));
  live.Children.Add(fanIdle=BoxText("",12,"Muted"));
  fanIdle.Margin=new Thickness(0,2,0,5);
  live.Children.Add(fanSource=BoxText("",12,"Muted"));
  fanData.Margin=new Thickness(0,8,0,4);fanData.TextWrapping=fanSource.TextWrapping=TextWrapping.Wrap;
  page.Children.Add(BoxCard(live));
  page.Children.Add(SensorConnection());

  var editor=new StackPanel();
  var header=new DockPanel();
  fanChoices=new WrapPanel();
  foreach(var item in new[]{"静音|silent","均衡|balanced","性能|performance"}){
   var pair=item.Split('|');
   var button=BoxButton(pair[0],delegate{commands.Execute("fan.profile",new CommandArgs().Set("name",pair[1]));});
   button.Margin=new Thickness(5,0,0,0);fanChoices.Children.Add(button);
  }
  DockPanel.SetDock(fanChoices,Dock.Right);header.Children.Add(fanChoices);
  header.Children.Add(fanPreset=BoxText("",14,"Text",true));fanPreset.VerticalAlignment=VerticalAlignment.Center;
  editor.Children.Add(header);
  editor.Children.Add(fanGraph=new Canvas{Height=126,Margin=new Thickness(0,6,0,4),ClipToBounds=true});
  fanGraph.SizeChanged+=delegate{DrawFans();};
  var inputs=new UniformGrid{Rows=1,Columns=4};
  for(int i=0;i<4;i++){
   int point=i;
   var input=new StackPanel();
   input.Children.Add(fanPointLabels[i]=BoxText("",12,"Muted",true));
   var dial=FanSlider(FanCurve.Degrees[i]+" 度时的输出百分比",FanCurve.Minimum,100,fanDraft[i]);
   dial.IsEnabled=i!=3;
   dial.ValueChanged+=delegate{
    if(!fanSync&&!fanClient.Busy)ApplyFanDraft(fanDraft.Edit(point,(int)dial.Value));
   };
   input.Children.Add(fanDials[i]=dial);inputs.Children.Add(input);
  }
  editor.Children.Add(inputs);
  var simulation=new DockPanel{Margin=new Thickness(0,6,0,0)};
  fanEstimate=BoxText("",13,"Accent",true);fanEstimate.Width=174;fanEstimate.VerticalAlignment=VerticalAlignment.Center;
  simulation.Children.Add(fanEstimate);
  simulation.Children.Add(fanSim=FanSlider("模拟 CPU 温度",30,90,60));
  fanSim.ValueChanged+=delegate{DrawFans();};
  editor.Children.Add(simulation);
  var caption=BoxText("模拟值只用于预览。实控下限取 45% 与启动时占空比的较高值，达到 85°C 时尝试释放控制。",12,"Muted");
  caption.TextWrapping=TextWrapping.Wrap;caption.Margin=new Thickness(0,5,0,0);editor.Children.Add(caption);
  page.Children.Add(BoxCard(editor));

  var control=new StackPanel();
  control.Children.Add(BoxText("机箱风扇控制",14,"Text",true));
  var actions=new WrapPanel{Margin=new Thickness(0,9,0,7)};
  fanSelect=new ComboBox{MinWidth=128,VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(6,4,6,4)};
  AutomationProperties.SetName(fanSelect,"已核对的机箱风扇接口");
  fanSelect.Items.Add("选择接口");for(int i=1;i<=4;i++)fanSelect.Items.Add("SYS_FAN"+i);
  fanPwm=Fg(new CheckBox{Content="已核对所选接口连接单个四针机箱风扇，且 BIOS 已设为 PWM 模式",Margin=new Thickness(0,2,0,8)},"Text");
  fanPwm.Checked+=delegate{RefreshFans();};fanPwm.Unchecked+=delegate{RefreshFans();};
  fanSelect.SelectedIndex=0;fanSelect.SelectionChanged+=delegate{fanPwm.IsChecked=false;RefreshFans();};
  actions.Children.Add(fanSelect);
  fanRun=BoxButton("校准并启用",BeginFanControl,true);
  fanOff=BoxButton("释放控制",delegate{commands.Execute("fan.profile",new CommandArgs().Set("name","bios"));});
  foreach(var b in new[]{fanRun,fanOff}){b.Margin=new Thickness(8,0,0,0);actions.Children.Add(b);}
  control.Children.Add(actions);control.Children.Add(fanPwm);
  control.Children.Add(fanNote=BoxText("",12,"Muted"));fanNote.TextWrapping=TextWrapping.Wrap;
  page.Children.Add(BoxCard(control));
  ShowFanDraft();
  RefreshFans();return page;
 }
 void DrawFans(){
  if(fanGraph==null||fanSim==null)return;
  int temp=(int)fanSim.Value;
  fanEstimate.Text="模拟  "+temp+"°C    →    "+(temp>=85?"请求释放":fanDraft.Target(temp)+"%");
  double w=fanGraph.ActualWidth;
  if(w<100)return;
  fanGraph.Children.Clear();
  Func<double,double> x=delegate(double t){return 44+(w-64)*(t-30)/60;};
  Func<double,double> y=delegate(double v){return 100-(v-40)*1.45;};
  foreach(int level in new[]{40,70,100}){
   var label=BoxText(level+"%",11,"Faint");Canvas.SetTop(label,y(level)-8);fanGraph.Children.Add(label);
   var line=new Line{X1=44,X2=w-18,Y1=y(level),Y2=y(level),StrokeThickness=1};line.SetResourceReference(Shape.StrokeProperty,"Line");fanGraph.Children.Add(line);
  }
  var plot=new Polyline{StrokeThickness=2.5,StrokeLineJoin=PenLineJoin.Round};
  plot.SetResourceReference(Shape.StrokeProperty,"Accent");plot.Points.Add(new Point(x(30),y(fanDraft[0])));
  for(int i=0;i<4;i++)plot.Points.Add(new Point(x(FanCurve.Degrees[i]),y(fanDraft[i])));
  plot.Points.Add(new Point(x(90),y(100)));fanGraph.Children.Add(plot);
  for(int i=0;i<4;i++){
   int t=FanCurve.Degrees[i];var label=BoxText(t+"°",11,"Faint");Canvas.SetLeft(label,x(t)-9);Canvas.SetTop(label,104);fanGraph.Children.Add(label);
   var dot=new Ellipse{Width=8,Height=8};dot.SetResourceReference(Shape.FillProperty,"Accent");
   Canvas.SetLeft(dot,x(t)-4);Canvas.SetTop(dot,y(fanDraft[i])-4);fanGraph.Children.Add(dot);
  }
  var marker=new Line{X1=x(temp),X2=x(temp),Y1=8,Y2=100,StrokeThickness=1.5,Stroke=Theme.Warn,StrokeDashArray=new DoubleCollection{3,2}};
  fanGraph.Children.Add(marker);
  var point=new Ellipse{Width=10,Height=10,Fill=Theme.Warn};Canvas.SetLeft(point,x(temp)-5);Canvas.SetTop(point,y(fanDraft.Target(temp))-5);fanGraph.Children.Add(point);
 }
 bool FanReady(FanApproval approved){
  return approved.Valid(fanSelect.SelectedIndex,fanDraft,fanPwm.IsChecked==true,
   exiting||boxStopped||Dispatcher.HasShutdownStarted||!fanPageActive||testMode||fanClient.Busy||sensorSetupBusy||SensorLink.Active||FanClient.Missing()!="");
 }
 void BeginFanControl(){
  var approved=new FanApproval(fanSelect.SelectedIndex,fanDraft);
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
 static string FanValue(double? value,string unit){return value.HasValue?value.Value.ToString("0")+unit:"—";}
 void RefreshFans(){
  if(fanNote==null)return;
  RefreshSensorConnection();
  var r=BoardTelemetry.Read();
  bool active=fanClient.Busy;
  fanState.Text=active?"SYS_FAN"+fanSelect.SelectedIndex+"   ·   "+fanClient.Status:
    fanClient.State=="unconfirmed"?"控制状态未确认，请检查 BIOS":fanClient.State=="release_requested"?"已请求交还控制，请核对转速":"ABox 未接管风扇";
  string spinning=r.Detail!=null?r.Detail.FanSummary(true):r.Fans;
  string idle=r.Detail!=null?r.Detail.ZeroChannels():"";
  fanData.Text="CPU  "+HardwareSampler.Celsius(r.Cpu)+"       主板  "+HardwareSampler.Celsius(r.Board)+"       GPU  "+FanValue(HardwareSampler.LastGpuTemperature,"°C")+
   "       显卡风扇  "+FanValue(HardwareSampler.LastGpuFanRpm," RPM")+(spinning.Length==0?"":"\n"+spinning);
  fanIdle.Visibility=idle.Length>0?Visibility.Visible:Visibility.Collapsed;
  fanIdle.Text="0 RPM    "+idle;
  fanIdle.ToolTip="零转速可能表示已停转或未连接。通道名称和占空比来自主板报告，无法据此判断实际接线和调速模式。";
  fanSource.Text=r.Source;
  string missing=SensorLink.Active?"已连接只读传感器。要启用校准，请先断开只读连接。":FanClient.Missing();
  fanNote.Text=(!active&&fanClient.Status!=""?fanClient.Status+"\n":"")+
   (missing!=""?missing:"仅支持 MS-7E92（SMBIOS 主板版本 2.0）的 NCT6687DR。请先关闭其他监测及调速软件。")+
   "\n不能自动识别接线。DC 或模式不明时请勿启用。失联或反馈异常时尝试释放控制。";
  fanSelect.IsEnabled=fanChoices.IsEnabled=!active;
  for(int i=0;i<3;i++)fanDials[i].IsEnabled=!active;
  fanPwm.IsEnabled=!active&&!testMode&&missing==""&&fanSelect.SelectedIndex>0;
  fanRun.IsEnabled=fanPwm.IsEnabled&&fanPwm.IsChecked==true;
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
