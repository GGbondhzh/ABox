using System;
using System.Collections.Generic;
using System.Globalization;

namespace AWall {
// Persisted IDs 1..4 are SYS/CHA, 5 is CPU, 6 is pump, 7..9 are SYS/CHA 5..7.
// A sensor's LHM index is local to the board and never comes from the pipe.
internal sealed class FanPort {
 // On Gigabyte, 10/11 are pump roles for SYS5/6. CPU_OPT has its own
 // fan and pump roles. Never reuse a confirmation for a different role.
 public const int Cpu=5,Pump=6,Pump5=10,Pump6=11,OptFan=12,OptPump=13,Last=OptPump;
 public readonly int Channel,FanChannel;
 public readonly string Name,RpmName,DutyName,RpmId,DutyId,Controller;
 public bool Hybrid {get{return FanChannel>0;}}
 public bool Matches(int channel){return channel>0&&(channel==Channel||channel==FanChannel);}
 public static bool IsPump(int channel){return channel==Pump||channel==Pump5||channel==Pump6||channel==OptPump;}
 public static bool IsCpu(int channel){return channel==Cpu||channel==OptFan;}
 internal FanPort(string chip,int channel,string name,int index,string rpm,string duty=null,int fanChannel=0){
  Controller=chip;Channel=channel;FanChannel=fanChannel;Name=name;RpmName=rpm;DutyName=duty??rpm;
  RpmId=chip+"/fan/"+index.ToString(CultureInfo.InvariantCulture);
  DutyId=chip+"/control/"+index.ToString(CultureInfo.InvariantCulture);
 }
 public static bool ValidChannel(int channel){return channel>=1&&channel<=Last;}
 bool HasSensor(SensorPacket packet,string key,string id){
  if(packet==null)return false;
  if(packet.FanIds==null||packet.FanIds.Count==0)return FanLayout.LegacyMsiReader(packet,Controller);
  string actual;
  return packet.FanIds.TryGetValue(key,out actual)&&id==actual;
 }
 public int? Rpm(SensorPacket packet){
  int rpm;
  return HasSensor(packet,"f:"+RpmName,RpmId)&&packet.Rpm.TryGetValue(RpmName,out rpm)?rpm:(int?)null;
 }
 public double? Duty(SensorPacket packet){
  double duty;
  return HasSensor(packet,"d:"+DutyName,DutyId)&&packet.Duty.TryGetValue(DutyName,out duty)?duty:(double?)null;
 }
}

// Match the board-specific names and indices from the pinned LHM SuperIOHardware.
// Optional/mirrored outputs are for display only. Never infer a pump from its RPM.
internal sealed class FanLayout {
 internal readonly FanPort[] Ports;
 internal readonly string Chip,SuperIo,CpuId,CpuName,Secondary;
 internal bool Ite{get{return Chip=="IT8689E"||Chip=="IT8696E";}}
 internal static readonly FanLayout Current=For(ControlBoard.Current);
 internal static readonly FanLayout Mortar=Msi(4);
 // Old installed MSI readers exposed names only. The control worker always
 // checks fresh device identifiers independently before using an output.
 internal static bool LegacyMsiReader(SensorPacket data,string controller){
  return data.FromInstalledReader&&controller==Mortar.SuperIo&&(data.FanController==null||data.FanController==controller);
 }
 internal bool Mismatch(SensorPacket data){
  if(data==null)return false;
  if(data.FanIds==null||data.FanIds.Count==0)return (data.Rpm.Count>0||data.Duty.Count>0)&&!LegacyMsiReader(data,SuperIo);
  if(data.FanController==SuperIo)return false;
  if(Secondary==null||data.FanController!="multiple")return true;
  bool primary=false,secondary=false;
  foreach(string id in data.FanIds.Values){
   if(String.IsNullOrEmpty(id))return true;
   if(id.StartsWith(SuperIo+"/",StringComparison.Ordinal))primary=true;
   else if(id.StartsWith(Secondary+"/",StringComparison.Ordinal))secondary=true;
   else return true;
  }
  return !primary||!secondary;
 }
 internal FanPort Find(int channel){return Array.Find(Ports,p=>p.Matches(channel));}
 FanLayout(string chip,int temperature,string cpuName,FanPort[] ports,string secondary=null){
  Chip=chip;SuperIo=Path(chip);CpuName=cpuName;Ports=ports;Secondary=secondary;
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
 // LHM c1b6a53, SuperIOHardware.GetIteConfigurationsB/C for IT86xx / IT87952E.
 // The extra controller has its own index namespace and no CPU temperature.
 static FanLayout Gigabyte(string chip,int sys,int opt=-1,int pump=-1,bool dual=false,bool shifted=false){
  string path=Path(chip),extra=dual?Path("IT87952E"):null;
  var ports=new List<FanPort>{new FanPort(path,FanPort.Cpu,"CPU_FAN",0,"CPU Fan")};
  if(opt>=0)ports.Add(new FanPort(path,FanPort.OptPump,"CPU_OPT",opt,"CPU Optional Fan",fanChannel:FanPort.OptFan));
  for(int n=1;n<=sys;n++)ports.Add(new FanPort(path,n,"SYS_FAN"+n,shifted?n+1:n,"System Fan #"+n));
  if(pump>=0)ports.Add(new FanPort(path,FanPort.Pump,"SYS_FAN"+(sys+1)+"_PUMP",pump,
   "System Fan #"+(sys+1)+" / Pump",fanChannel:sys+1));
  if(dual){
   ports.Add(new FanPort(extra,4,"SYS_FAN4",2,"System Fan #4"));
   ports.Add(new FanPort(extra,FanPort.Pump5,"SYS_FAN5_PUMP",0,"System Fan #5 / Pump",fanChannel:CaseId(5)));
   ports.Add(new FanPort(extra,FanPort.Pump6,"SYS_FAN6_PUMP",1,"System Fan #6 / Pump",fanChannel:CaseId(6)));
  }
  return new FanLayout(chip,shifted?0:2,"CPU",ports.ToArray(),extra);
 }
 static FanLayout GigabyteModel(string product){
  const string main="IT8689E",newer="IT8696E";
  switch(product){
   case "B560M AORUS ELITE":case "B560M AORUS PRO":case "B560M AORUS PRO AX":case "B560I AORUS PRO AX":
   case "B650 EAGLE AX":case "X670 AORUS ELITE AX":case "X670E AORUS XTREME":
    return Gigabyte(main,3,opt:4);
   case "B650I AX":return Gigabyte(main,2);
   case "B650 AORUS ELITE":case "B650 AORUS ELITE AX":case "B650 AORUS ELITE V2":case "B650 AORUS ELITE AX V2":
   case "B650 AORUS ELITE AX ICE":case "B650 GAMING X AX":case "B650E AORUS ELITE AX ICE":
   case "B650M AORUS PRO":case "B650M AORUS PRO AX":case "B650M AORUS ELITE":case "B650M AORUS ELITE AX":
   case "Z790 GAMING X":case "Z790 GAMING X AX":return Gigabyte(main,3,opt:5,pump:4);
   case "Z690 GAMING X DDR4":return Gigabyte(main,3,opt:4,pump:5);
   case "B660 DS3H DDR4":case "B660 DS3H DDR4-Y1":case "B660 DS3H AC DDR4":case "B660 DS3H AC DDR4-Y1":
   case "Z790 UD":case "Z790 UD AC":case "Z690 AORUS ULTRA":return Gigabyte(main,2,opt:4,pump:3);
   case "B660M DS3H AX DDR4":return Gigabyte(main,3,shifted:true);
   case "Z790 AORUS PRO X":case "Z790 AORUS PRO X WIFI7":case "Z690 AORUS PRO":case "Z690 AORUS MASTER":
    return Gigabyte(main,2,opt:4,pump:3,dual:true);
   case "X870 AORUS ELITE WIFI7":case "X870 AORUS ELITE WIFI7 ICE":
   case "X870E AORUS PRO":case "X870E AORUS PRO ICE":case "X870E AORUS XTREME AI TOP":
    return Gigabyte(newer,3,opt:4,dual:true);
   default:return null;
  }
 }
 internal static FanLayout For(ControlBoard board){
  if(board.Gigabyte)return GigabyteModel(board.Product);
  if(board.Msi){
   // Keep the original seven headers on MS-7E92. Other MSI boards must also
   // expose the DR controller and matching named sensor pairs at run time.
   if(board.MsiCode=="7E92"||board.MsiCode=="7E61")return Msi(4);
   if(board.Product=="MPG X870E CARBON WIFI (MS-7E49)"||board.MsiCode=="7E48")return Msi(7);
   return Msi(6);
  }
  return board.Asus?AsusModel(board.Product):null;
 }
 static FanLayout AsusModel(string product){
  const string newer="NCT6701D";
  switch(product){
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
