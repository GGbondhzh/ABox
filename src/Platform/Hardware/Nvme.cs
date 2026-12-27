using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AWall {
internal static class Nvme {
 internal sealed class Health {
  public byte Warning,Used;
  public byte? Spare,Threshold;
  public double? Celsius;
  public BigInteger ReadUnits,WrittenUnits,ReadCommands,WriteCommands,BusyMinutes,PowerCycles,Hours,UnsafeShutdowns,MediaErrors,ErrorEntries;
  public BigInteger? BytesRead {get{return Bytes(ReadUnits);}}
  public BigInteger? BytesWritten {get{return Bytes(WrittenUnits);}}
  static BigInteger? Bytes(BigInteger units){return units.IsZero?(BigInteger?)null:units*512000;}
  public ushort Kelvin;
  public byte RawSpare,RawThreshold;
  public uint WarningMinutes,CriticalMinutes;
  public readonly ushort[] Sensors=new ushort[8];
  public readonly uint[] Thermal=new uint[4];
 }
 internal sealed class Drive {
  public DiskSample Disk;
  public Health Data;
  public string Failure,Bus,Firmware,Serial,Standard,Link;
  public bool Trim,VolatileCache,ThermalManagement;
  public ushort WarningKelvin,CriticalKelvin;
  public AtaSmart Ata;
  public readonly List<string> Volumes=new List<string>();
  public readonly List<string> Letters=new List<string>();
 }
 static BigInteger Counter(byte[] page,int offset){
  var value=new byte[17]; // sign extension must stay zero
  Buffer.BlockCopy(page,offset,value,0,16);
  return new BigInteger(value);
 }
 internal static Health Parse(byte[] page){
  if(page==null||page.Length!=512)throw new ArgumentException("需要 512 字节的 NVMe 健康页。","page");
  ushort kelvin=BitConverter.ToUInt16(page,1);
  var health=new Health{
   Warning=page[0],Used=page[5],Spare=page[3]<=100?page[3]:(byte?)null,Threshold=page[4]<=100?page[4]:(byte?)null,
   RawSpare=page[3],RawThreshold=page[4],Kelvin=kelvin,Celsius=Temperature(kelvin),
   ReadUnits=Counter(page,32),WrittenUnits=Counter(page,48),ReadCommands=Counter(page,64),WriteCommands=Counter(page,80),
   BusyMinutes=Counter(page,96),PowerCycles=Counter(page,112),Hours=Counter(page,128),UnsafeShutdowns=Counter(page,144),
   MediaErrors=Counter(page,160),ErrorEntries=Counter(page,176),
   WarningMinutes=BitConverter.ToUInt32(page,192),CriticalMinutes=BitConverter.ToUInt32(page,196)
  };
  for(int i=0;i<8;i++)health.Sensors[i]=BitConverter.ToUInt16(page,200+i*2);
  for(int i=0;i<4;i++)health.Thermal[i]=BitConverter.ToUInt32(page,216+i*4);
  return health;
 }
 internal static double? Temperature(ushort kelvin){
  return kelvin==0||kelvin==65535?(double?)null:kelvin-273.15;
 }
 static byte[] Payload(byte[] buffer,int returned,int type,int size){
  // STORAGE_PROTOCOL_DATA_DESCRIPTOR has an 8-byte header. Offset is relative
  // to the start of STORAGE_PROTOCOL_SPECIFIC_DATA, not the descriptor itself.
  if(buffer==null||returned<48||returned>buffer.Length||BitConverter.ToInt32(buffer,0)!=48||
     BitConverter.ToInt32(buffer,4)!=48||BitConverter.ToInt32(buffer,8)!=3||BitConverter.ToInt32(buffer,12)!=type||
     BitConverter.ToInt32(buffer,16)!=type||BitConverter.ToInt32(buffer,28)!=size)return null;
  int offset=BitConverter.ToInt32(buffer,24);
  if(offset<40||offset>returned-8-size)return null;
  var page=new byte[size];
  Buffer.BlockCopy(buffer,8+offset,page,0,size);
  return page;
 }
 internal static Health Decode(byte[] buffer,int returned){
  var page=Payload(buffer,returned,2,512);
  if(page==null||page.All(b=>b==0)||page.All(b=>b==255))return null;
  return Parse(page);
 }
 internal static int[] Extents(byte[] buffer,int returned){
  if(buffer==null||returned<8||returned>buffer.Length)return null;
  int count=BitConverter.ToInt32(buffer,0);
  if(count<=0||count>(returned-8)/24)return null;
  var disks=new HashSet<int>();
  for(int i=0;i<count;i++){
   int index=BitConverter.ToInt32(buffer,8+i*24);
   if(index<0)return null;
   disks.Add(index);
  }
  return disks.OrderBy(i=>i).ToArray();
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int inputSize,[Out]byte[] output,int outputSize,out int returned,IntPtr overlapped);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr FindFirstVolume(StringBuilder path,int length);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool FindNextVolume(IntPtr find,StringBuilder path,int length);
 [DllImport("kernel32.dll")]static extern bool FindVolumeClose(IntPtr find);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool GetVolumePathNamesForVolumeName(string path,[Out]char[] names,int length,out int needed);
 static SafeFileHandle Open(string device){return CreateFile(device,0,3,IntPtr.Zero,3,0,IntPtr.Zero);}
 // Works for any volume, independently of the physical drive's bus or health data.
 internal static int[] VolumeDisks(string device){
  using(var file=Open(device.TrimEnd('\\'))){
   if(file.IsInvalid)return null;
   // A disk may have several extents. Never accept a partial result.
   for(int count=8;count<=32768;count*=2){
    int returned;
    var buf=new byte[8+24*count];
    if(DeviceIoControl(file,0x560000,null,0,buf,buf.Length,out returned,IntPtr.Zero))
     return Extents(buf,returned);
    if(Marshal.GetLastWin32Error()!=234)break;
   }
   return null;
  }
 }
 static void MapVolumes(List<Drive> drives){
  var path=new StringBuilder(1024);
  var find=FindFirstVolume(path,path.Capacity);
  if(find==new IntPtr(-1))return;
  try{
   int n=0;
   do{
    n++;
    string name=path.ToString();
    var indices=VolumeDisks(name);
    if(indices==null)continue;
    int length;
    var names=new char[32768];
    string label="卷 "+n+"（盘符未知）";
    string[] letters=new string[0];
    if(GetVolumePathNamesForVolumeName(name,names,names.Length,out length)){
     letters=new string(names).Split('\0').Where(s=>s.Length==3&&s[1]==':').ToArray();
     label=letters.Length>0?String.Join("、",letters):"卷 "+n+"（无盘符）";
    }
    if(indices.Length>1)label+=" [跨磁盘 "+String.Join("、",indices)+"]";
    foreach(var drive in drives)if(indices.Contains(drive.Disk.Index)){
     drive.Volumes.Add(label);
     drive.Letters.AddRange(letters.Select(s=>s.Substring(0,2)));
    }
   }while(FindNextVolume(find,path,path.Capacity));
  }finally{FindVolumeClose(find);}
 }
 const uint QueryProperty=0x002D1400;
 static string Failure(int code){
  return code==5?"权限不足（Windows 5）":"设备或驱动没有返回标准健康页（Windows "+code+"）";
 }
 static string Ascii(byte[] data,int offset,int count){
  int end=offset;
  while(end<offset+count&&data[end]!=0){
   if(data[end]<32||data[end]>126)return null;
   end++;
  }
  string text=Encoding.ASCII.GetString(data,offset,end-offset).Trim();
  return text.Length==0?null:text;
 }
 static string DescriptorText(byte[] data,int length,int field){
  int offset=BitConverter.ToInt32(data,field);
  return offset>=36&&offset<length?Ascii(data,offset,length-offset):null;
 }
 internal static void Identify(Drive drive,byte[] response,int returned){
  var page=Payload(response,returned,1,4096);
  if(page==null||page.All(b=>b==255))return;
  drive.Serial=Ascii(page,4,20)??drive.Serial;
  drive.Firmware=Ascii(page,64,8)??drive.Firmware;
  int major=BitConverter.ToUInt16(page,82);
  if(major>0&&major<65535)drive.Standard="NVM Express "+major+"."+page[81]+(page[80]==0?"":"."+page[80]);
  drive.WarningKelvin=BitConverter.ToUInt16(page,266);
  drive.CriticalKelvin=BitConverter.ToUInt16(page,268);
  drive.ThermalManagement=(page[322]&1)!=0;
  drive.Trim=(page[520]&4)!=0;
  drive.VolatileCache=(page[525]&1)!=0;
 }
 // NVMe Identify Controller (CNS 01h) and SMART Log (02h) use different properties.
 static byte[] QueryNvme(SafeFileHandle disk,bool controller,out int returned){
  int size=controller?4096:512;
  var query=new byte[48+size];
  query[0]=(byte)(controller?49:50);query[8]=3;
  query[12]=query[16]=(byte)(controller?1:2);
  query[24]=40;query[29]=(byte)(size>>8);
  var response=new byte[query.Length];
  return DeviceIoControl(disk,QueryProperty,query,query.Length,response,response.Length,out returned,IntPtr.Zero)?response:null;
 }
 static void ReadDrive(Drive drive,string deviceId){
  using(var disk=Open(@"\\.\PhysicalDrive"+drive.Disk.Index)){
   if(disk.IsInvalid){drive.Failure=Failure(Marshal.GetLastWin32Error());return;}
   var desc=new byte[4096];
   int n;
   if(DeviceIoControl(disk,QueryProperty,new byte[12],12,desc,desc.Length,out n,IntPtr.Zero)&&n>=36){
    int bus=BitConverter.ToInt32(desc,28);
    int length=Math.Min(n,BitConverter.ToInt32(desc,4));
    drive.Firmware=DescriptorText(desc,length,20);
    drive.Serial=DescriptorText(desc,length,24);
    switch(bus){
     case 3:case 11:
      drive.Bus=bus==3?"ATA":"Serial ATA";
      drive.Ata=AtaSmart.Read(disk,deviceId,out drive.Failure);
      return;
     case 7:drive.Bus="USB";break;
     case 8:drive.Bus="RAID";break;
     case 17:drive.Bus="NVM Express";break;
    }
    if(bus==7)drive.Failure="USB 桥未透传标准 NVMe 健康页";
    if(bus==8)drive.Failure="RAID 控制器未透传标准 NVMe 健康页";
   }
   // Query this namespace only, never attribute another controller's log to it.
   var reply=QueryNvme(disk,false,out n);
   if(reply==null){
    int code=Marshal.GetLastWin32Error();
    if(code==5||drive.Failure==null)drive.Failure=Failure(code);
   }else{
    drive.Data=Decode(reply,n);
    drive.Failure=drive.Data==null?"健康页为空或返回格式无效":null;
   }
   if(drive.Bus=="NVM Express"){
    var identify=QueryNvme(disk,true,out n);
    Identify(drive,identify,n);
    drive.Link=DiskLink.Read(deviceId);
   }
  }
 }
 internal static List<Drive> Read(){
  var deviceIds=new Dictionary<int,string>();
  var drives=SystemSensors.ReadDisks(deviceIds).Select(d=>new Drive{Disk=d}).ToList();
  MapVolumes(drives);
  foreach(var drive in drives){
   ReadDrive(drive,deviceIds[drive.Disk.Index]);
   if(drive.Data==null||!drive.Data.Celsius.HasValue)drive.Disk.Celsius=SystemSensors.DiskTemperature(drive.Disk.Index);
  }
  // A removable disk can be replaced during the query. Discard stale associations.
  var current=SystemSensors.ReadDisks();
  for(int i=0;i<drives.Count;i++){
   var disk=drives[i].Disk;
   if(!current.Any(d=>d.Index==disk.Index&&d.Identity==disk.Identity&&d.Name==disk.Name)){
    disk.Celsius=null;
    drives[i]=new Drive{Disk=disk,Failure="采集期间设备发生变化，请刷新"};
   }
  }
  return drives;
 }
}
}
