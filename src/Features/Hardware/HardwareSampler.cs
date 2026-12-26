using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AWall {
// UI, CLI and the fan page share one worker and one cache. No timer or monitoring thread lives here.
internal static class HardwareSampler {
 const int Capacity=31;
 static readonly object gate=new object();
 static readonly Queue<HardwareSample> samples=new Queue<HardwareSample>();
 static readonly SystemSensors sensors=new SystemSensors();
 static HardwareSample latest;
 static DateTime completed;
 static bool busy;
 static string error;
 public static event Action Changed;
 public static void InvalidateInventory(){sensors.Invalidate();}
 public static string LastError {get{lock(gate)return error;}}
 static bool Fresh(int seconds){
  double age=(DateTime.UtcNow-completed).TotalSeconds;
  return age>=0&&age<seconds;
 }
 public static HardwareSample Current {get{lock(gate)return Fresh(8)?latest:null;}}
 public static HardwareSample[] History(){lock(gate)return samples.ToArray();}
 public static double? LastGpuTemperature {
  get{var s=Current;return s==null?null:s.Gpus.Select(g=>g.Celsius).FirstOrDefault(v=>v.HasValue);}
 }
 public static double? LastGpuFanRpm {
  get{var s=Current;return s==null?null:s.Gpus.SelectMany(g=>g.Fans).Select(f=>f.Rpm).FirstOrDefault(v=>v.HasValue);}
 }
 // Called only by command pipe workers, before invoking the UI. Concurrent clients
 // wait on the same sample and never schedule persistent monitoring.
 public static void WaitForCommand(string name){
  if(String.Equals(name,"fan.status",StringComparison.OrdinalIgnoreCase)){
   BoardTelemetry.WaitForSample();
   return;
  }
  if(!String.Equals(name,"hardware.status",StringComparison.OrdinalIgnoreCase)&&
     !String.Equals(name,"hardware.temperature",StringComparison.OrdinalIgnoreCase)&&
     !String.Equals(name,"hardware.history",StringComparison.OrdinalIgnoreCase))return;
  lock(gate){
   if(latest!=null&&Fresh(2))return;
   Request();
   if(busy)Monitor.Wait(gate,2000);
  }
 }
 public static void Request(){
  lock(gate){
   if(busy||Fresh(1))return;
   busy=true;
  }
  ThreadPool.QueueUserWorkItem(delegate{
   HardwareSample result=null;string message=null;
   try{result=sensors.Read();}
   catch(Exception e){message="硬件采样暂不可用（"+e.GetType().Name+"）";}
   lock(gate){
    var now=DateTime.UtcNow;
    if(!Fresh(8))samples.Clear();
    if(result!=null){
     if(samples.Count>=Capacity)samples.Dequeue();
     samples.Enqueue(result);
    }
    latest=result;completed=now;error=message;busy=false;
    Monitor.PulseAll(gate);
   }
   var changed=Changed;
   if(changed!=null)changed();
  });
 }
 public static double? GpuLoad(HardwareSample s){return s.Gpus.Select(g=>g.Utilization).FirstOrDefault(v=>v.HasValue);}
 public static double? HottestDisk(HardwareSample s){return s.Disks.Select(d=>d.Celsius).Max();}
 public static string Value(double? value,string suffix){
  return value.HasValue?value.Value.ToString("0.#")+suffix:"—";
 }
 public static string Percent(double? value){return Value(value,"%");}
 public static string Celsius(double? value){return Value(value," °C");}
 public static string GiB(double? bytes){return Value(bytes/1073741824.0," GiB");}
 public static CommandResult Status(string mode){
  var s=Current;
  if(s==null){
   Request();
   string failure=LastError;
   return failure!=null?CommandResult.Fail(failure):CommandResult.Success("正在采样，请稍后再查。",new {Sampling=true});
  }
  if(mode=="history"){
   var points=History().Select(p=>new {p.CapturedUtc,p.CpuPercent,p.MemoryPercent,GpuPercent=GpuLoad(p),
    p.CpuCelsius,p.BoardCelsius,GpuCelsius=p.Gpus.Select(g=>g.Celsius).FirstOrDefault(t=>t.HasValue),DiskMaxCelsius=HottestDisk(p)}).ToArray();
   return CommandResult.Success("最近 "+points.Length+" 次采样。",points);
  }
  if(mode=="temperature"){
   return CommandResult.Success("CPU "+Celsius(s.CpuCelsius)+"，主板 "+Celsius(s.BoardCelsius)+
    "，显卡 "+Celsius(s.Gpus.Select(g=>g.Celsius).FirstOrDefault(t=>t.HasValue))+"，硬盘最高 "+Celsius(HottestDisk(s)),
    new {s.CapturedUtc,s.CpuCelsius,s.BoardCelsius,Gpus=s.Gpus.Select(g=>new {g.Name,g.Celsius}).ToArray(),
     Disks=s.Disks.Select(d=>new {d.Index,d.Name,d.Celsius}).ToArray()});
  }
  return CommandResult.Success("CPU "+Percent(s.CpuPercent)+"，内存 "+Percent(s.MemoryPercent)+
   "，GPU "+Percent(GpuLoad(s))+"，硬盘最高 "+Celsius(HottestDisk(s)),s);
 }
}
}
