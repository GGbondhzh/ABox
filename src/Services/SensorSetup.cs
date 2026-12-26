using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Installation=AWall.SensorInstallation;

namespace AWall {
// Explicit UAC only. Never run an external installer, accept a destination, or install the PWM helper.
internal static class SensorSetup {
 const uint Delete=0x10000,WriteDac=0x40000,QueryStatus=4;
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr OpenSCManager(string host,string database,uint access);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr OpenService(IntPtr manager,string name,uint access);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr CreateService(IntPtr manager,string name,string title,uint access,
  uint type,uint start,uint errorControl,string image,string group,IntPtr tag,string dependencies,string account,string password);
 [DllImport("advapi32.dll",SetLastError=true)]static extern bool SetServiceObjectSecurity(IntPtr service,uint info,byte[] descriptor);
 [DllImport("advapi32.dll",SetLastError=true)]static extern bool DeleteService(IntPtr service);
 [DllImport("advapi32.dll")]static extern bool CloseServiceHandle(IntPtr handle);
 static IntPtr Checked(IntPtr handle){if(handle==IntPtr.Zero)throw new Win32Exception();return handle;}

 // The one user can start and query the service, never change its executable, ACL or account.
 internal static byte[] Access(string sid){
  var d=new RawSecurityDescriptor("D:P(A;;0xF01FF;;;SY)(A;;0xF01FF;;;BA)(A;;0x14;;;"+sid+")");
  var bytes=new byte[d.BinaryLength];d.GetBinaryForm(bytes,0);return bytes;
 }
 static DirectorySecurity Permissions(){
  var security=new DirectorySecurity();
  var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
  security.SetAccessRuleProtection(true,false);security.SetOwner(admins);
  const InheritanceFlags inherit=InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit;
  foreach(var user in new[]{admins,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(Installation.Owner)}){
   security.AddAccessRule(new FileSystemAccessRule(user,user.Value==Installation.Owner?FileSystemRights.ReadAndExecute:FileSystemRights.FullControl,
    inherit,PropagationFlags.None,AccessControlType.Allow));
  }
  return security;
 }
 static void CheckDir(string dir){
  if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected directory link.");
 }
 static string[] Dependencies(){
  using(var input=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("ABox.lhm.lock"))){
   var lines=input.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
   if(lines.Length!=16)throw new InvalidDataException();
   return lines;
  }
 }
 static void CopyPayload(string target){
  var app=Assembly.GetExecutingAssembly();
  string source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"lhm");
  CheckDir(source);
  using(var exe=app.GetManifestResourceStream(Installation.Reader)){
   if(exe==null||exe.Length==0)throw new InvalidDataException();
   if(target!=null){
    using(var output=File.Open(Path.Combine(target,Installation.Reader),FileMode.CreateNew,FileAccess.Write))exe.CopyTo(output);
    Directory.CreateDirectory(Path.Combine(target,"lhm"));
   }
  }
  using(var sha=SHA256.Create()){
   foreach(var line in Dependencies()){
    string[] fields=line.Split(' ');
    string file=fields[0]+".dll",path=Path.Combine(source,file);
    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
    using(var input=File.OpenRead(path)){
     if(input.Length>32*1024*1024)throw new InvalidDataException();
     // Hash the exact bytes being installed. Only the embedded manifest controls names.
     var bytes=new byte[checked((int)input.Length)];
     int used=0;
     while(used<bytes.Length){
      int n=input.Read(bytes,used,bytes.Length-used);
      if(n==0)throw new EndOfStreamException();used+=n;
     }
     if(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","")!=fields[4])throw new InvalidDataException();
     if(target!=null)File.WriteAllBytes(Path.Combine(target,"lhm",file),bytes);
    }
   }
  }
 }
 // Delete only our fixed inventory. Never recursively remove an installation tree.
 static void Clean(string dir){
  if(!Directory.Exists(dir))return;
  CheckDir(dir);
  string libs=Path.Combine(dir,"lhm");
  if(Directory.Exists(libs)){
   CheckDir(libs);
   foreach(string line in Dependencies())File.Delete(Path.Combine(libs,line.Split(' ')[0]+".dll"));
   Directory.Delete(libs);
  }
  File.Delete(Path.Combine(dir,Installation.Reader));Directory.Delete(dir);
 }
 static void Install(IntPtr manager){
  string path=Installation.DirectoryPath;
  CheckDir(Path.GetDirectoryName(path));
  if(Directory.Exists(path)||File.Exists(path))throw new IOException("Existing installation.");
  string stage=path+"."+Guid.NewGuid().ToString("N");
  Directory.CreateDirectory(stage,Permissions());
  bool moved=false,registered=false;
  try{
   CopyPayload(stage);Directory.Move(stage,path);moved=true;
   // Own process, demand start, normal error handling. LocalSystem is required by the driver.
   var service=Checked(CreateService(manager,Installation.Name,"ABox 主板传感器（只读）",Delete|WriteDac,16,3,1,
    Installation.Image,null,IntPtr.Zero,null,null,null));
   try{
    if(!SetServiceObjectSecurity(service,4,Access(Installation.Owner)))throw new Win32Exception();
    registered=true;
   }finally{if(!registered)DeleteService(service);CloseServiceHandle(service);}
  }finally{if(!registered)Clean(moved?path:stage);}
 }
 static void Remove(IntPtr manager){
  if(!Installation.Installed)throw new InvalidOperationException();
  CheckDir(Installation.DirectoryPath);
  using(var controller=new ServiceController(Installation.Name)){
   controller.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(12));
  }
  var service=Checked(OpenService(manager,Installation.Name,Delete|QueryStatus));
  try{
   if(!Installation.Installed)throw new InvalidOperationException();
   if(!DeleteService(service))throw new Win32Exception();
  }finally{CloseServiceHandle(service);}
  for(int attempt=0;;attempt++){
   try{Clean(Installation.DirectoryPath);return;}
   catch(IOException){if(attempt>=10)throw;Thread.Sleep(250);}
   catch(UnauthorizedAccessException){if(attempt>=10)throw;Thread.Sleep(250);}
  }
 }
 public static int Main(string[] args){
  try{
   if(args.Length==1&&args[0]=="--verify-payload"){CopyPayload(null);return 0;}
   if(args.Length!=2||(args[0]!="--install"&&args[0]!="--remove"))return 64;
   using(var user=WindowsIdentity.GetCurrent()){
    if(!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)||
     args[1]!=user.User.Value||!user.Name.StartsWith(Environment.MachineName+@"\",StringComparison.OrdinalIgnoreCase))return 5;
   }
   bool install=args[0]=="--install";
   var manager=Checked(OpenSCManager(null,null,install?3u:1u));
   try{if(install)Install(manager);else Remove(manager);}
   finally{CloseServiceHandle(manager);}
   return 0;
  }catch(Win32Exception ex){return ex.NativeErrorCode;}
  catch(System.ServiceProcess.TimeoutException){return 1460;}
  catch(InvalidDataException){return 13;}
  catch(UnauthorizedAccessException){return 5;}
  catch(IOException){return 1117;}
  catch(Exception){return 1;}
 }
}
}
