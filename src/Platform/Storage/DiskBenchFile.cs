using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AWall {
internal sealed class BenchVolume {
 public readonly string Root,Volume;
 public readonly long Capacity,Available;
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
 static extern bool GetVolumeNameForVolumeMountPoint(string root,StringBuilder volume,int length);
 internal BenchVolume(string root,string volume,long capacity,long available){
  Root=root;Volume=volume;Capacity=capacity;Available=available;
 }
 public override string ToString(){
  return Root.Substring(0,2)+"  "+(100.0*(Capacity-Available)/Capacity).ToString("0")+"%  ("+
   ((Capacity-Available)/1073741824.0).ToString("0.#")+"/"+(Capacity/1073741824.0).ToString("0.#")+" GiB)";
 }
 public static BenchVolume[] List(){
  var result=new List<BenchVolume>();
  foreach(var drive in DriveInfo.GetDrives()){
   try{
    if((drive.DriveType!=DriveType.Fixed&&drive.DriveType!=DriveType.Removable)||!drive.IsReady)continue;
    var name=new StringBuilder(128);
    if(!GetVolumeNameForVolumeMountPoint(drive.Name,name,name.Capacity))continue;
    var volume=new BenchVolume(drive.Name,name.ToString(),drive.TotalSize,drive.AvailableFreeSpace);
    if(volume.Capacity>0)result.Add(volume);
   }catch(IOException){}catch(UnauthorizedAccessException){}
  }
  return result.ToArray();
 }
 public DiskBenchFile Create(int mib){
  var current=List().FirstOrDefault(d=>d.Root==Root&&d.Volume==Volume&&d.Capacity==Capacity);
  if(current==null)throw new IOException("所选卷已更换或离线，请重新选择。");
  if(current.Available<((mib+256L)<<20))throw new IOException("可用空间不足，请调小文件大小，至少留出 256 MiB。");
  if(mib>=4096&&new DriveInfo(Root).DriveFormat.StartsWith("FAT",StringComparison.OrdinalIgnoreCase))
   throw new IOException("FAT 卷不支持 4 GiB 及以上的单个文件，请调小测试文件。");
  // Use the volume GUID even after rechecking the letter. A reassigned letter cannot redirect writes.
  return new DiskBenchFile(Volume,mib);
 }
}

// A new directory and file, both owned by this session and removed by Windows on last close.
// Only the original file handle is reopened for measurement. No target supplied by a report is used.
internal sealed class DiskBenchFile : IDisposable {
 const int MiB=1<<20;
 const uint ReadWrite=0xC0000000,DeleteOnClose=0x04000000,Unbuffered=0x20000000,Overlapped=0x40000000;
 readonly SafeFileHandle directory,file;
 readonly int sizeMiB;
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern bool CreateDirectory(string path,IntPtr security);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern bool RemoveDirectory(string path);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern SafeFileHandle ReOpenFile(SafeFileHandle original,uint access,uint share,uint flags);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool WriteFile(SafeFileHandle file,IntPtr data,int length,out int written,IntPtr request);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool ReadFile(SafeFileHandle file,IntPtr data,int length,out int read,IntPtr request);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool FlushFileBuffers(SafeFileHandle file);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern SafeFileHandle CreateIoCompletionPort(SafeFileHandle file,IntPtr port,UIntPtr key,int concurrency);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetQueuedCompletionStatus(SafeFileHandle port,out int bytes,out UIntPtr key,out IntPtr request,int timeout);
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool CancelIoEx(SafeFileHandle file,IntPtr request);
 static void Check(bool ok){if(!ok)throw new Win32Exception(Marshal.GetLastWin32Error());}
 internal DiskBenchFile(string root,int mib){
  if(mib<16||mib>65536||!Environment.Is64BitProcess)throw new ArgumentOutOfRangeException("mib");
  sizeMiB=mib;
  string path=Path.Combine(root,"ABox-Bench-"+Guid.NewGuid().ToString("N"));
  Check(CreateDirectory(path,IntPtr.Zero));
  try{
   directory=CreateFile(path,0x10000,3,IntPtr.Zero,3,DeleteOnClose|0x02000000|0x00200000,IntPtr.Zero);
   Check(!directory.IsInvalid);
   file=CreateFile(path+@"\test.tmp",ReadWrite,7,IntPtr.Zero,1,DeleteOnClose|Unbuffered,IntPtr.Zero);
   Check(!file.IsInvalid);
  }catch{
   Dispose();
   if(directory==null||directory.IsInvalid)RemoveDirectory(path);
   throw;
  }
 }
 public void Dispose(){
  if(file!=null)file.Dispose();
  if(directory!=null)directory.Dispose();
 }
 static IntPtr Align(IntPtr p){return new IntPtr((p.ToInt64()+4095)&~4095L);}
 static void Fill(IntPtr data,int bytes){
  var random=new byte[bytes];
  using(var rng=RandomNumberGenerator.Create())rng.GetBytes(random);
  Marshal.Copy(random,0,data,bytes);
 }
 public void Prepare(CancellationToken token,Action<int> progress){
  IntPtr memory=Marshal.AllocHGlobal(MiB+4095);
  try{
   IntPtr buffer=Align(memory);
   Fill(buffer,MiB);
   int last=-1;
   for(int i=0;i<sizeMiB;i++){
    token.ThrowIfCancellationRequested();
    int written;
    Check(WriteFile(file,buffer,MiB,out written,IntPtr.Zero));
    if(written!=MiB)throw new IOException("测试文件未完整写入。");
    int percent=(i+1)*100/sizeMiB;
    if(percent!=last){progress(percent);last=percent;}
   }
   Check(FlushFileBuffers(file));
  }finally{Marshal.FreeHGlobal(memory);}
 }
 internal sealed class Sample {
  public long Operations,LatencyTicks;
  public double Seconds;
  public double Iops {get{return Operations/Seconds;}}
  public double Microseconds {get{return 1e6*LatencyTicks/Stopwatch.Frequency/Operations;}}
 }
 // One file object and completion port per thread, each maintaining its own outstanding depth.
 public Sample Measure(int block,int depth,int threads,bool random,bool write,int milliseconds,CancellationToken token){
  if((block!=4096&&block!=128*1024&&block!=MiB)||depth<1||depth>32||threads<1||threads>16||
     (long)block*depth*threads>32*MiB||milliseconds<=0)throw new ArgumentOutOfRangeException("block");
  using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(token))
  using(var ready=new CountdownEvent(threads))
  using(var start=new ManualResetEventSlim()){
   var jobs=new List<Task<Sample>>();
   long deadline=0;
   try{
    for(int i=0;i<threads;i++){
     int index=i;
     jobs.Add(Task.Factory.StartNew(delegate{
      bool signaled=false;
      try{
       using(var io=ReOpenFile(file,ReadWrite,7,Unbuffered|Overlapped)){
        Check(!io.IsInvalid);
        using(var port=CreateIoCompletionPort(io,IntPtr.Zero,UIntPtr.Zero,1)){
         Check(!port.IsInvalid);
         IntPtr memory=Marshal.AllocHGlobal(depth*(block+32)+4095);
         try{
          var data=Align(memory);
          if(write)Fill(data,depth*block);
          var requests=IntPtr.Add(data,depth*block);
          Marshal.Copy(new byte[depth*32],0,requests,depth*32);
          ready.Signal();signaled=true;start.Wait();
          return Pump(io,port,data,requests,block,depth,random,write,index,deadline,cancel.Token);
         }finally{Marshal.FreeHGlobal(memory);}
        }
       }
      }catch{cancel.Cancel();throw;}
      finally{if(!signaled)ready.Signal();}
     },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default));
    }
    ready.Wait();
    deadline=Stopwatch.GetTimestamp()+Stopwatch.Frequency*milliseconds/1000;
   }catch{cancel.Cancel();throw;}
   finally{
    start.Set();
    try{Task.WaitAll(jobs.ToArray());}
    catch(AggregateException ex){
     token.ThrowIfCancellationRequested();
     throw ex.Flatten().InnerExceptions.FirstOrDefault(e=>!(e is OperationCanceledException))??ex;
    }
   }
   token.ThrowIfCancellationRequested();
   var result=new Sample{Operations=jobs.Sum(t=>t.Result.Operations),LatencyTicks=jobs.Sum(t=>t.Result.LatencyTicks),
    Seconds=milliseconds/1000.0};
   if(result.Operations==0)throw new IOException("本轮未在规定时间内完成读写。");
   return result;
  }
 }
 Sample Pump(SafeFileHandle io,SafeFileHandle port,IntPtr data,IntPtr requests,int block,int depth,
             bool random,bool write,int thread,long deadline,CancellationToken token){
  var result=new Sample();
  var issued=new long[depth];
  long blocks=((long)sizeMiB<<20)/block,next=0;
  uint seed=unchecked((uint)Stopwatch.GetTimestamp()+0x9E3779B9u*(uint)(thread+1))|1;
  int pending=0,slot=0;
  try{
   while(true){
    token.ThrowIfCancellationRequested();
    if(pending<depth&&Stopwatch.GetTimestamp()<deadline){
     if(random){
      seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;
      next=seed%blocks;
     }
     var request=IntPtr.Add(requests,slot*32); // x64 OVERLAPPED: byte offset at +16, no event
     Marshal.WriteInt64(request,16,next*block);
     if(!random)next=(next+1)%blocks;
     IntPtr buffer=IntPtr.Add(data,slot*block);
     issued[slot]=Stopwatch.GetTimestamp();
     int ignored;
     bool ok=write?WriteFile(io,buffer,block,out ignored,request):ReadFile(io,buffer,block,out ignored,request);
     if(!ok){
      int error=Marshal.GetLastWin32Error();
      if(error!=997)throw new Win32Exception(error); // ERROR_IO_PENDING
     }
     pending++;slot++;continue;
    }
    if(pending==0)break;
    int bytes;UIntPtr key;IntPtr completed;
    bool done=GetQueuedCompletionStatus(port,out bytes,out key,out completed,100);
    int code=done?0:Marshal.GetLastWin32Error();
    long now=Stopwatch.GetTimestamp();
    if(completed==IntPtr.Zero&&code==258)continue;
    if(completed!=IntPtr.Zero)pending--;
    if(!done)throw new Win32Exception(code);
    if(bytes!=block)throw new IOException("设备返回了不完整的数据块。");
    slot=(int)((completed.ToInt64()-requests.ToInt64())/32);
    if(now<=deadline){result.Operations++;result.LatencyTicks+=now-issued[slot];}
   }
  }finally{
   // Even cancelled I/O may still own the buffer. Drain every completion before freeing it.
   if(pending>0)CancelIoEx(io,IntPtr.Zero);
   while(pending>0){
    int bytes;UIntPtr key;IntPtr completed;
    GetQueuedCompletionStatus(port,out bytes,out key,out completed,-1);
    if(completed!=IntPtr.Zero)pending--;
   }
  }
  return result;
 }
}
}
