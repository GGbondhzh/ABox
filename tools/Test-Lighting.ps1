# Offline tests use a fake controller. -ReadOnlyProbe additionally opens the real
# HID interface with GENERIC_READ only. Neither mode calls HidD_SetFeature.
param([switch]$ReadOnlyProbe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = (Get-Content -LiteralPath "$root\src\Features\Lighting\LightingSession.cs" -Encoding UTF8 -Raw)
if ($ReadOnlyProbe) {
    $source += [Environment]::NewLine + 'namespace AWall {' + [Environment]::NewLine
    $source += (Get-Content -LiteralPath "$root\src\Platform\Lighting\MsiLightPort.cs" -Encoding UTF8 -Raw).Replace('namespace AWall {', '')
    $source += 'namespace AWall {public static class LightingProbe {public static int Read(){return MsiLightPort.Detect().Read().Length;}}}'
}
$source += @'

namespace AWall {
public class LightingOffline {
 sealed class Fake : ILightingPort {
  public byte[] Data;
  public int Writes;
  public bool Busy;
  public byte[] Read(){return (byte[])Data.Clone();}
  public void Replace(byte[] expected,byte[] next) {
   if(Busy)throw new InvalidOperationException("Controller in use");
   Check(Data.SequenceEqual(expected) && next[289]==0 && next.Length==290 && next[0]==0x50);
   Writes++;Data=(byte[])next.Clone();
  }
 }
 static void Check(bool value){if(!value)throw new Exception("Lighting test failed.");}
 static void Reject(Action action){
  try{action();}catch(InvalidOperationException){return;}catch(InvalidDataException){return;}catch(ArgumentException){return;}
  throw new Exception("Invalid input was accepted.");
 }
 public static void Run() {
  byte[] original=new byte[290]; original[0]=0x50;
  byte[] zone={1,255,0,0,0,255,0,0,0,255,255,255,255,3,0x14,30};
  for(int i=0;i<4;i++)Array.Copy(zone,0,original,1+i*16,16);
  var fake=new Fake{Data=original};
  var session=new LightingSession(fake);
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
  int c;Check(MsiLightReport.ParseColor("#ff8800",out c) && c==0xFF8800);
  Check(!MsiLightReport.ParseColor("12gg00",out c));
 }
}
}
'@
Add-Type -TypeDefinition $source -Language CSharp -ReferencedAssemblies 'System.Core.dll','System.Management.dll','System.dll'
[AWall.LightingOffline]::Run()
Write-Output 'Lighting offline tests passed.'
if ($ReadOnlyProbe) {
    $length = [AWall.LightingProbe]::Read()
    Write-Output "MS-7E92 read-only HID report 0x50 verified, length $length."
}
