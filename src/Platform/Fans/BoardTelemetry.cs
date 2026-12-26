using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

namespace AWall {
// Observe an existing LibreHardwareMonitor provider. Never open its driver here.
internal static class BoardTelemetry {
 internal sealed class Reading {
  public double? Cpu,Board;
  public string Fans="",Source="等待采样";
  public DateTime Utc;
  public bool Connected;
 }
 static readonly object gate=new object();
 static Reading last=new Reading();
 static DateTime next;
 static bool busy,local;
 public static double? CpuCelsius(){return Read().Cpu;}
 public static double? BoardCelsius(){return Read().Board;}
 // For background command handlers only. UI code always uses Read() without waiting.
 public static void WaitForSample(){
  lock(gate){
   Read();
   if(busy&&!local&&(DateTime.UtcNow-last.Utc).TotalSeconds>8)Monitor.Wait(gate,1200);
  }
 }
 public static Reading Read(){
  lock(gate){
   var now=DateTime.UtcNow;
   if(!local&&!busy&&now>=next){
    busy=true;
    ThreadPool.QueueUserWorkItem(delegate{
     var value=Query();
     lock(gate){
      busy=false;
      if(!local){last=value;next=value.Utc.AddSeconds(value.Connected?1:5);}
      Monitor.PulseAll(gate);
     }
    });
   }
   var age=(now-last.Utc).TotalSeconds;
   return age<0||age>8?new Reading{Source=local?"正在验证控制器…":"正在查找 LHM 传感器…"}:last;
  }
 }
 public static void Session(bool active){
  lock(gate){local=active;last=new Reading();next=DateTime.MinValue;}
 }
 public static void Publish(double cpu,double? board,string fans){
  lock(gate)if(local)last=new Reading{Cpu=cpu,Board=board,Fans=fans,Source="LHM · 本地助手",Connected=true,Utc=DateTime.UtcNow};
 }
 static Reading Query(){
  var r=new Reading();
  try{
   var fans=new List<string>();
   var options=new EnumerationOptions{Timeout=TimeSpan.FromSeconds(2),ReturnImmediately=true};
   using(var search=new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
    "SELECT Name,Identifier,SensorType,Value FROM Sensor WHERE SensorType='Temperature' OR SensorType='Fan'",options))
   using(var rows=search.Get()){
    foreach(ManagementBaseObject item in rows)using(item){
     if(item["Value"]==null)continue;
     double v=Convert.ToDouble(item["Value"]);
     string id=Convert.ToString(item["Identifier"]).ToLowerInvariant();
     string name=Convert.ToString(item["Name"]);
     if(item["SensorType"].ToString()=="Fan"){
      if(id.StartsWith("/lpc/")&&v>0&&v<50000&&fans.Count<10)fans.Add(name+"  "+v.ToString("0")+" RPM");
      continue;
     }
     if(!(v>0&&v<130))continue;
     string key=name.ToLowerInvariant();
     if(id.StartsWith("/lpc/")){
      if(key=="system"||key=="motherboard")r.Board=v;
      if(key=="cpu"||key=="cpu core")r.Cpu=Math.Max(v,r.Cpu??0);
     }else if((id.StartsWith("/amdcpu/")||id.StartsWith("/intelcpu/"))&&
              (key.Contains("tctl")||key.Contains("package")||key.Contains("tdie")))r.Cpu=Math.Max(v,r.Cpu??0);
    }
   }
   r.Fans=String.Join("    ·    ",fans);
   r.Connected=true;r.Source="LibreHardwareMonitor · WMI";
  }catch(ManagementException ex){
   r.Source=ex.ErrorCode==ManagementStatus.InvalidNamespace||ex.ErrorCode==ManagementStatus.InvalidClass?
     "未检测到 LHM 的 WMI 数据源。可打开 LibreHardwareMonitor 只查看读数。":"读取 WMI 失败 · "+ex.ErrorCode;
  }catch(Exception ex){r.Source="无法读取 LHM · "+ex.Message;}
  r.Utc=DateTime.UtcNow;
  return r;
 }
}
}
