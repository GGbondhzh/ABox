namespace AWall {
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Enumerating interface paths and reading descriptors never sends a light command.
internal static class LightHid {
 // A matching HID on a different manufacturer's board is never a candidate.
 internal static int Product(ControlBoard board,string path){
  if(board.Msi)return path.StartsWith(@"\\?\hid#vid_0db0&pid_0076#",StringComparison.OrdinalIgnoreCase)?0x0076:0;
  string prefix=board.Asus?@"\\?\hid#vid_0b05&pid_":board.Gigabyte?@"\\?\hid#vid_048d&pid_":null;
  if(prefix==null||!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||path.Length<=prefix.Length+4)return 0;
  char end=path[prefix.Length+4];
  int pid;
  if((end!='#'&&end!='&')||!int.TryParse(path.Substring(prefix.Length,4),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out pid))return 0;
  bool supported=board.Asus?pid==0x19AF||pid==0x1939||pid==0x18F3:pid==0x5702||pid==0x8297;
  return supported?pid:0;
 }
 internal static bool IsWriter(ControlBoard board,string name){
  switch(name.ToLowerInvariant()){
   case "openrgb":case "signalrgb":return true;
   case "ledkeeper":case "ledkeeper2":case "lightkeeperservice":case "lightkeeperservice2":
   case "mystic_light_service":case "mysticlight":case "msi_mystic_light":return board.Msi;
   case "lightingservice":case "aura":case "aac3572mbhal_x64":case "aac3572mbhal_x86":return board.Asus;
   case "rgbfusion":case "gcc":case "rgbfusion2":case "gservice":case "rgbfusionrun":return board.Gigabyte&&name!="gcc";
   default:return false;
  }
 }
 internal static string[] Conflicts(){
  var running=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var process in Process.GetProcesses())using(process){
   try{
    string name=process.ProcessName;
    if(IsWriter(ControlBoard.Current,name))running.Add(name);
   }catch(InvalidOperationException){}catch(Win32Exception){}
  }
  return running.ToArray();
 }
 internal static void CheckConflicts(){
  var names=Conflicts();
  if(names.Length!=0)throw new InvalidOperationException("检测到其他灯控程序，请先退出："+String.Join("、",names));
 }
 internal static bool HasReport(IntPtr data,int kind,ushort count,int reportId,int bytes=0){
  const int stride=72; // sizeof(HIDP_VALUE_CAPS)
  if(count<1||count>256)return false;
  var values=new byte[count*stride];
  if(HidP_GetValueCaps(kind,values,ref count,data)!=0x110000)return false;
  for(int i=0;i<stride*count;i+=stride)
   if(values[i+2]==reportId&&BitConverter.ToUInt16(values,i+18)==8&&
      (bytes==0||BitConverter.ToUInt16(values,i+20)==bytes))return true;
  return false;
 }
 internal static string[] Interfaces(){
  Guid hidClass;
  HidD_GetHidGuid(out hidClass);
  uint size;
  if(CM_Get_Device_Interface_List_SizeW(out size,ref hidClass,null,0)!=0 || size<2 || size>1048576)
   throw new IOException("无法读取 HID 设备列表。");
  var list=new char[size];
  if(CM_Get_Device_Interface_ListW(ref hidClass,null,list,size,0)!=0)throw new IOException("设备列表有变化，请重新检测。");
  return new string(list).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
 }
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int CM_Get_Device_Interface_List_SizeW(out uint size,ref Guid id,string device,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int CM_Get_Device_Interface_ListW(ref Guid id,string device,[Out] char[] buffer,uint length,uint flags);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
 [DllImport("hid.dll")] internal static extern void HidD_GetHidGuid(out Guid guid);
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool HidD_GetAttributes(SafeFileHandle h,[In,Out] int[] attributes);
 [DllImport("hid.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool HidD_GetSerialNumberString(SafeFileHandle h,StringBuilder value,int bytes);
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool HidD_GetPreparsedData(SafeFileHandle h,out IntPtr data);
 [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool HidD_FreePreparsedData(IntPtr data);
 [DllImport("hid.dll")] internal static extern int HidP_GetCaps(IntPtr data,[Out] ushort[] caps);
 [DllImport("hid.dll")] internal static extern int HidP_GetValueCaps(int type,[Out] byte[] values,ref ushort count,IntPtr data);
 [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool HidD_GetFeature(SafeFileHandle h,[In,Out] byte[] buffer,int size);
 [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)] internal static extern bool HidD_SetFeature(SafeFileHandle h,[In] byte[] buffer,int size);
}
}
