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
  public BigInteger Hours,MediaErrors;
  public BigInteger? BytesWritten;
 }
 internal sealed class Drive {
  public DiskSample Disk;
  public Health Data;
  public string Failure;
  public readonly List<string> Volumes=new List<string>();
 }
 static BigInteger Counter(byte[] page,int offset){
  var value=new byte[17]; // sign extension must stay zero
  Buffer.BlockCopy(page,offset,value,0,16);
  return new BigInteger(value);
 }
 internal static Health Parse(byte[] page){
  if(page==null||page.Length!=512)throw new ArgumentException("需要 512 字节的 NVMe 健康页。","page");
  var written=Counter(page,48);
  int kelvin=BitConverter.ToUInt16(page,1);
  return new Health{
   Warning=page[0],Used=page[5],Spare=page[3]<=100?page[3]:(byte?)null,Threshold=page[4]<=100?page[4]:(byte?)null,
   Celsius=kelvin==0||kelvin==65535?(double?)null:kelvin-273.15,Hours=Counter(page,128),MediaErrors=Counter(page,160),
   BytesWritten=written.IsZero?(BigInteger?)null:written*512000
  };
 }
 internal static Health Decode(byte[] buffer,int returned){
  // STORAGE_PROTOCOL_DATA_DESCRIPTOR has an 8-byte header. Offset is relative
  // to the start of STORAGE_PROTOCOL_SPECIFIC_DATA, not the descriptor itself.
  if(buffer==null||returned<48||returned>buffer.Length||BitConverter.ToInt32(buffer,0)!=48||
     BitConverter.ToInt32(buffer,4)!=48||BitConverter.ToInt32(buffer,8)!=3||BitConverter.ToInt32(buffer,12)!=2||
     BitConverter.ToInt32(buffer,16)!=2||BitConverter.ToInt32(buffer,28)!=512)return null;
  int offset=BitConverter.ToInt32(buffer,24);
  if(offset<40||offset>returned-8-512)return null;
  var page=new byte[512];
  Buffer.BlockCopy(buffer,8+offset,page,0,512);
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
    if(GetVolumePathNamesForVolumeName(name,names,names.Length,out length)){
     var letters=new string(names).Split('\0').Where(s=>s.Length==3&&s[1]==':').ToArray();
     label=letters.Length>0?String.Join("、",letters):"卷 "+n+"（无盘符）";
    }
    if(indices.Length>1)label+=" [跨磁盘 "+String.Join("、",indices)+"]";
    foreach(var drive in drives)if(indices.Contains(drive.Disk.Index))drive.Volumes.Add(label);
   }while(FindNextVolume(find,path,path.Capacity));
  }finally{FindVolumeClose(find);}
 }
 const uint QueryProperty=0x002D1400;
 static string Failure(int code){
  return code==5?"权限不足（Windows 5）":"设备或驱动没有返回标准健康页（Windows "+code+"）";
 }
 static void ReadDrive(Drive drive){
  using(var disk=Open(@"\\.\PhysicalDrive"+drive.Disk.Index)){
   if(disk.IsInvalid){drive.Failure=Failure(Marshal.GetLastWin32Error());return;}
   var desc=new byte[4096];
   int n;
   if(DeviceIoControl(disk,QueryProperty,new byte[12],12,desc,desc.Length,out n,IntPtr.Zero)&&n>=36){
    int bus=BitConverter.ToInt32(desc,28);
    if(bus==3||bus==11){drive.Failure="ATA / SATA 设备，不适用 NVMe 健康页";return;}
    if(bus==7)drive.Failure="USB 桥未透传标准 NVMe 健康页";
    if(bus==8)drive.Failure="RAID 控制器未透传标准 NVMe 健康页";
   }
   // Query this namespace only, never attribute another controller's log to it.
   var request=new byte[560];
   request[0]=50;request[8]=3;request[12]=2;request[16]=2;request[24]=40;request[29]=2;
   var reply=new byte[560];
   if(!DeviceIoControl(disk,QueryProperty,request,request.Length,reply,reply.Length,out n,IntPtr.Zero)){
    int code=Marshal.GetLastWin32Error();
    if(code==5||drive.Failure==null)drive.Failure=Failure(code);
    return;
   }
   drive.Data=Decode(reply,n);
   drive.Failure=drive.Data==null?"健康页描述符或返回长度无效":null;
  }
 }
 internal static List<Drive> Read(){
  var drives=SystemSensors.ReadDisks().Select(d=>new Drive{Disk=d}).ToList();
  MapVolumes(drives);
  foreach(var drive in drives){
   ReadDrive(drive);
   if(drive.Data==null||!drive.Data.Celsius.HasValue)drive.Disk.Celsius=SystemSensors.DiskTemperature(drive.Disk.Index);
  }
  // A removable disk can be replaced during the query. Discard stale associations.
  var current=SystemSensors.ReadDisks();
  foreach(var drive in drives){
   if(!current.Any(d=>d.Index==drive.Disk.Index&&d.Identity==drive.Disk.Identity&&d.Name==drive.Disk.Name)){
    drive.Volumes.Clear();drive.Data=null;drive.Disk.Celsius=null;
    drive.Failure="采集期间设备发生变化，请刷新";
   }
  }
  return drives;
 }
}
}
