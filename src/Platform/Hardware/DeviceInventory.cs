using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AWall {
internal sealed class MemoryModule {
 public string Slot="",Bank="",Maker="",Part="",Kind="",RateUnit="";
 public string MakerSource="Win32_PhysicalMemory.Manufacturer",Profile="";
 public uint Speed,Configured;
 public ulong Bytes;
 public static bool HasRate(uint speed){return speed>0&&speed!=65535&&speed!=UInt32.MaxValue;}
 public string Rate(uint speed){return HasRate(speed)?speed+" "+RateUnit:"未知";}
 public string Location{get{return (Slot+" "+Bank).Trim();}}
 public string Summary{
  get{
   string description=String.Join(" ",new[]{Location,Maker,Part,Bytes>0?(Bytes/1073741824.0).ToString("0.##")+" GiB":"容量未知",
    Kind}.Where(t=>!String.IsNullOrWhiteSpace(t)));
   string rate="配置 "+Rate(Configured);
   return description+(Profile.Length>0?Environment.NewLine+rate+"  ·  参考时序 "+Profile:" "+rate);
  }
 }
}
// Read on demand, independently of the live sample. Only displayable data leaves this class.
internal sealed class DeviceInventory {
 public int CpuCores;
 public int? Slots;
 public ulong InstalledBytes;
 public string BoardMaker="",OS="",Bios="",RateUnit="（单位未知）";
 public MemoryModule[] Modules=new MemoryModule[0];
 public string[] Memory=new string[0],Displays=new string[0],Audio=new string[0],Network=new string[0];

 internal readonly Dictionary<string,int> VolumeDisks=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
 public static DeviceInventory Read(bool memoryOnly=false,bool includeVolumes=false){
  var result=new DeviceInventory();
  Query("SELECT SMBIOSBIOSVersion,SMBIOSMajorVersion,SMBIOSMinorVersion FROM Win32_BIOS",r=>{
   result.Bios=Clean(r["SMBIOSBIOSVersion"]);
   // SMBIOS Type 17 changed the unit label in 3.1. Never multiply or divide the raw fields.
   int major=Convert.ToInt32(r["SMBIOSMajorVersion"]),minor=Convert.ToInt32(r["SMBIOSMinorVersion"]);
   if(major>=2&&major<255&&minor<255)
    result.RateUnit=major>3||(major==3&&minor>=1)?"MT/s":"MHz";
  });
  var modules=new List<MemoryModule>();
  bool complete=Query("SELECT Manufacturer,PartNumber,Capacity,SMBIOSMemoryType,ConfiguredClockSpeed,Speed,DeviceLocator,BankLabel FROM Win32_PhysicalMemory",r=>{
   ulong bytes;
   UInt64.TryParse(Convert.ToString(r["Capacity"]),out bytes);
   modules.Add(new MemoryModule{Slot=Clean(r["DeviceLocator"]),Bank=Clean(r["BankLabel"]),Maker=Clean(r["Manufacturer"]),
    Part=Clean(r["PartNumber"]),Kind=MemoryType(Convert.ToUInt32(r["SMBIOSMemoryType"])),RateUnit=result.RateUnit,
    Speed=Convert.ToUInt32(r["Speed"]),Configured=Convert.ToUInt32(r["ConfiguredClockSpeed"]),Bytes=bytes==UInt64.MaxValue?0:bytes});
  });
  byte[] table=null;
  if(modules.Any(m=>MemorySpecs.NeedsMaker(m.Maker)))
   Query("SELECT SMBiosData FROM MSSmBios_RawSMBiosTables",r=>table=r["SMBiosData"] as byte[],@"root\wmi");
  MemorySpecs.Resolve(modules,table);
  result.SetModules(modules,complete);
  int slots=0;
  bool known=true;
  if(complete&&Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray WHERE Use=3",r=>{
   int count=Convert.ToInt32(r["MemoryDevices"]);
   if(count<=0||count>=65535||slots>Int32.MaxValue-count)known=false;
   else slots+=count;
  })&&known&&slots>=modules.Count&&modules.Count>0)result.Slots=slots;
  if(memoryOnly)return result;
  Query("SELECT NumberOfCores FROM Win32_Processor",r=>result.CpuCores+=Convert.ToInt32(r["NumberOfCores"]));
  Query("SELECT Manufacturer FROM Win32_BaseBoard",r=>result.BoardMaker=Clean(r["Manufacturer"]));
  Query("SELECT Caption,OSArchitecture,BuildNumber FROM Win32_OperatingSystem",r=>{
   string build=Clean(r["BuildNumber"]),release="";
   try{release=Clean(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","DisplayVersion",null));}
   catch(System.IO.IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
   var caption=Clean(r["Caption"]);
   if(caption.StartsWith("Microsoft ",StringComparison.OrdinalIgnoreCase))caption=caption.Substring("Microsoft ".Length);
   result.OS=Join(caption,release,Clean(r["OSArchitecture"]),build.Length==0?"":"(Build "+build+")");
  });
  result.Displays=ReadDisplays();
  result.Audio=Adapters("Win32_SoundDevice",new[]{"HDAUDIO","INTELAUDIO","USB","PCI","ACPI"});
  result.Network=Adapters("Win32_NetworkAdapter WHERE PhysicalAdapter=True",new[]{"PCI","USB","SD","PCMCIA","ACPI"});
  if(includeVolumes)result.MapVolumes();
  return result;
 }
 void MapVolumes(){
  foreach(var drive in DriveInfo.GetDrives()){
   if(drive.DriveType!=DriveType.Fixed)continue;
   var indices=Nvme.VolumeDisks(@"\\.\"+drive.Name);
   // Free space on a spanned volume cannot be attributed to any one disk.
   if(indices!=null&&indices.Length==1)VolumeDisks[drive.Name]=indices[0];
  }
 }
 internal IEnumerable<VolumeSample> VolumesFor(int diskIndex,IEnumerable<VolumeSample> volumes){
  foreach(var volume in volumes){
   int index;
   if(volume.TotalBytes>0&&volume.FreeBytes>=0&&volume.FreeBytes<=volume.TotalBytes&&
      VolumeDisks.TryGetValue(volume.Name,out index)&&index==diskIndex)yield return volume;
  }
 }
 internal void SetModules(List<MemoryModule> modules,bool complete){
  Modules=modules.OrderBy(m=>m.Slot,StringComparer.OrdinalIgnoreCase).ThenBy(m=>m.Bank,StringComparer.OrdinalIgnoreCase).ToArray();
  Memory=Modules.Select(m=>m.Summary).ToArray();
  ulong sum=0;
  foreach(var module in Modules){
   if(module.Bytes==0||UInt64.MaxValue-sum<module.Bytes){complete=false;break;}
   sum+=module.Bytes;
  }
  InstalledBytes=complete?sum:0;
 }
 static bool Query(string query,Action<ManagementObject> visit,string scope=@"root\cimv2"){
  try{
   using(var search=new ManagementObjectSearcher(scope,query)){
    search.Options.Timeout=TimeSpan.FromSeconds(3);
    using(var rows=search.Get())foreach(ManagementObject row in rows)using(row)visit(row);
   }
   return true;
  }catch(ManagementException){}catch(UnauthorizedAccessException){}catch(COMException){}catch(System.Security.SecurityException){}
  return false;
 }
 static string Join(params string[] parts){return String.Join(" ",parts.Where(p=>!String.IsNullOrWhiteSpace(p)));}
 internal static string Clean(object value){
  var text=Convert.ToString(value).Trim().Trim('\0').Trim();
  if(text.Any(Char.IsControl))return "";
  switch(text.ToLowerInvariant()){
   case "unknown":case "default string":case "not specified":case "not available":case "none":case "n/a":case "undefined":case "not provided":case "empty":
   case "to be filled by o.e.m.":case "to be filled by oem":case "system manufacturer":
   case "base board manufacturer":case "0000":case "ffff":return "";
   default:return text;
  }
 }
 // SMBIOS Type 17 memory technology.
 static string MemoryType(uint type){
  switch(type){
   case 18:return "DDR";case 19:return "DDR2";case 24:return "DDR3";case 26:return "DDR4";case 34:return "DDR5";
   case 27:return "LPDDR";case 28:return "LPDDR2";case 29:return "LPDDR3";case 30:return "LPDDR4";case 35:return "LPDDR5";
   default:return "";
  }
 }
 static string[] Adapters(string source,string[] buses){
  var devices=new List<string>();
  Query("SELECT Name,PNPDeviceID FROM "+source,r=>{
   // Some software tunnels report PhysicalAdapter=True. Never display the PnP identifier.
   var bus=Convert.ToString(r["PNPDeviceID"]).Split('\\')[0];
   var name=Clean(r["Name"]);
   if(buses.Contains(bus,StringComparer.OrdinalIgnoreCase)&&name.Length>0)devices.Add(name);
  });
  return devices.ToArray();
 }

 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct DisplayDevice {
  public int Size;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;
  public uint Flags;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Id;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Key;
 }
 // DEVMODEW has a fixed layout on both x86 and x64.
 [StructLayout(LayoutKind.Explicit,Size=220)]
 struct DisplayMode {
  [FieldOffset(68)]public ushort Size;
  [FieldOffset(172)]public uint Width;
  [FieldOffset(176)]public uint Height;
  [FieldOffset(184)]public uint Hz;
 }
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]
 static extern bool EnumDisplayDevices(string device,uint index,ref DisplayDevice data,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]
 static extern bool EnumDisplaySettings(string device,int index,ref DisplayMode mode);
 static string EdidText(object value){
  var bytes=value as ushort[];
  return bytes==null?"":Clean(new string(bytes.TakeWhile(n=>n!=0).Select(n=>(char)n).ToArray()));
 }
 static string[] ReadDisplays(){
  var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  Query("SELECT InstanceName,ManufacturerName,UserFriendlyName FROM WmiMonitorID WHERE Active=True",r=>{
   string instance=Convert.ToString(r["InstanceName"]),model=EdidText(r["UserFriendlyName"]);
   int end=instance.LastIndexOf('_');
   if(end<=0||model.Length==0)return;
   var maker=EdidText(r["ManufacturerName"]);
   names[instance.Substring(0,end)]=model.StartsWith(maker,StringComparison.OrdinalIgnoreCase)?model:Join(maker,model);
  },@"root\wmi");
  var displays=new List<string>();
  var adapter=new DisplayDevice{Size=Marshal.SizeOf(typeof(DisplayDevice))};
  for(uint i=0;EnumDisplayDevices(null,i,ref adapter,0);i++){
   if((adapter.Flags&1)==0)continue;
   var mode=new DisplayMode{Size=(ushort)Marshal.SizeOf(typeof(DisplayMode))};
   string settings="";
   if(EnumDisplaySettings(adapter.Name,-1,ref mode)&&mode.Width>0&&mode.Height>0)
    settings=mode.Width+" × "+mode.Height+(mode.Hz>1?" "+mode.Hz+" Hz":"");
   var panel=new DisplayDevice{Size=adapter.Size};
   int before=displays.Count;
   for(uint j=0;EnumDisplayDevices(adapter.Name,j,ref panel,1);j++){
    if((panel.Flags&1)==0)continue;
    // Match the active GDI interface to its EDID, never by enumeration order.
    string name;
    var id=panel.Id.Split('#');
    if(id.Length<3||!names.TryGetValue(@"DISPLAY\"+id[1]+"\\"+id[2],out name))name="";
    var description=Join(name,settings);
    if(description.Length>0)displays.Add(description);
   }
   if(before==displays.Count&&settings.Length>0)displays.Add(settings);
  }
  return displays.ToArray();
 }
}
}
