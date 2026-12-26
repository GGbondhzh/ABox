using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// The PID is shared by incompatible controllers. Only accept this exact DMI model,
// serial prefix and HID descriptor. Re-check the descriptor on each opened handle.
internal sealed class MsiLightPort : ILightingPort,IDisposable {
 internal const string Board="MAG B850M MORTAR MAX WIFI (MS-7E92)";
 const int FeatureSize=761;
 readonly string path;
 SafeFileHandle lease;
 MsiLightPort(string path){this.path=path;}

 // Generic MSI Center services are also used for non-lighting tasks. Only
 // classify known lighting processes, and never stop programs automatically.
 static readonly string[] Writers={"LEDKeeper","LEDKeeper2","LightKeeperService","LightKeeperService2",
  "Mystic_Light_Service","MysticLight","OpenRGB","SignalRgb","msi_mystic_light"};
 internal static string[] Conflicts() {
  var running=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var process in Process.GetProcesses())using(process) {
   try {
    var name=process.ProcessName;
    if(Writers.Contains(name,StringComparer.OrdinalIgnoreCase))running.Add(name);
   } catch(InvalidOperationException){}catch(Win32Exception){}
  }
  return running.ToArray();
 }
 internal static void CheckConflicts() {
  var names=Conflicts();
  if(names.Length!=0)throw new InvalidOperationException("检测到其他灯控程序，请先退出："+String.Join("、",names));
 }

 // Hold write exclusion across a short, explicitly requested verification.
 // Normal interactive use opens a write handle only during each replacement.
 internal MsiLightPort ForVerification() {
  CheckConflicts();
  return new MsiLightPort(path){lease=Open(true)};
 }
 public void Dispose(){if(lease!=null)lease.Dispose();}

 internal static MsiLightPort Detect() {
  bool supported=false;
  using(var search=new ManagementObjectSearcher("SELECT Manufacturer,Product,Version FROM Win32_BaseBoard"))
  using(var boards=search.Get()) {
   if(boards.Count==1)foreach(ManagementObject board in boards)using(board) {
    supported=String.Equals((string)board["Manufacturer"],"Micro-Star International Co., Ltd.",StringComparison.OrdinalIgnoreCase)
     && String.Equals((string)board["Product"],Board,StringComparison.OrdinalIgnoreCase)
     && (string)board["Version"]=="2.0";
   }
  }
  if(!supported)throw new NotSupportedException("此主板尚未适配直控，当前仅支持微星 MS-7E92（SMBIOS 报告的主板版本为 2.0）。");
  Guid hidClass;
  HidD_GetHidGuid(out hidClass);
  uint size;
  if(CM_Get_Device_Interface_List_SizeW(out size,ref hidClass,null,0)!=0 || size<2 || size>1048576)
   throw new IOException("无法读取 HID 设备列表。");
  var list=new char[size];
  if(CM_Get_Device_Interface_ListW(ref hidClass,null,list,size,0)!=0)throw new IOException("设备列表有变化，请重新检测。");
  string[] matches=new string(list).Split('\0').Where(p=>p.StartsWith(@"\\?\hid#vid_0db0&pid_0076#",StringComparison.OrdinalIgnoreCase)).ToArray();
  if(matches.Length!=1)throw new IOException("未找到唯一的 MSI 灯光控制器。请检查 BIOS 中的 LED 开关。");
  var port=new MsiLightPort(matches[0]);
  port.Read();
  return port;
 }

 static bool DescriptorMatches(SafeFileHandle h) {
  var attributes=new int[]{12,0,0};
  var serial=new StringBuilder(128);
  IntPtr data;
  if(!HidD_GetAttributes(h,attributes) || attributes[1]!=0x00760DB0
     || !HidD_GetSerialNumberString(h,serial,256) || !serial.ToString().StartsWith("7E92",StringComparison.OrdinalIgnoreCase)
     || !HidD_GetPreparsedData(h,out data))return false;
  try {
   // HIDP_CAPS: usage, page, input size, output size, max feature size, ... feature value count.
   var caps=new ushort[32];
   if(HidP_GetCaps(data,caps)!=0x110000 || caps[0]!=1 || caps[1]!=0xFF00 || caps[2]!=64 || caps[3]!=64 ||
      caps[4]!=FeatureSize || caps[30]<1 || caps[30]>128)return false;
   ushort count=caps[30];
   const int stride=72; // sizeof(HIDP_VALUE_CAPS)
   var values=new byte[count*stride];
   if(HidP_GetValueCaps(2,values,ref count,data)!=0x110000)return false;
   for(int i=0;i<count*stride;i+=stride) {
    if(values[i+2]==0x50 && BitConverter.ToUInt16(values,i+18)==8 &&
       BitConverter.ToUInt16(values,i+20)==MsiLightReport.Size-1)return true;
   }
   return false;
  } finally {HidD_FreePreparsedData(data);}
 }
 SafeFileHandle Open(bool write) {
  // No FILE_SHARE_WRITE while checking/replacing. Refuse a competing writer
  // even if it has not changed the device since the last successful read.
  var h=CreateFile(path,write?0xC0000000u:0x80000000u,write?1u:3u,IntPtr.Zero,3,0,IntPtr.Zero);
  try {
   if(h.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"无法访问主板灯控，请检查设备占用情况。");
   if(!DescriptorMatches(h))throw new IOException("灯光控制器的型号或 HID 描述符不匹配。");
   return h;
  } catch {h.Dispose();throw;}
 }
 static byte[] ReadReport(SafeFileHandle h) {
  var buffer=new byte[FeatureSize];
  buffer[0]=0x50;
  if(!HidD_GetFeature(h,buffer,buffer.Length))throw new Win32Exception(Marshal.GetLastWin32Error(),"读取主板灯光失败。");
  Array.Resize(ref buffer,MsiLightReport.Size);
  MsiLightReport.Validate(buffer);
  return buffer;
 }
 public byte[] Read(){
  if(lease!=null)return ReadReport(lease);
  using(var h=Open(false))return ReadReport(h);
 }
 public void Replace(byte[] expected,byte[] next) {
  MsiLightReport.Validate(expected);
  MsiLightReport.Validate(next);
  if(next[MsiLightReport.Store]!=0 || expected[MsiLightReport.Store]!=0)
   throw new InvalidOperationException("不允许写入灯光固件存储。");
  if(lease!=null){ReplaceOnHandle(lease,expected,next);return;}
  CheckConflicts();
  using(var h=Open(true))ReplaceOnHandle(h,expected,next);
 }
 static void ReplaceOnHandle(SafeFileHandle h,byte[] expected,byte[] next) {
   if(!ReadReport(h).SequenceEqual(expected))
    throw new InvalidOperationException("灯光已被其他程序或主板修改，未覆盖当前设置。请释放控制后重新启用。");
   // Windows expects the maximum report size. Only the first 290 bytes belong to ID 0x50.
   var buffer=new byte[FeatureSize];
   Array.Copy(next,buffer,MsiLightReport.Size);
   if(!HidD_SetFeature(h,buffer,buffer.Length))
    throw new LightingWriteUncertainException(new Win32Exception(Marshal.GetLastWin32Error()));
 }

 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int CM_Get_Device_Interface_List_SizeW(out uint size,ref Guid id,string device,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int CM_Get_Device_Interface_ListW(ref Guid id,string device,[Out] char[] buffer,uint length,uint flags);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
 [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetAttributes(SafeFileHandle h,[In,Out] int[] attributes);
 [DllImport("hid.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetSerialNumberString(SafeFileHandle h,StringBuilder value,int bytes);
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetPreparsedData(SafeFileHandle h,out IntPtr data);
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_FreePreparsedData(IntPtr data);
 [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data,[Out] ushort[] caps);
 [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type,[Out] byte[] values,ref ushort count,IntPtr data);
 [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetFeature(SafeFileHandle h,[In,Out] byte[] buffer,int size);
 [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)] static extern bool HidD_SetFeature(SafeFileHandle h,[In] byte[] buffer,int size);
}
}
