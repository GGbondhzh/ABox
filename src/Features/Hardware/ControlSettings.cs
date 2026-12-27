using System;
using System.Linq;
using System.Web.Script.Serialization;

namespace AWall {
// Keep the applied values and the decision to resume them in one atomic settings entry.
internal abstract class ControlSettings {
 public string Revision;
 public bool Enabled;
 internal abstract bool Valid {get;}
 internal abstract bool Confirmed {get;}
 protected abstract void ForgetConfirmation();

 internal static T Read<T>(string value,string revision) where T:ControlSettings,new(){
  T result=null;
  if(!String.IsNullOrEmpty(value)&&value.Length<=4096){
   try{result=new JavaScriptSerializer{RecursionLimit=8}.Deserialize<T>(value);}
   catch(ArgumentException){}catch(InvalidOperationException){}catch(OverflowException){}catch(FormatException){}
  }
  if(result==null||!result.Valid)result=new T();
  if(String.IsNullOrEmpty(revision)||result.Revision!=revision){
   result.ForgetConfirmation();
   result.Revision=revision;
  }
  result.Enabled=result.Enabled&&result.Confirmed;
  return result;
 }
 internal string Encode(){
  if(!Valid||(Enabled&&!Confirmed))throw new InvalidOperationException("硬件控制设置无效。");
  return new JavaScriptSerializer().Serialize(this);
 }
}
internal sealed class FanSettings:ControlSettings {
 public int Channel,VerifiedChannels,ResumeMask,Excluded;
 public string Profile;
 // Keep old per-role drafts as seeds when upgrading from the single-output editor.
 public string Curve="balanced",CpuCurve="balanced",PumpCurve="balanced";
 public string[] Custom=new string[FanPort.Last];
 int roles; // Hybrid wiring is explicitly chosen again after each launch.
 static int Bit(int ch){return FanPort.ValidChannel(ch)?1<<(ch-1):0;}
 static FanCurve Decode(string text,int ch){return FanCurve.Preset(text,ch)??FanCurve.Parse(text);}
 FanCurve Legacy(int ch){return Decode(FanPort.IsPump(ch)?PumpCurve:FanPort.IsCpu(ch)?CpuCurve:Curve,ch);}
 internal string Mode {get{return Profile??Legacy(Channel).Name;}}
 internal FanCurve Draft {get{return For(Channel);}}
 internal FanCurve For(int ch){
  if(Mode!="custom")return FanCurve.Preset(Mode,ch);
  string text=ch>0?Custom[ch-1]:null;
  return FanCurve.Parse(text??Legacy(ch).ToString());
 }
 internal static int Kind(int ch){return FanPort.IsCpu(ch)?0:FanPort.IsPump(ch)?1:2;}
 internal bool Edit(int ch,int point,int value){
  if(!FanPort.ValidChannel(ch))throw new ArgumentOutOfRangeException("ch");
  var original=For(ch);
  var next=original.Edit(point,value,ch);
  if(next==original)return false;
  // Fork the whole visible profile so untouched roles do not jump to old custom values.
  if(Mode!="custom"){
   for(int i=1;i<=FanPort.Last;i++)Custom[i-1]=For(i).ToString();
  }
  Profile="custom";
  // Identical curves of the same role share one line. Preserve distinct legacy drafts.
  for(int id=1;id<=FanPort.Last;id++)
   if(Kind(id)==Kind(ch)&&For(id).ToString()==original.ToString())Custom[id-1]=next.ToString();
  return true;
 }
 internal int Role(FanPort port){
  if(!port.Hybrid)return port.Channel;
  return (roles&Bit(port.Channel))!=0?port.Channel:(roles&Bit(port.FanChannel))!=0?port.FanChannel:0;
 }
 internal void Select(FanPort port,int channel){
  if(!port.Matches(channel))throw new ArgumentException("channel");
  if(port.Hybrid)roles=(roles&~(Bit(port.Channel)|Bit(port.FanChannel)))|Bit(channel);
 }
 internal bool FixedPump(int ch){return FanPort.IsPump(ch)&&(Excluded&Bit(ch))!=0;}
 internal void PumpMonitorOnly(int ch,bool monitor){
  if(!FanPort.IsPump(ch))throw new ArgumentException("channel");
  if(monitor)Excluded|=Bit(ch);else Excluded&=~Bit(ch);
 }
 internal string Skip(FanLayout layout,FanPort port,SensorPacket sample){
  int ch=Role(port);
  if(port.Channel==0)return "仅监测";
  if(ch==0)return "请选择风扇或水泵";
  if(FixedPump(ch))return "水泵仅监测";
  if(sample==null)return "等待监控读数";
  var rpm=port.Rpm(sample);
  var duty=port.Duty(sample);
  if(!rpm.HasValue)return "无转速读数";
  if(rpm<250||rpm>=20000)return rpm==0?"未接或停转":"转速异常";
  if(!duty.HasValue)return layout.Ite?null:"无占空比读数";
  if(!(duty>0&&duty<=100))return "占空比异常";
  if(!FanPort.IsPump(ch)&&duty>85)return "当前占空比过高";
  return null;
 }
 internal FanApproval[] Plan(FanLayout layout,SensorPacket sample,bool resume=false){
  if(layout==null||(!resume&&layout.Mismatch(sample)))return new FanApproval[0];
  return layout.Ports.Where(port=>resume?(ResumeMask&Bit(Role(port)))!=0:Skip(layout,port,sample)==null)
   .Select(port=>new FanApproval(Role(port),For(Role(port)))).ToArray();
 }
 internal static int Mask(FanApproval[] group){return group.Aggregate(0,(mask,a)=>mask|Bit(a.Channel));}
 internal bool Verified(int ch){return (VerifiedChannels&Bit(ch))!=0;}
 internal override bool Valid {get{
  var pump=Decode(PumpCurve,FanPort.Pump);
  if((Channel!=0&&!FanPort.ValidChannel(Channel))||(VerifiedChannels|ResumeMask|Excluded)<0||
     (VerifiedChannels|ResumeMask|Excluded)>=(1<<FanPort.Last)||Custom==null||Custom.Length!=FanPort.Last||
     (Profile!=null&&Profile!="custom"&&FanCurve.Preset(Profile)==null)||
     Decode(Curve,1)==null||Decode(CpuCurve,FanPort.Cpu)==null||pump==null||pump[0]<FanCurve.PumpMinimum)return false;
  for(int i=0;i<Custom.Length;i++)if(Custom[i]!=null){
   var curve=FanCurve.Parse(Custom[i]);
   if(curve==null||curve[0]<FanCurve.MinimumFor(i+1))return false;
  }
  return true;
 }}
 internal override bool Confirmed {get{return ResumeMask!=0&&(VerifiedChannels&ResumeMask)==ResumeMask;}}
 protected override void ForgetConfirmation(){VerifiedChannels=ResumeMask=0;}
 internal void Accept(FanApproval[] group,bool resume){
  ResumeMask=Mask(group);VerifiedChannels|=ResumeMask;Enabled=resume&&Confirmed;
 }
}
internal sealed class LightSettings:ControlSettings {
 public bool Verified,Follow,OnLock;
 public int Zone;
 public LightEffect Preview=new LightEffect();
 // Null means this port has never been set by the user. Leave it untouched on startup.
 public LightEffect[] Applied=new LightEffect[4];
 internal override bool Valid {get{return Applied!=null&&(Applied.Length==4||Applied.Length==8)&&Zone>=0&&Zone<=Applied.Length&&
  Preview!=null&&Preview.Valid&&Preview.Mode!=0&&Applied.All(x=>x==null||x.Valid);}}
 internal static LightSettings ForBackend(string saved,string revision,int slots){
  var settings=Read<LightSettings>(saved,revision);
  if(settings.Applied.Length!=slots)settings=new LightSettings{Revision=revision,Applied=new LightEffect[slots]};
  return settings;
 }
 internal override bool Confirmed {get{return Verified&&Applied.Any(x=>x!=null);}}
 protected override void ForgetConfirmation(){Verified=false;}
 internal void Remember(int zone,LightEffect effect,int mask=-1){
  Zone=zone;
  if(effect.Mode!=0)Preview=effect;
  for(int i=0;i<Applied.Length;i++)if((zone==0||zone==i+1)&&(mask&(1<<i))!=0)Applied[i]=effect;
 }
}
}
