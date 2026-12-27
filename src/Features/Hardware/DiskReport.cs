using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AWall {
// The detail view and the copy command use the same interpretation of each reading.
internal sealed class DiskReport {
 internal enum State {Unknown,Good,Caution,Bad}
 internal sealed class Field {
  public readonly string Name,Value,Tip;
  public Field(string name,string value,string tip=null){Name=name;Value=value??"—";Tip=tip;}
 }
 internal sealed class Attribute {
  public int Id;
  public string Name,Value;
  public BigInteger Raw;
  public AtaSmart.Attribute Ata;
  public State Status;
  public string RawText(bool hex){
   return hex?Raw.ToString("X").TrimStart('0').PadLeft(12,'0'):Raw.ToString();
  }
 }
 public readonly Nvme.Drive Drive;
 public readonly List<Field> Info=new List<Field>(),Counters=new List<Field>();
 public readonly List<Attribute> Attributes=new List<Attribute>();
 public readonly string Title,Letters,Volumes,Temperature,TemperatureTip;
 public State Status,Heat;
 public string Reason;
 public int? Remaining;
 static readonly string[] Labels={"未知","良好","警告","异常"};
 public string Health {get{
  return Labels[(int)Status]+(Remaining.HasValue?"  "+Remaining+"%":"");
 }}
 public DiskReport(Nvme.Drive drive){
  Drive=drive;
  var disk=drive.Disk;
  Title=(String.IsNullOrWhiteSpace(disk.Name)?"磁盘 "+disk.Index:disk.Name)+
   (disk.TotalBytes>0?"   "+(disk.TotalBytes/1e9).ToString("0.0")+" GB":"");
  Letters=drive.Letters.Count==0?"磁盘 "+disk.Index:String.Join(" ",drive.Letters.OrderBy(s=>s));
  Volumes=drive.Volumes.Count==0?"无可确认的卷":String.Join("   ",drive.Volumes);
  var h=drive.Data;
  double? c=h!=null&&h.Celsius.HasValue?h.Celsius:disk.Celsius;
  Temperature=c.HasValue?c.Value.ToString("0")+" °C":"—";
  TemperatureTip=c.HasValue?c.Value.ToString("0.##")+" °C  ·  "+(h!=null&&h.Celsius.HasValue?"NVMe 综合温度":"Windows 温度属性"):"设备未报告温度";
  Heat=c.HasValue?State.Good:State.Unknown;
  if(h!=null&&h.Celsius.HasValue){
   if(drive.CriticalKelvin>0&&h.Kelvin>=drive.CriticalKelvin)Heat=State.Bad;
   else if((h.Warning&2)!=0||(drive.WarningKelvin>0&&h.Kelvin>=drive.WarningKelvin))Heat=State.Caution;
  }
  Reason=drive.Failure;
  Info.Add(new Field("固件",drive.Firmware));
  Info.Add(new Field("接口",drive.Bus??(h!=null?"NVM Express":null)));
  if(drive.Bus=="NVM Express"||h!=null){
   Info.Add(new Field("传输模式",drive.Link,"当前链路 | 控制器最高链路"));
   Info.Add(new Field("标准",drive.Standard));
  }
  var features=new List<string>();
  if(h!=null||drive.Ata!=null)features.Add("S.M.A.R.T.");
  if(drive.Trim)features.Add("TRIM");
  if(drive.VolatileCache)features.Add("VWC");
  Info.Add(new Field("支持功能",features.Count>0?String.Join(", ",features):null));
  if(h!=null)NvmeReport(h);
  else{
   Counters.Add(new Field("盘符",drive.Letters.Count>0?Letters:"—"));
   if(drive.Ata!=null)AtaReport(drive.Ata);
  }
 }
 static string Warning(byte mask){
  if(mask==0)return "无";
  string[] flags={"备用空间低于阈值","温度超限","可靠性下降","介质只读","易失性内存备份故障","持久内存区域异常","保留位 6","保留位 7"};
  return String.Join("、",flags.Where((s,i)=>(mask&(1<<i))!=0));
 }
 static Field Transfer(string name,BigInteger? bytes){
  return !bytes.HasValue?new Field(name,"未报告"):new Field(name,(bytes.Value>>30).ToString("N0")+" GiB",
   ((double)bytes.Value/1e12).ToString("0.###")+" TB  ·  "+bytes+" B");
 }
 void Add(int id,string name,BigInteger raw,string value,State status=State.Good){
  Attributes.Add(new Attribute{Id=id,Name=name,Raw=raw,Value=value,Status=status});
 }
 static string Percent(byte? n){return n.HasValue?n+"%":"未知";}
 void NvmeReport(Nvme.Health h){
  Remaining=Math.Max(0,100-h.Used);
  var spare=State.Good;
  if(!h.Spare.HasValue||!h.Threshold.HasValue)spare=State.Unknown;
  else if(h.Spare<h.Threshold)spare=State.Bad;
  else if(h.Spare==h.Threshold&&h.Threshold>0&&h.Threshold<100)spare=State.Caution;
  string warning=Warning(h.Warning);
  if(h.Warning!=0){Status=State.Bad;Reason=warning;}
  else if(spare==State.Bad){Status=State.Bad;Reason="可用备用空间低于阈值";}
  else if(spare==State.Caution){Status=State.Caution;Reason="可用备用空间已降至阈值";}
  else if(Remaining<=10){Status=State.Caution;Reason="预计剩余寿命不高于 10%";}
  else if(spare==State.Unknown){Status=State.Unknown;Reason="备用空间或阈值无效";}
  else Status=State.Good;
  var read=Transfer("主机总计读取",h.BytesRead);
  var write=Transfer("主机总计写入",h.BytesWritten);
  Counters.Add(read);Counters.Add(write);
  Counters.Add(new Field("通电次数",h.PowerCycles.ToString("N0")+" 次"));
  Counters.Add(new Field("通电时间",h.Hours.ToString("N0")+" 小时"));
  Counters.Add(new Field("不安全关机",h.UnsafeShutdowns.ToString("N0")+" 次"));
  Counters.Add(new Field("介质错误",h.MediaErrors.ToString("N0")+" 次"));
  Add(1,"严重警告",h.Warning,warning,h.Warning==0?State.Good:State.Bad);
  Add(2,"综合温度",h.Kelvin,h.Celsius.HasValue?Temperature:"未知",h.Celsius.HasValue?Heat:State.Unknown);
  Add(3,"可用备用空间",h.RawSpare,Percent(h.Spare),spare);
  Add(4,"备用空间阈值",h.RawThreshold,Percent(h.Threshold),h.Threshold.HasValue?State.Good:State.Unknown);
  Add(5,"已用寿命",h.Used,h.Used==255?"超过 254%":h.Used+"%",Remaining<=10?State.Caution:State.Good);
  Add(6,"读取数据单元",h.ReadUnits,read.Value);
  Add(7,"写入数据单元",h.WrittenUnits,write.Value);
  Add(8,"主机读取命令",h.ReadCommands,h.ReadCommands.ToString("N0"));
  Add(9,"主机写入命令",h.WriteCommands,h.WriteCommands.ToString("N0"));
  Add(10,"控制器忙碌时间",h.BusyMinutes,h.BusyMinutes.ToString("N0")+" 分钟");
  Add(11,"通电次数",h.PowerCycles,h.PowerCycles.ToString("N0")+" 次");
  Add(12,"通电时间",h.Hours,h.Hours.ToString("N0")+" 小时");
  Add(13,"不安全关机次数",h.UnsafeShutdowns,h.UnsafeShutdowns.ToString("N0")+" 次");
  Add(14,"介质与数据完整性错误",h.MediaErrors,h.MediaErrors.ToString("N0")+" 次",h.MediaErrors>0?State.Caution:State.Good);
  Add(15,"错误日志条目",h.ErrorEntries,h.ErrorEntries.ToString("N0")+" 条");
  if(Drive.WarningKelvin>0||h.WarningMinutes>0)Add(16,"警告温度累计时间",h.WarningMinutes,h.WarningMinutes+" 分钟");
  if(Drive.CriticalKelvin>0||h.CriticalMinutes>0)Add(17,"临界温度累计时间",h.CriticalMinutes,h.CriticalMinutes+" 分钟");
  for(int i=0;i<h.Sensors.Length;i++){
   var reading=Nvme.Temperature(h.Sensors[i]);
   if(reading.HasValue)Add(18+i,"温度传感器 "+(i+1),h.Sensors[i],reading.Value.ToString("0")+" °C");
  }
  if(Drive.ThermalManagement||h.Thermal.Any(x=>x!=0)){
   for(int i=0;i<4;i++)Add(26+i,"热管理 "+(i%2+1)+(i<2?" 触发次数":" 累计时间"),h.Thermal[i],h.Thermal[i]+(i<2?" 次":" 秒"));
  }
 }
 static readonly Dictionary<int,string> AtaNames=new Dictionary<int,string>{
  {1,"读取错误率"},{3,"主轴起转时间"},{4,"启停次数"},{5,"重映射扇区数"},{7,"寻道错误率"},{9,"通电时间"},
  {10,"主轴重试次数"},{12,"通电次数"},{0xBB,"报告的不可校正错误"},{0xBC,"命令超时"},{0xBE,"气流温度"},
  {0xC0,"断电回缩次数"},{0xC1,"加载 / 卸载循环"},{0xC2,"温度"},{0xC4,"重映射事件数"},
  {0xC5,"待映射扇区数"},{0xC6,"不可校正扇区数"},{0xC7,"接口 CRC 错误数"}
 };
 void AtaReport(AtaSmart ata){
  Status=ata.PredictFailure?State.Bad:ata.Attributes.Count==0?State.Unknown:State.Good;
  if(ata.PredictFailure)Reason="驱动报告磁盘故障预警";
  foreach(var item in ata.Attributes){
   string name;
   if(!AtaNames.TryGetValue(item.Id,out name))name="厂商属性";
   var state=State.Good;
   if(item.Threshold>0&&item.Current<=item.Threshold){
    state=Status=State.Bad;Reason="SMART 属性 "+item.Id.ToString("X2")+" 已达到故障阈值";
   }else if(ata.Rotating&&(item.Id==5||item.Id==0xC5||item.Id==0xC6)&&item.Raw>0){
    state=State.Caution;
    if(Status==State.Good){Status=state;Reason=name+"非零";}
   }
   if(item.Id==9||item.Id==12)Counters.Add(new Field(name+"原值",item.Raw.ToString(),"原始计数的单位由厂商定义"));
   Attributes.Add(new Attribute{Id=item.Id,Name=name,Ata=item,Raw=item.Raw,Status=state,
    Value=item.Current+" / "+item.Worst+" / "+(item.Threshold.HasValue?item.Threshold.ToString():"—")});
  }
 }
 public void CopyTo(DiagnosticReadings.Section section){
  section.Row("关联卷",Volumes);
  section.Row("健康状态",Health+(Reason==null?"":"  ·  "+Reason));
  section.Row("温度",TemperatureTip);
  foreach(var field in Info.Concat(Counters))
   section.Row(field.Name,field.Value+(field.Tip==null?"":"  ·  "+field.Tip));
  if(Attributes.Count==0)return;
  section.Row("ID   属性",Drive.Ata==null?"读数   原始值 (HEX)":"当前 / 最差 / 阈值   原始值 (HEX)");
  foreach(var row in Attributes)section.Row(row.Id.ToString("X2")+"   "+row.Name,row.Value+"   "+row.RawText(true));
 }
}
}
