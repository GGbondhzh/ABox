# Offline tests. The only entry point is FanTests, using a simulated controller.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'research\abox-fans'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$test = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using AWall;
class DirectPwm {
 public int[] FAN_CONTROL_MODE_BIT=new int[16];
 private bool TryApplyNct6687DrFanControl(int i,byte mode,byte value){return true;}
 private bool IsNct6687DrFanControlValid(int i){return true;}
}
class LegacyCurveWriter {
 private void Set6687DRControl(int i,byte value){}
}
class MixedDriver {
 public int[] FAN_CONTROL_MODE_BIT=new int[16];
 private bool TryApplyNct6687DrFanControl(int i,byte mode,byte value){return true;}
 private bool IsNct6687DrFanControlValid(int i){return true;}
 private void Set6687DRControl(int i,byte value){}
}
class WrongSignature {
 public int[] FAN_CONTROL_MODE_BIT=new int[16];
 private bool TryApplyNct6687DrFanControl(int i,byte mode,int value){return true;}
 private bool IsNct6687DrFanControlValid(int i){return true;}
}
class FanTests : IFanDevice,IFanOutput {
 public IFanOutput[] Outputs{get{return new IFanOutput[]{this};}}
 public int Tick,End=16,Restores;
 public bool NoRpmChange,FreezeRpm,FailWrite,FailSensor,Stuck,FailRestore,StallAtMinimum;
 public Func<int,double> Temperature=t=>40+t%8;
 public List<string> Messages=new List<string>();
 public double Cpu{get{return Temperature(Tick);}}
 public int Channel{get;set;}
 public string Name{get{return Layout.Find(Channel).Name;}}
 public bool InitialDutyUnavailable{get;set;}
 public bool NullDuty,AfterMissing,AfterWrong;
 public FanLayout Layout=FanLayout.Mortar;
 public SensorPacket Sensors{get{
  var s=new SensorPacket{Core=Cpu,Board=35};
  foreach(var port in Layout.Ports){
   s.Add(port.RpmId,port.RpmName,port.Matches(Channel)?Rpm:0);
   s.Add(port.DutyId,port.DutyName,port.Matches(Channel)?Duty:50);
  }
  return s;
 }}
 double output;
 public double Duty{get{return (Tick==0&&NullDuty)||(Tick>0&&AfterMissing)?double.NaN:Tick==1&&AfterWrong?70:output;}private set{output=value;}}
 public double Rpm{get{return StallAtMinimum&&output==20?249:NoRpmChange?800:FreezeRpm&&Tick>=8?1608:output*16+Tick;}}
 public List<int> History=new List<int>();
 public FanTests(int channel=4){Channel=channel;Duty=FanPort.IsPump(channel)?100:57;}
 public void Sample(){if(FailSensor&&Tick==7)throw new InvalidOperationException();}
 public void Set(int n){
  Check(Messages.Count>0&&Messages[0]=="ARMED");
  if(FailWrite)throw new InvalidOperationException();
  History.Add(n);
  if(!Stuck||Tick<6)Duty=n;
 }
 public void Restore(){Restores++;if(FailRestore)throw new InvalidOperationException();}
 static void Check(bool ok,[System.Runtime.CompilerServices.CallerLineNumber]int line=0){if(!ok)throw new Exception("Fan test failed on line "+line);}
 void Run(bool shouldFail){
  bool failed=false;
  try{
   FanSession.Run(this,new[]{new FanApproval(Channel,FanCurve.Preset("silent",Channel))},()=>Tick<End,()=>{Tick++;return true;},Messages.Add);
  }catch(InvalidOperationException){failed=true;}
  Check(shouldFail==failed);
  Check(Restores==(Messages.Contains("ARMED")?1:0));
  var receipt=new FanReceipt();
  foreach(var message in Messages)receipt.Accept(message.Split(' ')[0]);
  Check(receipt.Result==(Restores==0?"bios":FailRestore?"unconfirmed":"release_requested"));
 }
 static FanLayout Msi(string code,string version="1.0"){
  return FanLayout.For(new ControlBoard("MSI","MS-"+code,version));
 }
 static void MsiTests(){
  Check(Msi("7ZZZ")==null&&Msi("7E82","")==null&&Msi("7E57","unknown")==null);
  Check(Msi("7E41").Ports.Length==6&&Msi("7E41","2.0").Ports.Length==7);
  Check(Msi("7E42").Ports.Length==5&&Msi("7E42","2.1").Ports.Length==6);
  Check(Msi("7E57").Ports.Length==6&&Msi("7E57","2.0").Ports.Last().Name=="EZ Conn");
  Check(Msi("7E77").Ports.Last().Name=="EZ Conn"&&Msi("7E77","2.0").Ports.Length==5);
  Check(Msi("7E82","2.0").Find(3)==null&&Msi("7E82","3.1").Find(3).Name=="SYS_FAN3");
  Check(Msi("7E76").Ports.Length==3&&Msi("7E76").Find(FanPort.Pump)==null);
  Check(Msi("7E79").Ports.Any(p=>p.Name=="CHIPSET_FAN"&&p.Channel==0));
  Check(Msi("7E54").Ports.Length==6&&Msi("7E54").Ports.Last().Name=="SYS_FAN4");
  var godlike=Msi("7E48");
  Check(godlike.Ports.Length==11&&godlike.Find(9).RpmId.EndsWith("/fan/9"));
  Check(godlike.Ports[2].Name=="PUMP_SYS2"&&godlike.Ports[2].Channel==0&&godlike.Ports[2].RpmId==null);
  Check(!godlike.Ports.Any(p=>p.Name=="W_FLOW"));
  var z890=Msi("7E21");
  Check(z890.Ports.Length==11&&z890.Find(9)==null&&z890.Ports.Any(p=>p.Name=="SYS_FAN7"&&p.RpmId==null));
  var tomahawk=Msi("7E62");
  Check(tomahawk.Ports.Length==9&&tomahawk.Find(8).Name=="SYS_FAN6");
  foreach(var layout in new[]{godlike,tomahawk,FanLayout.Mortar,Msi("7E76"),Msi("7F08")}){
   string[] headers=layout.Ports.Select(p=>p.Name).ToArray();
   Check(headers.Distinct().Count()==headers.Length);
   var data=new SensorPacket();
   foreach(var p in layout.Ports)Check(p.Rpm(data)==null&&p.Duty(data)==null);
   foreach(int rpm in new[]{0,825,0}){
    foreach(var p in layout.Ports){
     if(p.RpmId==null){Check(p.Channel==0&&p.Rpm(data)==null);continue;}
     data.Add(p.RpmId,p.RpmName,rpm);
     Check(p.Rpm(data)==rpm);
    }
    Check(!layout.Mismatch(data)&&headers.SequenceEqual(layout.Ports.Select(p=>p.Name)));
   }
  }
  var old=FanLayout.For(new ControlBoard("MSI","B650M GAMING PLUS WIFI (MS-7E24)","1.0"));
  Check(old.Ports.Length==5&&old.Find(6).DutyName=="CPU Pump Fan"&&old.Find(1).RpmId=="/lpc/nct6687d/0/fan/2");
  Check(FanLayout.For(new ControlBoard("MSI","Other (MS-7E24)","1.0"))==null);
  var z=FanLayout.For(new ControlBoard("MSI","MEG Z790 GODLIKE MAX (MS-7D85)","2.0"));
  Check(z.Ports.Length==10&&z.Find(9)==null&&z.Ports[2].RpmId.EndsWith("/fan/8"));
  Check(z.Ports.Last().Name=="SYS_FAN7"&&!z.Ports.Any(p=>p.Name=="EZ Conn"));
 }
 static FanLayout Gbt(string board){
  return FanLayout.For(new ControlBoard("Gigabyte Technology Co., Ltd.",board,"x.x"));
 }
 static void GigabyteTests(){
  var b=Gbt("B650 AORUS ELITE AX");
  Check(b.Ite&&b.Chip=="IT8689E"&&b.Find(5).RpmId=="/lpc/it8689e/0/fan/0");
  Check(b.Find(6)==b.Find(4)&&b.Find(6).DutyId.EndsWith("/control/4")&&b.Find(12).RpmId.EndsWith("/fan/5"));
  Check(Gbt("Z690 GAMING X DDR4").Find(6).DutyId.EndsWith("/control/5"));
  Check(Gbt("B650 EAGLE AX").Find(6)==null&&Gbt("B650I AX").Ports.Length==3);
  Check(Gbt("B660M DS3H AX DDR4").Find(1).RpmId.EndsWith("/fan/2")&&Gbt("B660M DS3H AX DDR4").CpuId.EndsWith("/0"));
  Check(Gbt("unknown")==null&&Gbt("Z790 UD AC").Find(6).FanChannel==3);
  var x=Gbt("X870 AORUS ELITE WIFI7");
  Check(x.Ports.Length==8&&x.Secondary=="/lpc/it87952e/0"&&x.CpuId=="/lpc/it8696e/0/temperature/2");
  Check(x.Find(7)==x.Find(10)&&x.Find(8)==x.Find(11)&&x.Find(10).RpmId==x.Secondary+"/fan/0");
  Check(x.Find(12)==x.Find(13)&&x.Find(4).DutyId==x.Secondary+"/control/2");
  var data=new SensorPacket();
  data.Add(x.SuperIo+"/temperature/0","System #1",31);
  data.Add(x.SuperIo+"/fan/0","CPU Fan",720);
  data.Add(x.Secondary+"/fan/0","System Fan #5 / Pump",2630);
  Check(data.Board==31&&data.FanController=="multiple"&&!x.Mismatch(data)&&b.Mismatch(data));
  Check(x.Find(5).Rpm(data)==720&&x.Find(10).Rpm(data)==2630);
  data.Add(x.Secondary+"/fan/1","System Fan #5 / Pump",700);
  Check(x.Find(10).Rpm(data)==null);
  data.Add("/lpc/other/0/fan/0","Other",700);
  Check(x.Mismatch(data));
  data.FanIds["f:Other"]=null;
  Check(x.Mismatch(data));
  foreach(int ch in new[]{6,10,11,13}){
   var board=ch==6?b:x;
   Check(FanApproval.Decode("CONFIRM PWM "+ch+" 50,65,82,100",board)==null);
   Check(FanApproval.Decode("CONFIRM PWM "+ch+" 90,92,96,100",board)!=null);
   var pump=new FanTests(ch){Layout=ch==6?b:x,NullDuty=true,InitialDutyUnavailable=true};
   pump.Run(false);Check(pump.History.Min()>=90&&pump.History.Take(3).SequenceEqual(new[]{100,90,100}));
  }
  foreach(int ch in new[]{4,5,7,8,12}){
   var fan=new FanTests(ch){Layout=x,NullDuty=true,InitialDutyUnavailable=true};
   fan.Run(false);Check(fan.History.First()==100&&fan.History.Last()<90&&fan.Messages.First()=="ARMED");
   var packet=new JavaScriptSerializer().Deserialize<SensorPacket>(fan.Messages[1].Split(new[]{' '},4)[3]);
   Check(x.Find(ch).Duty(packet)==100&&!x.Mismatch(packet));
  }
  var missing=new FanTests{NullDuty=true};missing.Run(true);Check(missing.History.Count==0);
  foreach(bool drop in new[]{true,false}){
   var failure=new FanTests(5){Layout=x,NullDuty=true,InitialDutyUnavailable=true,AfterWrong=!drop,AfterMissing=drop};
   failure.Run(true);Check(failure.Restores==1&&failure.Tick==1&&failure.History.SequenceEqual(new[]{100}));
  }
 }
 sealed class Bank:IFanDevice {
  internal FanTests[] Fans={new FanTests(FanPort.Cpu),new FanTests(FanPort.Pump),new FanTests(1)};
  public IFanOutput[] Outputs{get{return Fans;}}
  public double Cpu{get{return 55;}}
  public int Tick;
  public SensorPacket Sensors{get{
   var data=new SensorPacket{Core=Cpu};
   foreach(var f in Fans){
    var p=f.Layout.Find(f.Channel);
    data.Add(p.RpmId,p.RpmName,f.Rpm);data.Add(p.DutyId,p.DutyName,f.Duty);
   }
   return data;
  }}
  public void Sample(){foreach(var f in Fans){f.Tick=Tick;f.Sample();}}
  internal List<string> Events=new List<string>();
  internal void Run(string profile,bool fail,FanApproval[] custom=null){
   foreach(var f in Fans)f.Messages=Events;
   var group=custom??Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Preset(profile,f.Channel))).ToArray();
   group=FanApproval.Decode(FanApproval.Encode(group),FanLayout.Mortar);
   Check(group.Length==Fans.Length);
   bool failed=false;
   try{FanSession.Run(this,group,()=>Tick<22,()=>{Tick++;return true;},Events.Add);}
   catch(InvalidOperationException){failed=true;}
   Check(failed==fail);
  }
 }
 static void RevisionTests(){
  var bank=new Bank();
  var initial=bank.Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Preset("balanced",f.Channel))).ToArray();
  var changes=new FanRevisions(initial);
  var single=new FanRevisions(initial);
  single.Queue(ch=>FanCurve.Preset("performance",ch),1);
  var a1=single.Take();
  single.Queue(ch=>FanCurve.Preset("silent",ch),FanPort.Cpu);
  single.Applied(a1.Substring(7));
  Check(single.Current[0]==initial[0]&&single.Current[1]==initial[1]&&single.Current[2].Curve.Name=="performance");
  single.Applied(single.Take().Substring(7));
  Check(single.Current[0].Curve.Name=="silent"&&single.Current[1]==initial[1]&&single.Current[2].Curve.Name=="performance");
  try{single.Queue(ch=>FanCurve.Preset("silent",ch),2);Check(false);}catch(InvalidOperationException){}
  Check(!changes.Pending&&changes.Take()==null);
  changes.Queue(ch=>FanCurve.Preset("silent",ch));
  string first=changes.Take();
  Check(changes.Pending&&first.StartsWith("CURVES ")&&changes.Current==initial);
  changes.Queue(ch=>FanCurve.Preset("performance",ch));
  changes.Queue(ch=>FanCurve.Preset("balanced",ch).Edit(0,FanPort.IsPump(ch)?91:54,ch)
   .Edit(1,FanPort.IsPump(ch)?100:70,ch));
  Check(changes.Take()==null);
  try{changes.Applied("invalid");Check(false);}catch(System.IO.InvalidDataException){}
  changes.Applied(first.Substring(7));
  Check(changes.Pending&&changes.Current.All(a=>a.Curve.Name=="silent"));
  string last=changes.Take();
  Check(FanApproval.Revision(last.Substring(7),initial).Select(c=>c[0]).SequenceEqual(new[]{54,91,54}));
  changes.Applied(last.Substring(7));
  Check(!changes.Pending&&changes.Current.All(a=>a.Curve.Name=="custom"));
  foreach(var bad in new[]{"","bad",first,"45,50,85,100","45,55,75,100 45,55,75,100 45,55,75,100",
   "45,55,75,100 90,95,99,100 65,55,75,100","45,55,75,100 90,95,99,100 45,55,75,98"})
   Check(FanApproval.Revision(bad,initial)==null);
  foreach(var bad in new[]{false,true}){
   bank=new Bank();
   foreach(var f in bank.Fans){f.Messages=bank.Events;if(f.Channel!=6)f.Duty=45;}
   bool failed=false;
   try{
    FanSession.Run(bank,initial,()=>bank.Tick<30,()=>{bank.Tick++;return true;},bank.Events.Add,
     ()=>bank.Tick==13?(bad?"bad":FanApproval.Points(changes.Current)):null);
   }catch(InvalidOperationException){failed=true;}
   Check(failed==bad&&bank.Fans.All(f=>f.Restores==1)&&bank.Events.Last()=="RELEASE");
   Check(bank.Events.Count(e=>e.StartsWith("APPLIED "))==(bad?0:1));
   Check(bank.Events.Count(e=>e=="ARMED")==1&&bank.Events.Count(e=>e.StartsWith("CAL "))==11);
   if(!bad)Check(bank.Fans.Select(f=>f.Duty).SequenceEqual(new double[]{70,100,70}));
  }
 }
 static void LiveEditTests(){
  using(var stop=new System.Threading.ManualResetEvent(false))
  using(var edit=new System.Threading.AutoResetEvent(true)){
   var clock=new FanSampleClock(stop,edit);
   Check(!clock.Wait());
  }
  var bank=new Bank();
  foreach(var f in bank.Fans){f.Messages=bank.Events;if(f.Channel!=FanPort.Pump)f.Duty=60;}
  var initial=bank.Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Preset("balanced",f.Channel))).ToArray();
  int edits=0,applied=0;
  string next=null;
  FanSession.Run(bank,initial,()=>bank.Tick<12,()=>{
   if(bank.Tick==11&&edits<80){
    // Updates interleaved with the normal sample must neither use the initial 60% as a floor
    // nor defer small decreases, advance the other fans' cooldown or trip the stale counter.
    int value=20+edits++%2;
    next="50,65,80,100 95,95,100,100 "+value+","+value+",45,100";
    return false;
   }
   bank.Tick++;return true;
  },message=>{
   bank.Events.Add(message);
   if(message.StartsWith("APPLIED ")){
    Check(bank.Tick==11&&bank.Fans[2].Duty==20+applied++%2);
    Check(bank.Fans[0].Duty==65&&bank.Fans[1].Duty==95);
   }
  },()=>{string revision=next;next=null;return revision;});
  Check(applied==80&&bank.Fans.All(f=>f.Restores==1));
  Check(bank.Events.Count(e=>e=="ARMED")==1&&bank.Events.Count(e=>e.StartsWith("CAL "))==11);
  Check(bank.Events.Any(e=>e.StartsWith("RUN 65,95,20 20,90,20 ")));
  var stall=new Bank();
  stall.Fans[2].StallAtMinimum=true;
  var low=(FanApproval[])initial.Clone();
  low[2]=new FanApproval(1,FanCurve.Parse("20,20,20,100"));
  stall.Run("custom",true,low);
  Check(stall.Fans[2].History.Last()==20&&stall.Fans.All(f=>f.Restores==1)&&stall.Events.Last()=="RELEASE");
  var hot=new FanTests{Temperature=t=>t<6?40:85};
  FanSession.Run(hot,new[]{new FanApproval(hot.Channel,FanCurve.Preset("balanced"))},()=>hot.Tick<7,
   ()=>{hot.Tick++;return true;},hot.Messages.Add,()=>hot.Tick==6?"20,20,20,100":null);
  Check(hot.Messages.Contains("APPLIED 20,20,20,100")&&hot.Duty==100&&hot.Restores==1);
 }
 static void ResumeTests(){
  foreach(string mode in new[]{"silent","balanced","performance","custom"}){
   var bank=new Bank();
   var group=bank.Fans.Select(f=>new FanApproval(f.Channel,mode=="custom"?
    FanCurve.Parse(f.Channel==6?"91,93,95,100":"20,28,60,100"):FanCurve.Preset(mode,f.Channel),true)).ToArray();
   bank.Run(mode,false,group);
   Check(bank.Events[1].StartsWith("RUN ")&&!bank.Events.Any(e=>e.StartsWith("CAL ")));
   for(int i=0;i<group.Length;i++)Check(bank.Fans[i].History.Single()==group[i].Curve.Target(55));
  }
  var mixed=new Bank();
  mixed.Run("balanced",false,mixed.Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Preset("balanced",f.Channel),f.Channel!=1)).ToArray());
  Check(mixed.Fans[0].History.Single()==65&&mixed.Fans[1].History.Single()==95&&mixed.Fans[2].History.First()==100);
  Check(mixed.Events.Count(e=>e.StartsWith("CAL "))==5);
  var pump=new FanTests(FanPort.Pump);
  bool pumpStopped=false;
  try{
   FanSession.Run(pump,new[]{new FanApproval(6,FanCurve.Preset("balanced",6),true)},()=>pump.Tick<4,
    ()=>{pump.Tick++;pump.NoRpmChange=true;return true;},pump.Messages.Add);
  }catch(InvalidOperationException){pumpStopped=true;}
  Check(pumpStopped&&pump.Tick==1&&pump.History.Single()==95&&pump.Restores==1);
  var low=new FanApproval(1,FanCurve.Parse("20,20,40,100"),true);
  foreach(var fan in new[]{new FanTests(1){Duty=100,Temperature=t=>85},new FanTests(1){Temperature=t=>t<2?40:85},
   new FanTests(1){StallAtMinimum=true},new FanTests(1){InitialDutyUnavailable=true,NullDuty=true},
   new FanTests(1){InitialDutyUnavailable=true,NullDuty=true,AfterWrong=true}}){
   bool failed=false;
   try{FanSession.Run(fan,new[]{low},()=>fan.Tick<14,()=>{fan.Tick++;return true;},fan.Messages.Add);}
   catch(InvalidOperationException){failed=true;}
   Check(failed==(fan.StallAtMinimum||fan.AfterWrong)&&fan.Restores==1);
   Check(fan.History.First()==low.Curve.Target(fan.Temperature(0)));
   if(!failed)Check(fan.History.Last()==low.Curve.Target(fan.Temperature(13)));
  }
  foreach(string bad in new[]{"R","RR1","R0","R99","R6","R1 20,20,40,100 1"})
   Check(FanApproval.Decode("CONFIRM PWM "+bad+" 20,20,40,100",FanLayout.Mortar)==null);
 }
 static void GroupTests(){
  ResumeTests();
  LiveEditTests();
  RevisionTests();
  var all=new Bank{Fans=FanLayout.Mortar.Ports.Where(p=>p.Channel!=0).Select(p=>new FanTests(p.Channel)).ToArray()};
  var custom=all.Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Parse(FanPort.IsPump(f.Channel)?
   "92,95,98,100":"55,"+(55+5*f.Channel)+",85,100"))).ToArray();
  all.Run("custom",false,custom);
  Check(all.Fans.Length==6&&all.Fans.All(f=>f.Restores==1&&f.Duty==custom.Single(a=>a.Channel==f.Channel).Curve[1]));
  Check(all.Fans.Select(f=>f.Duty).Distinct().Count()==6&&all.Events.First(e=>e.StartsWith("RUN ")).Split(' ')[1].Split(',').Length==6);
  var close=new Bank{Fans=all.Fans.Select(f=>new FanTests(f.Channel)).ToArray()};
  var fine=close.Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Parse(FanPort.IsPump(f.Channel)?
   "92,96,98,100":"55,"+(60+f.Channel)+",85,100"))).ToArray();
  close.Run("custom",false,fine);
  // A decrease of one or two percentage points stays in the anti-hunting dead band.
  Check(close.Fans.Select(f=>f.Duty).SequenceEqual(new double[]{65,96,61,62,65,65}));
  foreach(string name in new[]{"silent","balanced","performance"}){
   var bank=new Bank();
   bank.Fans[0].Duty=bank.Fans[2].Duty=42;
   bank.Run(name,false);
   Check(bank.Tick==22&&bank.Events.Count(m=>m=="ARMED")==1&&bank.Events.Last()=="RELEASE");
   Check(bank.Events.Take(12).All(m=>!m.StartsWith("RUN"))&&bank.Events[12].StartsWith("RUN "));
   Check(bank.Fans.All(f=>f.Restores==1&&f.Duty==FanCurve.Preset(name,f.Channel).Target(55)));
   Check(bank.Fans[0].Duty>bank.Fans[2].Duty&&bank.Fans[1].History.Min()>=90);
  }
  var noFeedback=new Bank();noFeedback.Fans[2].NullDuty=true;noFeedback.Run("balanced",true);
  Check(noFeedback.Fans.All(f=>f.History.Count==0&&f.Restores==0)&&noFeedback.Events.Single()=="NOOP");
  var write=new Bank();write.Fans[1].FailWrite=true;write.Run("balanced",true);
  Check(write.Fans.Select(f=>f.Restores).SequenceEqual(new[]{1,1,0})&&write.Events.Last()=="RELEASE");
  var failed=new Bank();failed.Fans[1].FailRestore=true;failed.Run("balanced",true);
  Check(failed.Fans.All(f=>f.Restores==1)&&!failed.Events.Contains("RELEASE"));
  var stale=new Bank();stale.Fans[1].FailSensor=true;stale.Run("silent",true);
  Check(stale.Fans.All(f=>f.Restores==1)&&stale.Events.Last()=="RELEASE");
  var pump=new Bank();pump.Fans[1].NoRpmChange=true;pump.Run("performance",true);
  Check(pump.Fans.All(f=>f.Restores==1)&&!pump.Events.Any(e=>e.StartsWith("RUN")));
 }
 static void ExchangeTests(){
  // Exercise only the duplex protocol. Never call Begin, Work or any service entry point.
  var bank=new Bank();
  var ports=bank.Fans.Select(f=>f.Layout.Find(f.Channel)).ToArray();
  var initial=bank.Fans.Select(f=>new FanApproval(f.Channel,FanCurve.Preset("balanced",f.Channel))).ToArray();
  var client=new FanClient();
  const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
  Action<string,object> inject=(field,value)=>typeof(FanClient).GetField(field,flags).SetValue(client,value);
  inject("receipt",new FanReceipt());
  inject("revisions",new FanRevisions(initial));
  inject("ports",ports);
  var exchange=typeof(FanClient).GetMethod("Exchange",flags);
  var wake=typeof(FanClient).GetField("wake",flags);
  string name="ABox.FanTests."+Guid.NewGuid().ToString("N");
  var mode=System.IO.Pipes.PipeDirection.InOut;
  var options=System.IO.Pipes.PipeOptions.Asynchronous;
  using(var changed=new System.Threading.AutoResetEvent(false))
  using(var server=new System.IO.Pipes.NamedPipeServerStream(name,mode,1,System.IO.Pipes.PipeTransmissionMode.Byte,options))
  using(var peer=new System.IO.Pipes.NamedPipeClientStream(".",name,mode,options)){
   var connected=server.WaitForConnectionAsync();
   peer.Connect(2000);Check(connected.Wait(2000));
   client.Changed+=delegate{changed.Set();};
   var utf8=new System.Text.UTF8Encoding(false);
   using(var input=new System.IO.StreamReader(server,utf8)){
    var worker=new System.Threading.Tasks.Task(()=>exchange.Invoke(client,new object[]{server,input}),
     System.Threading.Tasks.TaskCreationOptions.LongRunning);
    inject("session",worker);
    inject("heartbeat",unchecked(Environment.TickCount-500));
    worker.Start();
    using(var reader=new System.IO.StreamReader(peer,utf8,false,1024,true))
    using(var writer=new System.IO.StreamWriter(peer,utf8,1024,true){NewLine="\n",AutoFlush=true}){
     Func<string> receive=()=>{
      var line=reader.ReadLineAsync();
      Check(line.Wait(2000));
      return line.Result;
     };
     string sensors=new JavaScriptSerializer().Serialize(bank.Sensors);
     Check(client.RestartBlocker(true)!=null);
     writer.WriteLine("ARMED");
     writer.WriteLine("RUN 65,95,60 20,90,20 "+sensors);
     Check(changed.WaitOne(2000)&&client.Running&&!client.Pending);
     Check(client.RestartBlocker(true)==null&&client.RestartBlocker(false)!=null);
     Check(ports.Select(p=>client.Target(p).Value).SequenceEqual(new[]{65,95,60}));
     Check(ports.Select(p=>client.Floor(p).Value).SequenceEqual(new[]{20,90,20}));
     Check(ports[0].Duty(bank.Sensors)==57&&client.Target(FanLayout.Mortar.Find(2))==null);

     // Synchronize with the idle pipe thread. The edit must wake it even if no
     // telemetry arrives. Observe its signal instead of asserting wall-clock latency.
     client.Pulse();Check(receive()=="PING");
     Check(System.Threading.SpinWait.SpinUntil(()=>wake.GetValue(client)!=null,1000));
     var idle=(System.Threading.Tasks.TaskCompletionSource<bool>)wake.GetValue(client);
     client.Update(ch=>FanCurve.Preset("silent",ch),0);
     Check(idle.Task.IsCompleted&&client.RestartBlocker(true)!=null);
     var first=receive();
     Check(first=="CURVES 45,55,70,100 90,90,95,100 45,45,60,100");
     client.Update(ch=>FanCurve.Preset("balanced",ch),FanPort.Cpu);
     client.Update(ch=>FanCurve.Preset("performance",ch),FanPort.Cpu);
     client.Update(ch=>FanCurve.Parse("20,20,70,100"),1);
     int now=Environment.TickCount;
     Check(System.Threading.SpinWait.SpinUntil(()=>Environment.TickCount!=now,1000));
     client.Pulse();Check(receive()=="PING"&&client.Pending&&client.Active==initial);
     writer.WriteLine("APPLIED "+first.Substring(7));
     Check(changed.WaitOne(2000)&&client.Pending&&client.Active.All(a=>a.Curve.Name=="silent"));
     var second=receive();
     Check(second=="CURVES 65,80,95,100 90,90,95,100 20,20,70,100");
     writer.WriteLine("APPLIED "+second.Substring(7));
     Check(changed.WaitOne(2000)&&!client.Pending&&FanApproval.Points(client.Active)==second.Substring(7));
     writer.WriteLine("RUN 80,90,20 20,90,20 "+sensors);
     Check(changed.WaitOne(2000)&&client.Target(ports[0])==80&&client.Target(ports[2])==20&&client.Floor(ports[2])==20);
     Check(client.RestartBlocker(true)==null);
     client.Stop();Check(receive()=="STOP"&&client.RestartBlocker(true)!=null);
     writer.WriteLine("RELEASE");
    }
    peer.Close();
    Check(worker.Wait(2000));
    client.Pulse();
    Check(client.RestartBlocker(false)==null);
    Check(!client.Busy&&client.State=="release_requested"&&client.Target(ports[0])==null&&client.Floor(ports[1])==null);
   }
  }
 }
 public static void Main(){
  ExchangeTests();
  GroupTests();
  MsiTests();
  GigabyteTests();
  var headers=FanLayout.Mortar;
  var commands=new System.IO.StringReader("PING\nSTOP\n");
  Check(FanService.ReadCommand(commands,4)=="PING"&&FanService.ReadCommand(commands,4)=="STOP");
  foreach(string bad in new[]{"PING","PING!\n","PI\0G\n","PING\r\n","\u0100\n"})
   Check(FanService.ReadCommand(new System.IO.StringReader(bad),4)==null);
  string identity="MSI|test|2.0",folder=@"D:\ABox\bin-desktop";
  var policy=new[]{identity,folder,"49"};
  Check(FanInstallation.Matches(headers,identity,folder,49,policy));
  Check(FanInstallation.Matches(headers,identity,folder.ToUpperInvariant(),17,policy));
  foreach(int invalid in new[]{0,2,51,-1,1<<FanPort.Last})
   Check(!FanInstallation.Matches(headers,identity,folder,invalid,policy));
  Check(!FanInstallation.Matches(headers,identity+"x",folder,1,policy));
  Check(!FanInstallation.Matches(headers,identity,folder+"-copy",1,policy));
  Check(!FanInstallation.Matches(headers,identity,folder,1,new[]{identity,folder,"-1"}));
  Check(!FanInstallation.ValidMask(headers,1<<6));
  var hybridBoard=Gbt("B650 AORUS ELITE AX");
  Check(FanInstallation.ValidMask(hybridBoard,8)&&FanInstallation.ValidMask(hybridBoard,32));
  Check(!FanInstallation.ValidMask(hybridBoard,8|32));
  Check(LocalFanDevice.SupportsDirectPwm(typeof(DirectPwm)));
  Check(!LocalFanDevice.SupportsDirectPwm(null));
  Check(!LocalFanDevice.SupportsDirectPwm(typeof(LegacyCurveWriter)));
  Check(!LocalFanDevice.SupportsDirectPwm(typeof(MixedDriver)));
  Check(!LocalFanDevice.SupportsDirectPwm(typeof(WrongSignature)));
  var original=FanCurve.Preset("silent");
  var ticket=new FanApproval(2,original);
  Check(ticket.Valid(2,original,true,false));
  Check(!ticket.Valid(2,FanCurve.Preset("silent"),true,false));
  Check(!ticket.Valid(2,FanCurve.Parse(original.ToString()).Edit(0,46,2),true,false));
  Check(!ticket.Valid(1,original,true,false));
  Check(!ticket.Valid(2,original,false,false));
  Check(!ticket.Valid(2,original,true,true));
  var layoutMsi=FanLayout.Mortar;
  Check(FanApproval.Decode("CONFIRM PWM 2 "+original,layoutMsi).Single().Channel==2);
  foreach(string bad in new[]{"CONFIRM DC 2 ","CONFIRM UNKNOWN 2 ","CONFIRM 2 ","CONFIRM PWM 0 ","CONFIRM PWM 6 ","CONFIRM PWM 10 ","CONFIRM PWM 1 45,70,75,100 1 "})
   Check(FanApproval.Decode(bad+original,layoutMsi)==null);
  Check(FanApproval.Decode("CONFIRM PWM 5 "+original,layoutMsi).Single().Channel==FanPort.Cpu);
  Check(FanApproval.Decode("CONFIRM PWM 6 90,92,96,100",layoutMsi).Single().Channel==FanPort.Pump);
  Check(FanApproval.Decode("CONFIRM PWM 4 45,55,75,100 6 90,92,96,100",Gbt("B650 AORUS ELITE AX"))==null);
  Check(!new FanApproval(6,original).Valid(6,original,true,false));
  Check(FanLayout.Mortar.Ports.Length==7&&FanLayout.Mortar.Find(0)==null&&FanLayout.Mortar.Find(7)==null);
  var readings=new SensorPacket();
  readings.Add("/lpc/nct6687dr/0/fan/1","Pump Fan #1",3234);
  readings.Add("/lpc/nct6687dr/0/control/1","Pump Fan",100);
  readings.Add("/lpc/nct6687dr/0/fan/10","System Fan #1",0);
  var pump=FanLayout.Mortar.Find(FanPort.Pump);
  Check(pump.Rpm(readings)==3234&&pump.Duty(readings)==100);
  Check(FanLayout.Mortar.Find(1).Rpm(readings)==0&&FanLayout.Mortar.Find(2).Rpm(readings)==null);
  Check(FanLayout.Mortar.Find(FanPort.Cpu).RpmId==FanLayout.Mortar.SuperIo+"/fan/0"&&pump.DutyId==FanLayout.Mortar.SuperIo+"/control/1");
  Check(FanLayout.Mortar.Find(4).DutyId==FanLayout.Mortar.SuperIo+"/control/13"&&FanLayout.Mortar.Ports[6].RpmId==FanLayout.Mortar.SuperIo+"/fan/3");
  const string maker="Micro-Star International Co., Ltd.",model="MAG B850M MORTAR MAX WIFI (MS-7E92)";
  var msi=new ControlBoard(maker,model,"2.0");
  var asus=new ControlBoard("ASUSTeK COMPUTER INC.","ROG STRIX B850-A GAMING WIFI","Rev 1.xx");
  var gigabyte=new ControlBoard("Gigabyte","B650 AORUS ELITE AX","x.x");
  var boards=new[]{msi,asus,gigabyte};
  foreach(var board in boards){
   foreach(var other in boards)if(board!=other){
    var mixed=new ControlBoard(board.Vendor,other.Product,other.Version);
    Check(FanLayout.For(mixed)==null);
    Check(board.FanKey!=other.FanKey);
    var otherCpu=FanLayout.For(other).Find(FanPort.Cpu);
    var sample=new SensorPacket();
    sample.Add(otherCpu.RpmId,otherCpu.RpmName,1234);
    sample.Add(otherCpu.DutyId,otherCpu.DutyName,63);
    var layout=FanLayout.For(board);
    Check(layout.Mismatch(sample)&&layout.Find(FanPort.Cpu).Rpm(sample)==null&&layout.Find(FanPort.Cpu).Duty(sample)==null);
   }
   Check((FanConflict.Reason(board,"DCv2",false)!=null)==board.Msi);
   Check((FanConflict.Reason(board,"AsusFanControlService",true)!=null)==board.Asus);
   foreach(string name in new[]{"GCC","SIV","EasyTuneEngineService"})
    Check((FanConflict.Reason(board,name,true)!=null)==board.Gigabyte);
   Check(FanConflict.Reason(board,"MSI.CentralServer",true)==null&&FanConflict.Reason(board,"GCCMbSensord",true)==null);
   Check(FanConflict.Reason(board,"ABox.Sensors",true)!=null&&FanConflict.Reason(board,"ABox.Sensors",false)==null);
   Check(FanConflict.Reason(board,"FanControl",false)!=null&&FanConflict.Reason(board,"gcc",true)==null);
  }
  var noId=new SensorPacket();noId.Rpm["CPU Fan"]=990;
  Check(FanLayout.Mortar.Mismatch(noId)&&FanLayout.Mortar.Find(FanPort.Cpu).Rpm(noId)==null);
  noId.FromInstalledReader=true;
  Check(!FanLayout.Mortar.Mismatch(noId)&&FanLayout.Mortar.Find(FanPort.Cpu).Rpm(noId)==990);
  foreach(var board in new[]{asus,gigabyte}){
   var layout=FanLayout.For(board);
   Check(layout.Mismatch(noId)&&layout.Find(FanPort.Cpu).Rpm(noId)==null);
  }
  noId.FanController=FanLayout.For(asus).SuperIo;
  Check(FanLayout.Mortar.Mismatch(noId)&&FanLayout.Mortar.Find(FanPort.Cpu).Rpm(noId)==null);
  Check(FanLayout.For(msi).Ports.Length==7);
  Check(FanLayout.For(new ControlBoard(maker,model,"1.0"))==null);
  Check(FanLayout.For(new ControlBoard(maker,model,null))==null);
  Check(FanLayout.For(new ControlBoard(maker,"MAG B850M MORTAR WIFI (MS-7E61)","1.0")).Chip=="NCT6687DR");
  Check(FanLayout.For(new ControlBoard("Other",model,"2.0"))==null);
  var strix=FanLayout.For(asus);
  Check(strix.Chip=="NCT6701D"&&strix.Find(5).RpmId.EndsWith("/fan/0")&&strix.Find(1).DutyId.EndsWith("/control/2"));
  Check(strix.Ports.Last().Channel==0&&strix.Find(7)==null);
  Check(strix.Mismatch(readings)&&!FanLayout.Mortar.Mismatch(readings));
  readings.Add("/lpc/nct6701d/0/fan/0","CPU Fan",1000);
  Check(strix.Mismatch(readings)&&FanLayout.Mortar.Mismatch(readings));
  var carbon=FanLayout.For(new ControlBoard(maker,"MPG X870E CARBON WIFI (MS-7E49)","1.0"));
  Check(carbon.Ports.Length==8&&carbon.Find(8)==null&&carbon.Find(9)==null&&carbon.Find(7).DutyId.EndsWith("/control/14"));
  var prime=FanLayout.For(new ControlBoard("ASUS","PRIME B650-PLUS","Rev 1.xx"));
  Check(prime.Chip=="NCT6799D"&&prime.Find(5).RpmId.EndsWith("/fan/1")&&prime.Find(6).DutyId.EndsWith("/control/5"));
  Check(FanLayout.For(new ControlBoard("ASUS","OTHER","1.0"))==null);
  var aborted=new FanReceipt();
  aborted.Accept("ERROR");Check(aborted.Result=="unconfirmed");
  aborted.Accept("ARMED");aborted.Accept("RUN");aborted.Accept("ERROR");
  Check(aborted.Active&&aborted.Result=="unconfirmed");
  try{aborted.Accept("NOOP");Check(false);}catch(System.IO.InvalidDataException){}
  Check(aborted.Result=="unconfirmed");
  try{new FanReceipt().Accept("RELEASE");Check(false);}catch(System.IO.InvalidDataException){}
  foreach(var name in new[]{"quiet","silent","balanced","performance"}){
   var curve=FanCurve.Preset(name);
   Check(FanCurve.Parse(curve.ToString()).ToString()==curve.ToString());
   int previous=0;
   for(int t=10;t<=100;t++){
    int v=curve.Target(t);
    Check(v>=45&&v>=previous&&v<=100);
    previous=v;
   }
   Check(curve.Target(85)==100);
   Check(curve.Edit(1,62,1).Name=="custom"&&curve.Name!="custom");
   var custom=FanCurve.Parse(curve.ToString());
   Check(custom.Edit(0,101,1)[0]==curve[1]);
   Check(custom.Edit(2,1,1)[2]==curve[1]);
  }
  Check(FanApproval.Decode("CONFIRM PWM 5 20,20,20,100 1 20,30,40,100",headers).Length==2);
  Check(FanApproval.Decode("CONFIRM PWM 6 89,95,98,100",headers)==null);
  Check(original.Edit(0,1,1)[0]==20&&FanCurve.Preset("balanced",6).Edit(0,20,6)[0]==90);
  foreach(string s in new[]{"19,50,80,100","45,50,80,95","45,90,60,100","45,50,800,100","45,55,70","bad","","0"})
   Check(FanCurve.Parse(s)==null);
  var fan=new FanTests();
  fan.Run(false);
  Check(fan.History[0]==100&&fan.History.Last()==45);
  for(int i=1;i<fan.History.Count;i++)Check(fan.History[i-1]-fan.History[i]<=5);
  new FanTests{End=0}.Run(false);
  new FanTests{End=2}.Run(false);
  // A single session must span the climb, sustained heat and controlled ramp-down.
  var hot=new FanTests{End=88,Temperature=t=>t<7?40+t:t<70?85:t<73?95:42};
  hot.Run(false);
  Check(hot.Tick==hot.End&&hot.Messages.Count==hot.End+2&&hot.Messages[hot.End+1]=="RELEASE");
  for(int t=7;t<73;t++){
   var fields=hot.Messages[t+1].Split(' ');
   Check(fields[0]=="RUN"&&fields[1]=="100");
  }
  Check(hot.Messages[74].Split(' ')[1]=="95"&&hot.Duty==45);
  var cpu=new FanTests(FanPort.Cpu);cpu.Run(false);
  var water=new FanTests(FanPort.Pump){End=26,Temperature=t=>t<19?40+t%6:85};
  water.Run(false);
  Check(water.History.Take(3).SequenceEqual(new[]{100,90,100})&&water.History.Min()>=90&&water.History.Last()==100);
  var last=water.Messages[water.Messages.Count-2].Split(new[]{' '},4);
  var packet=new JavaScriptSerializer().Deserialize<SensorPacket>(last[3]);
  Check(last[0]=="RUN"&&pump.Rpm(packet)>0&&pump.Duty(packet)==100&&packet.Rpm.Count==7&&packet.Duty.Count==7);
  new FanTests(FanPort.Pump){NoRpmChange=true}.Run(true);
  new FanTests(FanPort.Pump){End=6}.Run(false);
  new FanTests(FanPort.Pump){Temperature=t=>t>=6?75:45}.Run(true);
  var tooHot=new FanTests(FanPort.Pump){Temperature=t=>65};tooHot.Run(true);
  Check(tooHot.History.Count==0);
  var idle=new FanTests{Duty=0};idle.Run(true);Check(idle.History.Count==0);
  var stale=new FanTests{End=35,Temperature=t=>t<7?40+t:85,FreezeRpm=true};
  stale.Run(true);
  Check(stale.Tick==28);
  foreach(double bad in new[]{double.NaN,double.PositiveInfinity,0,127})
   new FanTests{Temperature=t=>t==7?bad:40+t}.Run(true);
  new FanTests{End=72,Temperature=t=>40}.Run(false);
  new FanTests{End=90,FreezeRpm=true}.Run(false);
  new FanTests{End=90,Temperature=t=>40,FreezeRpm=true}.Run(true);
  new FanTests{NoRpmChange=true}.Run(true);
  new FanTests{FailWrite=true}.Run(true);
  new FanTests{FailRestore=true}.Run(true);
  new FanTests{FailSensor=true}.Run(true);
  new FanTests{Stuck=true}.Run(true);
  Console.WriteLine("PASS: 20% custom PWM and stall recovery, live edits, pipe wakeups and acknowledgements, group calibration and rollback, locked profiles, Gigabyte ITE dual controllers, hybrid roles, automatic PWM handoff, MSI model and PCB layouts, empty headers, CPU and pump calibration, full telemetry, conflicts, PWM, approval, board version, receipt ordering, heartbeat, full speed, cooldown, sensor, write and recovery failures");
 }
}
'@
$source = Join-Path $out 'FanTests.cs'
$binary = Join-Path $out 'FanTests.exe'
Set-Content -LiteralPath $source -Value $test -Encoding UTF8
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /main:FanTests /define:FAN_SERVICE /reference:System.Management.dll /reference:System.ServiceProcess.dll /reference:System.Web.Extensions.dll /out:"$binary" "$source" "$root\src\Services\FanService.cs" "$root\src\Services\SensorWindowsService.cs" "$root\src\Platform\Fans\FanInstallation.cs" "$root\src\Features\Fans\FanCurve.cs" "$root\src\Features\Fans\FanPort.cs" "$root\src\Features\Fans\MsiFanLayout.cs" "$root\src\Platform\Hardware\ControlBoard.cs" "$root\src\Platform\Fans\FanConflict.cs" "$root\src\Platform\Fans\FanClient.cs" "$root\src\Platform\Fans\BoardTelemetry.cs" "$root\src\Platform\Hardware\SensorLink.cs" "$root\src\Platform\Hardware\SensorPacket.cs" "$root\src\App\AppPaths.cs" "$root\src\Services\LhmLibrary.cs" "/resource:$root\src\Services\lhm.lock,ABox.lhm.lock"
if ($LASTEXITCODE -ne 0) { throw 'Fan test compile failed' }
& $binary
if ($LASTEXITCODE -ne 0) { throw 'Fan tests failed' }
