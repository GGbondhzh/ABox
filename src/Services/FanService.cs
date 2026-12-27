// Short-lived, unelevated worker for one verified case fan. No service installation,
// listening socket, arbitrary file name, register, device ID or driver command.
using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Reflection;
using System.Text;
using System.Threading;

namespace AWall {
internal interface IFanDevice {
 void Sample();
 double Cpu{get;}
 double Rpm{get;}
 double Duty{get;}
 double? Board{get;}
 void Set(int percent);
 void Restore();
}

internal static class FanSession {
 public static void Run(IFanDevice device,FanCurve curve,Func<bool> alive,Action wait,Action<string> report){
  bool changed=false;
  int previous=0,floor=0,misses=0,unchanged=0,flatTemp=0;
  double initialRpm=0,lastRpm=-1,lastCpu=-1;
  try{
   for(int tick=0;alive();tick++){
    device.Sample();
    double cpu=device.Cpu,rpm=device.Rpm,duty=device.Duty;
    // Match SensorPacket's upper bound for plausible readings, excluding the 0x7F sentinel.
    if(!(cpu>=5&&cpu<=125))throw new InvalidOperationException("CPU 温度缺失或异常");
    if(!(rpm>=250&&rpm<20000&&duty>0&&duty<=100))throw new InvalidOperationException("转速过低或反馈丢失");
    if(!alive())return;
    if(tick==0){
     if(duty>85||cpu>=75)throw new InvalidOperationException("温度或原始占空比过高，暂不校准");
     floor=Math.Max(FanCurve.Minimum,(int)Math.Ceiling(duty));
     initialRpm=rpm;
    }
    // A flat temperature cannot lower the requested duty on the full-speed plateau.
    // Still require fresh RPM feedback and the expected control readback there.
    unchanged=lastRpm==rpm?unchanged+1:0;
    flatTemp=lastCpu==cpu&&cpu<FanCurve.FullSpeedCelsius?flatTemp+1:0;
    if(unchanged>=20||flatTemp>=60)throw new InvalidOperationException("传感器读数长时间未更新");
    lastCpu=cpu;lastRpm=rpm;
    bool calibrating=tick<5;
    if(tick==5&&(rpm<initialRpm*1.05||duty<95))
     throw new InvalidOperationException("校准未通过，请核对转速反馈和接线");
    if(!calibrating){
     misses=Math.Abs(duty-previous)>6?misses+1:0;
     if(misses>=3)throw new InvalidOperationException("目标和反馈不符，可能有其他软件正在调速");
    }
    int target=calibrating?100:curve.Next(cpu,previous,floor);
    if(previous!=target){
     if(!changed)report("ARMED");
     changed=true;
     device.Set(target);
     previous=target;
    }
    report(String.Format(CultureInfo.InvariantCulture,"{0} {1:0.0} {2} {3:0} {4:0} {5} {6}",
     calibrating?"CAL":"RUN",cpu,device.Board.HasValue?device.Board.Value.ToString("0.0",CultureInfo.InvariantCulture):"-",rpm,duty,target,floor));
    wait();
   }
  }finally{
   if(changed){
    device.Restore();
    report("RELEASE");
   }else report("NOOP");
  }
 }
}

internal sealed class LocalFanDevice:IFanDevice,IDisposable {
 const string SuperIo="/lpc/nct6687dr/0";
 object computer,chip,control;
 readonly LhmLibrary library=new LhmLibrary();
 readonly int channel;
 public double Cpu{get;private set;}
 public double Rpm{get;private set;}
 public double Duty{get;private set;}
 public double? Board{get;private set;}
 public LocalFanDevice(int ch){channel=ch;}
 static object Get(object o,string key){
  var prop=o.GetType().GetProperty(key);
  if(prop==null)throw new InvalidOperationException("不兼容的 LHM 属性 "+key);
  return prop.GetValue(o,null);
 }
 static void Call(object o,string method,params object[] args){
  o.GetType().InvokeMember(method,BindingFlags.Instance|BindingFlags.Public|BindingFlags.InvokeMethod,null,o,args);
 }
 internal static bool SupportedBoard(string manufacturer,string product,string version){
  return manufacturer=="Micro-Star International Co., Ltd."&&
         product=="MAG B850M MORTAR MAX WIFI (MS-7E92)"&&version=="2.0";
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
 static void RequireBoard(){
  using(var query=new ManagementObjectSearcher("SELECT Manufacturer,Product,Version FROM Win32_BaseBoard"))
  using(var rows=query.Get()){
   if(rows.Count==1)foreach(ManagementBaseObject row in rows)using(row){
    if(SupportedBoard(Convert.ToString(row["Manufacturer"]),Convert.ToString(row["Product"]),Convert.ToString(row["Version"])))return;
   }
  }
  throw new InvalidOperationException("仅支持 MS-7E92 且 SMBIOS 主板版本为 2.0");
 }
 public void Open(){
  if(channel<1||channel>4)throw new InvalidOperationException("只允许 SYS_FAN1–4");
  RequireBoard();
  foreach(string name in new[]{"ABox.Sensors","LibreHardwareMonitor","FanControl","MSI.CentralServer","MSI_Central_Service","MSI_Case_Service"}){
   var processes=Process.GetProcessesByName(name);
   foreach(var p in processes)p.Dispose();
   if(processes.Length>0)throw new InvalidOperationException("请先退出可能占用控制器的 "+name);
  }
  var lib=library.Load();
  if(!SupportsDirectPwm(lib.GetType("LibreHardwareMonitor.Hardware.Motherboard.Lpc.Nct677X",false)))
   throw new InvalidOperationException("此 LHM 未通过 NCT6687DR 独立 PWM 控制检查。0.9.6 等旧实现会覆盖风扇曲线，已拒绝接管。");
  var type=lib.GetType("LibreHardwareMonitor.Hardware.Computer",true);
  computer=Activator.CreateInstance(type);
  type.GetProperty("IsMotherboardEnabled").SetValue(computer,true,null);
  Call(computer,"Open");
  foreach(var h in (IEnumerable)Get(computer,"Hardware")){
   if(Get(h,"HardwareType").ToString()!="Motherboard")continue;
   foreach(var sub in (IEnumerable)Get(h,"SubHardware")){
    if(Get(sub,"HardwareType").ToString()=="SuperIO"&&Get(sub,"Identifier").ToString()==SuperIo){
     if(chip!=null)throw new InvalidOperationException("发现多个控制器");
     chip=sub;
    }
   }
  }
  if(chip==null)throw new InvalidOperationException("未找到 NCT6687DR。请检查兼容的 LHM 版本和本机驱动权限");
 }
 static double Number(object sensor){
  var value=Get(sensor,"Value");
  return value==null?double.NaN:Convert.ToDouble(value,CultureInfo.InvariantCulture);
 }
 public void Sample(){
  Call(chip,"Update");
  Cpu=Rpm=Duty=double.NaN;Board=null;
  object next=null;
  string index=(channel+9).ToString(CultureInfo.InvariantCulture),label="System Fan #"+channel;
  foreach(var s in (IEnumerable)Get(chip,"Sensors")){
   string id=Get(s,"Identifier").ToString(),name=Get(s,"Name").ToString();
   if(id==SuperIo+"/temperature/0"&&name=="CPU Core")Cpu=Number(s);
   if(id==SuperIo+"/temperature/1"&&name=="System"){
    double value=Number(s);if(value>0&&value<120)Board=value;
   }
   if(name!=label)continue;
   if(id==SuperIo+"/fan/"+index)Rpm=Number(s);
   if(id==SuperIo+"/control/"+index){
    Duty=Number(s);next=Get(s,"Control");
   }
  }
  if(next==null||(control!=null&&!Object.ReferenceEquals(next,control)))throw new InvalidOperationException("没有可验证的同一 SYS_FAN 转速与控制通道");
  control=next;
 }
 public void Set(int percent){
  if(percent<FanCurve.Minimum||percent>100)throw new ArgumentOutOfRangeException("percent");
  Call(control,"SetSoftware",(float)percent);
 }
 public void Restore(){
  try{Call(control,"SetDefault");}
  catch(Exception ex){throw new InvalidOperationException("恢复失败，请立即检查 BIOS 调速 · "+ex.GetBaseException().Message);}
 }
 public void Dispose(){
  try{if(computer!=null)Call(computer,"Close");}finally{library.Dispose();}
 }
}

internal static class FanService {
 static volatile bool stop;
 static int heartbeat;
 static bool Alive(){return !stop&&unchecked((uint)(Environment.TickCount-Volatile.Read(ref heartbeat)))<4500u;}
 static void Listen(){
  try{while(Console.ReadLine()=="PING")Interlocked.Exchange(ref heartbeat,Environment.TickCount);}
  catch(IOException){}finally{stop=true;}
 }
 static void Send(string text){Console.WriteLine(text);Console.Out.Flush();}
 static bool ParentIsApp(){
  int id=Process.GetCurrentProcess().Id;
  using(var query=new ManagementObjectSearcher("SELECT ParentProcessId FROM Win32_Process WHERE ProcessId="+id))
  using(var rows=query.Get()){
   foreach(ManagementBaseObject row in rows)using(row)
   using(var parent=Process.GetProcessById(Convert.ToInt32(row["ParentProcessId"]))){
    string path=parent.MainModule.FileName;
    return (parent.ProcessName=="ABox"||parent.ProcessName=="AWall")&&
      String.Equals(Path.GetDirectoryName(path),Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),StringComparison.OrdinalIgnoreCase);
   }
  }
  return false;
 }
 public static int Main(string[] args){
  if(args.Length!=1||args[0]!="--fan-session"||!Console.IsInputRedirected||!Console.IsOutputRedirected)return 64;
  Console.OutputEncoding=new UTF8Encoding(false);
  try{
   bool created;
   using(var gate=new Mutex(true,@"Global\ABox.FanSession",out created)){
    if(!created||!ParentIsApp()){Send("NOOP");Send("ERROR 非法会话或已有调速助手");return 1;}
    int channel;FanCurve curve;
    if(!FanApproval.Decode(Console.ReadLine(),out channel,out curve)){Send("NOOP");Send("ERROR 未确认 PWM 模式或曲线无效");return 64;}
    heartbeat=Environment.TickCount;
    new Thread(Listen){IsBackground=true}.Start();
    using(var device=new LocalFanDevice(channel)){
     try{device.Open();}catch{Send("NOOP");throw;}
     FanSession.Run(device,curve,Alive,delegate{Thread.Sleep(1000);},Send);
    }
    return 0;
   }
  }catch(Exception ex){
   try{Send("ERROR "+ex.GetBaseException().Message.Replace('\n',' ').Replace('\r',' '));}catch(IOException){}
   return 1;
  }
 }
}
}
