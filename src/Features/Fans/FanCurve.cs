using System;
using System.Globalization;

namespace AWall {
// A modal dialog can dispatch other UI-thread commands. Never approve a replacement
// curve (even one with the same name) or a different fan after the dialog closes.
internal sealed class FanApproval {
 public readonly int Channel;
 public readonly FanCurve Curve;
 public FanApproval(int channel,FanCurve curve){Channel=channel;Curve=curve;}
 public bool Valid(int channel,FanCurve curve,bool confirmedPwm,bool unavailable){
  return !unavailable&&confirmedPwm&&FanPort.ValidChannel(Channel)&&Channel==channel&&
   Curve!=null&&Curve[0]>=FanCurve.MinimumFor(channel)&&Object.ReferenceEquals(Curve,curve);
 }
 public static bool Decode(string line,out int channel,out FanCurve curve){
  string[] fields=(line??"").Split(' ');
  channel=0;curve=null;
  if(fields.Length!=4||fields[0]!="CONFIRM"||fields[1]!="PWM"||
     !Int32.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out channel)||!FanPort.ValidChannel(channel))return false;
  curve=FanCurve.Parse(fields[3]);
  return curve!=null&&curve[0]>=FanCurve.MinimumFor(channel);
 }
}
// The curve editor and the fan worker share the same validated points.
internal sealed class FanCurve {
 public const int Minimum=45, PumpMinimum=90, FullSpeedCelsius=85;
 public static int MinimumFor(int channel){return FanPort.IsPump(channel)?PumpMinimum:Minimum;}
 public static readonly int[] Degrees={35,55,70,FullSpeedCelsius};
 readonly int[] duty;
 public readonly string Name;
 FanCurve(string name,params int[] values){Name=name;duty=values;}
 public int this[int i]{get{return duty[i];}}
 public static FanCurve Preset(string name,int channel=0){
  bool pump=FanPort.IsPump(channel);
  switch((name??"").Trim().ToLowerInvariant()){
   case "quiet": case "silent":return pump?new FanCurve("silent",90,90,95,100):new FanCurve("silent",45,50,70,100);
   case "balanced":return pump?new FanCurve("balanced",92,94,97,100):new FanCurve("balanced",50,65,82,100);
   case "performance":return pump?new FanCurve("performance",96,98,100,100):new FanCurve("performance",65,80,95,100);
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
 public FanCurve Edit(int point,int value){
  if(point<0||point>=3)throw new ArgumentOutOfRangeException("point");
  var result=(int[])duty.Clone();
  result[point]=Math.Max(point==0?Minimum:duty[point-1],Math.Min(value,duty[point+1]));
  return new FanCurve("custom",result);
 }
 public override string ToString(){return string.Join(",",duty);}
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
