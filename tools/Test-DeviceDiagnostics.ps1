# Windows PowerShell 5.1. Synthetic checks run without opening any device.
param([switch]$ReadOnlyProbe,[string]$ABoxPath)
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
    'src\Platform\Hardware\DeviceInventory.cs'
    'src\Platform\Hardware\MemorySpecs.cs'
    'src\Platform\Hardware\RyzenTimings.cs'
    'src\Platform\Hardware\Nvme.cs'
    'src\Platform\Hardware\DiskLink.cs'
    'src\Platform\Hardware\AtaSmart.cs'
    'src\Platform\Hardware\PanelEdid.cs'
    'src\Platform\Hardware\BatteryReader.cs'
    'src\Features\Hardware\HardwareSampler.cs'
    'src\Features\Hardware\DeviceConfiguration.cs'
    'src\Features\Hardware\DeviceSnapshot.cs'
    'src\Features\Hardware\ColorCoverage.cs'
    'src\Features\Hardware\DiagnosticReadings.cs'
    'src\Features\Hardware\DiskReport.cs'
)
$sources = foreach ($file in $files) {
    $body = Get-Content -LiteralPath (Join-Path $root $file) -Encoding UTF8 -Raw
    "namespace AWall {`n" + $body.Replace('namespace AWall {','')
}
$sources += @'
namespace AWall {
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
public static class DeviceTests {
 static void Check(bool ok,string test){if(!ok)throw new Exception(test);}
 static void Put(byte[] buf,int pos,uint value){Buffer.BlockCopy(BitConverter.GetBytes(value),0,buf,pos,4);}
 static byte[] Dimm(string slot,string part,byte bank,byte vendor){
  var record=new byte[46];
  record[0]=17;record[1]=46;record[13]=64;
  record[16]=1;record[17]=2;record[24]=3;record[26]=4;
  record[44]=bank;record[45]=vendor;
  return record.Concat(System.Text.Encoding.ASCII.GetBytes(slot+"\0Bank\0private-serial\0"+part+"   \0\0")).ToArray();
 }
 static void Memory(){
  var a=new MemoryModule{Slot="DIMMA2",Bank="Bank",Part="same"};
  var b=new MemoryModule{Slot="DIMMB2",Bank="Bank",Part="same"};
  var modules=new List<MemoryModule>{a,b};
  var first=Dimm("DIMMA2","same",8,0x13);
  var second=Dimm("DIMMB2","same",0x80,0xAD);
  MemorySpecs.Resolve(modules,new byte[]{0,4,0,0,0,0}.Concat(second).Concat(first).ToArray());
  Check(a.Maker.StartsWith("Gloway")&&b.Maker.StartsWith("SK hynix")&&a.MakerSource.Contains("JEP106"),"Match identical parts by location, skip unrelated records");
  a.Maker="";
  for(int i=0;i<first.Length;i++)MemorySpecs.Resolve(modules,first.Take(i).ToArray());
  MemorySpecs.Resolve(modules,first.Concat(first).ToArray());
  MemorySpecs.Resolve(modules,Dimm("DIMMA2","mismatch",8,0x13));
  Check(a.Maker==""&&!a.Summary.Contains("private-serial"),"Ignore duplicate, truncated and mismatched records");
  a.Maker="Reported maker";b.Maker="0x0198000000";
  MemorySpecs.Resolve(modules,first);
  Check(a.Maker=="Reported maker"&&b.Maker.StartsWith("Kingston"),"Respect named maker and decode padded vendor bytes");
  var glow=new MemoryModule{Slot="DIMMA2",Bank="Bank",Kind="DDR5",Bytes=24UL<<30,Part="VGM5UH64C32CG-DVDASM",Configured=6000,RateUnit="MT/s"};
  var other=new MemoryModule{Slot="DIMMB2",Kind="DDR5",Bytes=24UL<<30,Part=glow.Part+"X"};
  modules=new List<MemoryModule>{glow,other};
  MemorySpecs.Resolve(modules,null);
  Check(glow.MakerSource.EndsWith(".PartNumber")&&glow.Maker.StartsWith("Gloway")&&glow.Profile=="6400 MT/s \u00b7 32-39-39-102","Exact profile fallback");
  Check(other.Profile==""&&other.Maker==""&&other.Configured==0,"No inference from a partial match");
  var info=new DeviceInventory();info.SetModules(modules,true);
  var sample=new HardwareSample{CapturedUtc=DateTime.UtcNow.ToString("o")};
  var snap=DeviceSnapshot.Capture(sample,info);
  var reading=new DiagnosticReadings();reading.Memory(info,"30-38-38-76");
  Check(reading.ToString().Contains("30-38-38-76")&&reading.ToString().Contains(glow.Profile)&&
   snap.Sheet.Contains(glow.Profile)&&snap.Sheet.Contains("6000 MT/s")&&!snap.Sheet.Contains("30-38-38-76")&&
   snap.Fields.Count(f=>f.Source==glow.MakerSource)==1,"Distinct configuration, model profile and controller timings");
  other.Part=glow.Part;other.Bytes=16UL<<30;
  MemorySpecs.Resolve(modules,null);
  Check(other.Profile=="","Conflicting capacity");
  other.Bytes=glow.Bytes;other.Maker="Other";
  MemorySpecs.Resolve(modules,null);
  Check(other.Profile==""&&other.Maker=="Other","Conflicting manufacturer");
  Check(RyzenTimings.Parse("GetMemCtrlTcl","GetMemCtrlTcl .......... 30 Memory clock cycles\r\n")==30&&
   RyzenTimings.Parse("GetMemCtrlTcl","GetMemCtrlTrp ... 30 Memory clock cycles")==0&&
   RyzenTimings.Parse("GetMemCtrlTcl","GetMemCtrlTcl ... Error 2")==0,"Validate AMD getter and units");
  Check(RyzenTimings.Unpack(RyzenTimings.Pack(32,39,39,102))=="32-39-39-102"&&
   RyzenTimings.Unpack(RyzenTimings.Pack(30,38,0,76))==null&&RyzenTimings.Unpack(RyzenTimings.Pack(30,38,38,255))==null&&
   RyzenTimings.Unpack(1)==null&&RyzenTimings.Unpack(-1)==null,"Do not display errors or incomplete controller data");
  Console.WriteLine("F02: SMBIOS matching, maker fallback, profile, privacy and controller timings passed.");
 }
 static void Inventory(string folder){
  var info=new DeviceInventory{Bios="v1.0"};
  var a=new MemoryModule{Bytes=16UL<<30,Part="P-100",Slot="DIMM-B",Speed=4800,RateUnit="MT/s"};
  var b=new MemoryModule{Bytes=16UL<<30,Part="P-100",Slot="DIMM-A",Configured=4000,RateUnit="MT/s"};
  info.SetModules(new List<MemoryModule>{a,b},true);
  Check(info.InstalledBytes==32UL<<30&&info.Modules[0]==b&&info.Memory.Length==2,"Two DIMMs, byte units, slot order");
  Check(!a.Summary.Contains("4800")&&DeviceInventory.Clean("   unknown ")=="","Missing configured speed, placeholder");
  var sample=new HardwareSample{CapturedUtc=DateTime.UtcNow.ToString("o"),CpuCelsius=58.3};
  var g1=new GpuSample{Name="same GPU",Luid=91,Pci="03:00.0",Source="DXGI"};
  var g2=new GpuSample{Name="same GPU",Luid=92,Pci="04:00.0",Source="DXGI"};
  sample.Gpus.AddRange(new[]{g1,g2});
  GraphicsInventory.MatchDrivers(sample.Gpus,new List<GpuSample>{
   new GpuSample{Pci="04:00.0",Driver="v4"},new GpuSample{Pci="03:00.0",Driver="v3"}});
  Check(g1.Driver=="v3"&&g2.Driver=="v4","PCI matching without names");
  var live=GraphicsInventory.Live(sample.Gpus,new List<GpuSample>{new GpuSample{Luid=92,Watts=77}});
  Check(live.Count==2&&live[1].Watts==77&&g2.Watts==null,"LUID matching and immutable static inventory");
  var before=DeviceSnapshot.Capture(sample,info);
  Check(before.Sheet.Split(new[]{"same GPU"},StringSplitOptions.None).Length==3,"Preserve duplicate model rows");
  var path=Path.Combine(folder,"test.abox-device");
  before.Save(path);
  bool refused=false;
  try{before.Save(path);}catch(IOException){refused=true;}
  Check(refused,"Cannot overwrite snapshot");
  var saved=File.ReadAllText(path);
  Check(!saved.Contains("LUID")&&!saved.Contains("58.3")&&!saved.Contains("CpuCelsius")&&!saved.Contains("PNPDeviceID"),"Private and live fields omitted");
  info.Bios="v1.1";b.Bytes=32UL<<30;g2.Driver="v5";sample.Gpus.Reverse();
  var after=DeviceSnapshot.Capture(sample,info);
  var diff=after.Compare(DeviceSnapshot.Load(path));
  Check(diff.Contains("v1.1")&&diff.Contains("v5")&&diff.Contains("DIMM-A")&&!diff.Contains("DIMM-B")&&!diff.Contains("03:00.0"),"Changed slot, BIOS and driver only");
  GraphicsInventory.MatchDrivers(sample.Gpus,new List<GpuSample>{new GpuSample{Name="same GPU",Source="WMI"}});
  Check(sample.Gpus.Count==3,"Do not infer a PCI match from the GPU name");
  a.Bytes=0;info.SetModules(new List<MemoryModule>{a,b},true);
  Check(info.InstalledBytes==0,"Partial capacities are not a total");
  Console.WriteLine("F01/F02: duplicate adapters and modules, export, diff, privacy, missing data passed.");
 }
 static void Storage(){
  foreach(int length in new[]{511,513}){
   bool rejected=false;
   try{Nvme.Parse(new byte[length]);}catch(ArgumentException){rejected=true;}
   Check(rejected,"Page size "+length);
  }
  var page=new byte[512];
  Check(Nvme.Parse(page).Celsius==null&&Nvme.Parse(page).BytesWritten==null,"Zero sentinels");
  page[1]=page[2]=255;Check(Nvme.Parse(page).Celsius==null,"Invalid temperature");
  page[1]=44;page[2]=1;page[3]=101;page[5]=101;page[48]=1;page[143]=128;page[175]=255;
  var health=Nvme.Parse(page);
  Check(health.Spare==null&&health.Used==101&&health.BytesWritten==512000&&Math.Abs(health.Celsius.Value-26.85)<1e-6,"Units and independent percentages");
  Check(health.Hours==(BigInteger.One<<127)&&health.MediaErrors>health.Hours,"Unsigned 128-bit counters");
  var response=new byte[568];response[0]=response[4]=48;response[8]=3;response[12]=response[16]=2;response[24]=48;response[29]=2;
  Buffer.BlockCopy(page,0,response,56,page.Length);
  Check(Nvme.Decode(response,568).Used==101&&Nvme.Decode(response,567)==null,"Valid nonzero offset and truncation");
  response[4]=0;Check(Nvme.Decode(response,568)==null,"Bad descriptor");
  response[4]=48;response[28]=1;Check(Nvme.Decode(response,568)==null,"Unexpected protocol data length");
  response[28]=0;Put(response,24,0x7fffffff);Check(Nvme.Decode(response,568)==null,"Overflow-safe offset");
  var extents=new byte[80];extents[0]=3;extents[8]=extents[32]=2;extents[56]=1;
  Check(Nvme.Extents(extents,80).SequenceEqual(new[]{1,2})&&Nvme.Extents(extents,79)==null,"Multi-disk extent list");
  Console.WriteLine("F04: page, descriptor boundaries, 128-bit counts, units and multiple extents passed.");
  DiskHealth();
 }
 static void Checksum(byte[] page){
  page[511]=0;page[511]=unchecked((byte)-page.Sum(x=>(int)x));
 }
 static void DiskHealth(){
  var drive=new Nvme.Drive{Disk=new DiskSample{Index=2,Name="NVMe SSD",TotalBytes=2000396321280},Serial="private-sn"};
  var page=new byte[512];
  page[1]=64;page[2]=1;page[3]=100;page[4]=10;page[5]=1;
  page[32]=2;page[48]=1;page[64]=3;page[80]=4;page[96]=5;page[112]=6;page[128]=7;
  page[144]=8;page[176]=9;page[192]=10;page[196]=11;page[200]=65;page[201]=1;page[216]=12;
  drive.Data=Nvme.Parse(page);
  var report=new DiskReport(drive);
  Check(report.Remaining==99&&report.Status==DiskReport.State.Good,"NVMe remaining life");
  Check(drive.Data.BytesRead==1024000&&drive.Data.BytesWritten==512000,"Read and write scales");
  Check(report.Attributes.Select(a=>(int)a.Raw).SequenceEqual(new[]{0,320,100,10,1,2,1,3,4,5,6,7,8,0,9,10,11,321,12,0,0,0}),"SMART ID order and optional sensors");
  Check(report.Attributes[17].Id==0x12&&report.Attributes[18].Id==0x1A&&report.Attributes[0].RawText(true)=="000000000000","Thermal ID mapping and hex");
  var section=new DiagnosticReadings.Section();report.CopyTo(section);
  Check(!section.Rows.Any(pair=>pair.Value.Contains(drive.Serial))&&section.Rows.Any(pair=>pair.Value.Contains("1024000 B")),"Private copy and exact bytes");
  page[47]=255;page[5]=101;drive.Data=Nvme.Parse(page);report=new DiskReport(drive);
  Check(report.Attributes[5].RawText(true)=="FF000000000000000000000000000002"&&report.Attributes[5].RawText(false)==((new BigInteger(255)<<120)+2).ToString(),"Unsigned full hex and decimal raw");
  Check(report.Remaining==0&&drive.Data.Used==101&&report.Status==DiskReport.State.Caution,"Clamp remaining life only");
  drive.Data.Used=90;Check(new DiskReport(drive).Status==DiskReport.State.Caution,"10 percent life left");
  drive.Data.Used=89;Check(new DiskReport(drive).Status==DiskReport.State.Good,"11 percent life left");
  drive.Data.Spare=10;Check(new DiskReport(drive).Status==DiskReport.State.Caution,"Spare at limit");
  drive.Data.Spare=9;Check(new DiskReport(drive).Status==DiskReport.State.Bad,"Spare below limit");
  drive.Data.Spare=100;drive.Data.Warning=3;Check(new DiskReport(drive).Status==DiskReport.State.Bad,"Critical warning priority");
  drive.Data=null;drive.Disk.Celsius=42;report=new DiskReport(drive);
  Check(report.Status==DiskReport.State.Unknown&&report.Remaining==null&&report.Attributes.Count==0&&report.Temperature.StartsWith("42"),"No false good from temperature");
  var reply=new byte[4144];reply[0]=reply[4]=48;reply[8]=3;reply[12]=reply[16]=1;reply[24]=40;reply[29]=16;
  reply[48+82]=2;reply[48+81]=1;reply[48+520]=4;reply[48+525]=1;reply[48+322]=1;
  Nvme.Identify(drive,reply,4143);Check(drive.Standard==null,"Short Identify data");
  Nvme.Identify(drive,reply,4144);Check(drive.Standard=="NVM Express 2.1"&&drive.Trim&&drive.VolatileCache&&drive.ThermalManagement,"Controller fields");
  reply[12]=reply[16]=2;reply[29]=2;Array.Clear(reply,48,512);
  Check(Nvme.Decode(reply,560)==null,"Empty log is not healthy");
  page=new byte[512];var thresholds=new byte[512];
  page[0]=thresholds[0]=1;page[2]=5;page[5]=90;page[6]=85;page[7]=3;page[12]=0x80;
  thresholds[14]=5;thresholds[15]=50;Checksum(page);Checksum(thresholds);
  drive.Ata=AtaSmart.Parse(page,thresholds,false);drive.Ata.Rotating=true;
  var attr=drive.Ata.Attributes.Single();
  Check(attr.Raw==0x800000000003UL&&attr.Threshold==50&&attr.Current==90&&attr.Worst==85,"ATA 48-bit and threshold by ID");
  Check(new DiskReport(drive).Status==DiskReport.State.Caution,"Reallocated sectors on rotating drive");
  attr.Current=50;Check(new DiskReport(drive).Status==DiskReport.State.Bad,"ATA normalized limit");
  thresholds[15]++;Check(AtaSmart.Parse(page,thresholds,false).Attributes.Single().Threshold==null,"Invalid threshold checksum");
  page[14]=5;Checksum(page);Check(AtaSmart.Parse(page,null,false).Attributes.Count==0,"Duplicate attribute IDs");
  page[14]++;drive.Ata=AtaSmart.Parse(page,null,true);
  Check(drive.Ata.Attributes.Count==0&&new DiskReport(drive).Status==DiskReport.State.Bad,"Keep driver failure for malformed attributes");
  Console.WriteLine("F04: SMART attributes, health states, controller, raw formats, privacy, SATA and failure handling passed.");
 }
 static void Monitor(){
  var data=new byte[128];for(int i=1;i<7;i++)data[i]=255;
  data[18]=1;data[25]=0x1B;data[26]=0xE4;
  for(int i=27;i<=34;i++)data[i]=100;
  data[127]=unchecked((byte)-data.Sum(x=>(int)x));
  var xy=PanelEdid.Chromaticity(data);
  Check(xy.Select(v=>(int)(v*1024)).SequenceEqual(new[]{400,401,402,403,403,402,401,400}),"EDID low bit order");
  data[127]++;Check(PanelEdid.Chromaticity(data)==null,"Checksum");
  data[127]--;data[18]++;data[127]--;Check(PanelEdid.Chromaticity(data)==null,"Version with correct checksum");
  var reference=ColorCoverage.Srgb;
  var match=reference.Concat(new[]{.3127,.329}).ToArray();
  Check(Math.Abs(ColorCoverage.Percent(match,reference).Value-100)<1e-6,"Complete color coverage");
  match[0]=.60;double? percent=ColorCoverage.Percent(match,reference);
  Check(percent>0&&percent<100,"Partial color coverage");
  match[0]=.91;Check(!ColorCoverage.Percent(match,reference).HasValue,"Invalid xy");
  Check(!ColorCoverage.Percent(Enumerable.Repeat(.2,8).ToArray(),reference).HasValue,"Degenerate triangle");
  Console.WriteLine("F09: EDID bit order, validation and gamut intersection passed.");
 }
 static void Battery(){
  var info=new byte[36];var status=new byte[16];info[3]=128;
  Put(info,12,50000);Put(info,16,40000);
  var first=BatteryReader.Decode(info,status);
  Check(first.Health==80&&first.Cycles==null&&first.Remaining==0,"Battery health and valid zero charge");
  Put(info,12,10000);Put(info,16,10100);
  var second=BatteryReader.Decode(info,status);
  Check(second.Health==101&&BatteryReader.Combined(new List<BatteryReader.Pack>{first,second})==83.5,"Over-design and weighted ratio");
  info[3]=192;
  Check(BatteryReader.Combined(new List<BatteryReader.Pack>{first,BatteryReader.Decode(info,null)})==null,"Mixed units");
  Put(info,12,0);Check(BatteryReader.Decode(info,null).Health==null,"Missing design capacity");
  Put(info,12,50000);Put(info,16,UInt32.MaxValue);Check(BatteryReader.Decode(info,null).Health==null,"Unknown capacity sentinel");
  info[3]=160;Check(BatteryReader.Decode(info,status)==null,"UPS excluded");
  Console.WriteLine("F13: capacity, separate remaining charge, mixed units and weighted aggregation passed.");
 }
 public static void Run(string folder,bool probe){
  Inventory(folder);Memory();Storage();Monitor();Battery();
  if(!probe)return;
  foreach(string id in new[]{"F01","F02","F04","F09","F13"}){
   var reading=DiagnosticReadings.Read(id);
   Check(!String.IsNullOrWhiteSpace(reading.ToString()),"Missing result "+id);
   if(id=="F02")Console.WriteLine(reading.ToString());
   Console.WriteLine(id+" read-only probe: "+(reading.Snapshot==null?reading.Sections.Count+" groups":reading.Snapshot.Fields.Count+" fields"));
  }
 }
}
}
'@
Add-Type -TypeDefinition ($sources -join "`n") -Language CSharp -ReferencedAssemblies 'System.dll','System.Core.dll','System.Management.dll','System.Web.Extensions.dll','System.ServiceProcess.dll','System.Numerics.dll'
$folder = Join-Path $root ('test-artifacts\device-diag\' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder -Force | Out-Null
[AWall.DeviceTests]::Run($folder,$ReadOnlyProbe.IsPresent)
if ($ABoxPath) {
    Add-Type -AssemblyName PresentationFramework,PresentationCore
    $binary = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ABoxPath).Path)
    $method = $binary.GetType('AWall.MainWindow').GetMethod('SaveConfigurationPng',[Reflection.BindingFlags]'NonPublic,Static')
    $output = Join-Path $folder 'sample.png'
    $method.Invoke($null,[string[]]@($output,("ABox GPU 1`nABox GPU 2`n" * 12)))
    $image = [Windows.Media.Imaging.BitmapFrame]::Create([uri]$output)
    if ($image.PixelWidth -ne 1200 -or $image.PixelHeight -lt 900) {throw 'Incorrect PNG dimensions'}
    Write-Output "F01 PNG export passed ($output)"
}
