using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Each binary handles one local connection. Its protocol is fixed at build time.
// The owner SID comes from the protected SCM configuration, never a start request.
internal sealed class SensorWindowsService : ServiceBase {
#if FAN_SERVICE
 const string Name=FanInstallation.Name,Prefix="ABox.Fans.";
#else
 const string Name="ABoxSensors",Prefix="ABox.Sensors.";
#endif
 readonly SecurityIdentifier owner;
 readonly CancellationTokenSource shutdown=new CancellationTokenSource();
 readonly ManualResetEvent finished=new ManualResetEvent(false);
 SensorWindowsService(SecurityIdentifier owner){
  this.owner=owner;ServiceName=Name;CanShutdown=true;AutoLog=false;
 }
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
 static extern bool LookupAccountSid(string system,byte[] sid,StringBuilder name,ref uint names,
  StringBuilder domain,ref uint domains,out int use);
 static SecurityIdentifier LocalUser(string value){
  if(String.IsNullOrEmpty(value)||!value.StartsWith("S-1-5-21-",StringComparison.Ordinal))return null;
  var sid=new SecurityIdentifier(value);
  if(!sid.IsAccountSid()||sid.Value!=value)return null;
  var bytes=new byte[sid.BinaryLength];sid.GetBinaryForm(bytes,0);
  var name=new StringBuilder(256);var domain=new StringBuilder(256);
  uint names=256,domains=256;int use;
  if(!LookupAccountSid(null,bytes,name,ref names,domain,ref domains,out use)||use!=1||
     !String.Equals(domain.ToString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase))return null;
  return sid;
 }
 internal static int RunAsSystem(string value){
  try{
   using(var identity=WindowsIdentity.GetCurrent())
   using(var process=Process.GetCurrentProcess())
    if(!identity.IsSystem||process.SessionId!=0)return 65;
   var sid=LocalUser(value);
   if(sid==null)return 65;
   using(var service=new SensorWindowsService(sid))Run(service);
   return 0;
  }catch(Exception){return 1;}
 }
 [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
 [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe,out uint session);
 [DllImport("kernel32.dll")]static extern SafeFileHandle OpenProcess(uint access,bool inherit,uint pid);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool QueryFullProcessImageName(
  SafeFileHandle process,uint flags,StringBuilder path,ref int size);
 [DllImport("advapi32.dll")]static extern bool OpenProcessToken(SafeFileHandle process,uint access,out SafeFileHandle token);
 [DllImport("advapi32.dll")]static extern bool GetTokenInformation(SafeFileHandle token,int info,out uint session,int size,out int returned);
 static bool IsOwner(NamedPipeClientStream pipe,SecurityIdentifier owner,out string appDirectory){
  appDirectory=null;
  uint pid,session;
  if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid)||pid==0||
     !GetNamedPipeServerSessionId(pipe.SafePipeHandle,out session)||session==0)return false;
  // Pin the process while querying its image and primary token. No VM or token modification rights.
  using(var process=OpenProcess(0x1000,false,pid)){ // PROCESS_QUERY_LIMITED_INFORMATION
   int size=32768;var path=new StringBuilder(size);
   if(process.IsInvalid||!QueryFullProcessImageName(process,0,path,ref size))return false;
   string file=Path.GetFileName(path.ToString());
   if(!String.Equals(file,"ABox.exe",StringComparison.OrdinalIgnoreCase)&&
      !String.Equals(file,"AWall.exe",StringComparison.OrdinalIgnoreCase))return false;
   appDirectory=Path.GetDirectoryName(path.ToString());
   SafeFileHandle token;
   if(!OpenProcessToken(process,8,out token))return false; // TOKEN_QUERY
   using(token){
    uint id;int returned;
    if(!GetTokenInformation(token,12,out id,4,out returned)||id!=session)return false; // TokenSessionId
    using(var user=new WindowsIdentity(token.DangerousGetHandle())){
     if(user.User!=owner||user.IsSystem)return false;
     foreach(SecurityIdentifier group in user.Groups)
      if(group.IsWellKnown(WellKnownSidType.InteractiveSid))return true;
    }
   }
  }
  return false;
 }
 internal static string Endpoint(string[] args){
  Guid id;
  if(args==null||args.Length!=1||args[0]==null||args[0].Length!=32||
     !Guid.TryParseExact(args[0],"N",out id)||id==Guid.Empty)throw new ArgumentException("Invalid sensor endpoint.");
  return Prefix+id.ToString("N");
 }
 protected override void OnStart(string[] args){
  string endpoint=Endpoint(args);
  var worker=new Thread(new ThreadStart(delegate{Work(endpoint);}));
  worker.IsBackground=true;worker.Start();
 }
 void Work(string endpoint){
  try{
   // Even a rejected connection must not call Stop while SCM still reports START_PENDING.
   using(var controller=new ServiceController(ServiceName))
    controller.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(5));
   if(shutdown.IsCancellationRequested)return;
   using(var pipe=new NamedPipeClientStream(".",endpoint,PipeDirection.InOut,PipeOptions.Asynchronous,
     TokenImpersonationLevel.Identification)){
    pipe.Connect(5000);
    string directory;
    if(!IsOwner(pipe,owner,out directory))return;
#if FAN_SERVICE
    FanService.Serve(pipe,shutdown.Token,directory);
#else
    SensorService.Serve(pipe,shutdown.Token);
#endif
   }
  }catch(Exception){/* Fail closed on disconnect, cancellation, or an unverifiable peer. */}
  finally{
   finished.Set();
   if(!shutdown.IsCancellationRequested)Stop();
  }
 }
 protected override void OnStop(){
  shutdown.Cancel();
  // The worker releases outputs and closes LHM before the process can exit.
  finished.WaitOne(20000);
 }
 protected override void OnShutdown(){OnStop();}
}
}
