using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Direct ATA disks only. Do not enable SMART, send pass-through commands or wake a helper.
internal sealed class AtaSmart {
 internal sealed class Attribute {
  public byte Id,Current,Worst;
  public byte? Threshold;
  public ulong Raw;
 }
 public bool PredictFailure,Rotating;
 public readonly List<Attribute> Attributes=new List<Attribute>();

 static bool Valid(byte[] page){
  if(page==null||page.Length!=512)return false;
  int revision=BitConverter.ToUInt16(page,0);
  int sum=0;foreach(byte b in page)sum+=b;
  return revision!=0&&revision!=65535&&(sum&255)==0;
 }
 internal static AtaSmart Parse(byte[] page,byte[] thresholds,bool failed){
  var result=new AtaSmart{PredictFailure=failed};
  if(!Valid(page))return result;
  var limits=new Dictionary<byte,byte>();
  if(Valid(thresholds)){
   for(int p=2;p<362;p+=12){
    byte id=thresholds[p];
    if(id==0||id==255)continue;
    if(limits.ContainsKey(id)){limits.Clear();break;}
    limits.Add(id,thresholds[p+1]);
   }
  }
  var ids=new HashSet<byte>();
  for(int p=2;p<362;p+=12){
   byte id=page[p];
   if(id==0||id==255)continue;
   if(!ids.Add(id)){result.Attributes.Clear();break;}
   ulong raw=0;
   for(int i=5;i>=0;i--)raw=(raw<<8)|page[p+5+i];
   byte limit;
   result.Attributes.Add(new Attribute{Id=id,Current=page[p+3],Worst=page[p+4],Raw=raw,
    Threshold=limits.TryGetValue(id,out limit)?limit:(byte?)null});
  }
  return result;
 }
 static byte[] Thresholds(string deviceId){
  if(String.IsNullOrEmpty(deviceId))return null;
  try{
   using(var search=new ManagementObjectSearcher(@"root\wmi","SELECT InstanceName,VendorSpecific FROM MSStorageDriver_FailurePredictThresholds")){
    search.Options.Timeout=TimeSpan.FromSeconds(3);
    using(var rows=search.Get())foreach(ManagementObject row in rows)using(row){
     if(String.Equals(Convert.ToString(row["InstanceName"]),deviceId+"_0",StringComparison.OrdinalIgnoreCase))
      return row["VendorSpecific"] as byte[];
    }
   }
  }catch(ManagementException){}catch(UnauthorizedAccessException){}catch(COMException){}
  return null;
 }
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int inputSize,[Out]byte[] output,int outputSize,out int returned,IntPtr overlapped);
 internal static AtaSmart Read(SafeFileHandle disk,string deviceId,out string failure){
  const uint Predict=0x002D1100,Query=0x002D1400;
  var response=new byte[516];int n;
  if(!DeviceIoControl(disk,Predict,null,0,response,response.Length,out n,IntPtr.Zero)){
   int code=Marshal.GetLastWin32Error();
   failure=code==5?"权限不足，无法读取 ATA SMART":"驱动未提供 ATA SMART（Windows "+code+"）";
   return null;
  }
  if(n!=response.Length){failure="ATA SMART 返回长度无效";return null;}
  var page=new byte[512];Buffer.BlockCopy(response,4,page,0,512);
  var info=Parse(page,Thresholds(deviceId),BitConverter.ToUInt32(response,0)!=0);
  var seek=new byte[12];seek[0]=7; // StorageDeviceSeekPenaltyProperty
  var descriptor=new byte[12];
  info.Rotating=DeviceIoControl(disk,Query,seek,seek.Length,descriptor,descriptor.Length,out n,IntPtr.Zero)&&n>=9&&descriptor[8]==1;
  failure=info.Attributes.Count==0?"驱动未返回可校验的 ATA SMART 属性":null;
  return info;
 }
}
}
