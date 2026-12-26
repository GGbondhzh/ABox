# Synthetic samples only. No device enumeration, libraries, services or UAC.
$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Platform\Hardware\SensorPacket.cs') -Encoding UTF8 -Raw
$source += @'

namespace AWall {
using System.Web.Script.Serialization;
public static class SensorPacketTests {
 const string Amd="/amdcpu/0/temperature/";
 const string Lpc="/lpc/nct6687dr/0/";
 static void Check(bool ok,string test){if(!ok)throw new Exception(test);}
 static SensorPacket RoundTrip(SensorPacket original){
  var writer=new JavaScriptSerializer();
  var reader=new JavaScriptSerializer{MaxJsonLength=16384,RecursionLimit=5};
  return reader.Deserialize<SensorPacket>(writer.Serialize(original));
 }
 public static void Run(){
  var empty=RoundTrip(new SensorPacket{Error="unavailable"});
  Check(!empty.Available&&empty.Error=="unavailable"&&empty.Cpu==null&&empty.CpuLabel==null,"Missing temperature");
  Check(empty.Rpm.Count==0&&empty.Duty.Count==0&&empty.FormatFans()=="","Missing fan");
  var s=new SensorPacket{Source="LHM \u00b7 NCT6687DR"};
  foreach(double invalid in new double[]{double.NaN,double.NegativeInfinity,double.PositiveInfinity,-1,0,127,255}){
   s.Add(Amd+"2","Core (Tctl/Tdie)",invalid);
   s.Add(Lpc+"temperature/1","System",invalid);
  }
  s.Add(Lpc+"temperature/2","VRM MOS",62);
  s.Add(Lpc+"temperature/3","System",59);
  s.Add(Amd+"4","CCD1 (Tdie)",89);
  s.Add(Amd+"5","Tctl Max",95);
  s.Add("/gpu-nvidia/0/temperature/0","CPU Package",87);
  s.Add("/gpu-nvidia/0/fan/0","Fan",1000);
  Check(!s.Available,"Non-package and invalid temperatures");
  s.Add(Lpc+"temperature/0","CPU Core",61);
  s.Add(Lpc+"temperature/1","System",35);
  Check(s.Cpu==61&&s.Board==35&&s.CpuLabel.Contains("CPU Core"),"Board fallback");
  s.Add(Amd+"0","Core (Tctl)",78);
  Check(s.Cpu==78&&s.CpuLabel=="Core (Tctl)","Labeled control temperature");
  s.Add(Amd+"1","Core (Tdie)",57.5);
  s.Add(Amd+"0","Core (Tctl)",79);
  Check(s.Cpu==57.5&&s.PackageLabel=="Core (Tdie)","Die preferred to control");
  s.Add(Amd+"2","Core (Tctl/Tdie)",52.125);
  s.Add(Amd+"1","Core (Tdie)",65);
  s.Add(Lpc+"fan/10","System Fan #1",0);
  s.Add(Lpc+"control/10","System Fan #1",0);
  s.Add(Lpc+"fan/11","System Fan #2",917);
  s.Add(Lpc+"control/11","System Fan #2",46.28);
  s.Add(Lpc+"fan/12","System Fan #3",-1);
  s.Add(Lpc+"fan/13","System Fan #4",double.NaN);
  s.Add(Lpc+"control/13","System Fan #4",101);
  var r=RoundTrip(s);
  Check(r.Source==s.Source&&r.Error==null&&r.Available,"Source/availability round trip");
  Check(r.Package==52.125&&r.Cpu==r.Package&&r.Core==61&&r.Board==35,"Distinct CPU and board sensors");
  Check(r.CpuLabel=="Core (Tctl/Tdie)"&&r.CpuLabel==r.PackageLabel,"Combined temperature preference");
  Check(r.Rpm.Count==2&&r.Rpm["System Fan #1"]==0&&r.Rpm["System Fan #2"]==917,"Stopped fan vs missing fan");
  Check(r.Duty.Count==2&&r.Duty["System Fan #1"]==0&&r.Duty["System Fan #2"]==46.3,"Duty readback");
  Check(r.FormatFans().Contains("System Fan #1  0 RPM"),"Zero RPM formatting");
  Check(r.ZeroChannels()=="SYS_FAN1"&&r.FanSummary(true).Contains("SYS_FAN2  917 RPM"),"Channel formatting");
  r.Add(Lpc+"fan/0","CPU Fan",980);
  r.Add(Lpc+"fan/1","Pump Fan #1",3300);
  Check(r.FanSummary(false).Contains("PUMP_FAN1  3300 RPM")&&r.FanSummary(false).Contains("CPU_FAN  980 RPM"),"CPU and pump labels");
  var intel=new SensorPacket();
  intel.Add("/intelcpu/0/temperature/4","CPU Package",51);
  intel.Add("/intelcpu/0/temperature/5","Core (Tdie)",70);
  Check(RoundTrip(intel).Cpu==51&&intel.CpuLabel=="CPU Package","Intel package");
 }
}
}
'@
Add-Type -TypeDefinition $source -Language CSharp -ReferencedAssemblies 'System.dll','System.Core.dll','System.Web.Extensions.dll'
[AWall.SensorPacketTests]::Run()
Write-Output 'Sensor packet offline tests passed.'
