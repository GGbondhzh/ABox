# Offline tests use a fake controller. -ReadOnlyProbe additionally opens the real
# HID interface with GENERIC_READ only. Neither mode calls HidD_SetFeature.
param([switch]$ReadOnlyProbe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = (Get-Content -LiteralPath "$root\src\Features\Lighting\LightingSession.cs" -Encoding UTF8 -Raw)
$source += Get-Content -LiteralPath "$root\src\Features\Lighting\UsbLightSession.cs" -Encoding UTF8 -Raw
$source += Get-Content -LiteralPath "$root\src\Platform\Hardware\ControlBoard.cs" -Encoding UTF8 -Raw
$source += Get-Content -LiteralPath "$root\src\Platform\Lighting\LightHid.cs" -Encoding UTF8 -Raw
$source += Get-Content -LiteralPath "$root\src\Platform\Lighting\UsbLightPort.cs" -Encoding UTF8 -Raw
foreach ($file in 'Platform\Hardware\SensorPacket.cs','Features\Fans\FanPort.cs','Features\Fans\MsiFanLayout.cs','Features\Fans\FanCurve.cs','Features\Hardware\ControlSettings.cs') {
    $source += [Environment]::NewLine + 'namespace AWall {' + [Environment]::NewLine
    $source += (Get-Content -LiteralPath "$root\src\$file" -Encoding UTF8 -Raw).Replace('namespace AWall {', '')
}
if ($ReadOnlyProbe) {
    $source += [Environment]::NewLine + 'namespace AWall {' + [Environment]::NewLine
    $source += (Get-Content -LiteralPath "$root\src\Platform\Lighting\MsiLightPort.cs" -Encoding UTF8 -Raw).Replace('namespace AWall {', '')
    $source += 'namespace AWall {public static class LightingProbe {public static int Read(){return MsiLightPort.Detect().Read().Length;}}}'
}
$source += @'

namespace AWall {
public class LightingOffline {
 sealed class FakeUsb:IUsbLightPort {
  public bool IsAura{get;set;}
  public int ProductId{get;set;}
  public bool Opened,Fail,Wrong;
  public int Fixed=2;
  public byte[] Map={0x21,0x10,0x20,0x11};
  public readonly System.Collections.Generic.List<byte[]> Sent=new System.Collections.Generic.List<byte[]>();
  public void Open(){Check(!Opened);Opened=true;}
  public void Dispose(){Opened=false;}
  public void Send(byte[] message){
   Check(Opened&&message.Length==(IsAura?65:64)&&message[0]==(IsAura?0xec:0xcc));
   int op=message[1];
   if(IsAura)Check((op==0x82||op==0xb0||op==0x31||op==0xb1||op==0x35||op==0x36||op==0x3f)&&message[4]==0);
   else Check(op==0x60||(op>=0x20&&op<=0x28));
   if(Fail)throw new IOException("disconnected");
   Sent.Add(message);
  }
  public byte[] Receive(){
   var data=new byte[IsAura?65:64];
   var op=Sent.Last()[1];
   if(IsAura){
    data[0]=0xec;data[1]=(byte)(op&127);
    if(op==0x82)System.Text.Encoding.ASCII.GetBytes("AULA3-AR32-0304").CopyTo(data,2);
    else if(op==0xb0){data[6]=2;data[31]=(byte)Fixed;}
    else{
     Check(op==0xb1&&Sent[Sent.Count-2][1]==0x31);
     int n=Sent[Sent.Count-2][2];data[2]=(byte)n;data[3]=n<Map.Length?Map[n]:(byte)0;
    }
   }else{
    Check(op==0x60);data[1]=1;data[0]=(byte)(ProductId==0x8297?0:0xcc);
    string id=ProductId==0x8297?"IT8297BX-GBX570":"IT5701-GIGABYTE V3.5";
    System.Text.Encoding.ASCII.GetBytes(Wrong?"Other":id).CopyTo(data,12);
   }
   return data;
  }
 }
 static void FanProfiles(){
  var layout=FanLayout.Mortar;
  string board=new ControlBoard("MSI",ControlBoard.Mortar,"2.0").Identity;
  var f=new FanSettings{Revision=board,Profile="balanced",Channel=FanPort.Cpu};
  var data=new SensorPacket();
  foreach(var p in layout.Ports){
   data.Add(p.RpmId,p.RpmName,p.Channel==3?0:850);
   data.Add(p.DutyId,p.DutyName,p.Channel==4?95:55);
  }
  Check(f.Plan(layout,null).Length==0);
  var channels=new[]{FanPort.Cpu,FanPort.Pump,1,2};
  foreach(string mode in new[]{"silent","balanced","performance","custom"}){
   f.Selected=1;f.Choose(mode);
   var group=f.Plan(layout,data);
   Check(f.Selected==0&&group.Select(a=>a.Channel).SequenceEqual(channels));
   Check(group.All(a=>a.Curve.Name==mode));
   if(mode=="custom")continue;
   Check(group.All(a=>a.Curve.ToString()==FanCurve.Preset(mode,a.Channel).ToString()));
   Check(group.Select(a=>a.Curve.ToString()).Distinct().Count()==3);
   string initial=f.Encode();
   Check(!f.Edit(FanPort.Cpu,0,51)&&!f.Edit(FanPort.Pump,0,92)&&!f.Edit(1,1,51));
   f.PumpMonitorOnly(FanPort.Pump,true);
   Check(f.Encode()==initial);
  }
  Check(f.Edit(1,0,56)&&f.For(2)[0]==56&&f.For(FanPort.Cpu)[0]==50);
  Check(f.Edit(FanPort.Pump,0,50)&&f.For(FanPort.Pump)[0]==90);
  f.Selected=1;
  Check(!f.Edit(2,0,55)&&f.Edit(1,0,54)&&f.Draft[0]==54&&f.For(2)[0]==56);
  Check(f.Plan(layout,data).Select(a=>a.Channel).SequenceEqual(channels));
  f.Selected=3;Check(f.Plan(layout,data).Select(a=>a.Channel).SequenceEqual(channels));
  f.Choose("performance");Check(f.For(1)[0]==55&&f.For(2)[0]==55);
  f=ControlSettings.Read<FanSettings>(f.Encode(),board);
  f.Choose("custom");Check(f.For(1)[0]==54&&f.For(2)[0]==56);
  Check(f.Edit(1,0,50)&&f.For(1)[0]==50&&f.For(2)[0]==56);
  // A legacy per-port preset is a custom curve, even with that port selected.
  f.PortProfiles[0]="performance";f=ControlSettings.Read<FanSettings>(f.Encode(),board);
  f.Selected=1;
  Check(f.Draft.Name=="custom"&&f.Draft.ToString()==FanCurve.Preset("performance",1).ToString());
  Check(f.Edit(1,0,57)&&f.PortProfiles[0]==null&&f.For(1)[0]==57&&f.For(2)[0]==56);
  Check(f.Plan(layout,data).All(a=>!a.Calibrated));
  f.Accept(f.Plan(layout,data));
  var saved=f.Encode();
  f=ControlSettings.Read<FanSettings>(saved,board);
  Check(f.Selected==0&&f.Enabled&&f.Confirmed&&f.Plan(layout,null,true).Select(a=>a.Channel).SequenceEqual(channels));
  Check(f.Plan(layout,null,true).All(a=>a.Calibrated)&&f.Plan(layout,data).All(a=>a.Calibrated));
  f.PumpMonitorOnly(FanPort.Pump,true);
  Check(!f.Enabled&&!f.Verified(FanPort.Pump)&&f.Plan(layout,null,true).Length==0);
  f.Choose("balanced");f.PumpMonitorOnly(FanPort.Pump,false);
  var fans=f.Plan(layout,data);
  Check(f.FixedPump(FanPort.Pump)&&fans.Length==3&&fans.All(a=>a.Channel!=FanPort.Pump));
  f.Accept(fans);
  f=ControlSettings.Read<FanSettings>(f.Encode(),board);
  Check(f.Enabled&&f.FixedPump(FanPort.Pump)&&f.Plan(layout,null,true).Length==3);
  f.Choose("custom");f.PumpMonitorOnly(FanPort.Pump,false);
  Check(!f.Verified(FanPort.Pump)&&f.Plan(layout,data).Length==4&&f.Plan(layout,null,true).Length==3);
  Check(f.Plan(layout,data).All(a=>a.Calibrated==(a.Channel!=FanPort.Pump)));
  f.Custom[5]="50,60,75,100";Check(!f.Valid);
  f=ControlSettings.Read<FanSettings>("{\"Curve\":\"48,56,70,100\",\"Single\":true,\"Channel\":2,\"Enabled\":true}","legacy");
  Check(f.Mode=="custom"&&f.For(2)[0]==48&&!f.Enabled);
  FanResume(layout,board,saved);
  FanWiring();
 }
 static void FanResume(FanLayout layout,string board,string saved){
  var low=ControlSettings.Read<FanSettings>(saved,board);
  Check(low.Edit(1,0,20)&&low.Edit(FanPort.Cpu,0,20));
  low=ControlSettings.Read<FanSettings>(low.Encode(),board);
  var active=low.Plan(layout,null,true);
  Check(active.Length==4&&active.Select(a=>a.Curve[0]).SequenceEqual(new[]{20,90,20,56}));
  foreach(int length in new[]{40,32}){
   var f=ControlSettings.Read<FanSettings>(saved,board);
   f.Revision=new string('a',length)+"|"+board;
   var legacy=f.Encode();
   var same=ControlSettings.Read<FanSettings>(legacy,board);
   Check(same.Revision==board&&same.Enabled&&same.For(1)[0]==57&&same.Plan(layout,null,true).Length==4);
   var changed=ControlSettings.Read<FanSettings>(legacy,board+"X");
   Check(!changed.Enabled&&!changed.Confirmed&&changed.For(1)[0]==57&&changed.Plan(layout,null,true).Length==0);
   f.Enabled=false;
   var off=ControlSettings.Read<FanSettings>(f.Encode(),board);
   Check(!off.Enabled&&off.Confirmed&&off.Plan(layout,null,true).Length==0);
   f.Enabled=true;f.Revision=new string('z',length)+"|"+board;
   Check(!ControlSettings.Read<FanSettings>(f.Encode(),board).Enabled);
  }
  // Invalid plans must fail as a whole, even if some headers still match.
  var bad=ControlSettings.Read<FanSettings>(saved,board);
  bad.VerifiedChannels=0;Check(bad.Plan(layout,null,true).Length==0);
  bad.VerifiedChannels=bad.ResumeMask;bad.Excluded=1<<(FanPort.Pump-1);
  Check(bad.Plan(layout,null,true).Length==0);
  bad.Excluded=0;bad.ResumeMask|=1<<(FanPort.OptFan-1);bad.VerifiedChannels=bad.ResumeMask;
  Check(bad.Plan(layout,null,true).Length==0&&bad.Plan(null,null,true).Length==0);
 }
 static void FanWiring(){
  var board=new ControlBoard("Gigabyte","B650 AORUS ELITE AX","1.0");
  var gig=FanLayout.For(board);
  var f=new FanSettings{Revision=board.Identity,Profile="balanced",Channel=FanPort.Cpu};
  var samples=new SensorPacket();
  foreach(var p in gig.Ports)samples.Add(p.RpmId,p.RpmName,950);
  var hybrid=gig.Find(4);
  f.Select(hybrid,4);
  Check(f.Role(hybrid)==0);
  f.Choose("custom");
  Check(f.Plan(gig,samples).All(a=>!gig.Find(a.Channel).Hybrid));
  f.Select(hybrid,4);f.Select(gig.Find(FanPort.OptPump),FanPort.OptPump);
  f.Selected=4;f.Accept(f.Plan(gig,samples));
  f=ControlSettings.Read<FanSettings>(f.Encode(),board.Identity);
  Check(f.Role(hybrid)==4&&f.Verified(4)&&f.Plan(gig,null,true).Length==gig.Ports.Length);
  f.Select(hybrid,FanPort.Pump);
  Check(!f.Enabled&&!f.Verified(4)&&!f.Verified(FanPort.Pump)&&f.Verified(FanPort.Cpu));
  Check(f.Plan(gig,null,true).Length==0&&f.Plan(gig,samples).Count(a=>FanPort.IsPump(a.Channel))==2);
  f.Accept(f.Plan(gig,samples));
  var saved=f.Encode();
  f=ControlSettings.Read<FanSettings>(saved,board.Identity);
  Check(f.Role(hybrid)==FanPort.Pump&&f.Verified(FanPort.Pump)&&f.Plan(gig,null,true).Length==gig.Ports.Length);
  Check(ControlSettings.Read<FanSettings>(saved,"another board").Roles==0);
  samples.Add("/lpc/test/0/fan/0","wrong",700);
  Check(f.Plan(gig,samples).Length==0&&f.Plan(gig,samples,true).Length==0);
  f.Roles|=1<<(hybrid.FanChannel-1);
  Check(f.Plan(gig,null,true).Length==0);
 }
 public static void Usb(){
  var fan=new FanSettings{Channel=1,Revision="gigabyte",Profile="custom"};
  fan.Accept(new[]{new FanApproval(1,fan.Draft)});
  var cfg=LightSettings.ForBackend(fan.Encode(),"gigabyte",8);
  Check(!cfg.Enabled&&!cfg.Confirmed);
  fan.Channel=FanPort.OptFan;
  fan.Edit(fan.Channel,0,46);
  fan.Accept(new[]{new FanApproval(fan.Channel,fan.Draft)});
  fan.Channel=FanPort.OptPump;
  Check(!fan.Verified(fan.Channel)&&fan.Draft[0]>=90);
  fan.Edit(fan.Channel,1,98);fan.Edit(fan.Channel,0,96);
  fan.Accept(new[]{new FanApproval(fan.Channel,fan.Draft)});
  fan=ControlSettings.Read<FanSettings>(fan.Encode(),"gigabyte");
  Check(fan.Verified(fan.Channel)&&fan.Enabled&&fan.Draft[0]==96);
  fan.Channel=FanPort.OptFan;
  Check(fan.Verified(fan.Channel)&&fan.Draft[0]==46);
  fan.Channel=7;
  Check(!fan.Verified(fan.Channel)&&fan.Draft[0]==45);
  FanProfiles();
  cfg.Follow=cfg.OnLock=true;
  cfg.Remember(8,new LightEffect{Color=123});cfg.Enabled=cfg.Verified=true;
  var saved=cfg.Encode();cfg=LightSettings.ForBackend(saved,"gigabyte",8);
  Check(cfg.Zone==8&&cfg.Enabled&&cfg.Follow&&cfg.OnLock&&cfg.Applied[7].Color==123&&cfg.Applied[6]==null);
  string identity="MSI|board|2.0|control.light";
  cfg.Revision=new string('a',40)+"|"+identity;
  var resumed=LightSettings.ForBackend(cfg.Encode(),identity,8);
  Check(resumed.Enabled&&resumed.Confirmed&&resumed.Applied[7].Color==123);
  Check(!LightSettings.ForBackend(cfg.Encode(),identity+".usb",8).Enabled);
  Check(!LightSettings.ForBackend(cfg.Encode(),identity,4).Enabled);
  resumed.Enabled=false;
  Check(!LightSettings.ForBackend(resumed.Encode(),identity,8).Enabled);
  cfg=LightSettings.ForBackend(saved,"asus-usb",4);
  Check(!cfg.Enabled&&cfg.Applied.Length==4&&cfg.Applied.All(x=>x==null));
  cfg.Remember(0,new LightEffect{Color=45},7);cfg.Enabled=cfg.Verified=true;
  Check(cfg.Applied[2].Color==45&&cfg.Applied[3]==null);
  Check(!LightSettings.ForBackend(cfg.Encode(),"other-board",4).Confirmed);
  var msi=new ControlBoard("MSI",ControlBoard.Mortar,"2.0");
  var asus=new ControlBoard("ASUS","PRIME B650-PLUS","Rev 1.xx");
  var gigabyte=new ControlBoard("Gigabyte Technology Co., Ltd.","Z490 VISION D","x.x");
  var unknown=new ControlBoard("Other",ControlBoard.Mortar,"2.0");
  Check(unknown.LightKey==null&&unknown.FanKey==null&&unknown.MsiCode==null);
  Check(msi.LightKey=="control.light"&&asus.LightKey=="control.light.asus.usb"&&gigabyte.LightKey=="control.light.gigabyte.usb");
  foreach(var board in new[]{msi,asus,gigabyte,unknown}){
   Check(LightHid.Product(board,@"\\?\hid#vid_0db0&pid_0076#mb")== (board.Msi?0x76:0));
   foreach(int pid in new[]{0x19af,0x1939,0x18f3})
    Check(LightHid.Product(board,@"\\?\HID#VID_0B05&PID_"+pid.ToString("X4")+"&mi_00#mb")== (board.Asus?pid:0));
   foreach(int pid in new[]{0x5702,0x8297})
    Check(LightHid.Product(board,@"\\?\hid#vid_048d&pid_"+pid.ToString("X4")+"#mb")== (board.Gigabyte?pid:0));
   Check(LightHid.Product(board,@"\\?\hid#vid_048d&pid_19af#mb")==0&&LightHid.Product(board,@"\\?\hid#vid_0b05&pid_5702#mb")==0);
   Check(LightHid.Product(board,@"\\?\hid#vid_048d&pid_57020#mb")==0&&LightHid.Product(board,@"\\?\hid#vid_048d&pid_5711#mb")==0);
   Check(LightHid.IsWriter(board,"LEDKeeper2")==board.Msi&&LightHid.IsWriter(board,"LightingService")==board.Asus);
   Check(LightHid.IsWriter(board,"RGBFusion")==board.Gigabyte&&LightHid.IsWriter(board,"GCC")==board.Gigabyte);
   Check(!LightHid.IsWriter(board,"gcc")&&LightHid.IsWriter(board,"SignalRgb")&&LightHid.IsWriter(board,"OpenRGB"));
  }
  var f=new FakeUsb{IsAura=true,ProductId=0x19af};
  var s=new UsbLightSession(f);
  Reject(()=>s.Apply(0,2,0,5));s.Enable();Reject(()=>s.Apply(5,2,0,5));
  Check(!f.Opened&&f.Sent.Count==0);
  s.Apply(2,4,0x102030,5);
  Check(s.AvailableMask==7&&f.Sent.Count==13);
  Check(f.Sent[10][1]==0x35&&f.Sent[10][2]==2&&f.Sent[10][5]==2);
  var rgb=f.Sent[11];
  Check(rgb[1]==0x36&&rgb[3]==4&&rgb[11]==16&&rgb[12]==32&&rgb[13]==48&&f.Sent.Last()[2]==0x55);
  Reject(()=>s.Apply(4,2,0,1));Check(f.Sent.Count==13);
  s.Lock();Check(s.Suspended&&f.Sent[14][11]==0);
  s.Unlock();Check(!s.Suspended&&f.Sent[17][11]==16);
  s.Apply(1,2,0x050A0F,2);
  Check(f.Sent[19][2]==1&&f.Sent[20][2]==3&&f.Sent[21][3]==3&&f.Sent[21][5]==2&&f.Sent[21][10]==6);
  s.Restore();Check(!s.Enabled&&!f.Opened&&f.Sent.Count==23);
  foreach(var bad in new[]{new FakeUsb{Fixed=15},new FakeUsb{Map=new byte[]{0x20,0x20}},new FakeUsb{Map=new byte[]{0x21}}}){
   bad.IsAura=true;s=new UsbLightSession(bad);s.Enable();Reject(()=>s.Apply(0,2,0,5));
   Check(!bad.Opened&&!s.Enabled&&!bad.Sent.Any(r=>r[1]==0x35||r[1]==0x36||r[1]==0x3f));
  }
  foreach(int id in new[]{0x5702,0x8297}){
   var g=new FakeUsb{ProductId=id};s=new UsbLightSession(g);s.Enable();s.Apply(8,4,0x123456,5);
   var r=g.Sent[1];
   Check(g.Sent.Count==3&&r[1]==0x27&&r[2]==128&&r[11]==2&&r[12]==90&&r[14]==0x56&&r[16]==0x12&&r[31]==1);
   Check(g.Sent[2][1]==0x28&&g.Sent[2][2]==128);
   s.Apply(0,0,0,5);Check(g.Sent.Count==12&&g.Sent.Last()[2]==255&&g.Sent[3][12]==0);
   g.Fail=true;Reject(()=>s.Apply(1,2,0,5));Check(s.NeedsRecovery);
   g.Fail=false;Reject(()=>s.Apply(1,2,0,5));s.Restore();Check(!g.Opened&&g.Sent.Count==12);
   g.Wrong=true;s.Enable();Reject(()=>s.Apply(1,2,0,5));Check(!g.Opened&&g.Sent.Count==13);
  }
 }
 sealed class Fake : ILightingPort {
  public byte[] Data;
  public int Writes;
  public bool Busy,LostAck,LostRead,IgnoreWrite,External,StaleRead;
  byte[] stale;
  public byte[] Read(){
   if(LostRead){LostRead=false;throw new IOException("read error");}
   if(stale!=null){byte[] result=stale;stale=null;return result;}
   return (byte[])Data.Clone();
  }
  public void Replace(byte[] expected,byte[] next) {
   if(Busy)throw new InvalidOperationException("Controller in use");
   if(!Data.SequenceEqual(expected))throw new InvalidOperationException("different owner");
   Check(next[289]==0 && next.Length==290 && next[0]==0x50);
   Writes++;
   if(IgnoreWrite)return;
   if(StaleRead){stale=Data;StaleRead=false;}
   Data=(byte[])next.Clone();
   if(External)Data[70]^=1;
   if(LostAck){LostAck=false;throw new LightingWriteUncertainException(new IOException("lost acknowledgement"));}
  }
 }
 static void Check(bool value){if(!value)throw new Exception("Lighting test failed.");}
 static void Reject(Action action){
  try{action();}catch(InvalidOperationException){return;}catch(InvalidDataException){return;}catch(ArgumentException){return;}catch(IOException){return;}
  throw new Exception("Invalid input was accepted.");
 }
 static void VerifyRecovery(byte[] original) {
  var f=new Fake{Data=(byte[])original.Clone()};var s=new LightingSession(f);
  f.Data[289]=1;Reject(()=>s.Enable());Check(!s.Enabled && f.Writes==0);
  f.Data[289]=0;f.Data[2]^=1;
  Reject(()=>s.Enable(original));Check(!s.Enabled && f.Writes==0);
  f.Data=(byte[])original.Clone();s.Enable(original);
  // Stale reads should never cause a duplicate write.
  f.StaleRead=true;s.Apply(1,2,0x4090BC,1);
  Check(f.Writes==1 && !s.NeedsRecovery);s.Restore();Check(f.Writes==2 && f.Data.SequenceEqual(original));
  // The controller accepted the command, then either the ACK or the readback failed.
  s.Enable();f.LostAck=true;Reject(()=>s.Apply(1,2,0x4090BC,1));
  Check(s.NeedsRecovery && f.Writes==3);Reject(()=>s.Apply(1,0,0,1));
  s.Restore();Check(!s.Enabled && f.Writes==4 && f.Data.SequenceEqual(original));
  s.Enable();f.LostRead=true;Reject(()=>s.Apply(1,2,0x4090BC,1));
  Check(s.NeedsRecovery && f.Writes==5);s.Restore();Check(f.Writes==6 && f.Data.SequenceEqual(original));
  // An unaccepted change is not reported as success and is not followed by a blind rollback.
  s.Enable();f.IgnoreWrite=true;Reject(()=>s.Apply(1,2,0x4090BC,1));f.IgnoreWrite=false;
  Check(s.NeedsRecovery && f.Writes==7);s.Restore();Check(f.Writes==7 && !s.Enabled);
  // A third party changed the controller either before or immediately after our send.
  s.Enable();f.Data[64]^=1;Reject(()=>s.Apply(1,2,0x4090BC,1));Reject(s.Restore);
  Check(f.Writes==7 && s.Enabled);s.Release();f.Data=(byte[])original.Clone();
  s.Enable();f.External=true;Reject(()=>s.Apply(1,2,0x4090BC,1));f.External=false;
  Reject(s.Restore);Check(f.Writes==8 && s.Enabled && f.Data[70]==1);s.Release();
  // A lost restore acknowledgement must not trigger another write once the original is visible.
  f.Data=(byte[])original.Clone();s.Enable();s.Apply(1,2,0x4090BC,1);
  f.LostAck=true;Reject(s.Restore);Check(s.Enabled && f.Writes==10);
  s.Restore();Check(f.Writes==10 && !s.Enabled && f.Data.SequenceEqual(original));
 }
 public static void Run() {
  byte[] original=new byte[290]; original[0]=0x50;
  byte[] zone={1,255,0,0,0,255,0,0,0,255,255,255,255,3,0x14,30};
  for(int i=0;i<4;i++)Array.Copy(zone,0,original,1+i*16,16);
  VerifyRecovery(original);
  var fake=new Fake{Data=original};
  var session=new LightingSession(fake);
  var profile=new LightEffect[]{new LightEffect{Mode=4,Level=2,Color=0x331199},null,new LightEffect{Mode=0},null};
  Reject(()=>session.ApplySaved(profile));
  session.Enable();session.ApplySaved(profile);
  Check(fake.Writes==1&&fake.Data[1]==4&&fake.Data[2]==0x33&&fake.Data[33]==0);
  Check(fake.Data.Skip(17).Take(16).SequenceEqual(original.Skip(17).Take(16))&&fake.Data.Skip(49).SequenceEqual(original.Skip(49)));
  session.Restore();Check(fake.Data.SequenceEqual(original));fake.Writes=0;
  Reject(()=>session.Apply(0,2,0xFF8800,5));session.Lock();session.Restore();
  session.Enable();Check(fake.Writes==0);
  session.Apply(2,2,0xFF8800,4);
  Check(fake.Data[17]==2 && fake.Data[18]==255 && fake.Data[19]==136 && fake.Data[20]==0 &&
        fake.Data[31]==0x30 && fake.Data[32]==30);
  for(int i=0;i<290;i++)if(i<17||i>32)Check(fake.Data[i]==original[i]);
  var before=fake.Data;
  session.Lock();session.Lock();Check(session.Suspended && fake.Writes==2);
  for(int i=1;i<=49;i+=16)Check(fake.Data[i]==0);
  Reject(()=>session.Apply(1,4,0xFF8800,5));
  session.Unlock();Check(fake.Data.SequenceEqual(before));
  session.Apply(0,4,0x123456,5);
  for(int i=1;i<=49;i+=16)Check(fake.Data[i]==4 && fake.Data[i+1]==0x12 && fake.Data[i+14]==0x34);
  session.Restore();Check(!session.Enabled && fake.Writes==5 && original.SequenceEqual(fake.Data));
  var saved=(byte[])original.Clone();saved[289]=1;
  Check(MsiLightReport.Change(saved,0,2,0,1)[289]==0 && saved[289]==1);
  // A failed write must leave the original snapshot available for another restore.
  session.Enable();session.Apply(4,2,0x987654,2);session.Apply(4,2,0x987654,2);
  Check(fake.Writes==6 && fake.Data[49]==2 && fake.Data[50]==0x98 && fake.Data[63]==0x28);
  fake.Busy=true;Reject(session.Restore);Check(session.Enabled && fake.Writes==6);
  fake.Busy=false;session.Restore();Check(!session.Enabled && fake.Writes==7 && original.SequenceEqual(fake.Data));
  session.Enable();session.Lock();session.Restore();
  Check(!session.Enabled && !session.Suspended && fake.Writes==9 && original.SequenceEqual(fake.Data));
  session.Enable();session.Apply(1,0,0,1);session.Release();session.Restore();
  Check(!session.Enabled && fake.Writes==10 && fake.Data[1]==0 && fake.Data[17]==1);
  // Preserve direction, speed, color count, cycle and all records beyond the four supported ports.
  saved[15]=0xD6;saved[14]=0xC2;saved[16]=48;saved[66]=0x87;saved[285]=0xED;
  var changed=MsiLightReport.Change(saved,1,2,0xABCDEF,3);
  Check(changed[14]==0xC2 && changed[15]==0x6E && changed[16]==48 && changed[66]==0x87 && changed[285]==0xED);
  Check(saved[15]==0xD6 && saved[289]==1);
  Reject(()=>MsiLightReport.Change(saved,5,2,0,1));
  Reject(()=>MsiLightReport.Change(saved,0,9,0,1));
  Reject(()=>MsiLightReport.Change(saved,0,2,0,6));
  Reject(()=>MsiLightReport.Validate(new byte[289]));
  var empty=new byte[290];empty[0]=0x50;Reject(()=>MsiLightReport.Validate(empty));
  saved[0]=0x51;Reject(()=>MsiLightReport.Validate(saved));
  saved[0]=0x50;saved[1]=9;Reject(()=>MsiLightReport.Validate(saved));
  int c;Check(LightEffect.ParseColor("#ff8800",out c) && c==0xFF8800);
  Check(!LightEffect.ParseColor("12gg00",out c));
 }
}
}
'@
Add-Type -TypeDefinition $source -Language CSharp -ReferencedAssemblies 'System.Core.dll','System.Management.dll','System.Web.Extensions.dll','System.dll'
[AWall.LightingOffline]::Run()
[AWall.LightingOffline]::Usb()
Write-Output 'Fan modes, group activation, wiring and startup settings offline tests passed.'
Write-Output 'MSI, ASUS USB and Gigabyte USB lighting offline tests passed.'
if ($ReadOnlyProbe) {
    $length = [AWall.LightingProbe]::Read()
    Write-Output "MSI read-only HID report 0x50 verified, length $length."
}
