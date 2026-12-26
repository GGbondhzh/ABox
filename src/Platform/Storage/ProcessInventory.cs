using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AWall {
internal sealed class ProcessReading {
 internal long Created,CpuTicks,Stamp;
 internal long Resident=-1,Private=-1;
 internal int Parent;
 internal double? Load;
 internal bool Shared;
 public string Name {get;set;}
 public int Id {get;set;}
 public string ParentName {get;set;}
 public string Cpu {get{return Load.HasValue?Load.Value.ToString("0.0")+"%":"—";}}
 public string WorkingSet {get{return StorageSize.Format(Resident);}}
 public string PrivateBytes {get{return StorageSize.Format(Private);}}
 public string Started {get{return Created==0?"未知":DateTime.FromFileTimeUtc(Created).ToLocalTime().ToString("MM-dd HH:mm:ss");}}
}

internal sealed class ProcessInventory {
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct Entry {
  public int Size,Usage,Pid;
  public UIntPtr Heap;
  public int Module,Threads,Parent,Priority,Flags;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Image;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct Counters {
  public int Size,Faults;
  public UIntPtr PeakResident,Resident,PeakPaged,Paged,PeakNonpaged,Nonpaged,PageFile,PeakPageFile,Private;
 }
 [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags,int pid);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32First(SafeFileHandle snap,ref Entry e);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32Next(SafeFileHandle snap,ref Entry e);
 [DllImport("kernel32.dll")] static extern SafeFileHandle OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeFileHandle process,out long created,out long exited,out long kernel,out long user);
 [DllImport("psapi.dll")] static extern bool GetProcessMemoryInfo(SafeFileHandle process,ref Counters memory,int bytes);

 Dictionary<int,ProcessReading> previous=new Dictionary<int,ProcessReading>();
 internal static bool ValidParent(ProcessReading child,ProcessReading parent) {
  return parent.Id!=child.Id&&parent.Created>0&&parent.Created<=child.Created;
 }
 internal static double? Cpu(ProcessReading before,ProcessReading now,int processors) {
  if(before==null||now.Id!=before.Id||now.Created==0||before.Created!=now.Created||
    before.Stamp>=now.Stamp||before.CpuTicks>now.CpuTicks||processors<=0)return null;
  double elapsed=(double)(now.Stamp-before.Stamp)/Stopwatch.Frequency;
  return 100*(now.CpuTicks-before.CpuTicks)/TimeSpan.TicksPerSecond/elapsed/processors;
 }
 internal ProcessReading[] Read(IEnumerable<int> renderers,long captureTime) {
  var owned=new HashSet<int>(renderers);
  using(var self=Process.GetCurrentProcess())owned.Add(self.Id);
  var result=new Dictionary<int,ProcessReading>();
  long snapshotTime=DateTime.UtcNow.ToFileTimeUtc();
  using(var snap=CreateToolhelp32Snapshot(2,0)){
   var entry=new Entry{Size=Marshal.SizeOf(typeof(Entry))};
   if(snap.IsInvalid||!Process32First(snap,ref entry))throw new InvalidOperationException("无法枚举系统进程。");
   do{
    var row=new ProcessReading{Id=entry.Pid,Name=entry.Image,Parent=entry.Parent};
    result[row.Id]=row;
    using(var handle=OpenProcess(0x1000,false,row.Id)){
     if(handle.IsInvalid)continue;
     long created,exit,kernel,user;
     if(!GetProcessTimes(handle,out created,out exit,out kernel,out user)||exit!=0||created>snapshotTime)continue;
     row.Created=created;row.CpuTicks=kernel+user;row.Stamp=Stopwatch.GetTimestamp();
     row.Shared=created<=captureTime&&owned.Contains(row.Id);
     ProcessReading last;
     if(previous.TryGetValue(row.Id,out last))row.Load=Cpu(last,row,Environment.ProcessorCount);
     var mem=new Counters{Size=Marshal.SizeOf(typeof(Counters))};
     if(GetProcessMemoryInfo(handle,ref mem,mem.Size)){
      row.Resident=(long)mem.Resident.ToUInt64();row.Private=(long)mem.Private.ToUInt64();
     }
    }
   }while(Process32Next(snap,ref entry));
  }
  foreach(var row in result.Values){
   ProcessReading parent;
   row.ParentName=result.TryGetValue(row.Parent,out parent)&&ValidParent(row,parent)?parent.Name+" ("+parent.Id+")":"未知";
  }
  previous=result;
  return result.Values.ToArray();
 }
}
}
