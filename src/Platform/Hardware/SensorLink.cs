using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using ServiceController=System.ServiceProcess.ServiceController;
using ServiceControllerStatus=System.ServiceProcess.ServiceControllerStatus;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// A normal ABox process owns the pipe. Only Start() may request UAC. The
// temporary helper and the installed reader both accept one sample byte or EOF.
internal sealed class SensorLink {
 const string ServiceName="ABoxSensors";
 static readonly object gate=new object();
 static readonly object serviceStartGate=new object();
 static SensorLink current;
 static string error;
 readonly AutoResetEvent wake=new AutoResetEvent(false);
 readonly string token=Guid.NewGuid().ToString("N");
 readonly bool service;
 NamedPipeServerStream pipe;
 bool pending=true;
 SensorPacket sample;
 DateTime sampled;
 SensorLink(bool service){this.service=service;}
 // Notify after releasing the pipe lock, only on lifecycle changes, never on routine samples.
 public static event Action StateChanged;
 static void NotifyState(){
  var changed=StateChanged;
  if(changed!=null)changed();
 }
 bool Live{get{lock(gate)return current==this;}}
 public static string LastError{get{lock(gate)return error;}}
 public static bool Active{get{lock(gate)return current!=null;}}
 public static bool UsingService{get{lock(gate)return current!=null&&current.service;}}
 public static bool Connecting{get{lock(gate)return current!=null&&current.sample==null;}}
 static string Root {get{return AppDomain.CurrentDomain.BaseDirectory;}}
 public static string Missing(){
  if(!File.Exists(Path.Combine(Root,"ABox.Sensors.exe")))return "缺少传感器助手，请重新构建。";
  if(!File.Exists(Path.Combine(Root,"lhm","LibreHardwareMonitorLib.dll"))||!File.Exists(Path.Combine(Root,"lhm","BlackSharp.Driver.dll")))
   return "未还原主板传感器库，请先运行 tools\\Restore-Lhm.ps1。";
  return null;
 }
 public static void Start(){StartLink(false);}
 public static void StartService(){StartLink(true);}
 static void StartLink(bool useService){
  lock(gate){
   if(current!=null){
    if(current.service!=useService)throw new InvalidOperationException("主板监控已在运行，无法同时启用另一种读取方式。");
    return;
   }
   string missing=useService?null:Missing();
   if(missing!=null)throw new InvalidOperationException(missing);
   error=null;current=new SensorLink(useService);
   try{
    var worker=new Thread(current.Work){Name="ABox sensor link",IsBackground=true};
    worker.SetApartmentState(ApartmentState.STA);worker.Start();
   }catch{current.wake.Dispose();current=null;throw;}
  }
  NotifyState();
 }
 public static void Stop(){
  NamedPipeServerStream close;
  lock(gate){
   var link=current;if(link==null){error=null;return;}
   close=link.pipe;
   current=null;error=null;link.wake.Set();Monitor.PulseAll(gate);
  }
  if(close!=null)try{close.Dispose();}catch(IOException){}
  NotifyState();
 }
 public static SensorPacket Request(bool wait){
  lock(gate){
   var link=current;
   if(link==null)return null;
   if(!link.pending&&(DateTime.UtcNow-link.sampled).TotalMilliseconds>=800){
    link.pending=true;link.wake.Set();
   }
   if(wait&&link.pending)Monitor.Wait(gate,1200);
   if(current!=link)return null;
   return (DateTime.UtcNow-link.sampled).TotalSeconds<6?link.sample:null;
  }
 }
 [DllImport("kernel32.dll")]static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
 // ServiceController.ServiceHandle may request SERVICE_ALL_ACCESS. Open only
 // the rights granted to this user by the installer.
 [StructLayout(LayoutKind.Sequential)]
 struct ServiceStatus {
  public uint Type;
  public ServiceControllerStatus State;
  public uint Controls,ExitCode,SpecificExitCode,Checkpoint,WaitHint,ProcessId,Flags;
 }
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern IntPtr OpenSCManager(string machine,string database,uint access);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern IntPtr OpenService(IntPtr manager,string name,uint access);
 [DllImport("advapi32.dll",SetLastError=true)]
 static extern bool QueryServiceStatusEx(IntPtr handle,int level,out ServiceStatus status,int size,out int needed);
 [DllImport("advapi32.dll")]static extern bool CloseServiceHandle(IntPtr handle);
 internal static uint RunningServicePid(string name){
  IntPtr manager=OpenSCManager(null,null,1); // SC_MANAGER_CONNECT
  if(manager==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
  IntPtr handle=IntPtr.Zero;
  try{
   handle=OpenService(manager,name,4); // SERVICE_QUERY_STATUS
   if(handle==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
   ServiceStatus status;int needed;
   if(!QueryServiceStatusEx(handle,0,out status,Marshal.SizeOf(typeof(ServiceStatus)),out needed))
    throw new Win32Exception(Marshal.GetLastWin32Error());
   return status.State==ServiceControllerStatus.Running?status.ProcessId:0;
  }finally{
   if(handle!=IntPtr.Zero)CloseServiceHandle(handle);
   CloseServiceHandle(manager);
  }
 }
 bool WaitStatus(ServiceController controller,ServiceControllerStatus target){
  var clock=Stopwatch.StartNew();
  while(Live){
   controller.Refresh();
   if(controller.Status==target)return true;
   if(clock.ElapsedMilliseconds>=8000)
    throw new TimeoutException(target==ServiceControllerStatus.Stopped?"上一次传感器服务尚未退出，请稍后再试。":"传感器服务未就绪。");
   wake.WaitOne(150);
  }
  return false;
 }
 bool StartInstalled(){
  // Stop may race a blocked SCM call. Serialize starts off the UI thread and
  // give a previous instance time to exit on EOF. Never stop another instance.
  lock(serviceStartGate)using(var controller=new ServiceController(ServiceName)){
   if(!WaitStatus(controller,ServiceControllerStatus.Stopped)||!Live)return false;
   controller.Start(new[]{token});
   return WaitStatus(controller,ServiceControllerStatus.Running);
  }
 }
 Process StartTemporary(){
  var start=new ProcessStartInfo(Path.Combine(Root,"ABox.Sensors.exe"),"--read-only "+token){
   UseShellExecute=true,Verb="runas",WorkingDirectory=Root,WindowStyle=ProcessWindowStyle.Hidden};
  return Process.Start(start);
 }
 void Work(){
  string failure=null;
  try{
   var security=new PipeSecurity();
   security.SetAccessRuleProtection(true,false);
   using(var self=WindowsIdentity.GetCurrent())
    security.AddAccessRule(new PipeAccessRule(self.User,PipeAccessRights.FullControl,AccessControlType.Allow));
   if(service)security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
   security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
   using(var channel=new NamedPipeServerStream("ABox.Sensors."+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,8192,security)){
    lock(gate){if(current!=this)return;pipe=channel;}
    if(service&&!StartInstalled())return;
    if(!Live)return;
    using(var worker=service?null:StartTemporary()){
     if(!Live)return;
     if(!channel.WaitForConnectionAsync().Wait(8000))throw new TimeoutException("主板传感器助手未连接。");
     uint pid;
     if(!GetNamedPipeClientProcessId(channel.SafePipeHandle,out pid)||pid==0||
        pid!=(service?RunningServicePid(ServiceName):(uint)worker.Id))throw new IOException("传感器助手身份不匹配。");
     var json=new JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=5};
     using(var reader=new StreamReader(channel,Encoding.UTF8,false,2048,true)){
      while(true){
       lock(gate){if(current!=this)return;pending=true;}
       channel.WriteByte(1);channel.Flush();
       var read=reader.ReadLineAsync();
       if(!read.Wait(15000))throw new TimeoutException("传感器读取超时。");
       string response=read.Result;
       if(response==null)throw new IOException("传感器助手已断开，请检查库与驱动。");
       var next=json.Deserialize<SensorPacket>(response);
       if(!String.IsNullOrEmpty(next.Error))throw new InvalidOperationException(next.Error);
       next.FromInstalledReader=service;
       bool first;
       lock(gate){
        if(current!=this)return;
        first=sample==null;
        sample=next;sampled=DateTime.UtcNow;pending=false;Monitor.PulseAll(gate);
       }
       if(first)NotifyState();
       if(service)wake.WaitOne(4000);
       else while(!wake.WaitOne(1000)){
        if(worker.HasExited)throw new IOException("传感器助手已退出。");
       }
      }
     }
    }
   }
  }catch(Win32Exception ex){failure=ex.NativeErrorCode==1223?"已取消管理员授权。":ex.Message;}
  catch(Exception ex){failure=ex.GetBaseException().Message;}
  finally{
   bool closed;
   lock(gate){
    closed=current==this;
    if(closed){current=null;error=failure;Monitor.PulseAll(gate);}
    wake.Dispose();
   }
   if(closed)NotifyState();
  }
 }
}
}
