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
 public DateTime Time;
 Section Add(string title){
  var section=new Section{Title=title};Sections.Add(section);return section;
 }
 public override string ToString(){
  if(Snapshot!=null)return Snapshot.Sheet;
  return Time.ToString("yyyy-MM-dd HH:mm:ss")+Environment.NewLine+String.Join(Environment.NewLine,Sections.Select(s=>
   s.Title+Environment.NewLine+String.Join(Environment.NewLine,s.Rows.Select(r=>r.Key+"   "+r.Value))))+Environment.NewLine+Hint;
 }
 internal static DiagnosticReadings Read(string id){
  var data=new DiagnosticReadings();
  switch(id){
   case "F01":
    var inventory=DeviceInventory.Read();
    var devices=SystemSensors.ReadInventory();
    data.Snapshot=DeviceSnapshot.Capture(devices,inventory);
    data.Hint="文本和长图只含设备规格。快照另存字段来源与时间、磁盘标识摘要，用于对比。均不导出序列号、账户和设备路径。";
    break;
   case "F02":data.Memory(DeviceInventory.Read(true));break;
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
 void Memory(DeviceInventory inventory){
  Hint="来自 Win32_PhysicalMemory。速率沿用 SMBIOS 17 型记录的单位，3.1 起使用 MT/s。这里不测实时内存时钟或 SPD。";
  var overview=Add(inventory.Modules.Length>0?"已识别 "+inventory.Modules.Length+" 条内存":"未读取到内存条信息");
  overview.Row("总容量",inventory.InstalledBytes>0?HardwareSampler.GiB(inventory.InstalledBytes)+"  ·  "+inventory.InstalledBytes+" B":"未完整报告容量");
  overview.Row("插槽",inventory.Slots.HasValue?"共 "+inventory.Slots+" 个，可能空余 "+(inventory.Slots-inventory.Modules.Length)+" 个":"未报告完整拓扑");
  foreach(var module in inventory.Modules){
   var section=Add(module.Location.Length==0?"插槽未标明":module.Location);
   section.Row("厂商",module.Maker);section.Row("料号",module.Part);
   section.Row("容量 / 类型",(module.Bytes==0?"未知":HardwareSampler.GiB(module.Bytes))+"  ·  "+Known(module.Kind));
   section.Row("固件标称",module.Rate(module.Speed)+"  ·  Speed");
   section.Row("配置速率",module.Rate(module.Configured)+"  ·  ConfiguredClockSpeed");
  }
 }
 static string Known(string value){return String.IsNullOrWhiteSpace(value)?"未知":value;}
 static string Rate(double? percent){return percent.HasValue?percent.Value.ToString("0.##")+"%":"未知";}
 static string Warning(byte mask){
  if(mask==0)return "0x00  ·  未报告告警";
  string[] flags={"备用空间低于阈值","温度超限","可靠性下降","介质只读","易失性内存备份故障","持久内存区域异常","保留位 6","保留位 7"};
  return "0x"+mask.ToString("X2")+"  ·  "+String.Join("、",flags.Where((s,i)=>(mask&(1<<i))!=0));
 }
 void Drives(List<Nvme.Drive> drives){
  if(drives.Count==0){Hint="无法枚举物理磁盘，请检查设备和读取权限。";return;}
  Hint="仅显示可确认的卷关联。NVMe 02h 页的写入量以 512,000 B 向上取整，已用寿命允许超过 100%。";
  foreach(var drive in drives){
   var disk=drive.Disk;
   var health=drive.Data;
   var section=Add("磁盘 "+disk.Index+"   ·   "+Known(disk.Name)+(health!=null&&health.Warning!=0?"   ·   存在告警":""));
   section.Row("关联卷",drive.Volumes.Count==0?"无可确认的卷":String.Join("   ",drive.Volumes));
   section.Row("设备摘要",disk.Identity==null?"未知":disk.Identity.Substring(0,12)+"   ·   PnP 标识 SHA-256 前 12 位");
   section.Row("温度",health!=null&&health.Celsius.HasValue?health.Celsius.Value.ToString("0.00")+" °C  ·  NVMe":
    disk.Celsius.HasValue?HardwareSampler.Celsius(disk.Celsius)+"  ·  Windows 温度属性":"未知");
   if(health==null){section.Row("健康页",drive.Failure);continue;}
   section.Row("告警位",Warning(health.Warning));
   section.Row("备用空间",Rate(health.Spare)+"  ·  阈值 "+Rate(health.Threshold));
   section.Row("已用寿命",health.Used==255?"超过 254%":health.Used+"%");
   section.Row("介质错误",health.MediaErrors.ToString());
   section.Row("通电时间",health.Hours+" 小时");
   section.Row("累计写入",health.BytesWritten.HasValue?((double)health.BytesWritten.Value/1e12).ToString("0.###")+" TB  ·  "+health.BytesWritten+" B":"未报告");
  }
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
