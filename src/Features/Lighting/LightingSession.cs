using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AWall {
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
 void Replace(byte[] expected,byte[] next);
}

// Single owner on the UI dispatcher. Attachment and read-only inspection never enable output.
internal sealed class LightingSession {
 readonly ILightingPort port;
 byte[] original,last,beforeLock;
 internal LightingSession(ILightingPort controller){port=controller;}
 internal bool Enabled { get{return original!=null;} }
 internal bool Suspended { get{return beforeLock!=null;} }
 internal void Enable() {
  if(Enabled)return;
  byte[] report=port.Read();
  MsiLightReport.Validate(report);
  original=(byte[])report.Clone();
  original[MsiLightReport.Store]=0;
  last=original;
 }
 void Send(byte[] report) {
  if(!Enabled)throw new InvalidOperationException("请先在灯光页启用本次控制。");
  if(!report.SequenceEqual(last))port.Replace(last,report);
  last=report;
 }
 internal void Apply(int zone,int mode,int color,int brightness) {
  if(!Enabled)throw new InvalidOperationException("请先在灯光页启用本次控制。");
  if(Suspended)throw new InvalidOperationException("锁屏期间暂停手动灯效。");
  Send(MsiLightReport.Change(last,zone,mode,color,brightness));
 }
 internal void Lock() {
  if(!Enabled || Suspended)return;
  var saved=last;
  Apply(0,0,0,5);
  beforeLock=saved;
 }
 internal void Unlock() {
  if(!Suspended)return;
  Send(beforeLock);
  beforeLock=null;
 }
 internal void Restore() {
  if(!Enabled)return;
  Send(original);
  original=last=beforeLock=null;
 }
 internal void Release(){original=last=beforeLock=null;}
}
}
