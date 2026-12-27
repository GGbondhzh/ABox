using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AWall {
// Persist only this allow-list, never a HardwareSample, raw identifiers or sensor data.
internal sealed class DeviceSnapshot {
 public sealed class Field {
  public string Key,Label,Value,Unit,Source,CapturedUtc,Missing;
  internal string Display{get{return String.IsNullOrEmpty(Missing)?Value+(Unit.Length==0?"":" "+Unit):"未知";}}
 }
 public string Format="ABox.Device.1",CapturedUtc;
 public List<Field> Fields=new List<Field>();
 internal string Sheet,Adapters;
 readonly Dictionary<string,int> counts=new Dictionary<string,int>();
 static string Number(ulong value){return value==0?"":value.ToString(CultureInfo.InvariantCulture);}
 string Unique(string key){
  int n;
  counts.TryGetValue(key,out n);counts[key]=n+1;
  return n==0?key:key+" #"+(n+1);
 }
 void Add(string label,string value,string source,string unit="",string key=null){
  value=DeviceInventory.Clean(value);
  Fields.Add(new Field{Label=label,Key=Unique(key??label),Value=value,Unit=unit,Source=source,CapturedUtc=CapturedUtc,
   Missing=value.Length==0?"未报告或无法读取":""});
 }
 void AddGroup(string label,string[] names,string source){
  Add(label,String.Join("、",names.OrderBy(s=>s,StringComparer.Ordinal)),source);
 }
 internal static DeviceSnapshot Capture(HardwareSample sample,DeviceInventory info){
  var snapshot=new DeviceSnapshot{CapturedUtc=sample.CapturedUtc,Sheet=new DeviceConfiguration(sample,info).ToString()};
  snapshot.Add("系统",info.OS,"Win32_OperatingSystem / DisplayVersion");
  snapshot.Add("处理器",sample.CpuName,"CentralProcessor");
  snapshot.Add("核心",Number((uint)info.CpuCores),"Win32_Processor","核");
  snapshot.Add("逻辑处理器",Number((uint)sample.LogicalProcessors),"Environment.ProcessorCount","线程");
  snapshot.Add("主板厂商",info.BoardMaker,"Win32_BaseBoard");
  snapshot.Add("主板型号",sample.BoardName,"Win32_BaseBoard");
  snapshot.Add("BIOS",info.Bios,"Win32_BIOS.SMBIOSBIOSVersion");
  const string memory="Win32_PhysicalMemory";
  snapshot.Add("已装内存",Number(info.InstalledBytes),memory,"B");
  snapshot.Add("内存槽数",info.Slots.ToString(),"Win32_PhysicalMemoryArray","个");
  foreach(var module in info.Modules){
   var slot="内存 "+(module.Location.Length>0?module.Location:"未知插槽")+" · ";
   snapshot.Add(slot+"厂商",module.Maker,module.MakerSource);
   snapshot.Add(slot+"料号",module.Part,memory);
   snapshot.Add(slot+"类型",module.Kind,memory);
   snapshot.Add(slot+"容量",Number(module.Bytes),memory,"B");
   snapshot.Add(slot+"标称速率",MemoryModule.HasRate(module.Speed)?Number(module.Speed):"",memory+".Speed",module.RateUnit);
   snapshot.Add(slot+"配置速率",MemoryModule.HasRate(module.Configured)?Number(module.Configured):"",memory+".ConfiguredClockSpeed",module.RateUnit);
   if(module.Profile.Length>0)snapshot.Add(slot+"参考时序",module.Profile,memory+".PartNumber · 型号资料");
  }
  var adapters=new List<string>();
  foreach(var card in sample.StaticGpus??sample.Gpus){
   string id=card.Pci==null?"未定位 "+card.Source:"PCI "+card.Pci;
   string source=card.Source=="DXGI"?"DXGI.AdapterDesc1":"Win32_VideoController";
   if(card.Luid.HasValue)adapters.Add(card.Name+"   ·   "+id+"   ·   LUID "+card.Luid.Value.ToString("X16"));
   else adapters.Add(card.Name+"   ·   "+id+"   ·   WMI 独立记录，未与 DXGI 一一对应");
   snapshot.Add(id+" 显卡",card.Name,source);
   snapshot.Add(id+" 专用显存",Number(card.MemoryTotalBytes??0),source,"B");
   snapshot.Add(id+" 驱动",card.Driver,"Win32_VideoController");
  }
  snapshot.Adapters=String.Join(Environment.NewLine,adapters);
  if(adapters.Count==0)snapshot.Add("显卡","","DXGI / Win32_VideoController");
  if(sample.Disks.Count==0)snapshot.Add("硬盘","","Win32_DiskDrive");
  foreach(var disk in sample.Disks){
   string key="Disk/"+(disk.Identity??disk.Name);
   string label="磁盘 "+disk.Index;
   snapshot.Add(label+" 型号",disk.Name,"Win32_DiskDrive","",key+"/model");
   snapshot.Add(label+" 容量",Number(disk.TotalBytes),"Win32_DiskDrive","B",key+"/size");
  }
  snapshot.AddGroup("显示器",info.Displays,"GDI / WmiMonitorID");
  snapshot.AddGroup("声卡",info.Audio,"Win32_SoundDevice");
  snapshot.AddGroup("网卡",info.Network,"Win32_NetworkAdapter");
  return snapshot;
 }
 internal string Details(){
  return Adapters+Environment.NewLine+String.Join(Environment.NewLine,Fields.Select(f=>f.Label+"   "+f.Display+
   (f.Missing.Length==0?"":"（"+f.Missing+"）")+"   ·   "+f.Source));
 }
 internal string Compare(DeviceSnapshot before){
  var old=before.Fields.ToDictionary(f=>f.Key);
  var current=Fields.ToDictionary(f=>f.Key);
  var lines=new List<string>();
  foreach(var key in old.Keys.Union(current.Keys)){
   Field a,b;
   old.TryGetValue(key,out a);current.TryGetValue(key,out b);
   if(a!=null&&b!=null&&a.Display==b.Display)continue;
   lines.Add((b??a).Label+"   "+(a==null?"无记录":a.Display)+"  →  "+(b==null?"无记录":b.Display));
  }
  return "快照 "+DateTime.Parse(before.CapturedUtc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"  →  本次采集"+
   Environment.NewLine+(lines.Count==0?"未发现配置变化。":String.Join(Environment.NewLine,lines));
 }
 const int MaxBytes=1024*1024;
 internal void Save(string path){
  var bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
  if(bytes.Length>MaxBytes)throw new InvalidDataException("配置过长，无法保存快照。");
  using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.Write(bytes,0,bytes.Length);
 }
 internal static DeviceSnapshot Load(string path){
  using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
   if(stream.Length>MaxBytes)throw new InvalidDataException("快照超过 1 MiB。");
   using(var reader=new StreamReader(stream,Encoding.UTF8)){
    var serializer=new JavaScriptSerializer{RecursionLimit=8,MaxJsonLength=MaxBytes};
    var map=serializer.DeserializeObject(reader.ReadToEnd()) as Dictionary<string,object>;
    if(map==null||!map.ContainsKey("Format")||!map.ContainsKey("Fields"))throw new InvalidDataException("文件不是配置快照。");
    var value=serializer.ConvertToType<DeviceSnapshot>(map);
    DateTime stamp;
    if(value.Format!="ABox.Device.1"||!DateTime.TryParse(value.CapturedUtc,out stamp)||
       value.Fields==null||value.Fields.Count==0||value.Fields.Count>4096||
       value.Fields.Any(f=>f==null||String.IsNullOrEmpty(f.Key)||String.IsNullOrEmpty(f.Label)||f.Value==null||f.Unit==null)||
       value.Fields.Select(f=>f.Key).Distinct().Count()!=value.Fields.Count)
     throw new InvalidDataException("快照版本或字段无效。");
    return value;
   }
  }
 }
}
}
