using System;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace AWall {
// Shared by the unelevated UI and the installer. The service never executes code in the user's checkout.
internal static class SensorInstallation {
 internal const string Name="ABoxSensors",Reader="ABox.Sensors.exe",Setup="ABox.SensorSetup.exe";
 internal static string DirectoryPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"ABox Sensors");}}
 internal static string Owner {get{using(var id=WindowsIdentity.GetCurrent())return id.User.Value;}}
 internal static string Image {get{return "\""+Path.Combine(DirectoryPath,Reader)+"\" --service "+Owner;}}
 internal static bool Installed {
  get{
   try{
    using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Name)){
     return key!=null&&String.Equals(key.GetValue("ImagePath") as string,Image,StringComparison.OrdinalIgnoreCase)
      &&Object.Equals(key.GetValue("Type"),16)&&Object.Equals(key.GetValue("Start"),3);
    }
   }catch(UnauthorizedAccessException){return false;}catch(System.Security.SecurityException){return false;}catch(IOException){return false;}
  }
 }
 internal static bool AutoConnect(bool installed,string preference){return installed&&preference!="off";}
}
}
