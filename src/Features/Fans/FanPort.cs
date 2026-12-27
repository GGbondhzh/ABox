using System;
using System.Globalization;

namespace AWall {
// Persisted IDs 1..4 are SYS/CHA, 5 is CPU, 6 is pump, 7..9 are SYS/CHA 5..7.
// A sensor's LHM index is local to the board and never comes from the pipe.
internal sealed class FanPort {
 public const int Cpu=5,Pump=6,Last=9;
 public readonly int Channel;
 public readonly string Name,RpmName,DutyName,RpmId,DutyId;
 internal FanPort(string chip,int channel,string name,int index,string rpm,string duty=null){
  Channel=channel;Name=name;RpmName=rpm;DutyName=duty??rpm;
  RpmId=chip+"/fan/"+index.ToString(CultureInfo.InvariantCulture);
  DutyId=chip+"/control/"+index.ToString(CultureInfo.InvariantCulture);
 }
 public static bool ValidChannel(int channel){return channel>=1&&channel<=Last;}
 public int? Rpm(SensorPacket packet){
  int rpm;
  return packet!=null&&packet.Rpm.TryGetValue(RpmName,out rpm)?rpm:(int?)null;
 }
 public double? Duty(SensorPacket packet){
  double duty;
  return packet!=null&&packet.Duty.TryGetValue(DutyName,out duty)?duty:(double?)null;
 }
}

// Match the board-specific names and indices from the pinned LHM SuperIOHardware.
// Optional/mirrored outputs are for display only. Never infer a pump from its RPM.
internal sealed class FanLayout {
 internal readonly FanPort[] Ports;
 internal readonly string Chip,SuperIo,CpuId,CpuName;
 internal static readonly FanLayout Current=For(ControlBoard.Current);
 internal static readonly FanLayout Mortar=Msi(4);
 internal bool Mismatch(SensorPacket data){
  return data!=null&&data.FanController!=null&&data.FanController!=SuperIo;
 }
 internal FanPort Find(int channel){return channel>0?Array.Find(Ports,p=>p.Channel==channel):null;}
 FanLayout(string chip,int temperature,string cpuName,FanPort[] ports){
  Chip=chip;SuperIo=Path(chip);CpuName=cpuName;Ports=ports;
  CpuId=SuperIo+"/temperature/"+temperature.ToString(CultureInfo.InvariantCulture);
 }
 static string Path(string chip){return "/lpc/"+chip.ToLowerInvariant()+"/0";}
 static int CaseId(int number){return number<=4?number:number+2;}
 static FanLayout Msi(int count){
  const string chip="NCT6687DR";
  string path=Path(chip);
  var ports=new FanPort[count+3];
  ports[0]=new FanPort(path,FanPort.Cpu,"CPU_FAN1",0,"CPU Fan");
  ports[1]=new FanPort(path,FanPort.Pump,"PUMP_SYS1",1,"Pump Fan #1","Pump Fan");
  for(int i=1;i<=count;i++)ports[i+1]=new FanPort(path,CaseId(i),"SYS_FAN"+i,i==7?9:i+9,"System Fan #"+i);
  ports[count+2]=new FanPort(path,0,"EZ Conn",3,"EZ-Connect Fan");
  return new FanLayout(chip,0,"CPU Core",ports);
 }
 static FanLayout Asus(string chip,int temperature,int cpu,int pump,int[] chassis,
                       int auxiliary=-1,string auxiliaryName="CPU Optional Fan",string single=null,string cpuName="CPU Fan"){
  string path=Path(chip);
  var ports=new FanPort[chassis.Length+(auxiliary<0?2:3)];
  ports[0]=new FanPort(path,FanPort.Cpu,"CPU_FAN",cpu,cpuName);
  ports[1]=new FanPort(path,FanPort.Pump,"AIO_PUMP",pump,"AIO Pump");
  for(int i=0;i<chassis.Length;i++)
   ports[i+2]=new FanPort(path,CaseId(i+1),"CHA_FAN"+(i+1),chassis[i],single??"Chassis Fan #"+(i+1));
  if(auxiliary>=0)ports[ports.Length-1]=new FanPort(path,0,auxiliaryName.StartsWith("CPU")?"CPU_OPT":
   auxiliaryName.StartsWith("Water")?"W_PUMP":"辅助风扇",auxiliary,auxiliaryName);
  return new FanLayout(chip,temperature,"CPU",ports);
 }
 internal static FanLayout For(ControlBoard board){
  if(board.Msi){
   // Keep the original seven headers on MS-7E92. Other MSI boards must also
   // expose the DR controller and matching named sensor pairs at run time.
   if(board.MsiCode=="7E92"||board.MsiCode=="7E61")return Msi(4);
   if(board.Product=="MPG X870E CARBON WIFI (MS-7E49)"||board.MsiCode=="7E48")return Msi(7);
   return Msi(6);
  }
  if(!board.Asus)return null;
  const string newer="NCT6701D";
  switch(board.Product){
   case "PRIME B650-PLUS":return Asus("NCT6799D",22,1,5,new[]{0,2,3},4);
   case "PROART B760-CREATOR D4":return Asus("NCT6798D",1,1,6,new[]{0,2,3,4},5);
   case "ROG MAXIMUS Z790 DARK HERO":return Asus("NCT6798D",22,1,6,new[]{0,2,3,4},5,"Water Pump");
   case "PRIME X870-P":return Asus(newer,22,1,6,new[]{0,2,3,5},4,"CPU_OPT");
   case "ROG STRIX X870E-E GAMING WIFI":
   case "ROG STRIX X870E-E GAMING WIFI7 R2":return Asus(newer,22,1,6,new[]{0,2,3,4,5});
   case "ROG STRIX X870-I GAMING WIFI":return Asus(newer,22,1,6,new[]{0},5,"Chipset / Disk","Chassis","CPU");
   case "ROG CROSSHAIR X870E HERO":return Asus(newer,22,1,6,new[]{0,2,3,4},5,"Water Pump");
   case "TUF GAMING X870-PRO WIFI7 W NEO":return Asus(newer,21,1,6,new[]{0,2,3,4},5,"Water Pump+");
   case "ROG STRIX B850-A GAMING WIFI":
   case "TUF GAMING B850-BTF WIFI W":return Asus(newer,21,0,6,new[]{2,3,4,5},1);
   case "ROG STRIX B850-E GAMING WIFI":return Asus(newer,21,1,6,new[]{0,2,3,4,5});
   case "ROG STRIX B850-I GAMING WIFI":return Asus(newer,22,1,6,new[]{0},5,"Extra Flow Fan","Chassis Fan");
   case "TUF GAMING B850M-PLUS II":return Asus(newer,22,1,5,new[]{0,2,3},4);
   default:return null;
  }
 }
}
}
