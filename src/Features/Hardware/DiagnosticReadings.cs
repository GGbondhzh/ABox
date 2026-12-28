using System;
using System.Collections.Generic;
using System.Linq;

namespace AWall {
// One manually requested acquisition. No polling or persistent handles.
internal sealed class DiagnosticReadings {
 internal sealed class Section {
  public string Title;
  public readonly List<KeyValuePair<string,string>> Rows=new List<KeyValuePair<string,string>>();
  public void Row(string label,string value){Rows.Add(new KeyValuePair<string,string>(label,String.IsNullOrWhiteSpace(value)?"未知":value));}
 }
 public readonly List<Section> Sections=new List<Section>();
 public string Hint;
 public DeviceSnapshot Snapshot;
 public bool CanReadTimings;
 public string CurrentTimings;
 public DiskReport[] Disks;
 public DateTime Time;
 Section Add(string title){
  var section=new Section{Title=title};Sections.Add(section);return section;
 }
 public override string ToString(){
  if(Snapshot!=null)return Snapshot.Sheet;
  return Time.ToString("yyyy-MM-dd HH:mm:ss")+Environment.NewLine+String.Join(Environment.NewLine,Sections.Select(s=>
   s.Title+Environment.NewLine+String.Join(Environment.NewLine,s.Rows.Select(r=>r.Key+"   "+r.Value))))+Environment.NewLine+Hint;
 }
 internal static DiagnosticReadings Read(string id,bool requestTimings=false){
  var data=new DiagnosticReadings();
  switch(id){
   case "F01":
    var inventory=DeviceInventory.Read();
    var devices=SystemSensors.ReadInventory();
    data.Snapshot=DeviceSnapshot.Capture(devices,inventory);
    data.Hint="文本和长图只含设备规格。快照另存字段来源与时间、磁盘标识摘要，用于对比。均不导出序列号、账户和设备路径。";
    break;
   case "F02":
    var memory=DeviceInventory.Read(true);
    data.CanReadTimings=memory.Modules.Length>0&&RyzenTimings.Available();
    data.Memory(memory,requestTimings&&data.CanReadTimings?RyzenTimings.Request(out data.CurrentTimings):null);
    break;
   case "F04":data.Drives(Nvme.Read());break;
   case "F09":data.Panels(PanelEdid.Read());break;
   case "F13":
    int errors;
    var packs=BatteryReader.Read(out errors);data.Batteries(packs,errors);break;
   default:throw new ArgumentOutOfRangeException("id");
  }
  data.Time=DateTime.Now;
  return data;
 }
 internal void Memory(DeviceInventory inventory,string current){
  Hint="主时序按 CL-tRCD-tRP-tRAS 排列，参考值按料号匹配。";
  string slots=inventory.Slots.HasValue?"  ·  共 "+inventory.Slots+" 个插槽，可能空余 "+(inventory.Slots-inventory.Modules.Length)+" 个":"  ·  插槽总数未知";
  var overview=Add(inventory.Modules.Length>0?"已识别 "+inventory.Modules.Length+" 条内存"+slots:"未读取到内存条信息");
  overview.Row("总容量",inventory.InstalledBytes>0?HardwareSampler.GiB(inventory.InstalledBytes)+"  ·  "+inventory.InstalledBytes+" B":"未完整报告容量");
  if(inventory.Modules.Length==0)return;
  overview.Row("当前主时序",current??(CanReadTimings?"点击“读取当前时序”，按提示授权一次":"未检测到兼容的 AMD Ryzen Master SDK 和运行中的驱动"));
  foreach(var module in inventory.Modules){
   var section=Add(module.Location.Length==0?"插槽未标明":module.Location);
   string maker=module.Maker;
   if(module.MakerSource.Contains("JEP106"))maker+="  ·  JEDEC 编码";
   if(module.MakerSource.EndsWith(".PartNumber",StringComparison.Ordinal))maker+="  ·  料号匹配";
   section.Row("厂商",maker);section.Row("料号",module.Part);
   section.Row("容量 / 类型",(module.Bytes==0?"未知":HardwareSampler.GiB(module.Bytes))+"  ·  "+Known(module.Kind));
   section.Row("配置速率",module.Rate(module.Configured));
   section.Row("参考时序",module.Profile.Length>0?module.Profile:"未匹配到此型号的时序资料");
   section.Row("固件标称",module.Rate(module.Speed));
  }
 }
 static string Known(string value){return String.IsNullOrWhiteSpace(value)?"未知":value;}
 static string Rate(double? percent){return percent.HasValue?percent.Value.ToString("0.##")+"%":"未知";}
 void Drives(List<Nvme.Drive> drives){
  Disks=drives.Select(d=>new DiskReport(d)).ToArray();
  Hint=Disks.Length==0?"无法枚举物理磁盘，请检查设备和读取权限。":"NVMe 寿命为设备估计值。读写量按每单位 512,000 B 换算，ATA 原始值由厂商定义。";
  foreach(var report in Disks)report.CopyTo(Add("磁盘 "+report.Drive.Disk.Index+"   ·   "+report.Title));
 }
 void Panels(List<PanelEdid.Panel> panels){
  if(panels.Count==0){Hint="当前会话未返回可用的活动显示路径。";return;}
  Hint="按显示目标路径读取 EDID 声明值。在 CIE 1931 xy 平面计算 RGB 三角形交集占参考面积的比例。实际表现请用校色仪测量。";
  foreach(var panel in panels){
   var section=Add(panel.Display+"   ·   "+Known(panel.Name));
   if(panel.Failure!=null){section.Row("EDID",panel.Failure);continue;}
   section.Row("EDID","1."+panel.Revision+"  ·  基本块校验通过");
   var xy=panel.XY;
   string[] labels={"红 R","绿 G","蓝 B","白点 W"};
   for(int i=0;i<4;i++)section.Row(labels[i],"x  "+xy[2*i].ToString("0.00000")+"     y  "+xy[2*i+1].ToString("0.00000"));
   var srgb=ColorCoverage.Percent(xy,ColorCoverage.Srgb);
   section.Row("声明覆盖率",srgb.HasValue?"sRGB  "+Rate(srgb)+"     Display P3  "+Rate(ColorCoverage.Percent(xy,ColorCoverage.P3))+
    "     Adobe RGB  "+Rate(ColorCoverage.Percent(xy,ColorCoverage.Adobe)):"坐标缺失、越界或 RGB 三角形退化");
  }
 }
 static string Quantity(uint? value,bool relative){return value.HasValue?value+(relative?" 相对单位":" mWh"):"未知";}
 void Batteries(List<BatteryReader.Pack> packs,int errors){
  if(packs.Count==0){Hint=errors==0?"未检测到可用的系统电池。":"没有可读取的电池，接口或权限受限。";return;}
  Hint="健康比例按满充容量与设计容量计算。高于 100% 时按原值显示，可能与制造偏差或电量计校准有关。";
  if(errors>0)Hint+="  另有 "+errors+" 个接口不可用。";
  var combined=BatteryReader.Combined(packs);
  if(combined.HasValue&&errors==0)Add("全部电池").Row("综合健康",Rate(combined)+"  ·  按设计容量加权");
  int i=0;
  foreach(var pack in packs){
   string state=!pack.State.HasValue?"状态未知":(pack.State&4)!=0?"充电中":(pack.State&2)!=0?"放电中":(pack.State&1)!=0?"外接电源":"空闲";
   var section=Add("电池 "+(++i)+"   ·   "+state);
   section.Row("设计容量",Quantity(pack.Design,pack.Relative));
   section.Row("满充容量",Quantity(pack.Full,pack.Relative));
   section.Row("健康比例",Rate(pack.Health)+(pack.Health>100?"  ·  高于设计值":""));
   section.Row("损耗",pack.Health>100?"满充容量高于设计值":Rate(100-pack.Health));
   section.Row("当前剩余",Quantity(pack.Remaining,pack.Relative)+(pack.Full>0&&pack.Remaining.HasValue?"  ·  "+Rate(100.0*pack.Remaining/pack.Full):""));
   section.Row("循环次数",pack.Cycles.ToString());
  }
 }
}
}
