using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Interpret only protocol tokens. Messages, including localized errors, are display text.
internal sealed class FanReceipt {
 volatile bool armed,invalid,active;
 volatile string terminal;
 public bool Active{get{return active&&!invalid&&terminal==null;}}
 public string Result{get{return invalid||terminal==null?"unconfirmed":terminal=="NOOP"?"bios":"release_requested";}}
 public void Accept(string token){
  if(token=="ERROR")return;
  if(!invalid&&terminal==null){
   if(token=="ARMED"&&!armed){armed=true;return;}
   if(token=="NOOP"&&!armed){terminal=token;return;}
   if(token=="RELEASE"&&armed){terminal=token;return;}
   if(armed&&(token=="CAL"||token=="RUN")){active=token=="RUN";return;}
  }
  invalid=true;throw new InvalidDataException();
 }
}
// Only the pipe thread advances Current. Newer UI edits may replace a queued
// revision, but an acknowledgement always belongs to the exact one in flight.
internal sealed class FanRevisions {
 volatile FanApproval[] current,latest;
 FanApproval[] sent;
 int started;
 public FanRevisions(FanApproval[] initial){current=latest=initial;}
 public FanApproval[] Current{get{return current;}}
 public bool Pending{get{return latest!=current;}}
 internal int ConfirmationWait{get{
  if(sent==null)return Int32.MaxValue;
  uint elapsed=unchecked((uint)(Environment.TickCount-started));
  return elapsed>=5000u?0:5000-(int)elapsed;
 }}
 public void Queue(Func<int,FanCurve> curve,int selected=0){
  // Keep other edits that may already be queued or waiting for an acknowledgement.
  if(selected!=0&&!latest.Any(a=>a.Channel==selected))throw new InvalidOperationException("此接口未接管。");
  var group=latest.Select(a=>selected==0||a.Channel==selected?new FanApproval(a.Channel,curve(a.Channel),a.Calibrated):a).ToArray();
  if(FanApproval.Revision(FanApproval.Points(group),current)==null)throw new InvalidOperationException("曲线超出范围。");
  latest=group;
 }
 public string Take(){
  if(sent!=null){
   if(ConfirmationWait==0)throw new IOException("未收到曲线更新确认。");
   return null;
  }
  if(!Pending)return null;
  started=Environment.TickCount;sent=latest;
  return "CURVES "+FanApproval.Points(sent);
 }
 public void Applied(string points){
  if(sent==null||FanApproval.Points(sent)!=points)throw new InvalidDataException("曲线确认与请求不一致。");
  current=sent;sent=null;
 }
}
internal sealed class FanClient {
 Task session;
 TaskCompletionSource<bool> wake;
 volatile string feedback="",failure="";
 FanReceipt receipt;
 volatile bool stopping;
 volatile int heartbeat;
 FanRevisions revisions;
 FanPort[] ports;
 // Publish the whole RUN frame together. Measured duty stays in BoardTelemetry.
 struct Output {public int? Target,Floor;}
 volatile Output[] outputs;
 Output OutputFor(FanPort port){
  var snapshot=outputs;
  int i=snapshot!=null&&Running?Array.IndexOf(ports,port):-1;
  return i<0?new Output():snapshot[i];
 }
 public int? Target(FanPort port){return OutputFor(port).Target;}
 public int? Floor(FanPort port){return OutputFor(port).Floor;}
 public event Action Changed;
 void Notify(){var changed=Changed;if(changed!=null)changed();}
 void Wake(){
  var signal=Interlocked.Exchange(ref wake,null);
  if(signal!=null)signal.TrySetResult(true);
 }
 public bool Controls(FanPort port){return Busy&&ports.Contains(port);}
 public FanApproval[] Active{get{return Running?revisions.Current:null;}}
 public string ActiveCurve {get{return State=="active"?String.Join(" · ",revisions.Current.Select((a,i)=>ports[i].Name+" "+a.Curve+" %")):null;}}
 public bool Pending{get{return Running&&revisions.Pending;}}
 public void Update(Func<int,FanCurve> curve,int selected){
  if(!Running)return;
  revisions.Queue(curve,selected);
  Wake();
 }
 public bool Busy{get{return session!=null;}}
 public bool Running{get{return State=="active"&&!session.IsCompleted&&failure.Length==0;}}
 // Normal shutdown handles STOP and startup restores an approved curve.
 internal string RestartBlocker(bool resume){
  if(!Busy)return State=="unconfirmed"?"未确认风扇控制已交还，请先核对转速和 BIOS 设置。":null;
  if(!Running)return "请等待风扇检测、校准或交还控制完成。";
  if(Pending)return "请等待风扇曲线应用完成。";
  return resume?null:"当前调速未开启自动恢复，请先在风扇页停用调速。";
 }
 public static bool Elevated {get{
  using(var self=WindowsIdentity.GetCurrent())return new WindowsPrincipal(self).IsInRole(WindowsBuiltInRole.Administrator);
 }}
 public static bool ReaderRunning(){
  var readers=Process.GetProcessesByName("ABox.Sensors");
  foreach(var reader in readers)reader.Dispose();
  return readers.Length!=0;
 }
 public string State{get{return Busy?(stopping?"stopping":receipt.Active?"active":"checking"):receipt==null?"bios":receipt.Result;}}
 public string Status{get{
  string note=State=="unconfirmed"?"未收到有效的交还反馈，请立即核对转速和 BIOS 设置。":
   State=="release_requested"?"已请求交还控制，请核对风扇转速。":feedback;
  return failure==""?note:failure+" · "+note;
 }}
 public static string Missing(){
  if(FanInstallation.Installed)return File.Exists(Path.Combine(FanInstallation.DirectoryPath,FanInstallation.Reader))?"":
   "调速服务文件缺失，请在设置中卸载调速服务后重新启用。";
  if(!File.Exists(AppPaths.InBase("ABox.Service.exe")))return "缺少 ABox.Service.exe，请重新构建。";
  if(!File.Exists(AppPaths.InBase(@"lhm\LibreHardwareMonitorLib.dll")))return "缺少本地控制库，请先还原随版本锁定的 LHM 及其依赖。";
  return "";
 }
 public static bool Authorized(FanApproval[] group){
  return group.Length>0&&FanInstallation.Installed&&FanInstallation.Allows(AppPaths.BaseDir,FanApproval.Mask(group));
 }
 public static bool UseInstalledService(FanApproval[] group){
  if(FanInstallation.NeedsUpdate)throw new InvalidOperationException("请在设置的「启动与监控」中更新调速服务。");
  if(FanInstallation.Installed&&!FanInstallation.Compatible)
   throw new InvalidOperationException("调速服务与当前程序不兼容，请核对安装版本。");
  if(Authorized(group))return true;
  if(Elevated&&!FanInstallation.Installed)return false;
  throw new InvalidOperationException("请停用后重新启用，完成一次调速服务授权。");
 }
 public void Begin(FanApproval[] group,bool confirmedPwm){
  if(Busy||!confirmedPwm||Missing()!=""||FanApproval.Decode(FanApproval.Encode(group),FanLayout.Current)==null)
   throw new InvalidOperationException("调速助手不可用或接口清单无效。");
  // Legacy sessions can still run when the app already has the required rights.
  // Starting a session never prompts or installs anything.
  bool service=UseInstalledService(group);
  feedback="正在核对主板与通道…";failure="";stopping=false;
  revisions=new FanRevisions((FanApproval[])group.Clone());
  ports=group.Select(a=>FanLayout.Current.Find(a.Channel)).ToArray();
  receipt=new FanReceipt();outputs=null;heartbeat=Environment.TickCount;
  BoardTelemetry.Session(true);
  try{session=Task.Factory.StartNew(()=>Work(service),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);}
  catch{BoardTelemetry.Session(false);throw;}
 }
 [DllImport("kernel32.dll")]static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
 int HeartbeatWait{get{
  int last=heartbeat;
  uint age=unchecked((uint)(Environment.TickCount-last));
  return stopping||age>=4000u?0:4000-(int)age;
 }}
 bool Live{get{return HeartbeatWait>0;}}
 static void Send(NamedPipeServerStream pipe,string text){
  var bytes=Encoding.UTF8.GetBytes(text+"\n");
  if(!pipe.WriteAsync(bytes,0,bytes.Length).Wait(1500))throw new IOException("调速通信超时。");
 }
 void StartInstalled(string token){
  using(var controller=new ServiceController(FanInstallation.Name)){
   controller.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(6));
   if(!Live)return;
   controller.Start(new[]{token});
   controller.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(6));
  }
 }
 void Exchange(NamedPipeServerStream pipe,StreamReader reader){
  bool sentStop=false;
  int sent=heartbeat;
  while(true){
   var read=reader.ReadLineAsync();
   var timer=Stopwatch.StartNew();
   while(!read.IsCompleted){
    // Arm before inspecting the queue so an edit cannot land between Take and
    // the wait. Only this thread writes, including immediately after APPLIED.
    var signal=new TaskCompletionSource<bool>();
    Interlocked.Exchange(ref wake,signal);
    if(!sentStop){
     if(!Live){Send(pipe,"STOP");sentStop=true;}
     else{
      if(sent!=heartbeat){sent=heartbeat;Send(pipe,"PING");}
      if(receipt.Active&&failure.Length==0){
       string update=revisions.Take();
       if(update!=null)Send(pipe,update);
      }
     }
    }
    if(read.IsCompleted)break;
    int wait=8000-(int)timer.ElapsedMilliseconds;
    if(wait<=0)throw new IOException("调速助手未响应。");
    if(!sentStop){
     wait=Math.Min(wait,HeartbeatWait);
     if(receipt.Active&&failure.Length==0)wait=Math.Min(wait,revisions.ConfirmationWait);
    }
    if(wait>0)Task.WaitAny(new Task[]{read,signal.Task},wait);
   }
   if(read.Result==null)return;
   Message(read.Result);
  }
 }
 void Work(bool service){
  bool requested=false;
  try{
   string token=Guid.NewGuid().ToString("N");
   var security=new PipeSecurity();
   security.SetAccessRuleProtection(true,false);
   using(var self=WindowsIdentity.GetCurrent())
    security.AddAccessRule(new PipeAccessRule(self.User,PipeAccessRights.FullControl,AccessControlType.Allow));
   if(service)security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
   security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
   using(var pipe=new NamedPipeServerStream("ABox.Fans."+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,16384,4096,security)){
    if(!Live)return;
    if(service)StartInstalled(token);
    using(var worker=service?null:Process.Start(new ProcessStartInfo(AppPaths.InBase(FanInstallation.Reader),"--fan-session "+token){
     WorkingDirectory=AppPaths.BaseDir,UseShellExecute=false,CreateNoWindow=true})){
     if(!Live)return;
     feedback="正在核对主板与通道…";
     uint pid;
     if(!pipe.WaitForConnectionAsync().Wait(6000)||!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid)||pid==0||
        pid!=(service?SensorLink.RunningServicePid(FanInstallation.Name):(uint)worker.Id))throw new IOException("无法验证调速助手，请使用当前账户授权。");
     if(!Live)return;
     requested=true;
     Send(pipe,FanApproval.Encode(revisions.Current));
     using(var reader=new StreamReader(pipe,Encoding.UTF8,false,4096,true))Exchange(pipe,reader);
    }
   }
  }catch(System.ComponentModel.Win32Exception ex){
   failure=ex.NativeErrorCode==1223?"已取消调速授权。":ex.Message;
  }catch(Exception ex){failure=ex.GetBaseException().Message;}
  finally{Interlocked.Exchange(ref wake,null);if(!requested)Message("NOOP");}
 }
 void Message(string line){
  if(line.StartsWith("ERROR ")){failure=line.Substring(6);return;}
  if(line.StartsWith("APPLIED ",StringComparison.Ordinal)){
   if(!receipt.Active)throw new InvalidDataException();
   revisions.Applied(line.Substring(8));Notify();return;
  }
  if(line=="ARMED"||line=="NOOP"||line=="RELEASE"){
   receipt.Accept(line);
   feedback=line=="ARMED"?"准备校准…":line=="NOOP"?"本次未接管。":"已请求交还控制，请核对风扇转速。";
   return;
  }
  string[] fields=line.Split(new[]{' '},4);
  if(fields.Length!=4||(fields[0]!="CAL"&&fields[0]!="RUN"))throw new InvalidDataException();
  var detail=new JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=5}.Deserialize<SensorPacket>(fields[3]);
  string[] targets=fields[1].Split(','),floors=fields[2].Split(',');
  if(!detail.Core.HasValue||targets.Length!=ports.Length||floors.Length!=ports.Length||
     ports.Any(port=>!port.Rpm(detail).HasValue||!port.Duty(detail).HasValue))throw new InvalidDataException();
  if(fields[0]=="RUN"){
   var frame=new Output[ports.Length];
   for(int i=0;i<ports.Length;i++){
    int target,floor;
    if(!Int32.TryParse(targets[i],NumberStyles.None,CultureInfo.InvariantCulture,out target)||
       !Int32.TryParse(floors[i],NumberStyles.None,CultureInfo.InvariantCulture,out floor)||
       floor<FanCurve.MinimumFor(revisions.Current[i].Channel)||target<floor||target>100)throw new InvalidDataException();
    frame[i]=new Output{Target=target,Floor=floor};
   }
   outputs=frame;
  }
  BoardTelemetry.Publish(detail,detail.FormatFans());
  string stage=fields[0]=="CAL"?"校准中":"运行中";
  feedback=ports.Length==1?ports[0].Name+" "+stage+" · "+ports[0].Rpm(detail)+" RPM · 目标 "+fields[1]+"% · 保护下限 "+fields[2]+"%":
   ports.Length+" 路"+stage+" · "+String.Join("  ",ports.Select((p,i)=>p.Name+" "+p.Rpm(detail)+" RPM"));
  receipt.Accept(fields[0]);
  if(fields[0]=="RUN")Notify();
 }
 public void Pulse(){
  if(!Busy)return;
  if(session.IsCompleted){session=null;BoardTelemetry.Session(false);return;}
  if(failure.Length>0)Stop();
  heartbeat=Environment.TickCount;Wake();
 }
 public void Stop(){
  if(!Busy||stopping)return;
  stopping=true;feedback="正在释放风扇控制…";Wake();
 }
 public void Close(){
  if(!Busy)return;
  Stop();
  // Never terminate the helper while it may be restoring firmware control.
  session.Wait(2200);
  BoardTelemetry.Session(false);
 }
}
}
