using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading.Tasks;

namespace AWall {
internal sealed class FrameCapture : IDisposable {
 readonly MemoryMappedFile map;
 readonly MemoryMappedViewAccessor view;
 volatile string status="等待授权";
 int heartbeat;
 public FrameCapture(int pid,long ticks){
  string key=Guid.NewGuid().ToString("N");
  map=MemoryMappedFile.CreateNew("ABoxFrames"+key,24);
  view=map.CreateViewAccessor();view.Write(0,1);
  Task.Run(delegate{
   try{
    string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ABox.Frames.exe");
    using(var host=Process.Start(new ProcessStartInfo(path,key+" "+pid+" "+ticks){UseShellExecute=true,Verb="runas"})){
     status="等待游戏画面";host.WaitForExit();
     status=host.ExitCode==2?"组件校验失败":"采集已停止";
    }
   }catch(System.ComponentModel.Win32Exception ex){status=ex.NativeErrorCode==1223?"未授权":"无法启动采集";}
   catch(Exception){status="采集不可用";}
  });
 }
 public void Pulse(){lock(this)if(!disposed)view.Write(4,++heartbeat);}
 public double? Interval {
  get{lock(this){
   if(disposed)return null;
   long stamp=view.ReadInt64(16);
   double ms=view.ReadDouble(8);
   return stamp>0&&Stopwatch.GetTimestamp()-stamp<3*Stopwatch.Frequency&&ms>0&&ms<=60000?ms:(double?)null;
  }}
 }
 public string Display {
  get{
   var ms=Interval;
   return ms.HasValue?String.Format("{0:0.#} FPS   {1:0.0} ms",1000/ms.Value,ms.Value):"FPS · "+status;
  }
 }
 bool disposed;
 public void Dispose(){
  lock(this){
   if(disposed)return;
   disposed=true;view.Write(0,0);view.Dispose();map.Dispose();
  }
 }
}
}
