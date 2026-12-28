using System;
using System.Diagnostics;
using System.IO;

namespace AWall {
internal static class GameDetector {
 internal static bool Matches(string path,Func<string,bool> exists){
  if(String.IsNullOrEmpty(path)||path.StartsWith(@"\\"))return false;
  var name=Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
  foreach(string skip in new[]{"launcher","unins","setup","crashreport","anti-cheat","anticheat","webhelper","editor","updater","bootstrapper","settings","helper","benchmark"})
   if(name.Contains(skip))return false;
  var dir=Path.GetDirectoryName(path);
  var lower=path.ToLowerInvariant();
  if(lower.Contains(@"\steamapps\common\steamworks shared\"))return false;
  if(lower.Contains(@"\steamapps\common\")||lower.Contains(@"\xboxgames\")||
     lower.Contains(@"\epic games\")||lower.Contains(@"\riot games\")||
     lower.Contains(@"\kurogames launcher\games\")||lower.Contains(@"\mihoyo launcher\games\"))return true;
  if(lower.Contains(@"\binaries\win")&&name.EndsWith("-shipping"))return true;
  return exists(Path.Combine(dir,"steam_api64.dll"))||exists(Path.Combine(dir,"steam_api.dll"))||
   (exists(Path.Combine(dir,"UnityPlayer.dll"))&&exists(Path.Combine(dir,name+"_Data","globalgamemanagers")));
 }
 internal static Tuple<long,string> Inspect(int id){
  try{
   using(var p=Process.GetProcessById(id)){
    long ticks=p.StartTime.ToUniversalTime().Ticks;
    if(p.MainWindowHandle!=IntPtr.Zero&&Matches(p.MainModule.FileName,File.Exists))
     return Tuple.Create(ticks,p.ProcessName);
   }
  }catch(Exception){}
  return null;
 }
}
}
