using System;
using System.Globalization;
using System.Linq;

namespace AWall {
// A modal dialog can dispatch other UI-thread commands. Never approve a replacement
// curve (even one with the same name) or a different fan after the dialog closes.
internal sealed class FanApproval {
 public readonly int Channel;
 public readonly FanCurve Curve;
 public readonly bool Calibrated;
 public FanApproval(int channel,FanCurve curve,bool calibrated=false){Channel=channel;Curve=curve;Calibrated=calibrated;}
 public static int Mask(FanApproval[] group){return group.Aggregate(0,(mask,a)=>mask|(1<<(a.Channel-1)));}
 public bool Valid(int channel,FanCurve curve,bool confirmedPwm,bool unavailable){
  return !unavailable&&confirmedPwm&&FanPort.ValidChannel(Channel)&&Channel==channel&&
   Curve!=null&&Curve[0]>=FanCurve.MinimumFor(channel)&&Object.ReferenceEquals(Curve,curve);
 }
 public static string Encode(FanApproval[] group){
  // Unmarked channels always require calibration. R applies only to this exact role.
  return "CONFIRM PWM "+String.Join(" ",group.Select(a=>(a.Calibrated?"R":"")+a.Channel.ToString(CultureInfo.InvariantCulture)+" "+a.Curve));
 }
 // Live revisions contain only the points, in the original approval order.
 public static string Points(FanApproval[] group){return String.Join(" ",group.Select(a=>a.Curve.ToString()));}
 public static FanCurve[] Revision(string text,FanApproval[] group){
  if(String.IsNullOrEmpty(text)||text.Length>256)return null;
  var values=text.Split(' ');
  if(values.Length!=group.Length||group.Length==0)return null;
  var curves=values.Select(FanCurve.Parse).ToArray();
  for(int i=0;i<curves.Length;i++)
   if(curves[i]==null||curves[i][0]<FanCurve.MinimumFor(group[i].Channel))return null;
  return curves;
 }
 // The worker resolves logical roles itself. Two roles can refer to the same header.
 public static FanApproval[] Decode(string line,FanLayout layout){
  if(layout==null||String.IsNullOrEmpty(line)||line.Length>512)return null;
  string[] fields=line.Split(' ');
  if(fields.Length<4||fields.Length%2!=0||fields.Length>2+2*FanPort.Last||
     fields[0]!="CONFIRM"||fields[1]!="PWM")return null;
  var result=new FanApproval[fields.Length/2-1];
  for(int i=0;i<result.Length;i++){
   int ch;
   string role=fields[2+i*2];
   bool calibrated=role.StartsWith("R",StringComparison.Ordinal);
   if(!Int32.TryParse(calibrated?role.Substring(1):role,NumberStyles.None,CultureInfo.InvariantCulture,out ch)||!FanPort.ValidChannel(ch))return null;
   var port=layout.Find(ch);
   var curve=FanCurve.Parse(fields[3+i*2]);
   if(port==null||curve==null||curve[0]<FanCurve.MinimumFor(ch)||
      result.Take(i).Any(a=>layout.Find(a.Channel).DutyId==port.DutyId))return null;
   result[i]=new FanApproval(ch,curve,calibrated);
  }
  return result;
 }
}
// The curve editor and the fan worker share the same validated points.
internal sealed class FanCurve {
 public const int Minimum=20, PumpMinimum=90, FullSpeedCelsius=85;
 public static int MinimumFor(int channel){return FanPort.IsPump(channel)?PumpMinimum:Minimum;}
 public static readonly int[] Degrees={35,55,70,FullSpeedCelsius};
 readonly int[] duty;
 public readonly string Name;
 FanCurve(string name,params int[] values){Name=name;duty=values;}
 public int this[int i]{get{return duty[i];}}
 public static FanCurve Preset(string name,int channel=0){
  bool pump=FanPort.IsPump(channel),cpu=FanPort.IsCpu(channel);
  switch((name??"").Trim().ToLowerInvariant()){
   case "quiet": case "silent":return pump?new FanCurve("silent",90,90,95,100):
    cpu?new FanCurve("silent",45,55,70,100):new FanCurve("silent",45,45,60,100);
   case "balanced":return pump?new FanCurve("balanced",95,95,100,100):
    cpu?new FanCurve("balanced",50,65,80,100):new FanCurve("balanced",45,60,70,100);
   case "performance":return pump?new FanCurve("performance",100,100,100,100):
    cpu?new FanCurve("performance",65,80,95,100):new FanCurve("performance",55,70,85,100);
   default:return null;
  }
 }
 public static FanCurve Parse(string encoded){
  string[] parts=(encoded??"").Split(',');
  if(parts.Length!=Degrees.Length)return null;
  int[] values=new int[parts.Length];
  for(int i=0;i<values.Length;i++)
   if(!int.TryParse(parts[i],NumberStyles.None,CultureInfo.InvariantCulture,out values[i])||
      values[i]<Minimum||values[i]>100||(i>0&&values[i]<values[i-1]))return null;
  return values[3]==100?new FanCurve("custom",values):null;
 }
 public FanCurve Edit(int point,int value,int channel){
  if(point<0||point>=3)throw new ArgumentOutOfRangeException("point");
  var result=(int[])duty.Clone();
  result[point]=Math.Max(point==0?MinimumFor(channel):duty[point-1],Math.Min(value,duty[point+1]));
  return result[point]==duty[point]?this:new FanCurve("custom",result);
 }
 public override string ToString(){return string.Join(",",duty);}
 internal bool SamePoints(FanCurve other){return duty.SequenceEqual(other.duty);}
 public int Target(double celsius){
  if(double.IsNaN(celsius)||double.IsInfinity(celsius))throw new ArgumentOutOfRangeException("celsius");
  if(celsius<=Degrees[0])return duty[0];
  for(int i=1;i<Degrees.Length;i++){
   if(celsius>Degrees[i])continue;
   double ratio=(celsius-Degrees[i-1])/(Degrees[i]-Degrees[i-1]);
   return (int)Math.Round(duty[i-1]+ratio*(duty[i]-duty[i-1]));
  }
  return 100;
 }
 // Rapid ramp-up. Downward changes require a dead band and are limited per sample.
 public int Next(double celsius,int current,int floor){
  int target=Math.Max(floor,Target(celsius));
  if(target>=current)return target;
  return current-target<3?current:Math.Max(current-5,target);
 }
}
}
