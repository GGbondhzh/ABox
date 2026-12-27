using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

namespace AWall {
// Prefer an active fan session, then the explicitly started sensor helper, then existing WMI.
internal static class BoardTelemetry {
 internal sealed class Reading {
  public double? Cpu,Board;
  public string Fans="",Source="等待采样";
  public DateTime Utc;
  public bool Connected;
  public SensorPacket Detail;
 }
 static readonly object gate=new object();
 static Reading last=new Reading();
 static DateTime next;
 static bool busy,local;
 public static double? CpuCelsius(){return Read().Cpu;}
 public static double? BoardCelsius(){return Read().Board;}
 // For background command handlers only. UI code always uses Read() without waiting.
 public static void WaitForSample(){
  if(SensorLink.Active){SensorLink.Request(true);return;}
  lock(gate){
   Read();
   if(busy&&!local&&(DateTime.UtcNow-last.Utc).TotalSeconds>8)Monitor.Wait(gate,1200);
  }
 }
 public static Reading Read(){
  lock(gate){
   var now=DateTime.UtcNow;
   if(!local&&SensorLink.Active){
    var data=SensorLink.Request(false);
    if(data==null)return new Reading{Source="正在连接主板传感器…"};
    return new Reading{Cpu=data.Cpu,Board=data.Board,Fans=data.FormatFans(),Connected=true,Source=data.Source,Detail=data,Utc=now};
   }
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
 public static void Publish(SensorPacket detail,string fans){
  lock(gate)if(local)last=new Reading{Cpu=detail.Cpu,Board=detail.Board,Fans=fans,Source=detail.Source,Detail=detail,Connected=true,Utc=DateTime.UtcNow};
 }
 static Reading Query(){
  var r=new Reading();
  try{
   var packet=new SensorPacket{Source="LibreHardwareMonitor · WMI"};
   var options=new EnumerationOptions{Timeout=TimeSpan.FromSeconds(2),ReturnImmediately=true};
   using(var search=new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
    "SELECT Name,Identifier,SensorType,Value FROM Sensor WHERE SensorType='Temperature' OR SensorType='Fan' OR SensorType='Control'",options))
   using(var rows=search.Get()){
    foreach(ManagementBaseObject item in rows)using(item){
     if(item["Value"]==null)continue;
     double v=Convert.ToDouble(item["Value"]);
     string id=Convert.ToString(item["Identifier"]).ToLowerInvariant();
     string name=Convert.ToString(item["Name"]);
     packet.Add(id,name,v);
    }
   }
   r.Fans=packet.FormatFans();r.Cpu=packet.Cpu;r.Board=packet.Board;r.Detail=packet;
   r.Connected=packet.Available;r.Source=packet.Source;
  }catch(ManagementException ex){
   r.Source=ex.ErrorCode==ManagementStatus.InvalidNamespace||ex.ErrorCode==ManagementStatus.InvalidClass?
     "未检测到 LHM 数据源。可在设置的“启动与监控”中开启主板监控。":"读取 WMI 失败 · "+ex.ErrorCode;
  }catch(Exception ex){r.Source="无法读取 LHM · "+ex.Message;}
  r.Utc=DateTime.UtcNow;
  return r;
 }
}
}
