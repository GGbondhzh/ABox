using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Separate, read-only process. Only CPU and motherboard sensor groups are opened.
// No command bus, arbitrary device paths, fan-control objects or user settings.
internal sealed class SensorService : IDisposable {
 object computer;
 readonly LhmLibrary library=new LhmLibrary();
 string backend;
 static object Get(object source,string key){return source.GetType().GetProperty(key).GetValue(source,null);}
 static void Run(object source,string name){source.GetType().GetMethod(name,Type.EmptyTypes).Invoke(source,null);}
 public void Open(){
  if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
   throw new InvalidOperationException("读取主板需要 Windows 管理员授权。");
  var lib=library.Load();
  var driver=lib.GetType("LibreHardwareMonitor.KernelDriver.HardwareDriver",true);
  var kind=driver.GetProperty("Kind",BindingFlags.Static|BindingFlags.Public);
  backend="Hawk";
  kind.SetValue(null,Enum.Parse(kind.PropertyType,backend),null);
  var type=lib.GetType("LibreHardwareMonitor.Hardware.Computer",true);
  computer=Activator.CreateInstance(type);
  type.GetProperty("IsCpuEnabled").SetValue(computer,true,null);
  type.GetProperty("IsMotherboardEnabled").SetValue(computer,true,null);
  Run(computer,"Open");
 }
 void Visit(object device,SensorPacket packet){
  string id=Get(device,"Identifier").ToString();
  if(id.StartsWith("/lpc/")||id.StartsWith("/amdcpu/")||id.StartsWith("/intelcpu/")){
   Run(device,"Update");
   if(id.StartsWith("/lpc/"))packet.Source+=" · "+Get(device,"Name");
   foreach(object s in (IEnumerable)Get(device,"Sensors")){
    object value=Get(s,"Value");
    if(value!=null)packet.Add(Get(s,"Identifier").ToString(),Get(s,"Name").ToString(),Convert.ToDouble(value));
   }
  }
  foreach(object sub in (IEnumerable)Get(device,"SubHardware"))Visit(sub,packet);
 }
 public SensorPacket Read(){
  var r=new SensorPacket{Source="LibreHardwareMonitor · "+backend.ToUpperInvariant()};
  foreach(object hw in (IEnumerable)Get(computer,"Hardware"))Visit(hw,r);
  if(!r.Available)r.Error="未发现可用的 CPU 或主板传感器，请检查驱动与设备支持。";
  return r;
 }
 public void Dispose(){
  try{if(computer!=null)Run(computer,"Close");}finally{library.Dispose();}
 }
 [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
 static bool SameApplication(NamedPipeClientStream pipe){
  uint pid;
  if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid))return false;
  using(var owner=Process.GetProcessById((int)pid)){
   var path=owner.MainModule.FileName;
   return (owner.ProcessName=="ABox"||owner.ProcessName=="AWall")&&
     String.Equals(Path.GetDirectoryName(path),Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),StringComparison.OrdinalIgnoreCase);
  }
 }
 // The legacy UAC reader can stay connected while hidden. The SCM worker has a
 // cancellation token and must relinquish the driver after 45 seconds of idle time.
 static bool Requested(NamedPipeClientStream pipe,CancellationToken stop){
  stop.ThrowIfCancellationRequested();
  var data=new byte[1];
  var read=pipe.ReadAsync(data,0,1);
  return read.Wait(stop.CanBeCanceled?45000:Timeout.Infinite,stop)&&read.Result==1&&data[0]==1;
 }
 static bool Send(NamedPipeClientStream pipe,JavaScriptSerializer json,SensorPacket packet,CancellationToken stop){
  var bytes=Encoding.UTF8.GetBytes(json.Serialize(packet)+"\n");
  // A client that stops reading must not retain an open driver indefinitely.
  return bytes.Length<=16384&&pipe.WriteAsync(bytes,0,bytes.Length).Wait(8000,stop);
 }
 internal static int Serve(NamedPipeClientStream pipe,CancellationToken stop){
  var json=new JavaScriptSerializer{MaxJsonLength=16384};
  if(!Requested(pipe,stop))return 0;
  try{
   using(var service=new SensorService()){
    stop.ThrowIfCancellationRequested();
    service.Open();
    do{
     stop.ThrowIfCancellationRequested();
     var sample=service.Read();
     if(!Send(pipe,json,sample,stop)||!sample.Available)return 2;
    }while(!stop.WaitHandle.WaitOne(350)&&Requested(pipe,stop));
   }
   return 0;
  }catch(OperationCanceledException){return 0;}
  catch(Exception ex){
   if(pipe.IsConnected&&!stop.IsCancellationRequested){
    string reason=stop.CanBeCanceled?"只读服务无法访问传感器，请检查依赖与驱动。":ex.GetBaseException().Message;
    Send(pipe,json,new SensorPacket{Error=reason},stop);
   }
   return 2;
  }
 }
 public static int Main(string[] args){
  if(args.Length==1&&args[0]=="--memory-timings")return RyzenTimings.RunHelper();
  if(args.Length==2&&args[0]=="--service")return SensorWindowsService.RunAsSystem(args[1]);
  if(args.Length==1&&args[0]=="--verify-library"){
   try{
    using(var library=new LhmLibrary()){
     var lhm=library.Load();
     lhm.GetType("LibreHardwareMonitor.Hardware.Computer",true);
     lhm.GetType("LibreHardwareMonitor.KernelDriver.HardwareDriver",true);
     Console.WriteLine("OK "+lhm.GetName().Name+" "+lhm.GetName().Version);
     return 0;
    }
   }catch(Exception e){Console.Error.WriteLine(e.GetBaseException().Message);return 2;}
  }
  Guid endpoint;
  if(args.Length!=2||args[0]!="--read-only"||!Guid.TryParseExact(args[1],"N",out endpoint))return 64;
  try{
   using(var pipe=new NamedPipeClientStream(".","ABox.Sensors."+endpoint.ToString("N"),PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
    pipe.Connect(5000);
    if(!SameApplication(pipe))return 65;
    return Serve(pipe,CancellationToken.None);
   }
  }catch(Exception){return 1;}
 }
}
}
