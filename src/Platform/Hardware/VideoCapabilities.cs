using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AWall {
// Only query driver declarations. No decoder, test stream or display surface is created.
internal static class VideoCapabilities {
 [DllImport("d3d11.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
 static extern int D3D11CreateDevice(IntPtr adapter,uint driver,IntPtr soft,uint flags,IntPtr levels,uint count,uint sdk,
  out IntPtr device,out uint level,out IntPtr context);
 [StructLayout(LayoutKind.Sequential)]struct Description {public Guid Profile;public uint Width,Height,Format;}
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate uint Count(IntPtr self);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Profile(IntPtr self,uint index,out Guid profile);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Check(IntPtr self,ref Guid profile,uint format,out int supported);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int Configurations(IntPtr self,ref Description desc,out uint count);
 static T Method<T>(IntPtr self,int slot) where T:class {
  return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self),slot*IntPtr.Size),typeof(T));
 }
 static string Label(Guid profile){
  switch(profile.ToString()){
   case "1b81be68-a0c7-11d3-b984-00c04f2e73c5":return "H.264 VLD";
   case "5b11d51b-2f4c-4452-bcc3-09f2a1160cc0":return "HEVC Main";
   case "107af0e0-ef1a-4d19-aba8-67a163073d13":return "HEVC Main10";
   case "463707f8-a1d0-4585-876d-83aa6d60b89e":return "VP9 Profile 0";
   case "a4c749ef-6ecf-48aa-8448-50a7a1165ff7":return "VP9 Profile 2";
   case "b8be4ccb-cf53-46ba-8d59-d6b8a6da5d2a":return "AV1 Profile 0";
   case "ee27417f-5e28-4e65-beea-1d26b508adc9":return "MPEG-2";
   case "1b81bea3-a0c7-11d3-b984-00c04f2e73c5":return "VC-1";
   default:return profile.ToString();
  }
 }
 public static string Read(uint width,uint height){
  var text=new StringBuilder();
  GraphicsInventory.Enumerate(delegate(IntPtr adapter,string name,long luid){
   text.AppendLine(name+"   ·   LUID "+luid.ToString("X16")+"   ·   "+width+" × "+height);
   IntPtr device=IntPtr.Zero,context=IntPtr.Zero,video=IntPtr.Zero;
   try{
    uint level;
    int hr=D3D11CreateDevice(adapter,0,IntPtr.Zero,0x800,IntPtr.Zero,0,7,out device,out level,out context);
    var iid=new Guid("10ec4d5b-975a-4689-b9e4-d0aac30fe333");
    if(hr<0||(hr=Marshal.QueryInterface(device,ref iid,out video))<0){text.AppendLine("无法查询视频设备 · 0x"+hr.ToString("X"));return;}
    uint count=Method<Count>(video,11)(video);
    if(count==0)text.AppendLine("没有可枚举的解码配置。");
    for(uint i=0;i<Math.Min(256u,count);i++){
     Guid id;if(Method<Profile>(video,12)(video,i,out id)<0)continue;
     text.Append(Label(id));
     foreach(uint format in new uint[]{103,104}){
      int ok;uint n;
      text.Append(format==103?"    NV12 ":"    P010 ");
      var desc=new Description{Profile=id,Width=width,Height=height,Format=format};
      int code=Method<Check>(video,13)(video,ref id,format,out ok);
      if(code<0)text.Append("查询失败");
      else if(ok==0)text.Append("未声明");
      else if(Method<Configurations>(video,14)(video,ref desc,out n)<0)text.Append("查询失败");
      else text.Append(n==0?"无配置":"支持（"+n+" 种配置）");
     }
     text.AppendLine();
    }
   }finally{foreach(var ptr in new[]{video,context,device})if(ptr!=IntPtr.Zero)Marshal.Release(ptr);}
  });
  return text.Length>0?text.ToString():"没有可查询的 DXGI 硬件适配器。";
 }
}
}
