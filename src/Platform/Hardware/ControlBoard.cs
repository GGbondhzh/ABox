namespace AWall {
using System;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

// Select a backend from SMBIOS. Identification alone never permits an output.
internal sealed class ControlBoard {
 internal readonly string Vendor="Unknown",Product,Version,MsiCode,LightKey,FanKey;
 internal bool Msi {get{return Vendor=="MSI";}}
 internal bool Asus {get{return Vendor=="ASUS";}}
 internal bool Gigabyte {get{return Vendor=="GIGABYTE";}}
 internal string Identity {get{return Vendor+"|"+Product+"|"+Version;}}
 internal const string Mortar="MAG B850M MORTAR MAX WIFI (MS-7E92)";
 internal static readonly ControlBoard Current=ReadRegistry();
 internal ControlBoard(string maker,string product,string version){
  maker=(maker??"").Trim().ToUpperInvariant();
  Product=(product??"").Trim().ToUpperInvariant();
  Version=(version??"").Trim().ToUpperInvariant();
  if(Product.Length==0)return;
  if(maker=="ASUSTEK COMPUTER INC."||maker=="ASUSTEK COMPUTER INC"||maker=="ASUS"){
   Vendor="ASUS";LightKey="control.light.asus.usb";FanKey="control.fan.asus";return;
  }
  if(maker=="GIGABYTE TECHNOLOGY CO., LTD."||maker=="GIGABYTE TECHNOLOGY CO., LTD"||maker=="GIGABYTE"){
   Vendor="GIGABYTE";LightKey="control.light.gigabyte.usb";FanKey="control.fan.gigabyte";return;
  }
  if(maker!="MICRO-STAR INTERNATIONAL CO., LTD."&&maker!="MICRO-STAR INTERNATIONAL CO., LTD"&&maker!="MSI")return;
  var id=Regex.Match(Product,@"(?:^MS-([0-9A-Z]{4})$| \(MS-([0-9A-Z]{4})\)$)");
  if(!id.Success)return;
  string code=id.Groups[1].Success?id.Groups[1].Value:id.Groups[2].Value;
  if(code=="7E92"&&(Product!=Mortar||Version!="2.0"))return;
  Vendor="MSI";MsiCode=code;LightKey="control.light";FanKey="control.fan";
 }
 static ControlBoard ReadRegistry(){
  try{
   using(var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
    if(key!=null)return new ControlBoard(key.GetValue("BaseBoardManufacturer") as string,
     key.GetValue("BaseBoardProduct") as string,key.GetValue("BaseBoardVersion") as string);
  }catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}catch(System.IO.IOException){}
  return new ControlBoard(null,null,null);
 }
 internal static void RequireCurrent(){
  using(var query=new ManagementObjectSearcher("SELECT Manufacturer,Product,Version FROM Win32_BaseBoard"))
  using(var rows=query.Get()){
   if(rows.Count==1)foreach(ManagementBaseObject row in rows)using(row){
    var actual=new ControlBoard(row["Manufacturer"] as string,row["Product"] as string,row["Version"] as string);
    if((actual.Asus||actual.Msi||actual.Gigabyte)&&actual.Identity==Current.Identity)return;
   }
  }
  throw new NotSupportedException("主板不受支持或 SMBIOS 信息不一致，未启用控制。");
 }
}
}
