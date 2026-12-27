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
 public int Channel,VerifiedChannels;
 public string Curve="balanced",CpuCurve="balanced",PumpCurve="balanced";
 static FanCurve Decode(string text,int channel){return FanCurve.Preset(text,channel)??FanCurve.Parse(text);}
 internal FanCurve Draft {get{return Decode(FanPort.IsPump(Channel)?PumpCurve:FanPort.IsCpu(Channel)?CpuCurve:Curve,Channel);}}
 internal void SetDraft(FanCurve next){
  string text=next.Name=="custom"?next.ToString():next.Name;
  if(FanPort.IsPump(Channel))PumpCurve=text;
  else if(FanPort.IsCpu(Channel))CpuCurve=text;
  else Curve=text;
 }
 internal override bool Valid {get{
  var pump=Decode(PumpCurve,FanPort.Pump);
  return (Channel==0||FanPort.ValidChannel(Channel))&&VerifiedChannels>=0&&VerifiedChannels<(1<<FanPort.Last)&&
   Decode(Curve,1)!=null&&Decode(CpuCurve,FanPort.Cpu)!=null&&pump!=null&&pump[0]>=FanCurve.PumpMinimum;
 }}
 internal override bool Confirmed {get{return FanPort.ValidChannel(Channel)&&(VerifiedChannels&(1<<(Channel-1)))!=0;}}
 protected override void ForgetConfirmation(){VerifiedChannels=0;}
 internal void Accept(){VerifiedChannels|=1<<(Channel-1);Enabled=true;}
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
