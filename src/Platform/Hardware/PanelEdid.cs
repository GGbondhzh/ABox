using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AWall {
internal static class PanelEdid {
 internal sealed class Panel {
  public string Name,Display,Failure;
  public double[] XY;
  public int Revision;
 }
 // QueryDisplayConfig returns 72-byte DISPLAYCONFIG_PATH_INFO records.
 [StructLayout(LayoutKind.Explicit,Size=72)]
 struct Path {
  [FieldOffset(0)]public long SourceAdapter;
  [FieldOffset(8)]public uint SourceId;
  [FieldOffset(20)]public long TargetAdapter;
  [FieldOffset(28)]public uint TargetId;
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=4)]
 struct Target {
  public uint Type,Size;
  public long Adapter;
  public uint Id,Flags,Output;
  public ushort Maker,Product;
  public uint Connector;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string Name;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string DevicePath;
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=4)]
 struct Source {
  public uint Type,Size;
  public long Adapter;
  public uint Id;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
 }
 [DllImport("user32.dll")]static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
 [DllImport("user32.dll")]static extern int QueryDisplayConfig(uint flags,ref uint paths,[Out]Path[] data,ref uint modes,[Out]byte[] modesData,IntPtr topology);
 [DllImport("user32.dll")]static extern int DisplayConfigGetDeviceInfo(ref Target target);
 [DllImport("user32.dll")]static extern int DisplayConfigGetDeviceInfo(ref Source source);
 static byte[] ReadEdid(string path){
  if(String.IsNullOrEmpty(path))return null;
  var parts=path.Split('#');
  if(parts.Length!=4||!String.Equals(parts[0],@"\\?\DISPLAY",StringComparison.OrdinalIgnoreCase)||
     parts[1].Contains("\\")||parts[2].Contains("\\"))return null;
  string key=@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\DISPLAY\"+parts[1]+"\\"+parts[2]+@"\Device Parameters";
  return Registry.GetValue(key,"EDID",null) as byte[];
 }
 static Panel ReadPath(Path path){
  var target=new Target{Type=2,Size=(uint)Marshal.SizeOf(typeof(Target)),Adapter=path.TargetAdapter,Id=path.TargetId};
  var source=new Source{Type=1,Size=(uint)Marshal.SizeOf(typeof(Source)),Adapter=path.SourceAdapter,Id=path.SourceId};
  var panel=new Panel{Display=DisplayConfigGetDeviceInfo(ref source)==0?source.Name.Replace(@"\\.\",""):"显示路径未知"};
  int error=DisplayConfigGetDeviceInfo(ref target);
  if(error!=0){panel.Failure="无法读取显示目标（Windows "+error+"）";return panel;}
  panel.Name=DeviceInventory.Clean(target.Name);
  try{
   var data=ReadEdid(target.DevicePath);
   if(data==null)panel.Failure="目标设备没有可读的 EDID 基本块";
   else if((panel.XY=Chromaticity(data))==null)panel.Failure="EDID 头、版本、长度或校验和无效";
   else panel.Revision=data[19];
  }catch(UnauthorizedAccessException){panel.Failure="没有读取 EDID 的权限";}
  catch(System.Security.SecurityException){panel.Failure="系统限制读取 EDID";}
  catch(System.IO.IOException){panel.Failure="显示器已断开或 EDID 不可用";}
  return panel;
 }
 internal static List<Panel> Read(){
  var result=new List<Panel>();
  for(int attempt=0;attempt<3;attempt++){
   uint paths,modes;
   int error=GetDisplayConfigBufferSizes(2,out paths,out modes); // QDC_ONLY_ACTIVE_PATHS
   if(error!=0||paths>4096||modes>16384)break;
   var data=new Path[paths];
   error=QueryDisplayConfig(2,ref paths,data,ref modes,new byte[modes*64],IntPtr.Zero);
   if(error==122)continue; // topology changed between calls
   if(error==0)for(int i=0;i<paths;i++)result.Add(ReadPath(data[i]));
   break;
  }
  return result;
 }
 internal static double[] Chromaticity(byte[] data){
  if(data==null||data.Length<128||data[18]!=1)return null;
  int sum=0;
  for(int i=0;i<128;i++){
   if(i<8&&data[i]!=(i==0||i==7?0:255))return null;
   sum+=data[i];
  }
  if((sum&255)!=0)return null;
  var xy=new double[8];
  for(int i=0;i<8;i++){
   int low=(data[25+i/4]>>(6-2*(i%4)))&3;
   xy[i]=((data[27+i]<<2)|low)/1024.0;
  }
  return xy;
 }
}
}
