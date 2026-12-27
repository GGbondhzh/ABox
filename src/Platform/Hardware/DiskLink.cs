using System;
using System.Runtime.InteropServices;

namespace AWall {
// Read the immediate PCI controller only. A more distant bridge can have a different link.
internal static class DiskLink {
 [StructLayout(LayoutKind.Sequential)]
 struct PropertyKey { public Guid Set;public uint Id; }
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
 static extern int CM_Locate_DevNodeW(out uint node,string instance,uint flags);
 [DllImport("cfgmgr32.dll")]
 static extern int CM_Get_Parent(out uint parent,uint node,uint flags);
 [DllImport("cfgmgr32.dll")]
 static extern int CM_Get_DevNode_PropertyW(uint node,ref PropertyKey key,out uint type,out uint value,ref uint length,uint flags);

 static uint ReadProperty(uint node,uint id){
  var key=new PropertyKey{Set=new Guid("3AB22E31-8264-4B4E-9AF5-A8D2D8E33E62"),Id=id};
  uint type,value,length=4;
  return CM_Get_DevNode_PropertyW(node,ref key,out type,out value,ref length,0)==0&&type==7&&length==4?value:0;
 }
 static string Mode(uint speed,uint width){
  return speed>0&&speed<=7&&width>0&&width<=32?"PCIe "+speed+".0 x"+width:null;
 }
 internal static string Read(string instance){
  uint disk,pci;
  if(String.IsNullOrEmpty(instance)||CM_Locate_DevNodeW(out disk,instance,0)!=0||CM_Get_Parent(out pci,disk,0)!=0)return null;
  string current=Mode(ReadProperty(pci,9),ReadProperty(pci,10));
  string maximum=Mode(ReadProperty(pci,11),ReadProperty(pci,12));
  return current==null&&maximum==null?null:(current??"—")+" | "+(maximum??"—");
 }
}
}
