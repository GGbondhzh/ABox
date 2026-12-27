using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AWall {
// SMBIOS Type 17, offset 2Ch: two SPD module manufacturer bytes (JEP106).
// The first byte includes a parity bit. The second byte includes the vendor's parity.
internal static class MemorySpecs {
 static readonly Dictionary<int,string> Makers=new Dictionary<int,string>{
  {0x002C,"Micron 美光"},{0x00AD,"SK hynix 海力士"},{0x00CE,"Samsung 三星"},
  {0x014F,"Transcend 创见"},{0x017A,"Apacer 宇瞻"},{0x0198,"Kingston 金士顿"},{0x01BA,"PNY"},
  {0x029E,"Corsair 海盗船"},{0x030B,"Nanya 南亚"},{0x0325,"Kingmax 胜创"},{0x0443,"Ramaxel 记忆科技"},
  {0x04CB,"ADATA 威刚"},{0x04CD,"G.SKILL 芝奇"},{0x04EF,"TeamGroup 十铨"},{0x0502,"Patriot"},
  {0x059B,"Crucial 英睿达"},{0x065E,"Lexar 雷克沙"},{0x0746,"Gloway 光威"},{0x0813,"Gloway 光威"},
  {0x09CD,"Longsys 江波龙"},{0x09EC,"Colorful 七彩虹"},{0x09F7,"Netac 朗科"},
  {0x0A76,"Lexar 雷克沙"},{0x0AD6,"Longsys 江波龙"}
 };
 static readonly Regex Code=new Regex(@"^(?:0x)?([0-9a-f]{4})(?:00)*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 internal static bool NeedsMaker(string name){return name.Length==0||Code.IsMatch(name);}
 static string Maker(int id){
  string name;
  return Makers.TryGetValue(id&0x7FFF,out name)?name:"";
 }
 // Resolve only the requested string indexes. Serial numbers and asset tags are never collected.
 static string Field(byte[] data,int start,int end,int index){
  for(int i=1;i<=index&&start<end;i++){
   int stop=start;
   while(stop<end&&data[stop]!=0)stop++;
   if(i==index)return DeviceInventory.Clean(Encoding.ASCII.GetString(data,start,stop-start));
   start=stop+1;
  }
  return "";
 }
 static Dictionary<MemoryModule,int> ModuleIds(List<MemoryModule> modules,byte[] table){
  var ids=new Dictionary<MemoryModule,int>();
  if(table==null)return ids;
  for(int p=0;p<=table.Length-4&&table[p]!=127;){
   int length=table[p+1];
   if(length<4||length>table.Length-p-2)break;
   int start=p+length,end=start;
   while(end<table.Length-1&&(table[end]!=0||table[end+1]!=0))end++;
   if(end>=table.Length-1)break;
   if(table[p]==17&&length>=0x2E&&(table[p+12]!=0||table[p+13]!=0)){
    string slot=Field(table,start,end,table[p+16]),bank=Field(table,start,end,table[p+17]);
    string part=Field(table,start,end,table[p+26]);
    // Identical DIMMs are common. Do not join on enumeration order or part number alone.
    var matches=modules.Where(m=>slot.Length>0&&slot.Equals(m.Slot,StringComparison.OrdinalIgnoreCase)
     &&bank.Equals(m.Bank,StringComparison.OrdinalIgnoreCase)&&part.Equals(m.Part,StringComparison.OrdinalIgnoreCase)).ToArray();
    if(matches.Length==1){
     var module=matches[0];
     ids[module]=ids.ContainsKey(module)?0:((table[p+44]<<8)|table[p+45]);
    }
   }
   p=end+2;
  }
  return ids;
 }
 internal static void Resolve(List<MemoryModule> modules,byte[] table){
  var ids=ModuleIds(modules,table);
  foreach(var m in modules){
   if(NeedsMaker(m.Maker)){
    int id;
    string name=ids.TryGetValue(m,out id)?Maker(id):"";
    var code=Code.Match(m.Maker);
    if(name.Length>0)m.MakerSource="SMBIOS Type 17 · JEP106";
    else if(code.Success){
     name=Maker(Convert.ToInt32(code.Groups[1].Value,16));
     if(name.Length>0)m.MakerSource="Win32_PhysicalMemory.Manufacturer · JEP106";
    }
    if(name.Length>0)m.Maker=name;
    else if(code.Success&&(code.Groups[1].Value=="0000"||code.Groups[1].Value.Equals("FFFF",StringComparison.OrdinalIgnoreCase)))m.Maker="";
   }
   // Published kit profiles, never live timings. Require an exact DIMM part, capacity and type.
   if(m.Kind!="DDR5"||m.Bytes!=(24UL<<30))continue;
   switch(m.Part.ToUpperInvariant()){
    case "VGM5UH64C32CG-DVDASM":m.Profile="6400 MT/s · 32-39-39-102";break;
    case "VGM5UH68C34CG-DVDASM":m.Profile="6800 MT/s · 34-46-46-108";break;
    default:continue;
   }
   if(m.Maker.Length==0){m.Maker="Gloway 光威";m.MakerSource="Win32_PhysicalMemory.PartNumber";}
   else if(m.Maker.IndexOf("Gloway",StringComparison.OrdinalIgnoreCase)<0&&!m.Maker.Contains("光威"))m.Profile="";
  }
 }
}
}
