using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// A normal ABox process owns the pipe. UAC is only requested from the explicit
// connection action. The elevated reader accepts one fixed "sample" byte or EOF.
internal sealed class SensorLink {
 static readonly object gate=new object();
 static SensorLink current;
 static string error;
 readonly AutoResetEvent wake=new AutoResetEvent(false);
 readonly string token=Guid.NewGuid().ToString("N");
 NamedPipeServerStream pipe;
 bool pending=true;
 SensorPacket sample;
 DateTime sampled;
 public static string LastError{get{lock(gate)return error;}}
 public static bool Active{get{lock(gate)return current!=null;}}
 public static bool Connecting{get{lock(gate)return current!=null&&current.sample==null;}}
 static string Root {get{return AppDomain.CurrentDomain.BaseDirectory;}}
 public static string Missing(){
  if(!File.Exists(Path.Combine(Root,"ABox.Sensors.exe")))return "缺少传感器助手，请重新构建。";
  if(!File.Exists(Path.Combine(Root,"lhm","LibreHardwareMonitorLib.dll"))||!File.Exists(Path.Combine(Root,"lhm","BlackSharp.Driver.dll")))
   return "未还原主板传感器库，请先运行 tools\\Restore-Lhm.ps1。";
  return null;
 }
 public static void Start(){
  lock(gate){
   if(current!=null)return;
   string missing=Missing();
   if(missing!=null)throw new InvalidOperationException(missing);
   error=null;current=new SensorLink();
   var worker=new Thread(current.Work){Name="ABox sensor link",IsBackground=true};
   worker.SetApartmentState(ApartmentState.STA);worker.Start();
  }
 }
 public static void Stop(){
  SensorLink link;
  lock(gate){
   link=current;if(link==null)return;
   current=null;error=null;link.wake.Set();Monitor.PulseAll(gate);
  }
  if(link.pipe!=null)try{link.pipe.Dispose();}catch(IOException){}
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
 void Work(){
  string failure=null;
  try{
   var security=new PipeSecurity();
   security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
   security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
   using(pipe=new NamedPipeServerStream("ABox.Sensors."+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,8192,security)){
    lock(gate)if(current!=this)return;
    var start=new ProcessStartInfo(Path.Combine(Root,"ABox.Sensors.exe"),"--read-only "+token){
     UseShellExecute=true,Verb="runas",WorkingDirectory=Root,WindowStyle=ProcessWindowStyle.Hidden};
    using(var worker=Process.Start(start)){
     var ready=pipe.BeginWaitForConnection(null,null);
     using(var signal=ready.AsyncWaitHandle){
      if(!signal.WaitOne(8000))throw new TimeoutException("主板传感器助手未连接。");
      pipe.EndWaitForConnection(ready);
     }
     uint pid;
     if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid)||pid!=worker.Id)throw new IOException("传感器助手身份不匹配。");
     var json=new JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=5};
     using(var reader=new StreamReader(pipe,Encoding.UTF8,false,2048,true)){
      while(true){
       lock(gate)if(current!=this)return;
       pipe.WriteByte(1);pipe.Flush();
       string response=reader.ReadLine();
       if(response==null)throw new IOException("传感器助手已断开，请检查库与驱动。");
       var next=json.Deserialize<SensorPacket>(response);
       if(!String.IsNullOrEmpty(next.Error))throw new InvalidOperationException(next.Error);
       lock(gate){
        if(current!=this)return;
        sample=next;sampled=DateTime.UtcNow;pending=false;Monitor.PulseAll(gate);
       }
       while(!wake.WaitOne(1000)){
        if(worker.HasExited)throw new IOException("传感器助手已退出。");
       }
      }
     }
    }
   }
  }catch(System.ComponentModel.Win32Exception ex){failure=ex.NativeErrorCode==1223?"已取消管理员授权。":ex.Message;}
  catch(Exception ex){failure=ex.GetBaseException().Message;}
  finally{
   lock(gate){
    if(current==this){current=null;error=failure;Monitor.PulseAll(gate);}
    wake.Dispose();
   }
  }
 }
}
}
