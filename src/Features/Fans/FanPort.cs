using System;
using System.Globalization;

namespace AWall {
// MS-7E92 v2.0. Persisted IDs 1..4 must keep their original SYS_FAN meanings.
// The NCT6687DR sensor indices are sparse and differ from MSI Center's IDs.
internal sealed class FanPort {
 public const int Cpu=5,Pump=6;
 public const string SuperIo="/lpc/nct6687dr/0";
 public readonly int Channel;
 public readonly string Name,RpmName,DutyName,RpmId,DutyId;
 FanPort(int channel,string name,int index,string rpm,string duty=null){
  Channel=channel;Name=name;RpmName=rpm;DutyName=duty??rpm;
  RpmId=SuperIo+"/fan/"+index.ToString(CultureInfo.InvariantCulture);
  DutyId=SuperIo+"/control/"+index.ToString(CultureInfo.InvariantCulture);
 }
 public static readonly FanPort[] Ports={
  new FanPort(Cpu,"CPU_FAN1",0,"CPU Fan"),
  new FanPort(Pump,"PUMP_SYS1",1,"Pump Fan #1","Pump Fan"),
  new FanPort(1,"SYS_FAN1",10,"System Fan #1"),
  new FanPort(2,"SYS_FAN2",11,"System Fan #2"),
  new FanPort(3,"SYS_FAN3",12,"System Fan #3"),
  new FanPort(4,"SYS_FAN4",13,"System Fan #4"),
  new FanPort(0,"EZ Conn",3,"EZ-Connect Fan")
 };
 public static bool SupportedBoard(string maker,string model,string version){
  return maker=="Micro-Star International Co., Ltd."&&
         model=="MAG B850M MORTAR MAX WIFI (MS-7E92)"&&version=="2.0";
 }
 public static FanPort Find(int channel){
  return channel>0?Array.Find(Ports,p=>p.Channel==channel):null;
 }
 public int? Rpm(SensorPacket packet){
  int rpm;
  return packet!=null&&packet.Rpm.TryGetValue(RpmName,out rpm)?rpm:(int?)null;
 }
 public double? Duty(SensorPacket packet){
  double duty;
  return packet!=null&&packet.Duty.TryGetValue(DutyName,out duty)?duty:(double?)null;
 }
}
}
