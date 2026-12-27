using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace AWall {
internal sealed class LightEffect {
 public int Color=0xFF8800,Mode=2,Level=5;
 internal bool Valid {get{return (Mode==0||Mode==2||Mode==4)&&Color>=0&&Color<=0xFFFFFF&&Level>=1&&Level<=5;}}
}
// Only session-scoped firmware effects. No EEPROM, advanced/per-LED or firmware reports.
internal static class MsiLightReport {
 internal const int Size=290, Store=289;
 internal static readonly string[] Zones={"全部接口","JARGB 1","JARGB 2","JARGB 3","EZ Conn"};

 internal static void Validate(byte[] report) {
  if(report==null || report.Length!=Size || report[0]!=0x50 || report[Store]>1)
   throw new InvalidDataException("主板灯光报告格式不匹配，已停止控制。");
  bool initialized=false;
  for(int i=1;i<Store;i+=16) {
   if(report[i]>10)throw new InvalidDataException("主板返回了未知灯效，已停止控制。");
   if(i<=49) {
    if(report[i]==9)throw new InvalidDataException("接口正由逐灯模式控制，请先退出其他灯控程序。");
    if(report[i+15]>0)initialized=true;
   }
  }
  if(!initialized)throw new InvalidDataException("未读到有效的主板灯区信息。");
 }
 internal static bool ParseColor(string hex,out int color) {
  color=0;
  if(hex!=null && hex.StartsWith("#",StringComparison.Ordinal))hex=hex.Substring(1);
  return hex!=null && hex.Length==6 && int.TryParse(hex,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out color);
 }
 // 0x50: 18 records of 16 bytes. Preserve unselected zones, direction, speed, cycle,
 // user color count and all undocumented fields. Clear the persistent-store flag even on restore.
 // https://github.com/Delcado19/msi-mystic-light/blob/master/docs/MB_800_HID_PROTOCOL.md
 internal static byte[] Change(byte[] original,int zone,int mode,int color,int brightness) {
  Validate(original);
  if(zone<0 || zone>4 || (mode!=0 && mode!=2 && mode!=4) || color<0 || color>0xFFFFFF || brightness<1 || brightness>5)
   throw new ArgumentException("不支持的灯区、模式、亮度或颜色。");
  byte[] report=(byte[])original.Clone();
  report[Store]=0;
  for(int i=1;i<=4;i++) {
   if(zone!=0 && zone!=i)continue;
   int at=1+(i-1)*16;
   report[at]=(byte)mode;
   // Clear SelectAll. Other ports must not be changed by a per-port command.
   report[at+14]&=0x7F;
   if(mode==0)continue;
   for(int j=at+1;j<at+13;j+=3) {
    report[j]=(byte)(color>>16); report[j+1]=(byte)(color>>8); report[j+2]=(byte)color;
   }
   report[at+14]=(byte)((report[at+14]&0x43) | 0x20 | (brightness<<2));
  }
  return report;
 }
}

internal interface ILightingPort {
 byte[] Read();
 // Compare on the handle used for the write. Throw LightingWriteUncertainException
 // only if the write was submitted but its result cannot be determined.
 void Replace(byte[] expected,byte[] next);
}

internal sealed class LightingWriteUncertainException : IOException {
 internal LightingWriteUncertainException(Exception cause)
  :base("发送临时设置后未收到确认，请尝试恢复原灯效。",cause){}
}

internal interface ILightControl {
 bool Enabled{get;}
 bool Suspended{get;}
 bool NeedsRecovery{get;}
 void Enable();
 void Apply(int zone,int mode,int color,int brightness);
 void ApplySaved(LightEffect[] effects,int requiredZone=0);
 void Lock();
 void Unlock();
 void Restore();
 void Release();
}

// Single owner on the UI dispatcher. Attachment and read-only inspection never enable output.
internal sealed class LightingSession:ILightControl {
 readonly ILightingPort port;
 byte[] original,last,beforeLock,pending;
 internal LightingSession(ILightingPort controller){port=controller;}
 public bool Enabled { get{return original!=null;} }
 public bool Suspended { get{return beforeLock!=null;} }
 public bool NeedsRecovery { get{return pending!=null;} }
 void ILightControl.Enable(){Enable();}
 byte[] Read() {
  var value=port.Read();
  MsiLightReport.Validate(value);
  // Never mask the flag in a readback: a saved and a transient state must not
  // compare equal. We cannot restore a nonzero flag without requesting a save.
  if(value[MsiLightReport.Store]!=0)throw new InvalidDataException("控制器报告了持久化标志，已拒绝写入。");
  return value;
 }
 internal void Enable(byte[] expected=null) {
  if(Enabled)return;
  var actual=Read();
  if(expected!=null && !actual.SequenceEqual(expected))
   throw new InvalidOperationException("初始报告已发生变化，未启用灯控。");
  original=(byte[])actual.Clone();
  last=original;
 }
 void Verify(byte[] expected,byte[] previous) {
  // Poll only while the device still reports the old configuration. A third
  // state may belong to another owner: never adopt it as a restore target.
  for(int retry=0;retry<4;retry++) {
   var actual=Read();
   if(actual.SequenceEqual(expected))return;
   if(!actual.SequenceEqual(previous))throw new InvalidOperationException("灯光已被更改，未覆盖其他设置。请仅释放控制。");
   if(retry<3)Thread.Sleep(35);
  }
  throw new IOException("灯光回读未确认更改，请尝试恢复原灯效。");
 }
 void Send(byte[] report) {
  if(!Enabled)throw new InvalidOperationException("请先在“本机”的“灯光”中启用控制。");
  if(NeedsRecovery)throw new InvalidOperationException("上次设置尚未确认，请先恢复或释放控制。");
  if(!report.SequenceEqual(last)) {
   try {port.Replace(last,report);}
   catch(LightingWriteUncertainException){pending=report;throw;}
   pending=report;
  }
  Verify(report,last);
  last=report;
  pending=null;
 }
 public void Apply(int zone,int mode,int color,int brightness) {
  if(!Enabled)throw new InvalidOperationException("请先在“本机”的“灯光”中启用控制。");
  if(Suspended)throw new InvalidOperationException("锁屏期间暂停手动灯效。");
  Send(MsiLightReport.Change(last,zone,mode,color,brightness));
 }
 // Compose all saved ports on the freshly read report, never replay a previous raw HID report.
 public void ApplySaved(LightEffect[] effects,int requiredZone=0){
  if(!Enabled||Suspended||effects==null||effects.Length!=4)throw new InvalidOperationException("无法恢复灯光设置。");
  var report=last;
  for(int i=0;i<effects.Length;i++){
   var e=effects[i];
   if(e!=null)report=MsiLightReport.Change(report,i+1,e.Mode,e.Color,e.Level);
  }
  Send(report);
 }
 public void Lock() {
  if(!Enabled || Suspended)return;
  var saved=last;
  Apply(0,0,0,5);
  beforeLock=saved;
 }
 public void Unlock() {
  if(!Suspended)return;
  Send(beforeLock);
  beforeLock=null;
 }
 public void Restore() {
  if(!Enabled)return;
  var actual=Read();
  if(!actual.SequenceEqual(original)) {
   // An error during readback may follow an accepted write. Restore only a
   // known value from this session, even on retry after an interrupted restore.
   if(!actual.SequenceEqual(last) && (pending==null || !actual.SequenceEqual(pending)))
    throw new InvalidOperationException("控制器状态与本次设置不符，未覆盖其他程序的灯效。");
   port.Replace(actual,original);
   Verify(original,actual);
  }
  Release();
 }
 public void Release(){original=last=beforeLock=pending=null;}
}
}
