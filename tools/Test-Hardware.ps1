# By default, exercise only in-memory decoding and missing-value handling.
# -ReadOnlyProbe also queries the system sensors and existing telemetry providers.
param([switch]$ReadOnlyProbe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$files = @(
    'src\Core\Commands\CommandBus.cs'
    'src\Platform\Fans\BoardTelemetry.cs'
    'src\Platform\Hardware\SensorPacket.cs'
    'src\Platform\Hardware\SensorLink.cs'
    'src\Platform\Hardware\NvidiaSensors.cs'
    'src\Platform\Hardware\GraphicsInventory.cs'
    'src\Platform\Hardware\SystemSensors.cs'
    'src\Features\Hardware\HardwareSampler.cs'
)
$sources = foreach ($file in $files) {
    $body = Get-Content -LiteralPath (Join-Path $root $file) -Encoding UTF8 -Raw
    "namespace AWall {`n" + $body.Replace('namespace AWall {','')
}
$sources += @'
namespace AWall {
using System;
using System.Threading;
using System.Web.Script.Serialization;
public static class HardwareTests {
 static void Require(bool ok,string name){if(!ok)throw new Exception(name);}
 public static void Run(bool probe){
  var data=new byte[56];
  data[12]=2;data[27]=128;data[42]=47;
  Require(SystemSensors.DecodeDiskTemperature(data,56)==47,"Secondary temperature");
  Require(SystemSensors.DecodeDiskTemperature(data,40)==null,"Invalid temperature");
  Require(SystemSensors.DecodeDiskTemperature(data,39)==null,"Truncated record");
  Require(SystemSensors.DecodeDiskTemperature(data,60)==null,"Overlong result");
  data[12]=0;
  Require(SystemSensors.DecodeDiskTemperature(data,56)==null,"Missing sensors");
  var empty=new HardwareSample();
  Require(HardwareSampler.HottestDisk(empty)==null&&HardwareSampler.GpuLoad(empty)==null,"Missing devices");
  Require(HardwareSampler.Percent(0)=="0%"&&HardwareSampler.Percent(null)!="0%","Missing is distinct from zero");
  HardwareSampler.WaitForCommand("app.commands");
  Require(HardwareSampler.History().Length==0,"Other commands cannot start sampling");
  if(!probe)return;
  var workers=new Thread[6];
  for(int i=0;i<workers.Length;i++){
   workers[i]=new Thread(new ThreadStart(delegate{HardwareSampler.WaitForCommand("hardware.status");}));
   workers[i].Start();
  }
  foreach(var worker in workers)Require(worker.Join(3000),"Command timeout");
  if(HardwareSampler.Current==null)HardwareSampler.WaitForCommand("hardware.status");
  var sample=HardwareSampler.Current;
  Require(sample!=null&&sample.MemoryPercent>=0&&sample.MemoryPercent<=100,"Physical memory");
  Require(sample.CpuPercent>=0&&sample.CpuPercent<=100,"CPU load");
  Require(HardwareSampler.History().Length==1,"Concurrent requests should share one sample");
  foreach(var mode in new[]{"status","history","temperature"}){
   CommandResult result=HardwareSampler.Status(mode);
   Require(result.Ok&&result.Data!=null,"No response for "+mode);
   new JavaScriptSerializer().Serialize(result.Data);
  }
  Thread.Sleep(2200);
  Require(HardwareSampler.History().Length==1,"No recurring background polling");
  HardwareSampler.WaitForCommand("hardware.temperature");
  Require(HardwareSampler.History().Length==2,"Second sample");
 }
}
}
'@
Add-Type -TypeDefinition ($sources -join "`n") -Language CSharp -ReferencedAssemblies 'System.dll','System.Core.dll','System.Management.dll','System.Web.Extensions.dll','System.ServiceProcess.dll'
[AWall.HardwareTests]::Run($ReadOnlyProbe.IsPresent)
Write-Output "Hardware tests passed. Read-only probe: $($ReadOnlyProbe.IsPresent)"
