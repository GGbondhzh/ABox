using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;

#if FAN_SERVICE
[assembly: AssemblyVersion(AWall.FanInstallation.ServiceVersion)]
#endif

namespace AWall {
// The SCM owns the account binding. The same read-only policy check runs in
// the interactive client and in the service, where the current SID is SYSTEM.
internal static class FanInstallation {
 internal const string Name="ABoxFans",Reader="ABox.Service.exe",Setup="ABox.FanSetup.exe",Policy="channels.ini";
 // Only bump for releases that require a new privileged worker. The original
 // service had no explicit assembly version and reports 0.0.0.0.
 internal const string ServiceVersion="1.1.0.0";
 internal const string Backup=Reader+".previous";
 static readonly Version Required=new Version(ServiceVersion);
 internal static string DirectoryPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"ABox Fans");}}
 internal static string Owner {get{using(var id=WindowsIdentity.GetCurrent())return id.User.Value;}}
 internal static string Image {get{return "\""+Path.Combine(DirectoryPath,Reader)+"\" --service "+Owner;}}
 internal static bool Installed {get{
  try{
   using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Name)){
    return key!=null&&String.Equals(key.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string,Image,StringComparison.OrdinalIgnoreCase)
     &&Object.Equals(key.GetValue("Type"),16)&&Object.Equals(key.GetValue("Start"),3)
     &&String.Equals(key.GetValue("ObjectName") as string,"LocalSystem",StringComparison.OrdinalIgnoreCase);
   }
  }catch(UnauthorizedAccessException){return false;}catch(System.Security.SecurityException){return false;}catch(IOException){return false;}
 }}
 internal static int CompareVersion(string path){
  if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new InvalidDataException();
  return CompareMetadata(AssemblyName.GetAssemblyName(path));
 }
 internal static int CompareMetadata(AssemblyName name){
  if(name.Name!=Path.GetFileNameWithoutExtension(Reader)||name.Version==null)throw new InvalidDataException();
  return name.Version.CompareTo(Required);
 }
 static int? InstalledVersion {get{
  if(!Installed)return null;
  try{return CompareVersion(Path.Combine(CheckDirectory(DirectoryPath),Reader));}
  catch(IOException){return null;}catch(InvalidDataException){return null;}catch(BadImageFormatException){return null;}
  catch(UnauthorizedAccessException){return null;}catch(System.Security.SecurityException){return null;}
 }}
 internal static bool NeedsUpdate {get{return InstalledVersion<0;}}
 internal static bool Compatible {get{return InstalledVersion==0;}}
 internal static bool ValidMask(FanLayout layout,int mask){
  if(layout==null||mask<=0||mask>=(1<<FanPort.Last))return false;
  var outputs=new HashSet<string>();
  for(int ch=1;ch<=FanPort.Last;ch++)if((mask&(1<<(ch-1)))!=0){
   var port=layout.Find(ch);
   if(port==null||port.DutyId==null||!outputs.Add(port.DutyId))return false;
  }
  return true;
 }
 // Do not follow a junction in an approved application path or the policy path.
 static void CheckParents(DirectoryInfo dir){
  if(dir.Parent!=null)CheckParents(dir.Parent);
  if((File.GetAttributes(dir.FullName)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
   throw new InvalidDataException();
 }
 internal static string CheckDirectory(string path){
  if(String.IsNullOrEmpty(path)||path.Length<3||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0)
   throw new InvalidDataException();
  string full=Path.GetFullPath(path);
  if(!String.Equals(full,path,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
  CheckParents(new DirectoryInfo(full));
  return full.Length==3?full:full.TrimEnd('\\');
 }
 internal static string PolicyPath(){
  string file=Path.Combine(CheckDirectory(DirectoryPath),Policy);
  if((File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new InvalidDataException();
  return file;
 }
 internal static int Approval(FanLayout layout,string board,string app,string[] lines){
  int approved;
  return lines.Length==3&&lines[0]==board&&String.Equals(lines[1],app,StringComparison.OrdinalIgnoreCase)&&
   Int32.TryParse(lines[2],NumberStyles.None,CultureInfo.InvariantCulture,out approved)&&
   ValidMask(layout,approved)?approved:0;
 }
 internal static bool Matches(FanLayout layout,string board,string app,int mask,string[] lines){
  return mask>0&&(Approval(layout,board,app,lines)&mask)==mask;
 }
 internal static bool Allows(string appDirectory,int mask){
  try{
   string file=PolicyPath();
   if(new FileInfo(file).Length>4096)return false;
   return Matches(FanLayout.Current,ControlBoard.Current.Identity,CheckDirectory(appDirectory),mask,File.ReadAllLines(file));
  }catch(IOException){return false;}catch(InvalidDataException){return false;}catch(UnauthorizedAccessException){return false;}
  catch(System.Security.SecurityException){return false;}catch(ArgumentException){return false;}catch(NotSupportedException){return false;}
 }
}
}
