// One session for verified PWM headers. No arbitrary file name, register,
// device ID or driver command is accepted from the client.
using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AWall {
internal interface IFanDevice {
 void Sample();
 SensorPacket Sensors{get;}
 double Cpu{get;}
 IFanOutput[] Outputs{get;}
}
internal interface IFanOutput {
 int Channel{get;}
 string Name{get;}
 double Rpm{get;}
 double Duty{get;}
 bool InitialDutyUnavailable{get;}
 void Set(int percent);
 void Restore();
}

internal static class FanSession {
 // Each output has its own feedback, minimum duty and calibration state.
 sealed class Track {
  readonly IFanOutput device;
  readonly bool pump,calibrated;
  bool startedWithoutDuty;
  int previous,misses;
  double initialRpm,fullRpm,lastRpm=-1,lastDuty=-1;
  internal bool Calibrating,Changed;
  internal int Target,Floor;
  internal Track(IFanOutput output,FanApproval approval){
   if(approval.Channel!=output.Channel)throw new InvalidOperationException("接口顺序不匹配");
   device=output;pump=FanPort.IsPump(output.Channel);calibrated=approval.Calibrated;
  }
  internal bool FeedbackChanged(){
   bool changed=lastRpm!=device.Rpm||lastDuty!=device.Duty;
   lastRpm=device.Rpm;lastDuty=device.Duty;
   return changed;
  }
  internal void Evaluate(int tick,double cpu,FanCurve curve,bool periodic,bool edited){
   double rpm=device.Rpm,duty=device.Duty;
   // Match SensorPacket's upper bound for plausible readings, excluding the 0x7F sentinel.
   if(!(cpu>=5&&cpu<=125))throw new InvalidOperationException("CPU 温度缺失或异常");
   // In automatic mode IT87XX exposes a named Control with a null Value.
   // Require feedback matching the first command on the next sample.
   bool autoStart=tick==0&&device.InitialDutyUnavailable&&double.IsNaN(duty);
   if(!(rpm>=250&&rpm<20000&&(autoStart||(duty>0&&duty<=100))))throw new InvalidOperationException("转速过低或反馈丢失");
   if(tick==1&&startedWithoutDuty&&Math.Abs(duty-previous)>2)throw new InvalidOperationException("未收到预期 PWM 反馈，停止接管。");
   if(tick==0){
    if(!FanPort.ValidChannel(device.Channel)||curve[0]<FanCurve.MinimumFor(device.Channel))
     throw new InvalidOperationException("接口或曲线无效");
    if(!calibrated&&(pump?cpu>=65:(duty>85||cpu>=75)))throw new InvalidOperationException("温度或原始占空比过高，暂不校准");
    startedWithoutDuty=autoStart;
    // The firmware's output at takeover is not a measured stall threshold.
    Floor=FanCurve.MinimumFor(device.Channel);
    initialRpm=rpm;
   }
   // A pump at 100% has no upward headroom. Only after explicit pump
   // approval, verify a small reduction AND a return to full speed.
   Calibrating=!calibrated&&tick<(pump?11:5);
   if(calibrated){
    // Keep pump drop detection without forcing a full-speed reference run.
    if(pump&&rpm<initialRpm*.75)throw new InvalidOperationException("水泵转速异常下降");
   }else if(pump){
    if(tick==4){
     if(duty<98||rpm<initialRpm*.9||cpu>=65)throw new InvalidOperationException("水泵全速或温度检查未通过");
     fullRpm=rpm;
    }
    if(tick>=4&&tick<8&&cpu>=65)throw new InvalidOperationException("温度升高，取消水泵降速验证");
    if(fullRpm>0&&rpm<fullRpm*.75)throw new InvalidOperationException("水泵转速异常下降");
    if(tick==8&&(Math.Abs(duty-FanCurve.PumpMinimum)>2||rpm>fullRpm*.98))
     throw new InvalidOperationException("水泵未响应 PWM，请核对接线、型号和 BIOS 模式");
    if(tick==11&&(duty<98||rpm<fullRpm*.95))throw new InvalidOperationException("水泵未恢复全速");
   }else if(tick==5&&(rpm<initialRpm*1.05||duty<95))
    throw new InvalidOperationException("校准未通过，请核对转速反馈和接线");
   if(periodic&&tick>0){
    misses=Math.Abs(duty-previous)>(pump?2:6)?misses+1:0;
    if(misses>=3)throw new InvalidOperationException("目标和反馈不符，可能有其他软件正在调速");
   }
   if(Calibrating)Target=pump&&tick>=4&&tick<8?FanCurve.PumpMinimum:100;
   else if(tick==0||edited)Target=Math.Max(Floor,curve.Target(cpu));
   else if(periodic)Target=curve.Next(cpu,previous,Floor);
   // Extra samples may raise other outputs, but must not accelerate their cooldown.
   else Target=Math.Max(previous,curve.Target(cpu));
  }
  internal void Apply(){
   if(previous==Target)return;
   Changed=true;
   device.Set(Target);
   previous=Target;
  }
 }
 // wait returns true for a regular sample and false for an early edit notification.
 public static void Run(IFanDevice device,FanApproval[] group,Func<bool> alive,Func<bool> wait,Action<string> report,Func<string> revision=null){
  bool armed=false,running=false,periodic=true;
  int tick=0,unchanged=0;
  double lastCpu=double.NaN;
  var curves=group.Select(a=>a.Curve).ToArray();
  var json=new JavaScriptSerializer{MaxJsonLength=16384};
  var outputs=device.Outputs;
  if(group.Length==0||group.Length!=outputs.Length)throw new InvalidOperationException("接口清单不匹配");
  var tracks=outputs.Select((output,i)=>new Track(output,group[i])).ToArray();
  try{
   for(;alive();periodic=wait()){
    string next=running&&revision!=null?revision():null;
    if(!periodic&&next==null)continue;
    var previous=curves;
    if(next!=null){
     curves=FanApproval.Revision(next,group);
     if(curves==null)throw new InvalidOperationException("调速曲线更新无效");
    }
    device.Sample();
    // Validate the entire snapshot before the first write of each tick.
    bool fresh=lastCpu!=device.Cpu;
    for(int i=0;i<tracks.Length;i++){
     bool edited=next!=null&&!curves[i].SamePoints(previous[i]);
     try{tracks[i].Evaluate(tick,device.Cpu,curves[i],periodic,edited);}
     catch(InvalidOperationException ex){throw new InvalidOperationException(outputs[i].Name+" · "+ex.Message);}
     if(periodic)fresh|=tracks[i].FeedbackChanged();
    }
    // A single steady tachometer or a quantized CPU temperature is normal.
    // Count a frozen snapshot only when the entire group's feedback is static.
    if(periodic){
     lastCpu=device.Cpu;
     unchanged=fresh?0:unchanged+1;
     if(unchanged>=(lastCpu>=FanCurve.FullSpeedCelsius?20:60))
      throw new InvalidOperationException("整组温度、转速和占空比读数长时间未更新");
    }
    for(int i=0;i<tracks.Length;i++){
     if(!alive())return;
     if(!armed){report("ARMED");armed=true;}
     tracks[i].Apply();
    }
    running=!tracks.Any(t=>t.Calibrating);
    if(next!=null)report("APPLIED "+next);
    if(tick>0||!outputs.Any(o=>o.InitialDutyUnavailable))
     report((running?"RUN ":"CAL ")+String.Join(",",tracks.Select(t=>t.Target))+" "+
      String.Join(",",tracks.Select(t=>t.Floor))+" "+json.Serialize(device.Sensors));
    if(periodic)tick++;
   }
  }finally{
   // A failed restore must never prevent a different output from being released.
   Exception error=null;
   for(int i=tracks.Length-1;i>=0;i--)if(tracks[i].Changed){
    try{outputs[i].Restore();}catch(Exception ex){if(error==null)error=ex;}
   }
   if(error!=null)throw new InvalidOperationException("恢复失败，请立即检查 BIOS 调速 · "+error.GetBaseException().Message);
   report(armed?"RELEASE":"NOOP");
  }
 }
}

internal sealed class LocalFanDevice:IFanDevice,IDisposable {
 readonly FanLayout layout=FanLayout.Current;
 object computer,chip,secondary;
 readonly LhmLibrary library=new LhmLibrary();
 public IFanOutput[] Outputs{get;private set;}
 public SensorPacket Sensors{get;private set;}
 public double Cpu{get;private set;}
 readonly Output[] selected;
 sealed class Output:IFanOutput {
  internal readonly FanPort Port;
  public string Name{get{return Port.Name;}}
  public int Channel{get;private set;}
  public bool InitialDutyUnavailable{get;private set;}
  public double Rpm{get;private set;}
  public double Duty{get;private set;}
  object control,next;
  bool seenRpm;
  internal Output(FanLayout layout,int channel){Channel=channel;Port=layout.Find(channel);}
  internal void Reset(){
   next=null;seenRpm=InitialDutyUnavailable=false;Rpm=Duty=double.NaN;
  }
  internal void Read(string id,string name,object sensor,double value,bool automatic){
   if(id==Port.RpmId&&name==Port.RpmName){
    if(seenRpm)throw new InvalidOperationException(Port.Name+" 测速通道不唯一。");
    seenRpm=true;Rpm=value;
   }
   if(id==Port.DutyId&&name==Port.DutyName){
    if(next!=null)throw new InvalidOperationException(Port.Name+" 控制通道不唯一。");
    Duty=value;next=Get(sensor,"Control");
    InitialDutyUnavailable=automatic&&next!=null&&control==null;
   }
  }
  internal object Bind(){
   if(next==null||(control!=null&&!Object.ReferenceEquals(next,control)))throw new InvalidOperationException("无法核对 "+Port.Name+" 的控制通道");
   return control=next;
  }
  public void Set(int percent){
   if(percent<FanCurve.MinimumFor(Channel)||percent>100)throw new ArgumentOutOfRangeException("percent");
   Call(control,"SetSoftware",(float)percent);
  }
  public void Restore(){Call(control,"SetDefault");}
 }
 public LocalFanDevice(FanApproval[] group){
  selected=group.Select(a=>new Output(layout,a.Channel)).ToArray();
  Outputs=selected;
 }
 static object Get(object o,string key){
  var prop=o.GetType().GetProperty(key);
  if(prop==null)throw new InvalidOperationException("不兼容的 LHM 属性 "+key);
  return prop.GetValue(o,null);
 }
 static void Call(object o,string method,params object[] args){
  o.GetType().InvokeMember(method,BindingFlags.Instance|BindingFlags.Public|BindingFlags.InvokeMethod,null,o,args);
 }
 // Older LHM builds replace all curve points for manual control. Reject that path
 // before constructing Computer, even when a fork advertises a newer version.
 internal static bool SupportsDirectPwm(Type chipType){
  if(chipType==null)return false;
  const BindingFlags instance=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly;
  var bits=chipType.GetField("FAN_CONTROL_MODE_BIT",instance);
  if(bits==null||bits.FieldType!=typeof(int[]))return false;
  bool apply=false,validate=false;
  foreach(var method in chipType.GetMethods(instance|BindingFlags.Static)){
   if(method.Name=="Set6687DRControl")return false;
   if(method.IsStatic||method.IsGenericMethod||method.ReturnType!=typeof(bool))continue;
   var args=method.GetParameters();
   if(args.Length==0||args[0].ParameterType!=typeof(int))continue;
   if(method.Name=="TryApplyNct6687DrFanControl"&&args.Length==3&&
      args[1].ParameterType==typeof(byte)&&args[2].ParameterType==typeof(byte))apply=true;
   if(method.Name=="IsNct6687DrFanControlValid"&&args.Length==1)validate=true;
  }
  return apply&&validate;
 }
 public void Open(){
  if(selected.Any(o=>o.Port==null))throw new InvalidOperationException("不支持此调速接口");
  ControlBoard.RequireCurrent();
  FanConflict.Check(true);
  var lib=library.Load();
  if(layout.Chip=="NCT6687DR"&&!SupportsDirectPwm(lib.GetType("LibreHardwareMonitor.Hardware.Motherboard.Lpc.Nct677X",false)))
   throw new InvalidOperationException("此 LHM 未通过 NCT6687DR 独立 PWM 控制检查。0.9.6 等旧实现会覆盖风扇曲线，已拒绝接管。");
  var driver=lib.GetType("LibreHardwareMonitor.KernelDriver.HardwareDriver",true);
  var kind=driver.GetProperty("Kind",BindingFlags.Static|BindingFlags.Public);
  kind.SetValue(null,Enum.Parse(kind.PropertyType,"Hawk"),null);
  var type=lib.GetType("LibreHardwareMonitor.Hardware.Computer",true);
  computer=Activator.CreateInstance(type);
  type.GetProperty("IsMotherboardEnabled").SetValue(computer,true,null);
  Call(computer,"Open");
  foreach(var h in (IEnumerable)Get(computer,"Hardware")){
   if(Get(h,"HardwareType").ToString()!="Motherboard")continue;
   foreach(var sub in (IEnumerable)Get(h,"SubHardware")){
    if(Get(sub,"HardwareType").ToString()!="SuperIO")continue;
    string id=Get(sub,"Identifier").ToString();
    if(id==layout.SuperIo){
     if(chip!=null)throw new InvalidOperationException("发现多个控制器");
     chip=sub;
    }else if(id==layout.Secondary){
     if(secondary!=null)throw new InvalidOperationException("发现多个辅助控制器");
     secondary=sub;
    }
   }
  }
  if(chip==null)throw new InvalidOperationException("未找到匹配的 "+layout.Chip+"，请检查控制器和驱动权限。");
  if(secondary==null&&selected.Any(o=>o.Port.Controller==layout.Secondary))throw new InvalidOperationException("未找到所选接口对应的 IT87952E 辅助控制器。");
 }
 public void Sample(){
  FanConflict.Check(true);
  Sensors=new SensorPacket{Source="LHM · HAWK · "+layout.Chip+(secondary==null?"":" + IT87952E")+" 调速助手"};
  Cpu=double.NaN;
  foreach(var o in selected)o.Reset();
  foreach(var io in new[]{chip,secondary}){
   if(io==null)continue;
   Call(io,"Update");
   foreach(var s in (IEnumerable)Get(io,"Sensors")){
    string id=Get(s,"Identifier").ToString(),name=Get(s,"Name").ToString().Trim();
    var raw=Get(s,"Value");
    double value=raw==null?double.NaN:Convert.ToDouble(raw,CultureInfo.InvariantCulture);
    Sensors.Add(id,name,value);
    if(io==chip&&id==layout.CpuId&&name==layout.CpuName)Cpu=value;
    foreach(var o in selected)if(o.Port.Controller==(io==chip?layout.SuperIo:layout.Secondary))
     o.Read(id,name,s,value,layout.Ite&&raw==null);
   }
  }
  var controls=new System.Collections.Generic.HashSet<object>();
  foreach(var o in selected)if(!controls.Add(o.Bind()))throw new InvalidOperationException("控制接口重复。");
 }
 public void Dispose(){
  try{if(computer!=null)Call(computer,"Close");}finally{library.Dispose();}
 }
}

// Keep the one-second safety clock independent of UI activity. A drag can
// wake the controller early, at most ten times a second, without starving it.
internal sealed class FanSampleClock {
 readonly Stopwatch period=Stopwatch.StartNew();
 readonly Stopwatch edit=new Stopwatch();
 readonly WaitHandle[] signals;
 internal FanSampleClock(WaitHandle stop,WaitHandle changed){signals=new[]{stop,changed};}
 internal bool Wait(){
  int remaining=(int)Math.Max(0,1000-period.ElapsedMilliseconds);
  if(remaining>0&&WaitHandle.WaitAny(signals,remaining)==1){
   if(edit.IsRunning&&edit.ElapsedMilliseconds<100)
    signals[0].WaitOne((int)Math.Max(0,100-edit.ElapsedMilliseconds));
   if(period.ElapsedMilliseconds<1000){edit.Restart();return false;}
  }
  period.Restart();return true;
 }
}

internal static class FanService {
 static volatile bool stop;
 static string pending;
 static readonly AutoResetEvent changed=new AutoResetEvent(false);
 static int heartbeat;
 static bool Alive(){return !stop&&unchecked((uint)(Environment.TickCount-Volatile.Read(ref heartbeat)))<4500u;}
 // Limit client input before allocating a line. Commands are ASCII and LF terminated.
 internal static string ReadCommand(TextReader input,int limit){
  var command=new StringBuilder(limit);
  for(;;){
   int c=input.Read();
   if(c=='\n')return command.ToString();
   if(c<32||c>126||command.Length==limit)return null;
   command.Append((char)c);
  }
 }
 static void Listen(StreamReader input){
  try{
   string line;
   while((line=ReadCommand(input,263))!=null){
    if(line=="PING")Interlocked.Exchange(ref heartbeat,Environment.TickCount);
    else if(line.StartsWith("CURVES ",StringComparison.Ordinal)){
     if(Interlocked.CompareExchange(ref pending,line.Substring(7),null)!=null)break;
     changed.Set();
    }else break;
   }
  }
  catch(IOException){}catch(ObjectDisposedException){}finally{stop=true;changed.Set();}
 }
 [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle,out uint pid);
 static bool OwnerIsApp(NamedPipeClientStream pipe){
  uint pid;
  if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid)||pid==0)return false;
  using(var owner=Process.GetProcessById((int)pid)){
   string path=owner.MainModule.FileName;
   return (owner.ProcessName=="ABox"||owner.ProcessName=="AWall")&&
    String.Equals(Path.GetDirectoryName(path),Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),StringComparison.OrdinalIgnoreCase);
  }
 }
 internal static int Serve(NamedPipeClientStream pipe,CancellationToken shutdown,string appDirectory){
  return ServeSession(pipe,shutdown,group=>FanInstallation.Allows(appDirectory,FanApproval.Mask(group)));
 }
 static int ServeSession(NamedPipeClientStream pipe,CancellationToken shutdown,Func<FanApproval[],bool> allowed){
  var input=new StreamReader(pipe,Encoding.UTF8,false,1024,true);
  Action<string> send=delegate(string line){
   var bytes=Encoding.UTF8.GetBytes(line+"\n");
   if(!pipe.WriteAsync(bytes,0,bytes.Length).Wait(1500))throw new IOException("调速通信超时");
  };
  try{
   bool created;
   using(var gate=new Mutex(true,@"Global\ABox.FanSession",out created)){
    if(!created){send("NOOP");send("ERROR 已有调速助手");return 1;}
    FanApproval[] group;
    var request=Task.Run(()=>ReadCommand(input,512));
    if(!request.Wait(5000,shutdown)||(group=FanApproval.Decode(request.Result,FanLayout.Current))==null){
     send("NOOP");send("ERROR 未确认 PWM 模式或曲线无效");return 64;
    }
    if(!allowed(group)){
     send("NOOP");send("ERROR 当前主板、程序目录或风扇接口未经授权。");return 65;
    }
    shutdown.ThrowIfCancellationRequested();
    heartbeat=Environment.TickCount;
    new Thread(new ThreadStart(delegate{Listen(input);})){IsBackground=true}.Start();
    using(var device=new LocalFanDevice(group)){
     try{device.Open();}catch{send("NOOP");throw;}
     var clock=new FanSampleClock(shutdown.WaitHandle,changed);
     FanSession.Run(device,group,()=>!shutdown.IsCancellationRequested&&Alive(),
      clock.Wait,send,()=>Interlocked.Exchange(ref pending,null));
    }
    return 0;
   }
  }catch(Exception ex){
   send("ERROR "+ex.GetBaseException().Message.Replace('\n',' ').Replace('\r',' '));
   return 1;
  }
 }
 public static int Main(string[] args){
  if(args.Length==2&&args[0]=="--service")return SensorWindowsService.RunAsSystem(args[1]);
  Guid token;
  if(args.Length!=2||args[0]!="--fan-session"||!Guid.TryParseExact(args[1],"N",out token))return 64;
  try{
   using(var self=WindowsIdentity.GetCurrent())
    if(!new WindowsPrincipal(self).IsInRole(WindowsBuiltInRole.Administrator))return 65;
   using(var pipe=new NamedPipeClientStream(".","ABox.Fans."+token.ToString("N"),PipeDirection.InOut,
       PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
    pipe.Connect(5000);
    if(!OwnerIsApp(pipe))return 65;
    return ServeSession(pipe,CancellationToken.None,group=>true);
   }
  }catch(Exception){return 1;}
 }
}
}
