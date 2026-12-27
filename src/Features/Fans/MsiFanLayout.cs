using System.Collections.Generic;

namespace AWall {
internal sealed partial class FanLayout {
 // MSI enumerates board connectors before reading the tachometers. Keep that
 // inventory separate from the chip's PWM capacity and the current RPM values.
 static FanLayout MsiModel(ControlBoard board){
  // Older 6687D layouts use different sensor names and indices. These
  // products also cover boards where the generic board ID has several variants.
  switch(board.Product){
   case "B550-A PRO (MS-7C56)":return MsiD(6,cpu:"CPU Core");
   case "MAG B650 TOMAHAWK WIFI (MS-7D75)":return MsiD(6);
   case "B650 GAMING PLUS WIFI (MS-7E26)":return MsiD(4);
   case "B650M GAMING PLUS WIFI (MS-7E24)":return MsiD(3,pump:"CPU Pump Fan");
   case "MEG Z790 GODLIKE MAX (MS-7D85)":return MsiD(6,pump:"Pump Fan #1",godlike:true);
  }
  switch(board.MsiCode){
   // On these boards the first digit of the PCB revision changes the inventory.
   case "7E41":case "7E42":case "7E57":case "7E77":case "7E82":
    string version=board.Version;
    if(version.Length==0||version[0]<'1'||version[0]>'9'||(version.Length>1&&version[1]!='.'))return null;
    int pcb=version[0]-'0';
    if(board.MsiCode=="7E82")return MsiDr(pcb>2?3:2);
    if(board.MsiCode=="7E77")return MsiDr(3,ez:pcb==1);
    return MsiDr(board.MsiCode=="7E42"?3:4,ez:pcb!=1);

   case "7E74":case "7E76":case "7F02":case "7F03":return MsiDr(2,pumps:0);
   case "7E43":case "7E65":case "7E95":return MsiDr(1);
   case "7E50":case "7E79":return MsiDr(1,ez:true,chipset:true);
   case "7E33":return MsiDr(1,ez:true,mos:true);
   case "7E68":case "7F01":return MsiDr(2);
   case "7E69":case "7E71":case "7E78":case "7F10":return MsiDr(3);
   case "7E66":case "7E81":case "7E87":case "7E88":case "7E90":case "7F04":
    return MsiDr(3,ez:true);
   case "7E54":case "7E58":case "7E93":case "7E97":return MsiDr(4);
   case "7E40":case "7E56":case "7E61":case "7E63":case "7E75":
   case "7E80":case "7E83":case "7E89":case "7E91":case "7E92":
    return MsiDr(4,ez:true);
   case "7E17":case "7E34":case "7E39":case "7E49":return MsiDr(5,ez:true);
   case "7E19":case "7E32":case "7E47":case "7E51":case "7E53":case "7E59":
   case "7E62":case "7E67":case "7E70":case "7E84":case "7E86":case "7E98":
    return MsiDr(6,ez:true);

   // W_FLOW is a flow meter, never a fan or a PWM target.
   case "7E20":return MsiDr(4,ez:true,pumps:2);
   case "7E22":case "7E73":case "7E85":return MsiDr(5,ez:true,pumps:2);
   case "7E21":case "7E48":return MsiDr(7,ez:true,pumps:2,sys7Sensor:board.MsiCode=="7E48");
   case "7E94":case "7F05":case "7F16":return MsiDr(4,ez:true,sysX:true);
   case "7E99":case "7F23":return MsiDr(4,ez:true,sysX:true,mos:true);
   case "7F06":case "7F09":return MsiDr(3,ez:true,pumps:2,sysX:true,mos:true);
   case "7F08":return MsiDr(6,ez:true,pumps:2,sysX:true,mos:true);
   case "7F11":case "7F14":return MsiDr(3,ez:true,sysX:true);
   case "7F15":return MsiDr(2,ez:true,sysX:true,mos:true);
   case "7F18":case "7F22":return MsiDr(2,sysX:true);
   case "7F20":return MsiDr(2,ez:true,sysX:true);

   default:return null;
  }
 }

 static FanLayout MsiD(int systems,string cpu="CPU",string pump="Pump Fan",bool godlike=false){
  const string chip="NCT6687D";
  string path=Path(chip);
  var ports=new List<FanPort>{
   new FanPort(path,FanPort.Cpu,"CPU_FAN1",0,"CPU Fan"),
   new FanPort(path,FanPort.Pump,"PUMP_FAN1",1,pump)
  };
  if(godlike)ports.Add(new FanPort(path,0,"PUMP_FAN2",8,"Pump Fan #2"));
  for(int n=1;n<=systems;n++)
   ports.Add(new FanPort(path,CaseId(n),"SYS_FAN"+n,n+1,"System Fan #"+n));
  if(godlike)ports.Add(new FanPort(path,0,"SYS_FAN7",16,"System Fan #7"));
  return new FanLayout(chip,0,cpu,ports.ToArray());
 }

 static FanLayout MsiDr(int systems,bool ez=false,int pumps=1,bool chipset=false,bool sysX=false,bool mos=false,bool sys7Sensor=false){
  const string chip="NCT6687DR";
  string path=Path(chip);
  var ports=new List<FanPort>{new FanPort(path,FanPort.Cpu,"CPU_FAN1",0,"CPU Fan")};
  if(pumps>0)ports.Add(new FanPort(path,FanPort.Pump,"PUMP_SYS1",1,"Pump Fan #1","Pump Fan"));
  if(pumps==2)ports.Add(new FanPort("PUMP_SYS2"));
  for(int n=1;n<=systems;n++)
   ports.Add(n==7&&!sys7Sensor?new FanPort("SYS_FAN7"):
    new FanPort(path,CaseId(n),"SYS_FAN"+n,n==7?9:n+9,"System Fan #"+n));
  if(sysX)ports.Add(new FanPort("SYS_FANX1"));
  if(chipset)ports.Add(new FanPort(path,0,"CHIPSET_FAN",2,"Chipset Fan"));
  if(mos)ports.Add(new FanPort("MOS_FAN"));
  if(ez)ports.Add(new FanPort(path,0,"EZ Conn",3,"EZ-Connect Fan"));
  return new FanLayout(chip,0,"CPU Core",ports.ToArray());
 }
}
}
