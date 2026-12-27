using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AWall {
internal sealed class GpuFanSample {
 public int Index;
 public double? Rpm,Percent;
}
internal sealed class GpuSample {
 public string Name,Driver,Pci,Source;
 public long? Luid;
 public double? Utilization,Celsius,Watts;
 public ulong? MemoryUsedBytes,MemoryTotalBytes;
 public List<GpuFanSample> Fans=new List<GpuFanSample>();
}
internal sealed class DiskSample {
 public int Index;
 public string Name;
 internal string Identity;
 public ulong TotalBytes;
 public double? Celsius;
}
internal sealed class VolumeSample {
 public string Name;
 public long FreeBytes,TotalBytes;
}
internal sealed class HardwareSample {
 public string CapturedUtc,CpuName,BoardName;
 public int LogicalProcessors;
 public double? CpuPercent,CpuCelsius,BoardCelsius;
 public SensorPacket BoardSensors;
 public ulong? MemoryTotalBytes,MemoryAvailableBytes;
 public double? MemoryPercent;
 public List<GpuSample> Gpus=new List<GpuSample>();
 internal List<GpuSample> StaticGpus;
 public List<DiskSample> Disks=new List<DiskSample>();
 public List<VolumeSample> Volumes=new List<VolumeSample>();
}

// Used by one sampler worker at a time. All slow storage and WMI calls stay off the Dispatcher.
internal sealed class SystemSensors {
 [StructLayout(LayoutKind.Sequential)] struct MemoryInfo {
  public uint length,load;
  public ulong total,available,totalPage,freePage,totalVirtual,freeVirtual,extended;
 }
 [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryInfo info);
 [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
 static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
 [DllImport("kernel32.dll")]
 static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int inputSize,[Out]byte[] output,int outputSize,out int returned,IntPtr overlapped);
 const uint QueryProperty=0x002D1400;
 const byte DeviceTemperatureProperty=52;
 ulong idle,kernel,user;
 DateTime previous,inventoryTime;
 volatile bool inventoryDirty;
 string boardName,cpuName;
 List<GpuSample> adapters=new List<GpuSample>();
 List<DiskSample> disks=new List<DiskSample>();

 internal static double? DecodeDiskTemperature(byte[] bytes,int length){
  // STORAGE_TEMPERATURE_DATA_DESCRIPTOR has a 24-byte header and 16-byte records.
  if(bytes==null||length<40||length>bytes.Length)return null;
  int available=Math.Min(BitConverter.ToUInt16(bytes,12),(length-24)/16);
  for(int i=0;i<available;i++){
   short value=BitConverter.ToInt16(bytes,26+i*16);
   if(value>=-50&&value<=150)return value;
  }
  return null;
 }
 internal static double? DiskTemperature(int index){
  using(var file=CreateFile(@"\\.\PhysicalDrive"+index,0,3,IntPtr.Zero,3,0,IntPtr.Zero)){
   if(file.IsInvalid)return null;
   var query=new byte[12];query[0]=DeviceTemperatureProperty;
   var result=new byte[1024];int bytes;
   return DeviceIoControl(file,QueryProperty,query,query.Length,result,result.Length,out bytes,IntPtr.Zero)
    ?DecodeDiskTemperature(result,bytes):null;
  }
 }
 static void Query(string query,Action<ManagementObject> visit){
  try{
   using(var search=new ManagementObjectSearcher(query)){
    search.Options.Timeout=TimeSpan.FromSeconds(3);
    using(var rows=search.Get())foreach(ManagementObject row in rows)using(row)visit(row);
   }
  }catch(ManagementException){}catch(UnauthorizedAccessException){}catch(COMException){}
 }
 void RefreshInventory(){
  cpuName=Convert.ToString(Microsoft.Win32.Registry.GetValue(
   @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString","")).Trim();
  Query("SELECT Product FROM Win32_BaseBoard",row=>boardName=Convert.ToString(row["Product"]).Trim());
  var drivers=new List<GpuSample>();
  Query("SELECT Name,DriverVersion,PNPDeviceID FROM Win32_VideoController",row=>drivers.Add(new GpuSample{
   Name=Convert.ToString(row["Name"]).Trim(),Driver=Convert.ToString(row["DriverVersion"]).Trim(),
   Pci=GraphicsInventory.Pci(Convert.ToString(row["PNPDeviceID"])),Source="WMI"}));
  adapters=GraphicsInventory.Read(drivers);
  disks=ReadDisks();
  inventoryTime=DateTime.UtcNow;
 }
 internal static List<DiskSample> ReadDisks(Dictionary<int,string> deviceIds=null){
  var result=new List<DiskSample>();
  Query("SELECT Index,Model,Size,PNPDeviceID FROM Win32_DiskDrive",delegate(ManagementObject row){
   string id=Convert.ToString(row["PNPDeviceID"]).Trim(),key=null;
   if(id.Length>0)using(var hash=System.Security.Cryptography.SHA256.Create())
    key=BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(id.ToUpperInvariant()))).Replace("-","");
   if(row["Index"]!=null&&Convert.ToUInt32(row["Index"])<Int32.MaxValue){
    int index=Convert.ToInt32(row["Index"]);
    if(deviceIds!=null)deviceIds[index]=id;
    result.Add(new DiskSample{Index=index,Identity=key,Name=Convert.ToString(row["Model"]).Trim(),TotalBytes=Convert.ToUInt64(row["Size"])});
   }
  });
  result.Sort((a,b)=>a.Index.CompareTo(b.Index));
  return result;
 }
 // For a static sheet do not start board services, vendor polling or the CPU baseline.
 internal static HardwareSample ReadInventory(){
  var source=new SystemSensors();
  source.RefreshInventory();
  return new HardwareSample{CpuName=source.cpuName,BoardName=source.boardName,LogicalProcessors=Environment.ProcessorCount,
   Gpus=source.adapters,Disks=source.disks,CapturedUtc=source.inventoryTime.ToString("o")};
 }
 internal void Invalidate(){inventoryDirty=true;}
 static void ReadVolumes(HardwareSample sample){
  foreach(var drive in DriveInfo.GetDrives()){
   try{
    if(drive.DriveType==DriveType.Fixed&&drive.IsReady)
     sample.Volumes.Add(new VolumeSample{Name=drive.Name,FreeBytes=drive.AvailableFreeSpace,TotalBytes=drive.TotalSize});
   }catch(IOException){}catch(UnauthorizedAccessException){}
  }
 }
 double? CpuLoad(){
  ulong nowIdle,nowKernel,nowUser;
  if(!GetSystemTimes(out nowIdle,out nowKernel,out nowUser))return null;
  var now=DateTime.UtcNow;
  if((now-previous).TotalSeconds>8){
   // Establish a short baseline after startup or a long idle period.
   idle=nowIdle;kernel=nowKernel;user=nowUser;
   System.Threading.Thread.Sleep(150);
   if(!GetSystemTimes(out nowIdle,out nowKernel,out nowUser))return null;
  }
  double total=(nowKernel-kernel)+(nowUser-user);
  double unused=nowIdle-idle;
  idle=nowIdle;kernel=nowKernel;user=nowUser;previous=DateTime.UtcNow;
  if(total<=0||unused>total)return null;
  return Math.Round((1-unused/total)*100,1);
 }
 internal HardwareSample Read(){
  BoardTelemetry.Read(); // Start optional WMI discovery alongside the other sensors.
  if(inventoryDirty||(DateTime.UtcNow-inventoryTime).TotalMinutes>=1){inventoryDirty=false;RefreshInventory();}
  var sample=new HardwareSample{CpuName=cpuName,BoardName=boardName,LogicalProcessors=Environment.ProcessorCount};
  sample.CpuPercent=CpuLoad();
  var memory=new MemoryInfo{length=(uint)Marshal.SizeOf(typeof(MemoryInfo))};
  if(GlobalMemoryStatusEx(ref memory)&&memory.total>0&&memory.available<=memory.total){
   sample.MemoryTotalBytes=memory.total;sample.MemoryAvailableBytes=memory.available;
   sample.MemoryPercent=Math.Round(100.0*(memory.total-memory.available)/memory.total,1);
  }
  // Keep the configuration independent of vendor telemetry and its view of usable VRAM.
  sample.StaticGpus=adapters;
  sample.Gpus=GraphicsInventory.Live(adapters,NvidiaSensors.Read());
  foreach(var disk in disks)
   sample.Disks.Add(new DiskSample{Index=disk.Index,Identity=disk.Identity,Name=disk.Name,TotalBytes=disk.TotalBytes,Celsius=DiskTemperature(disk.Index)});
  ReadVolumes(sample);
  BoardTelemetry.WaitForSample();
  var board=BoardTelemetry.Read();
  sample.CpuCelsius=board.Cpu;
  sample.BoardCelsius=board.Board;
  sample.BoardSensors=board.Detail;
  sample.CapturedUtc=DateTime.UtcNow.ToString("o");
  return sample;
 }
}
}
