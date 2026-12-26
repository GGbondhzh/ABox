using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AWall {
// Start with Windows: HKCU\Software\Microsoft\Windows\CurrentVersion\Run, value "AWall" = "<exe>" --autostart.
public static class Autostart {
 const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
 const string Conflict="已有其他安装或自定义命令使用 AWall 启动项，已保留原设置。";
 public static string ExePath {get {return System.Reflection.Assembly.GetEntryAssembly().Location;}}
 static string Read(RegistryKey key){
  object raw=key==null?null:key.GetValue("AWall",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
  if(raw!=null&&key.GetValueKind("AWall")!=RegistryValueKind.String)throw new InvalidOperationException(Conflict);
  return (string)raw;
 }
 public static string Value(){try{using(var key=Registry.CurrentUser.OpenSubKey(RunKey)){return Read(key);}}catch{return null;}}
 public static bool Enabled {get {string target;Plan(Value(),ExePath,null,Exists,out target);return target!=null;}}
 public static void Set(bool on){Apply(on);}
 public static string Repair(){return Apply(null);}
 static string Apply(bool? on){
  string old,value=Value(),next=Plan(value,ExePath,on,Exists,out old);
  if(next==value)return null;
  using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
   if(Read(key)!=value)throw new InvalidOperationException(Conflict);
   if(next==null)key.DeleteValue("AWall",false);else key.SetValue("AWall",next);
   return old;
  }
 }
 static bool Exists(string path){return File.Exists(path)||Directory.Exists(path);}
 static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
 static string Project(string dir){
  string name=Path.GetFileName(dir);
  return Same(name,"bin")||Same(name,"bin-desktop")?Path.GetDirectoryName(dir):null;
 }
 static bool KnownPath(string path){
  if(!Regex.IsMatch(path,@"^(?:[a-zA-Z]:\\|\\\\).+\\(?i:(ABox|AWall)\.exe)$"))return false;
  try{return Same(path,Path.GetFullPath(path));}
  catch(ArgumentException){return false;}
  catch(NotSupportedException){return false;}
  catch(PathTooLongException){return false;}
 }
 // null = startup repair. Only accept our known executable names and launch flags.
 // Keep other installations intact. A vanished project may have been moved.
 internal static string Plan(string value,string exe,bool? on,Func<string,bool> exists,out string old){
  old=null;
  if(String.IsNullOrEmpty(value))return on==true?"\""+exe+"\" --autostart":value;
  var match=Regex.Match(value,@"^\s*(?:""(?<path>[^""]+)""|(?<path>[^""\r\n]+?))(?<args>(?:[ \t]+(?:--autostart|--connect-sensors))*)\s*$");
  string path=match.Groups["path"].Value;
  if(KnownPath(path)){
   string from=Path.GetDirectoryName(path),to=Path.GetDirectoryName(exe),root=Project(from);
   bool local=Same(from,to)||(root!=null&&Same(root,Project(to)));
   // Ambiguous unquoted paths with spaces are only safe within our own project.
   bool unambiguous=path.IndexOf(' ')<0||value.TrimStart().StartsWith("\"");
   if(local||(unambiguous&&root!=null&&Project(to)!=null&&!root.StartsWith(@"\\")&&
      exists(Path.GetPathRoot(root))&&!exists(root)&&!exists(path))){
    old=path;
    if(on==false)return null;
    // Prefer the installed desktop copy; never let a development launch steal it.
    bool desktop=Same(Path.GetFileName(to),"bin-desktop")&&Same(Path.GetFileName(exe),"ABox.exe");
    string target=desktop||!local||(!Same(path,exe)&&!exists(path))?exe:path;
    string args=match.Groups["args"].Value;
    return "\""+target+"\""+args+(args.Contains("--autostart")?"":" --autostart");
   }
  }
  if(on.HasValue)throw new InvalidOperationException(Conflict);
  return value;
 }
}
}
