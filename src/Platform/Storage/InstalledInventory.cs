using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AWall {
internal sealed class InstalledProgram {
 public string Name {get;set;}
 public string Publisher {get;set;}
 public string Version {get;set;}
 public string Location {get;set;}
 public string Scope {get;set;}
 public string View {get;set;}
}

internal sealed class DisplayPackage {
 // Local comparison uses a digest. Public exports omit even this pseudonymous key.
 public string Key {get;set;}
 public string Name {get;set;}
 public string Vendor {get;set;}
 public string Version {get;set;}
 public string Date {get;set;}
 public string Signed {get;set;}
 public string Slot {get;set;}
 internal string Description {get{return Name+"  ·  "+Version+"  ·  "+Date+"  ·  "+Vendor+"  ·  签名 "+Signed;}}
}

internal sealed class InstalledInventory {
 const string Uninstall=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
 internal List<InstalledProgram> Programs=new List<InstalledProgram>();
 internal List<DisplayPackage> Drivers=new List<DisplayPackage>();
 internal int Denied;
 internal string DriverError;
 internal DateTime Captured=DateTime.Now;
 static string Show(object value){
  string text=Convert.ToString(value).Trim();
  return text==""?"未知":text;
 }
 internal static string Identity(RegistryHive scope,RegistryView view,string key) {
  return scope+"/"+view+"/"+key;
 }
 static string RegistryText(RegistryKey key,string field){
  return Show(key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
 }
 static bool Inaccessible(Exception e){
  return e is UnauthorizedAccessException||e is System.Security.SecurityException||e is IOException;
 }
 void ReadPrograms() {
  var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var scope in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
   foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
    try{
     using(var hive=RegistryKey.OpenBaseKey(scope,view))
     using(var uninstall=hive.OpenSubKey(Uninstall)){
      if(uninstall==null)continue;
      foreach(var name in uninstall.GetSubKeyNames()){
       try{
        using(var key=uninstall.OpenSubKey(name)){
         if(key==null)continue;
         string display=RegistryText(key,"DisplayName");
         if(display=="未知")continue;
         var app=new InstalledProgram{Name=display,Publisher=RegistryText(key,"Publisher"),
          Version=RegistryText(key,"DisplayVersion"),Location=RegistryText(key,"InstallLocation"),
          Scope=scope==RegistryHive.LocalMachine?"计算机":"当前用户",View=view==RegistryView.Registry64?"64 位":"32 位"};
         // HKCU\Software generally shares its view. Collapse only identical entries of that same key.
         string identity=scope==RegistryHive.CurrentUser
          ?Identity(scope,RegistryView.Default,name)+"\t"+String.Join("\t",display,app.Publisher,app.Version,app.Location)
          :Identity(scope,view,name);
         if(seen.Add(identity))Programs.Add(app);
         else if(scope==RegistryHive.CurrentUser){
          var same=Programs.LastOrDefault(x=>x.Scope==app.Scope&&x.Name==display&&x.Version==app.Version&&x.Location==app.Location&&x.Publisher==app.Publisher);
          if(same!=null)same.View="共享";
         }
        }
       }catch(Exception e){if(!Inaccessible(e))throw;Denied++;}
      }
     }
    }catch(Exception e){if(!Inaccessible(e))throw;Denied++;}
  Programs.Sort((a,b)=>StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name));
 }
 internal static string DeviceKey(string id){
  using(var sha=SHA256.Create())
   return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(id.Trim().ToUpperInvariant()))).Replace("-","");
 }
 static string DriverDate(object value) {
  var raw=Show(value);
  return raw.Length>=8?raw.Substring(0,4)+"-"+raw.Substring(4,2)+"-"+raw.Substring(6,2):"未知";
 }
 void ReadDrivers() {
  var devices=new Dictionary<string,DisplayPackage>();
  var options=new EnumerationOptions{Timeout=TimeSpan.FromSeconds(10),ReturnImmediately=true};
  using(var query=new ManagementObjectSearcher(@"root\cimv2",
   "SELECT DeviceID,DeviceName,DriverProviderName,DriverVersion,DriverDate,IsSigned FROM Win32_PnPSignedDriver WHERE DeviceClass='DISPLAY'",options))
  using(var rows=query.Get())
   foreach(ManagementObject row in rows)using(row){
    var id=Convert.ToString(row["DeviceID"]);
    if(String.IsNullOrWhiteSpace(id))continue;
    var key=DeviceKey(id);
    devices[key]=new DisplayPackage{Key=key,Name=Show(row["DeviceName"]),Vendor=Show(row["DriverProviderName"]),
     Version=Show(row["DriverVersion"]),Date=DriverDate(row["DriverDate"]),
     Signed=row["IsSigned"]==null?"未知":Convert.ToBoolean(row["IsSigned"])?"是":"否"};
   }
  Drivers=devices.Values.OrderBy(x=>x.Name).ThenBy(x=>x.Key).ToList();
  for(int i=0;i<Drivers.Count;i++)Drivers[i].Slot="#"+(i+1);
 }
 internal static InstalledInventory Read() {
  var list=new InstalledInventory();list.ReadPrograms();
  try{list.ReadDrivers();}catch(Exception e){list.DriverError=e.Message;}
  return list;
 }
 internal string ExportDrivers() {
  return Captured.ToString("yyyy-MM-dd HH:mm:ss")+"\r\n"+
   String.Join("\r\n",Drivers.Select(x=>x.Slot+"  "+x.Description));
 }
 internal void SaveBaseline(string path) {
  if(Drivers.Count==0)throw new InvalidOperationException("缺少可保存的显卡驱动。");
  Directory.CreateDirectory(Path.GetDirectoryName(path));
  string temp=path+"."+Guid.NewGuid().ToString("N");
  try{
   File.WriteAllText(temp,new JavaScriptSerializer().Serialize(Drivers),Encoding.UTF8);
   if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
  }finally{if(File.Exists(temp))File.Delete(temp);}
 }
 internal string Compare(string path) {
  if(DriverError!=null)return "驱动读取失败，未比较。"+DriverError;
  if(Drivers.Count==0)return "未读到显示设备的驱动，未比较。";
  if(!File.Exists(path))return "没有基线。保存当前版本后，下次刷新会按设备实例比较。";
  var info=new FileInfo(path);
  if(info.Length>1024*1024)throw new InvalidDataException("基线文件异常。");
  var previous=new JavaScriptSerializer().Deserialize<List<DisplayPackage>>(File.ReadAllText(path,Encoding.UTF8));
  if(previous==null||previous.Count==0||previous.Any(p=>p==null||String.IsNullOrEmpty(p.Key)))throw new InvalidDataException("基线内容无效。");
  var old=previous.ToDictionary(x=>x.Key);
  var lines=new List<string>();
  foreach(var driver in Drivers){
   DisplayPackage before;
   if(!old.TryGetValue(driver.Key,out before))lines.Add(driver.Slot+" 新出现  "+driver.Description);
   else if(driver.Description!=before.Description)lines.Add(driver.Slot+" "+before.Description+"  →  "+driver.Description);
   old.Remove(driver.Key);
  }
  lines.AddRange(old.Values.Select(x=>"本次未检出  "+x.Description));
  return "基线 "+info.LastWriteTime.ToString("yyyy-MM-dd HH:mm")+"   "+(lines.Count==0?"驱动信息未变化。":"\r\n"+String.Join("\r\n",lines));
 }
}
}
