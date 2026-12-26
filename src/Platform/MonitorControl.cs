using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace AWall {
// Acquire and release physical handles within a single operation. Never retain them across a hotplug.
internal static class MonitorControl {
 internal sealed class Reading {
  public int Display;public string Name,Device,Error;
  public int? Brightness;
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct MonitorInfo {
  public int Size;
  public System.Drawing.Rectangle Monitor,Work;
  public uint Flags;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct Physical {
  public IntPtr Handle;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Name;
 }
 delegate bool EnumProc(IntPtr mon,IntPtr dc,IntPtr rc,IntPtr data);
 [DllImport("user32.dll",SetLastError=true)]static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,EnumProc callback,IntPtr data);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetMonitorInfo(IntPtr mon,ref MonitorInfo info);
 [DllImport("dxva2.dll",SetLastError=true)]static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr mon,out uint n);
 [DllImport("dxva2.dll",SetLastError=true)]static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr mon,uint n,[Out] Physical[] result);
 [DllImport("dxva2.dll")]static extern bool DestroyPhysicalMonitors(uint n,Physical[] p);
 [DllImport("dxva2.dll")]static extern bool GetMonitorBrightness(IntPtr mon,out uint low,out uint value,out uint high);
 [DllImport("dxva2.dll",SetLastError=true)]static extern bool SetMonitorBrightness(IntPtr mon,uint value);
 static int busy;
 public static List<Reading> Read(){return Visit(0,null,null);}
 public static Reading Set(int display,int value,string expectedDevice){
  if(display<1||value<0||value>100)throw new ArgumentOutOfRangeException("显示器编号或亮度超出范围");
  var result=Visit(display,value,expectedDevice);
  if(result.Count!=1)throw new InvalidOperationException("显示器已断开，请刷新。");
  if(result[0].Error!=null)throw new InvalidOperationException(result[0].Error);
  return result[0];
 }
 static List<Reading> Visit(int display,int? value,string expectedDevice){
  if(Interlocked.Exchange(ref busy,1)!=0)throw new InvalidOperationException("显示器正在通信，请稍后重试。");
  try{
   var list=new List<Reading>();int index=0;
   var monitors=new List<Tuple<IntPtr,MonitorInfo>>();
   if(!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,delegate(IntPtr h,IntPtr dc,IntPtr rect,IntPtr data){
    var info=new MonitorInfo{Size=Marshal.SizeOf(typeof(MonitorInfo))};
    if(GetMonitorInfo(h,ref info))monitors.Add(Tuple.Create(h,info));return true;
   },IntPtr.Zero))throw new Win32Exception();
   monitors.Sort((a,b)=>StringComparer.Ordinal.Compare(a.Item2.Device,b.Item2.Device));
   foreach(var m in monitors){
    uint n;Physical[] p;
    if(!GetNumberOfPhysicalMonitorsFromHMONITOR(m.Item1,out n)||n==0||n>32||
       !GetPhysicalMonitorsFromHMONITOR(m.Item1,n,p=new Physical[n])){
     index++;
     if(display==0||display==index)list.Add(new Reading{Display=index,Device=m.Item2.Device,Name=m.Item2.Device,Error="无法获取物理显示器。"});
     continue;
    }
    try{
     foreach(var panel in p){
      index++;if(display!=0&&display!=index)continue;
      var r=new Reading{Display=index,Device=m.Item2.Device,Name=panel.Name};list.Add(r);
      if(expectedDevice!=null&&expectedDevice!=r.Device){r.Error="显示器布局已变化，请刷新。";continue;}
      uint min,v,max;
      if(!GetMonitorBrightness(panel.Handle,out min,out v,out max)||min>=max||v<min||v>max){
       r.Error="无法读取亮度，请检查 DDC/CI 设置或连接方式。";continue;
      }
      if(value.HasValue){
       uint target=min+(uint)Math.Round((max-min)*value.Value/100.0);
       if(!SetMonitorBrightness(panel.Handle,target)){r.Error="显示器未接受亮度设置。";continue;}
       if(!GetMonitorBrightness(panel.Handle,out min,out v,out max)||min>=max||v<min||v>max){
        r.Error="亮度指令已发送，无法回读。";continue;
       }
      }
      r.Brightness=(int)Math.Round((v-min)*100.0/(max-min));
     }
    }finally{DestroyPhysicalMonitors(n,p);}
   }
   return list;
  }finally{Interlocked.Exchange(ref busy,0);}
 }
}
}
