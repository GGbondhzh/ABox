using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace AWall {
// Names are not identifiers. LUIDs are valid only in this session, PCI locations
// permit a comparison with the independent Win32_VideoController driver list.
internal static class GraphicsInventory {
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct Description {
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Name;
  public uint Vendor,Device,Subsystem,Revision;
  public UIntPtr Dedicated,DedicatedSystem,Shared;
  public long Luid;
  public uint Flags;
 }
 [DllImport("dxgi.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
 static extern int CreateDXGIFactory1(ref Guid iid,out IntPtr factory);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int EnumAdapter(IntPtr self,uint index,out IntPtr adapter);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Describe(IntPtr self,out Description desc);
 static Delegate Method(IntPtr obj,int slot,Type type){
  return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),slot*IntPtr.Size),type);
 }
 // The callback borrows the adapter only for the duration of the call.
 public static void Enumerate(Action<IntPtr,string,long> visit){
  Enumerate((ptr,desc)=>visit(ptr,desc.Name,desc.Luid));
 }
 static void Enumerate(Action<IntPtr,Description> visit){
  var iid=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
  IntPtr factory;
  try{if(CreateDXGIFactory1(ref iid,out factory)<0)return;}
  catch(DllNotFoundException){return;}catch(EntryPointNotFoundException){return;}
  try{
   var next=(EnumAdapter)Method(factory,12,typeof(EnumAdapter)); // IDXGIFactory1.EnumAdapters1
   for(uint i=0;i<128;i++){
    IntPtr ptr;
    if(next(factory,i,out ptr)<0)break;
    try{
     Description desc;
     var get=(Describe)Method(ptr,10,typeof(Describe)); // IDXGIAdapter1.GetDesc1
     if(get(ptr,out desc)>=0&&(desc.Flags&2)==0)visit(ptr,desc);
    }finally{Marshal.Release(ptr);}
   }
  }finally{Marshal.Release(factory);}
 }
 [StructLayout(LayoutKind.Sequential)]struct OpenAdapter {public long Luid;public uint Handle;}
 [StructLayout(LayoutKind.Sequential)]struct QueryInfo {public uint Handle,Type;public IntPtr Data;public uint Size;}
 [DllImport("gdi32.dll")]static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter data);
 [DllImport("gdi32.dll")]static extern int D3DKMTQueryAdapterInfo(ref QueryInfo data);
 [DllImport("gdi32.dll")]static extern int D3DKMTCloseAdapter(ref uint handle);
 static string Address(int bus,int device,int function){
  return bus<0||bus>255||device<0||device>31||function<0||function>7?null:
   bus.ToString("X2")+":"+device.ToString("X2")+"."+function;
 }
 static string Pci(long luid){
  var open=new OpenAdapter{Luid=luid};
  try{
   if(D3DKMTOpenAdapterFromLuid(ref open)!=0)return null;
   try{
    var query=new QueryInfo{Handle=open.Handle,Type=6,Data=Marshal.AllocHGlobal(12),Size=12}; // ADAPTERADDRESS
    try{
     if(D3DKMTQueryAdapterInfo(ref query)!=0)return null;
     return Address(Marshal.ReadInt32(query.Data),Marshal.ReadInt32(query.Data,4),Marshal.ReadInt32(query.Data,8));
    }finally{Marshal.FreeHGlobal(query.Data);}
   }finally{D3DKMTCloseAdapter(ref open.Handle);}
  }catch(EntryPointNotFoundException){return null;}
 }
 [StructLayout(LayoutKind.Sequential)]struct PropertyKey {public Guid Group;public int Property;}
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Locate_DevNode(out uint node,string id,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_DevNode_Property(uint node,ref PropertyKey key,out uint type,out int data,ref int size,uint flags);
 internal static string Pci(string id){
  if(String.IsNullOrEmpty(id)||!id.StartsWith(@"PCI\",StringComparison.OrdinalIgnoreCase))return null;
  uint node,type;
  int size=4,bus,address;
  if(CM_Locate_DevNode(out node,id,0)!=0)return null;
  var key=new PropertyKey{Group=new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),Property=23};
  if(CM_Get_DevNode_Property(node,ref key,out type,out bus,ref size,0)!=0||size!=4)return null;
  key.Property=30;
  if(CM_Get_DevNode_Property(node,ref key,out type,out address,ref size,0)!=0||size!=4)return null;
  return Address(bus,address>>16,address&65535);
 }
 internal static List<GpuSample> Read(List<GpuSample> drivers){
  var cards=new List<GpuSample>();
  Enumerate((ptr,d)=>cards.Add(new GpuSample{Name=d.Name.Trim(),Source="DXGI",Luid=d.Luid,Pci=Pci(d.Luid),
   MemoryTotalBytes=d.Dedicated==UIntPtr.Zero?(ulong?)null:d.Dedicated.ToUInt64()}));
  MatchDrivers(cards,drivers);
  return cards;
 }
 internal static void MatchDrivers(List<GpuSample> cards,List<GpuSample> drivers){
  var separate=new List<GpuSample>();
  foreach(var driver in drivers){
   if(driver.Pci!=null&&drivers.Count(x=>x.Pci==driver.Pci)==1&&cards.Count(x=>x.Pci==driver.Pci)==1)
    cards.First(x=>x.Pci==driver.Pci).Driver=driver.Driver;
   else separate.Add(driver);
  }
  cards.AddRange(separate);
 }
 // Never reuse a mutable live reading as part of the static inventory.
 internal static List<GpuSample> Live(List<GpuSample> cards,List<GpuSample> telemetry){
  var live=new List<GpuSample>();
  foreach(var card in cards){
   GpuSample gpu=null;
   if(card.Luid.HasValue&&telemetry.Count(t=>t.Luid==card.Luid)==1)
    gpu=telemetry.First(t=>t.Luid==card.Luid);
   if(gpu==null&&card.Pci!=null&&cards.Count(c=>c.Pci==card.Pci)==1&&telemetry.Count(t=>t.Pci==card.Pci)==1)
    gpu=telemetry.First(t=>t.Pci==card.Pci);
   if(gpu==null)gpu=new GpuSample{Name=card.Name,Source=card.Source,MemoryTotalBytes=card.MemoryTotalBytes};
   gpu.Driver=card.Driver;gpu.Luid=card.Luid;gpu.Pci=card.Pci;
   live.Add(gpu);
  }
  live.AddRange(telemetry.Except(live));
  return live;
 }
}
}
