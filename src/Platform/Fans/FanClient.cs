using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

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
internal sealed class FanClient {
 Process child;
 volatile string feedback="",failure="";
 volatile bool finished;
 FanReceipt receipt;
 bool stopping;
 int channel;
 string approvedCurve;
 public string ActiveCurve {get{return State=="active"?"SYS_FAN"+channel+" "+approvedCurve+" %":null;}}
 public bool Busy{get{return child!=null;}}
 public bool Running{get{return State=="active"&&!finished&&failure.Length==0&&!child.HasExited;}}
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
  if(!File.Exists(AppPaths.InBase("ABox.Service.exe")))return "缺少 ABox.Service.exe，请重新构建。";
  if(!File.Exists(AppPaths.InBase(@"lhm\LibreHardwareMonitorLib.dll")))return "缺少本地控制库。lhm 目录需提供含 NCT6687DR 独立 PWM 控制的 LHM（.NET Framework x64）及依赖。0.9.6 不兼容。";
  return "";
 }
 public void Begin(FanApproval approval,bool confirmedPwm){
  if(Busy||!approval.Valid(approval.Channel,approval.Curve,confirmedPwm,false)||Missing()!="")throw new InvalidOperationException("调速助手不可用。");
  var proc=new Process{StartInfo=new ProcessStartInfo(AppPaths.InBase("ABox.Service.exe"),"--fan-session"){
   WorkingDirectory=AppPaths.BaseDir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
   RedirectStandardOutput=true,StandardOutputEncoding=new UTF8Encoding(false)}};
  proc.OutputDataReceived+=delegate(object sender,DataReceivedEventArgs e){
   if(!Object.ReferenceEquals(child,sender))return;
   if(e.Data==null){finished=true;return;}
   try{Message(e.Data);}catch(Exception){failure="调速助手返回了无效反馈，正在退出。";}
  };
  try{
   if(!proc.Start())throw new IOException("无法启动助手。");
   feedback="正在核对主板与通道…";failure="";finished=stopping=false;channel=approval.Channel;
   approvedCurve=approval.Curve.ToString();receipt=new FanReceipt();child=proc;
   BoardTelemetry.Session(true);
   proc.BeginOutputReadLine();
   proc.StandardInput.WriteLine("CONFIRM PWM "+channel+" "+approval.Curve);
  }catch{
   if(child!=null){Stop();DisposeProcess();}else proc.Dispose();
   throw;
  }
 }
 void Message(string line){
  if(line.StartsWith("ERROR ")){failure=line.Substring(6);return;}
  if(line=="ARMED"||line=="NOOP"||line=="RELEASE"){
   receipt.Accept(line);
   feedback=line=="ARMED"?"准备校准…":line=="NOOP"?"本次未接管。":"已请求交还控制，请核对风扇转速。";
   return;
  }
  string[] fields=line.Split(' ');
  if(fields.Length!=7||(fields[0]!="CAL"&&fields[0]!="RUN"))throw new InvalidDataException();
  receipt.Accept(fields[0]);
  double cpu=Double.Parse(fields[1],CultureInfo.InvariantCulture);
  double? board=fields[2]=="-"?(double?)null:Double.Parse(fields[2],CultureInfo.InvariantCulture);
  string fans="SYS_FAN"+channel+"   "+fields[3]+" RPM   ·   反馈 "+fields[4]+"%";
  var detail=new SensorPacket{Source="LHM · 本地助手",Core=cpu,Board=board};
  double rpm;
  if(Double.TryParse(fields[3],NumberStyles.Float,CultureInfo.InvariantCulture,out rpm)&&rpm>=0&&rpm<50000)
   detail.Rpm["SYS_FAN"+channel]=(int)Math.Round(rpm);
  BoardTelemetry.Publish(detail,fans);
  feedback=(fields[0]=="CAL"?"校准中 · 全速验证":"运行中 · 目标 "+fields[5]+"%")+"   ·   起始保护下限 "+fields[6]+"%";
 }
 public void Pulse(){
  if(!Busy)return;
  if(finished){DisposeProcess();return;}
  if(failure.Length>0){Stop();return;}
  if(!stopping)try{child.StandardInput.WriteLine("PING");}catch(IOException){Stop();}
 }
 public void Stop(){
  if(!Busy||stopping)return;
  stopping=true;feedback="正在释放风扇控制…";
  try{child.StandardInput.Close();}catch(IOException){}
 }
 void DisposeProcess(){
  child.Dispose();child=null;BoardTelemetry.Session(false);
 }
 public void Close(){
  if(!Busy)return;
  Stop();
  // Do not kill a worker that may still need to restore firmware control.
  if(child.WaitForExit(1800))child.WaitForExit();
  DisposeProcess();
 }
}
}
