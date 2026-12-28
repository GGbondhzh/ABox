using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Basalt starts a Python listener and GPU workers. A named job covers the whole tree and
// survives ABox restarts. The existing LocalAI launcher uses the same job in this logon session.
internal static class LocalAiRuntimeJob {
 const string JobName=@"Local\LocalAI-Basalt-e06f1ea433";
 const uint JobQuery=4,JobTerminate=8,CreateSuspended=4,CreateNoWindow=0x08000000;
 [StructLayout(LayoutKind.Sequential)]
 struct Startup {
  public int Size;
  public IntPtr Reserved,Desktop,Title;
  public uint X,Y,Width,Height,Columns,Rows,Fill,Flags;
  public ushort Show,ReservedSize;
  public IntPtr ReservedData,Input,Output,Error;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct Created { public IntPtr Process,Thread; public uint Pid,Tid; }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateJobObject(IntPtr attr,string name);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle OpenJobObject(uint access,bool inherit,string name);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool DuplicateHandle(IntPtr source,SafeFileHandle handle,IntPtr target,out IntPtr copy,uint access,bool inherit,uint options);
 [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
 [DllImport("kernel32.dll")] static extern bool IsProcessInJob(SafeFileHandle process,SafeFileHandle job,out bool inJob);
 [DllImport("kernel32.dll")] static extern SafeFileHandle OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeFileHandle process,uint flags,StringBuilder name,ref int length);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(string path,StringBuilder args,IntPtr processAttr,IntPtr threadAttr,bool inherit,uint flags,IntPtr env,string workDir,ref Startup info,out Created created);
 [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
 [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process,uint code);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
 [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool sort,int family,int kind,int reserved);

 // Zero means no IPv4 listener for this port. Wildcard listeners are never ours.
 internal static int Listener(int port){
  int length=0;
  for(int attempt=0;attempt<4;attempt++){
   IntPtr table=length==0?IntPtr.Zero:Marshal.AllocHGlobal(length);
   try{
    uint error=GetExtendedTcpTable(table,ref length,false,2,3,0); // AF_INET, TCP_TABLE_OWNER_PID_LISTENER
    if(error==122)continue;
    if(error!=0||table==IntPtr.Zero)throw new InvalidOperationException("无法检查本机端口占用。");
    int count=Marshal.ReadInt32(table);
    for(int i=0;i<count;i++){
     int offset=4+i*24; // MIB_TCPROW_OWNER_PID
     if((ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(table,offset+8))!=port)continue;
     int address=Marshal.ReadInt32(table,offset+4);
     if(address==0)return -1;
     if(address==0x0100007f)return Marshal.ReadInt32(table,offset+20);
    }
    return 0;
   }finally{if(table!=IntPtr.Zero)Marshal.FreeHGlobal(table);}
  }
  throw new InvalidOperationException("端口状态正在变化，请稍后重试。");
 }

 static bool Matches(SafeFileHandle job,int pid,string engine){
  if(pid<=0||job.IsInvalid)return false;
  using(var process=OpenProcess(0x1000,false,pid)){
   bool member;
   if(process.IsInvalid||!IsProcessInJob(process,job,out member)||!member)return false;
   int size=32768;
   var path=new StringBuilder(size);
   return QueryFullProcessImageName(process,0,path,ref size)&&
     path.ToString().StartsWith(engine+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
  }
 }
 internal static bool Owns(int pid,string engine){
  using(var job=OpenJobObject(JobQuery,false,JobName))return Matches(job,pid,engine);
 }
 internal static void Stop(int port,string engine){
  // Recheck the listener against the *same handle* we will terminate, not an old PID.
  using(var job=OpenJobObject(JobQuery|JobTerminate,false,JobName)){
   if(!Matches(job,Listener(port),engine))throw new InvalidOperationException("服务归属已改变，未停止任何进程。");
   if(!TerminateJobObject(job,0))throw new Win32Exception();
  }
 }
 internal static void Start(string exe,string config,string engine){
  using(var job=CreateJobObject(IntPtr.Zero,JobName)){
   int error=Marshal.GetLastWin32Error();
   if(job.IsInvalid)throw new Win32Exception(error);
   if(error==183)throw new InvalidOperationException("已有本地 AI 服务，请核对目录和端口，或等待启动完成。");
   var command=new StringBuilder("\""+exe+"\" serve --config \""+config+"\"");
   var startup=new Startup{Size=Marshal.SizeOf(typeof(Startup))};
   Created child;
   // Assign the suspended process before it can create children. Do not inherit ABox handles.
   if(!CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,false,CreateNoWindow|CreateSuspended,
                     IntPtr.Zero,engine,ref startup,out child))throw new Win32Exception();
   try{
    // Windows unlinks the job's *name* when its last open handle closes. Keep a query-only,
    // non-inheritable handle in the supervisor until it exits. The handle belongs to that process.
    IntPtr remoteHandle;
    if(!AssignProcessToJobObject(job,child.Process)||
       !DuplicateHandle(GetCurrentProcess(),job,child.Process,out remoteHandle,JobQuery,false,0)||
       ResumeThread(child.Thread)==UInt32.MaxValue){
     error=Marshal.GetLastWin32Error();
     TerminateProcess(child.Process,1);
     throw new Win32Exception(error);
    }
   }finally{CloseHandle(child.Thread);CloseHandle(child.Process);}
  }
 }
 internal static bool Exists(){
  using(var job=OpenJobObject(JobQuery,false,JobName))return !job.IsInvalid;
 }
}
}
