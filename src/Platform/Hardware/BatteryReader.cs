using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Enumeration and each query use a fresh tag. No battery handle or tag is cached.
internal static class BatteryReader {
 internal sealed class Pack {
  public uint? Full,Design,Cycles,Remaining,State;
  public bool Relative;
  public double? Health{get{return Full>0&&Design>0?100.0*Full/Design:null;}}
 }
 internal static double? Combined(List<Pack> items){
  if(items.Count<2||items.Any(p=>p.Relative||!p.Health.HasValue))return null;
  return 100.0*items.Sum(p=>(double)p.Full.Value)/items.Sum(p=>(double)p.Design.Value);
 }
 [StructLayout(LayoutKind.Sequential)]
 struct DeviceInterface {public int Size;public Guid Class;public int Flags;public IntPtr Reserved;}
 [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern IntPtr SetupDiGetClassDevs(ref Guid cls,string enumerator,IntPtr parent,uint flags);
 [DllImport("setupapi.dll",SetLastError=true)]
 static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices,IntPtr info,ref Guid cls,uint index,ref DeviceInterface device);
 [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices,ref DeviceInterface device,[In,Out]byte[] detail,int size,out int needed,IntPtr info);
 [DllImport("setupapi.dll")]static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int inputSize,[Out]byte[] output,int outputSize,out int returned,IntPtr overlapped);
 static byte[] Query(SafeFileHandle file,uint code,uint tag,int size,int length){
  var request=new byte[size];var bytes=new byte[length];
  Buffer.BlockCopy(BitConverter.GetBytes(tag),0,request,0,4);
  int n;
  return DeviceIoControl(file,code,request,size,bytes,length,out n,IntPtr.Zero)&&n==length?bytes:null;
 }
 static uint? Metric(byte[] data,int offset,bool allowZero=false){
  uint raw=BitConverter.ToUInt32(data,offset);
  return raw==UInt32.MaxValue||(!allowZero&&raw==0)?(uint?)null:raw;
 }
 internal static Pack Decode(byte[] info,byte[] status){
  if(info==null||info.Length!=36)return null;
  uint flags=BitConverter.ToUInt32(info,0);
  if((flags&0x80000000)==0||(flags&0x20000000)!=0)return null; // system batteries only, exclude UPS
  var pack=new Pack{Relative=(flags&0x40000000)!=0,Design=Metric(info,12),Full=Metric(info,16),Cycles=Metric(info,32)};
  if(status!=null&&status.Length==16){
   pack.State=Metric(status,0,true);pack.Remaining=Metric(status,4,true);
  }
  return pack;
 }
 static uint Tag(SafeFileHandle file){
  var tag=Query(file,0x294040,0,4,4);
  return tag==null?0:BitConverter.ToUInt32(tag,0);
 }
 static Pack ReadDevice(string path,out bool failed){
  failed=false;
  using(var file=CreateFile(path,0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero)){
   if(file.IsInvalid){failed=true;return null;}
   for(int attempt=0;attempt<2;attempt++){
    uint tag=Tag(file);
    if(tag==0)return null;
    byte[] info=Query(file,0x294044,tag,12,36);
    byte[] state=Query(file,0x29404C,tag,20,16);
    if(Tag(file)!=tag)continue;
    failed=info==null;
    return Decode(info,state);
   }
  }
  failed=true;return null;
 }
 internal static List<Pack> Read(out int errors){
  errors=0;
  var packs=new List<Pack>();
  var cls=new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
  IntPtr devices=SetupDiGetClassDevs(ref cls,null,IntPtr.Zero,0x12);
  if(devices==new IntPtr(-1)){errors++;return packs;}
  try{
   var device=new DeviceInterface{Size=Marshal.SizeOf(typeof(DeviceInterface))};
   for(uint i=0;i<256;i++){
    if(!SetupDiEnumDeviceInterfaces(devices,IntPtr.Zero,ref cls,i,ref device)){
     if(Marshal.GetLastWin32Error()!=259)errors++;
     break;
    }
    int needed;
    SetupDiGetDeviceInterfaceDetail(devices,ref device,null,0,out needed,IntPtr.Zero);
    if(needed<8||needed>65536){errors++;continue;}
    var detail=new byte[needed];
    detail[0]=(byte)(IntPtr.Size==8?8:6);
    if(!SetupDiGetDeviceInterfaceDetail(devices,ref device,detail,detail.Length,out needed,IntPtr.Zero)){errors++;continue;}
    string path=System.Text.Encoding.Unicode.GetString(detail,4,detail.Length-4).TrimEnd('\0');
    bool failed;
    Pack pack=ReadDevice(path,out failed);
    if(failed)errors++;
    if(pack!=null)packs.Add(pack);
   }
  }finally{SetupDiDestroyDeviceInfoList(devices);}
  return packs;
 }
}
}
