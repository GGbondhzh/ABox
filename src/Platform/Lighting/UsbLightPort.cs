namespace AWall {
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Use only the motherboard vendor's lighting collection. In particular, skip
// keyboards, the ITE auxiliary usage and the Windows LampArray collection.
internal sealed class UsbLightPort:IUsbLightPort {
 readonly string path;
 SafeFileHandle handle;
 FileStream stream;
 public int ProductId{get;private set;}
 public bool IsAura{get;private set;}
 internal string Name{get{return (IsAura?"ASUS Aura USB · 0B05:":"GIGABYTE RGB Fusion USB · 048D:")+ProductId.ToString("X4");}}
 UsbLightPort(string path,bool aura,int product){this.path=path;IsAura=aura;ProductId=product;}
 internal static bool Supported(bool aura,int pid){
  return aura?pid==0x19AF||pid==0x1939||pid==0x18F3:pid==0x5702||pid==0x8297;
 }
 internal static UsbLightPort Detect(){
  ControlBoard.RequireCurrent();
  var board=ControlBoard.Current;
  if(!board.Asus&&!board.Gigabyte)throw new NotSupportedException("此主板未适配 USB 灯控。");
  var prefix=board.Asus?@"\\?\hid#vid_0b05&pid_":@"\\?\hid#vid_048d&pid_";
  UsbLightPort found=null;
  foreach(string path in LightHid.Interfaces()){
   if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||path.Length<prefix.Length+5)continue;
   int pid;
   if(!int.TryParse(path.Substring(prefix.Length,4),System.Globalization.NumberStyles.HexNumber,
    System.Globalization.CultureInfo.InvariantCulture,out pid)||!Supported(board.Asus,pid))continue;
   var port=new UsbLightPort(path,board.Asus,pid);
   using(var h=LightHid.CreateFile(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero)){
    if(h.IsInvalid||!port.Matches(h))continue;
   }
   if(found!=null)throw new IOException("发现多个匹配的灯光接口，无法确定主板控制器。");
   found=port;
  }
  if(found==null)throw new IOException("未找到兼容的 "+(board.Asus?"Aura USB":"RGB Fusion USB")+" 主板灯光接口。");
  return found;
 }
 bool Matches(SafeFileHandle h){
  var info=new int[]{12,0,0};
  IntPtr data;
  if(!LightHid.HidD_GetAttributes(h,info)||info[1]!=((ProductId<<16)|(IsAura?0x0B05:0x048D))||
     !LightHid.HidD_GetPreparsedData(h,out data))return false;
  try{
   var caps=new ushort[32];
   if(LightHid.HidP_GetCaps(data,caps)!=0x110000)return false;
   if(IsAura)return caps[1]>=0xFF00&&(ProductId!=0x19AF||(caps[1]==0xFF72&&caps[0]==0xA1))&&caps[2]==65&&caps[3]==65&&
    HasReport(data,0,caps[24],0xEC)&&HasReport(data,1,caps[27],0xEC);
   return caps[1]==0xFF89&&caps[0]==0xCC&&caps[4]==64&&HasReport(data,2,caps[30],0xCC);
  }finally{LightHid.HidD_FreePreparsedData(data);}
 }
 static bool HasReport(IntPtr data,int kind,ushort count,int reportId){
  const int stride=72;
  if(count<1||count>256)return false;
  var values=new byte[count*stride];
  if(LightHid.HidP_GetValueCaps(kind,values,ref count,data)!=0x110000)return false;
  for(int i=0;i<stride*count;i+=stride)if(values[i+2]==reportId&&BitConverter.ToUInt16(values,i+18)==8)return true;
  return false;
 }
 public void Open(){
  if(handle!=null)throw new InvalidOperationException("灯光设备已打开。");
  CheckConflicts(IsAura);
  // Retain write exclusion from identification until explicit release.
  handle=LightHid.CreateFile(path,0xC0000000u,1,IntPtr.Zero,3,IsAura?0x40000000u:0,IntPtr.Zero);
  try{
   if(handle.IsInvalid)throw new IOException("主板灯控正被占用或无法访问，请退出其他灯控程序。");
   if(!Matches(handle))throw new IOException("HID 灯光接口发生变化，请重新检测。");
   if(IsAura){
    stream=new FileStream(handle,FileAccess.ReadWrite,1,true);
    if(!HidD_FlushQueue(handle))throw new IOException("无法清理过期的 Aura 回复。");
   }
  }catch{Dispose();throw;}
 }
 static void CheckConflicts(bool aura){
  var processes=Process.GetProcesses();
  try{
   foreach(var p in processes){
    string name;
    try{name=p.ProcessName.ToLowerInvariant();}catch(InvalidOperationException){continue;}
    if(aura?name=="lightingservice"||name=="aura"||name=="aac3572mbhal_x64"||name=="aac3572mbhal_x86":
     name=="rgbfusion"||name=="gcc"||name=="rgbfusion2"||name=="gservice"||name=="rgbfusionrun")
     throw new IOException("请先关闭其他主板灯控（"+p.ProcessName+"），再使用 USB 直控。");
   }
  }finally{foreach(var p in processes)p.Dispose();}
 }
 public void Send(byte[] report){
  if(handle==null||report.Length!=(IsAura?65:64)||report[0]!=(IsAura?0xEC:0xCC))
   throw new InvalidOperationException("USB 灯光报文不匹配。");
  if(IsAura)Transfer(report,false);
  else if(!LightHid.HidD_SetFeature(handle,report,report.Length))throw new Win32Exception(Marshal.GetLastWin32Error(),"RGB Fusion 发送失败。");
 }
 public byte[] Receive(){
  if(IsAura){var reply=new byte[65];Transfer(reply,true);return reply;}
  var info=new byte[64];info[0]=0xCC;
  if(!LightHid.HidD_GetFeature(handle,info,info.Length))throw new Win32Exception(Marshal.GetLastWin32Error(),"RGB Fusion 查询失败。");
  return info;
 }
 void Transfer(byte[] buffer,bool read){
  var input=read?stream.ReadAsync(buffer,0,buffer.Length):null;
  var op=read?input:stream.WriteAsync(buffer,0,buffer.Length);
  if(!op.Wait(700)){
   CancelIoEx(handle,IntPtr.Zero);
   throw new TimeoutException("Aura USB 通信超时，请停用后重试。");
  }
  if(read&&input.Result!=buffer.Length)throw new IOException("Aura USB 回复长度不符。");
 }
 public void Dispose(){
  try{if(stream!=null)stream.Dispose();}
  finally{stream=null;if(handle!=null)handle.Dispose();handle=null;}
 }
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_FlushQueue(SafeFileHandle handle);
 [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle handle,IntPtr request);
}
}
