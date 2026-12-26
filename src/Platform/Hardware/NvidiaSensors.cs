using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AWall {
// NVML ships with the NVIDIA display driver. No executable launch or driver installation.
internal static class NvidiaSensors {
 const string Dll="nvml.dll";
 [StructLayout(LayoutKind.Sequential)] struct Utilization { public uint gpu,memory; }
 [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong total,free,used; }
 [StructLayout(LayoutKind.Sequential)] struct FanInfo { public uint version,fan,speed; }
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetCount_v2(out uint count);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr handle);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetName(IntPtr handle,StringBuilder name,uint length);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetLuid(IntPtr handle,[Out]byte[] luid,out uint nodeMask);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetPciInfo_v3(IntPtr handle,[Out]byte[] pci);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetTemperature(IntPtr handle,uint sensor,out uint temperature);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetPowerUsage(IntPtr handle,out uint milliwatts);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetUtilizationRates(IntPtr handle,out Utilization utilization);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetMemoryInfo(IntPtr handle,out Memory memory);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetNumFans(IntPtr handle,out uint count);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetFanSpeedRPM(IntPtr handle,ref FanInfo fan);
 [DllImport(Dll),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetFanSpeed_v2(IntPtr handle,uint fan,out uint percent);

 static void ReadFans(IntPtr handle,GpuSample gpu){
  uint count;
  try{if(nvmlDeviceGetNumFans(handle,out count)!=0)return;}
  catch(EntryPointNotFoundException){return;}
  for(uint i=0;i<Math.Min(count,16u);i++){
   var value=new GpuFanSample{Index=(int)i};
   var info=new FanInfo{version=(1u<<24)|12u,fan=i};
   try{if(nvmlDeviceGetFanSpeedRPM(handle,ref info)==0)value.Rpm=info.speed;}
   catch(EntryPointNotFoundException){} // Older drivers only expose percent. Never infer RPM from it.
   uint percent;
   try{if(nvmlDeviceGetFanSpeed_v2(handle,i,out percent)==0)value.Percent=percent;}
   catch(EntryPointNotFoundException){}
   gpu.Fans.Add(value);
  }
 }
 internal static List<GpuSample> Read(){
  var list=new List<GpuSample>();
  bool opened=false;
  try{
   // Resolve only the system driver for optional, read-only queries.
   if(!System.IO.File.Exists(System.IO.Path.Combine(Environment.SystemDirectory,Dll)))return list;
   opened=nvmlInit_v2()==0;
   uint count;
   if(!opened||nvmlDeviceGetCount_v2(out count)!=0)return list;
   for(uint i=0;i<count;i++){
    IntPtr h;
    if(nvmlDeviceGetHandleByIndex_v2(i,out h)!=0)continue;
    var name=new StringBuilder(128);
    var gpu=new GpuSample{Name=nvmlDeviceGetName(h,name,128)==0?name.ToString():"NVIDIA GPU "+i,Source="NVML"};
    try{
     var luid=new byte[8];uint nodeMask;
     if(nvmlDeviceGetLuid(h,luid,out nodeMask)==0)gpu.Luid=BitConverter.ToInt64(luid,0);
    }catch(EntryPointNotFoundException){}
    if(!gpu.Luid.HasValue)try{
     var pci=new byte[68]; // nvmlPciInfo_t.busId begins at offset 36
     if(nvmlDeviceGetPciInfo_v3(h,pci)==0){
      string id=Encoding.ASCII.GetString(pci,36,32).TrimEnd('\0').ToUpperInvariant();
      if(System.Text.RegularExpressions.Regex.IsMatch(id,@"^0{4,8}:[0-9A-F]{2}:[0-9A-F]{2}\.[0-7]$"))
       gpu.Pci=id.Substring(id.IndexOf(':')+1);
     }
    }catch(EntryPointNotFoundException){}
    uint value;
    if(nvmlDeviceGetTemperature(h,0,out value)==0&&value<200)gpu.Celsius=value;
    if(nvmlDeviceGetPowerUsage(h,out value)==0)gpu.Watts=Math.Round(value/1000.0,1);
    Utilization load;
    if(nvmlDeviceGetUtilizationRates(h,out load)==0&&load.gpu<=100)gpu.Utilization=load.gpu;
    Memory memory;
    if(nvmlDeviceGetMemoryInfo(h,out memory)==0&&memory.total>0&&memory.used<=memory.total){
     gpu.MemoryUsedBytes=memory.used;gpu.MemoryTotalBytes=memory.total;
    }
    ReadFans(h,gpu);
    list.Add(gpu);
   }
  }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}catch(BadImageFormatException){}
  finally{if(opened)nvmlShutdown();}
  return list;
 }
}
}
