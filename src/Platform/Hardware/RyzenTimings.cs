using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.RegularExpressions;

namespace AWall {
// Optional, interactive only. Never run the vendor CLI from the installed SYSTEM service.
internal static class RyzenTimings {
 const string Program="AMDRyzenMasterCLI.exe";
 static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
  @"AMD\RyzenMasterSDK\AMDRyzenMasterCLI\bin-prebuilt");
 static bool Running(){
  // This SDK's sample tries to install the driver if it isn't already running.
  using(var service=new ServiceController("AMDRyzenMasterDriverV29"))
   return service.Status==ServiceControllerStatus.Running;
 }
 static FileStream Pin(string file,string hash){
  string path=Path.Combine(Folder,file);
  if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
  var input=File.OpenRead(path);
  try{
   using(var sha=SHA256.Create())
    if(BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")!=hash)throw new InvalidDataException();
   return input;
  }catch{input.Dispose();throw;}
 }
 static int WithSdk(bool probe){
  try{
   if(!File.Exists(Path.Combine(Folder,Program))||!Running())return 1;
   // AMD-signed SDK 3.0.0.3620, with the matching CLI syntax, DLLs and V29 driver.
   using(Pin(Program,"B11A073FC9E036A2BB8D139CA0865096997522DD937ECE171758F1E6548B1BB1"))
   using(Pin("Device.dll","9FCA8435FCF254EE0BA97EC2A0881C541150320493E3ABF64E95A1F750078061"))
   using(Pin("Platform.dll","39253CD18C972072EB23753D1F03ACD96F78A5AE34DD510596945428C6000C62")){
    if(!probe)return 0;
    int cl=Cycles("GetMemCtrlTcl");
    int rcd=Cycles("GetMemCtrlTrcd");
    if(rcd==0)rcd=Cycles("GetMemCtrlTrcdrd");
    return Pack(cl,rcd,Cycles("GetMemCtrlTrp"),Cycles("GetMemCtrlTras"));
   }
  }catch(Exception){return 1;}
 }
 internal static bool Available(){return WithSdk(false)==0;}
 internal static int RunHelper(){
  using(var id=WindowsIdentity.GetCurrent())
   if(id.IsSystem||!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))return 1;
  return WithSdk(true);
 }
 static int Cycles(string getter){
  if(!Running())throw new InvalidOperationException();
  var start=new ProcessStartInfo(Path.Combine(Folder,Program),"--api "+getter){
   WorkingDirectory=Folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
  using(var child=Process.Start(start)){
   var output=child.StandardOutput.ReadToEndAsync();
   if(!child.WaitForExit(6000)){child.Kill();throw new System.TimeoutException();}
   return child.ExitCode==0&&output.Wait(500)?Parse(getter,output.Result):0;
  }
 }
 internal static int Parse(string getter,string output){
  var match=Regex.Match(output,@"^\s*"+Regex.Escape(getter)+@"\s+\.+\s+([0-9]{1,3}) Memory clock cycles\s*$");
  return match.Success?Int32.Parse(match.Groups[1].Value):0;
 }
 // A single tagged Win32 process result avoids a privileged file or a second service protocol.
 // CL, tRCD and tRP each occupy 7 bits, tRAS takes 8. Reject incomplete and sentinel values.
 internal static int Pack(int cl,int rcd,int rp,int ras){
  if(cl<4||cl>=127||rcd<4||rcd>=127||rp<4||rp>=127||ras<8||ras>=255)return 2;
  return 0x40000000|(cl<<22)|(rcd<<15)|(rp<<8)|ras;
 }
 internal static string Unpack(int result){
  int cl=(result>>22)&127,rcd=(result>>15)&127,rp=(result>>8)&127,ras=result&255;
  if(result<0x40000000||Pack(cl,rcd,rp,ras)!=result)return null;
  return cl+"-"+rcd+"-"+rp+"-"+ras;
 }
 internal static string Request(out string timings){
  timings=null;
  var start=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ABox.Sensors.exe"),"--memory-timings"){
   WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
  try{
   using(var child=Process.Start(start)){
    if(!child.WaitForExit(35000))return "读取超时";
    timings=Unpack(child.ExitCode);
    return timings==null?"未读到完整时序，请检查 AMD SDK 和 BIOS 支持":timings+"  ·  AMD Ryzen Master";
   }
  }catch(Win32Exception e){return e.NativeErrorCode==1223?"已取消授权":"无法启动只读助手";}
  catch(InvalidOperationException){return "未收到只读助手的结果";}
 }
}
}
