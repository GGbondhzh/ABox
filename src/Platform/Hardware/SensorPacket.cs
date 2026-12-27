using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AWall {
// Only measurements cross the process boundary. A missing value and a stopped fan differ.
internal sealed class SensorPacket {
 public string Source=null,Error=null,PackageLabel,FanController;
 public double? Package,Core,Board;
 public Dictionary<string,int> Rpm=new Dictionary<string,int>();
 public Dictionary<string,double> Duty=new Dictionary<string,double>();
 // Old readers provide names only. New readers also preserve chip and index
 // so two Super I/O controllers cannot impersonate one another by label.
 public Dictionary<string,string> FanIds=new Dictionary<string,string>();
 public bool HasFanId(string key,string id){
  string actual;
  return FanIds==null||FanIds.Count==0||(FanIds.TryGetValue(key,out actual)&&id==actual);
 }
 public double? Cpu {get{return Package??Core;}}
 public string CpuLabel {get{return Package.HasValue?PackageLabel:Core.HasValue?"主板 CPU Core":null;}}
 public string FormatFans(){
  return String.Join("    ·    ",Rpm.Select(x=>x.Key+"  "+x.Value.ToString(CultureInfo.InvariantCulture)+" RPM"));
 }
 static string Port(string key){
  if(key.StartsWith("System Fan #",StringComparison.Ordinal))return "SYS_FAN"+key.Substring(12);
  if(key.StartsWith("Pump Fan #",StringComparison.Ordinal))return "PUMP_FAN"+key.Substring(10);
  if(key=="CPU Fan")return "CPU_FAN";
  return key;
 }
 public string FanSummary(bool percentages){
  return String.Join("     ",Rpm.Where(x=>x.Value>0).Select(x=>{
   double duty;
   return Port(x.Key)+"  "+x.Value+" RPM"+(percentages&&Duty.TryGetValue(x.Key,out duty)?" ("+duty.ToString("0.#")+"%)":"");
  }));
 }
 public string ZeroChannels(){
  return String.Join("、",Rpm.Where(x=>x.Value==0).Select(x=>Port(x.Key)));
 }
 public bool Available {get{return Cpu.HasValue||Board.HasValue||Rpm.Count!=0;}}
 // Tctl can include a fan-control offset. Never choose the highest value across
 // different sensor types or treat an individual CCD as package temperature.
 static int Priority(string label){
  switch((label??"").ToLowerInvariant()){
   case "core (tctl/tdie)":case "cpu (tctl/tdie)":case "tctl/tdie":return 4;
   case "core (tdie)":case "cpu (tdie)":case "tdie":return 3;
   case "cpu package":return 2;
   case "core (tctl)":case "cpu (tctl)":case "tctl":return 1;
   default:return 0;
  }
 }
 public void Add(string id,string name,double value){
  if(double.IsNaN(value)||double.IsInfinity(value)||String.IsNullOrEmpty(id))return;
  id=id.ToLowerInvariant();
  name=(name??"").Trim();
  if(name.Length==0||name.Length>64||name.Any(Char.IsControl))return;
  string key=name.ToLowerInvariant();
  // Reject missing/overflow readings, including the common 0x7F sentinel.
  bool temperature=id.Contains("/temperature/")&&value>0&&value<=125;
  if(id.StartsWith("/amdcpu/")||id.StartsWith("/intelcpu/")){
   if(!temperature)return;
   int rank=Priority(key);
   if(rank==0||(id.StartsWith("/intelcpu/")&&key!="cpu package"))return;
   int previous=Priority(PackageLabel);
   if(!Package.HasValue||rank>previous||(rank==previous&&value>Package.Value)){
    Package=value;PackageLabel=name;
   }
   return;
  }
  if(!id.StartsWith("/lpc/"))return;
  if(temperature){
   // NCT6687DR: temperature/2 is VRM MOS and /3 is the chipset.
   bool dr=id.StartsWith("/lpc/nct6687dr/");
   if((key=="cpu core"||key=="cpu")&&(!dr||id.EndsWith("/temperature/0")))Core=value;
   else if((key=="system"||key=="motherboard"||key=="system #1")&&(!dr||id.EndsWith("/temperature/1")))Board=value;
   return;
  }
  // Older read-only services omit this field. Never label merged controllers
  // as the ports of one board just because their fan names are identical.
  int suffix=id.IndexOf("/fan/",StringComparison.Ordinal);
  if(suffix<0)suffix=id.IndexOf("/control/",StringComparison.Ordinal);
  if(suffix<0)return;
  string controller=id.Substring(0,suffix);
  FanController=FanController==null||FanController==controller?controller:"multiple";
  if(id.Contains("/fan/")&&value>=0&&value<50000&&(Rpm.Count<24||Rpm.ContainsKey(name))){
   FanIds["f:"+name]=id;Rpm[name]=(int)Math.Round(value);
  }
  if(id.Contains("/control/")&&value>=0&&value<=100&&(Duty.Count<24||Duty.ContainsKey(name))){
   FanIds["d:"+name]=id;Duty[name]=Math.Round(value,1);
  }
 }
}
}
