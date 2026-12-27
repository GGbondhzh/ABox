namespace AWall {
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Enumerating interface paths and reading descriptors never sends a light command.
internal static class LightHid {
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
