using System;
using System.Collections.Generic;
using System.Linq;

namespace AWall {
// A configuration sheet contains specifications only. Keep the same category order
// and line breaks for the view and plain-text copy, independent of live readings.
internal sealed class DeviceConfiguration {
 public const string DiskLabel="硬盘";
 public readonly string[] DiskModels;
 public readonly List<KeyValuePair<string,string>> Rows=new List<KeyValuePair<string,string>>();
 public readonly string OS;

 public DeviceConfiguration(HardwareSample sample,DeviceInventory inventory){
  OS=inventory.OS;
  string cores=inventory.CpuCores>0?inventory.CpuCores+" 核心":"";
  string threads=sample.LogicalProcessors>0?sample.LogicalProcessors+" 线程":"";
  string cpu=sample.CpuName??"";
  string suffix=" "+inventory.CpuCores+"-Core Processor";
  if(inventory.CpuCores>0&&cpu.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
   cpu=cpu.Substring(0,cpu.Length-suffix.Length);
  Add("处理器",Describe(cpu,(cores+" "+threads).Trim()));
  string maker=inventory.BoardMaker;
  if(maker.StartsWith("Micro-Star International",StringComparison.OrdinalIgnoreCase))maker="MSI";
  string board=sample.BoardName??"";
  string model=board.StartsWith(maker,StringComparison.OrdinalIgnoreCase)?board:(maker+" "+board).Trim();
  Add("主板",Describe(model,inventory.Bios.Length==0?"":"BIOS "+inventory.Bios));
  if(inventory.Memory.Length==0)Add("内存",HardwareSampler.GiB(sample.MemoryTotalBytes));
  else{
   var modules=inventory.Modules.Length>0?inventory.Memory.ToArray():
    inventory.Memory.GroupBy(m=>m).Select(g=>g.Key+(g.Count()>1?" × "+g.Count():"")).ToArray();
   if(inventory.InstalledBytes>0&&inventory.Memory.Length>1)
    modules[0]=(inventory.InstalledBytes/1073741824.0).ToString("0.##")+(inventory.Modules.Length>0?" GiB":" GB")+"  ·  "+modules[0];
   Add("内存",modules);
  }
  Add("显卡",(sample.StaticGpus??sample.Gpus).Select(DescribeGpu).ToArray());
  Add("显示器",inventory.Displays);
  DiskModels=sample.Disks.Select(DescribeDisk).ToArray();
  Add(DiskLabel,DiskModels);
  Add("声卡",inventory.Audio);
  Add("网卡",inventory.Network);
 }
 static string DescribeGpu(GpuSample gpu){
  var label=gpu.Name+(gpu.Pci!=null?"  ·  PCI "+gpu.Pci:gpu.Source=="WMI"?"  ·  WMI":gpu.Luid.HasValue?"  ·  DXGI":"");
  var specs=new List<string>();
  if(gpu.MemoryTotalBytes>0)specs.Add(HardwareSampler.GiB(gpu.MemoryTotalBytes));
  if(!String.IsNullOrEmpty(gpu.Driver))specs.Add("驱动 "+gpu.Driver);
  return Describe(label,String.Join("  ·  ",specs));
 }
 static string Describe(string model,string specs){
  if(String.IsNullOrWhiteSpace(model))return specs;
  return String.IsNullOrEmpty(specs)?model:model+"  ("+specs+")";
 }
 static string DescribeDisk(DiskSample disk){
  ulong bytes=disk.TotalBytes;
  if(bytes==0)return String.IsNullOrWhiteSpace(disk.Name)?"—":disk.Name;
  string size=bytes>=1000000000000?(bytes/1e12).ToString("0.##")+" TB":(bytes/1e9).ToString("0.##")+" GB";
  string model=disk.Name??"";
  if(model.EndsWith(" "+size.Replace(" ",""),StringComparison.OrdinalIgnoreCase))
   return model.Substring(0,model.Length-size.Length+1)+size;
  if(model.EndsWith(" "+size,StringComparison.OrdinalIgnoreCase))return model;
  return Describe(model,size);
 }
 void Add(string label,params string[] lines){
  string detail=String.Join(Environment.NewLine,lines.Where(s=>!String.IsNullOrWhiteSpace(s)));
  Rows.Add(new KeyValuePair<string,string>(label,detail.Length==0?"—":detail));
 }
 public override string ToString(){
  return (OS.Length==0?"":"系统\t"+OS+Environment.NewLine)+String.Join(Environment.NewLine,
   Rows.Select(row=>row.Key+"\t"+row.Value.Replace(Environment.NewLine,Environment.NewLine+"\t")));
 }
}
}
