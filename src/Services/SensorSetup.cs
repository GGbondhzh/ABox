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
#if FAN_SERVICE
using System.Globalization;
using Installation=AWall.FanInstallation;
#else
using Installation=AWall.SensorInstallation;
#endif

namespace AWall {
// Each installer has one fixed destination and one distinct, embedded executable.
// The read-only sensor package cannot install or authorize the PWM service.
internal static class SensorSetup {
#if FAN_SERVICE
 const string Title="ABox 风扇调速";
#else
 const string Title="ABox 主板传感器（只读）";
#endif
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
 static T Permissions<T>(T security,InheritanceFlags inherit) where T:FileSystemSecurity {
  var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
  security.SetAccessRuleProtection(true,false);security.SetOwner(admins);
  foreach(var user in new[]{admins,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(Installation.Owner)}){
   security.AddAccessRule(new FileSystemAccessRule(user,user.Value==Installation.Owner?FileSystemRights.ReadAndExecute:FileSystemRights.FullControl,
    inherit,PropagationFlags.None,AccessControlType.Allow));
  }
  return security;
 }
 static void CreateDirectory(string path){
  Directory.CreateDirectory(path,Permissions(new DirectorySecurity(),InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit));
 }
 // The interactive SID must not become the owner of files loaded as SYSTEM.
 static FileStream NewFile(string path){
  return new FileStream(path,FileMode.CreateNew,FileSystemRights.Write|FileSystemRights.Synchronize,FileShare.None,4096,FileOptions.None,
   Permissions(new FileSecurity(),InheritanceFlags.None));
 }
 static void CheckUnlinked(string path){
  if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected link.");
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
  CheckUnlinked(source);
  using(var exe=app.GetManifestResourceStream(Installation.Reader)){
   if(exe==null||exe.Length==0)throw new InvalidDataException();
   if(target!=null){
    using(var output=NewFile(Path.Combine(target,Installation.Reader)))exe.CopyTo(output);
    CreateDirectory(Path.Combine(target,"lhm"));
   }
  }
  CopyDependencies(source,target);
 }
 static void CopyDependencies(string source,string target){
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
     if(target!=null)using(var output=NewFile(Path.Combine(target,"lhm",file)))output.Write(bytes,0,bytes.Length);
    }
   }
  }
 }
 // Delete only our fixed inventory. Never recursively remove an installation tree.
 static void Clean(string dir){
  if(!Directory.Exists(dir))return;
  CheckUnlinked(dir);
  string libs=Path.Combine(dir,"lhm");
  if(Directory.Exists(libs)){
   CheckUnlinked(libs);
   foreach(string line in Dependencies())File.Delete(Path.Combine(libs,line.Split(' ')[0]+".dll"));
   Directory.Delete(libs);
  }
#if FAN_SERVICE
  File.Delete(Path.Combine(dir,Installation.Policy));
  File.Delete(Path.Combine(dir,Installation.Backup));
#endif
  File.Delete(Path.Combine(dir,Installation.Reader));Directory.Delete(dir);
 }
#if FAN_SERVICE
 static void RequireStopped(){
  using(var service=new ServiceController(Installation.Name)){
   if(!Installation.Installed||service.Status!=ServiceControllerStatus.Stopped)throw new InvalidOperationException();
  }
 }
 static void CheckProtected(string path){
  var attributes=File.GetAttributes(path);
  if((attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
  FileSystemSecurity acl=(attributes&FileAttributes.Directory)!=0?
   (FileSystemSecurity)Directory.GetAccessControl(path):File.GetAccessControl(path);
  var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
  if(!admins.Equals(acl.GetOwner(typeof(SecurityIdentifier))))throw new UnauthorizedAccessException();
  foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))){
   var sid=(SecurityIdentifier)rule.IdentityReference;
   if(rule.AccessControlType!=AccessControlType.Allow||sid==admins||sid.IsWellKnown(WellKnownSidType.LocalSystemSid))continue;
   if((rule.FileSystemRights&~(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize))!=0)
    throw new UnauthorizedAccessException();
  }
 }
 static void UpgradeWorker(string path,string reader){
  // Only the embedded executable changes. Verify the existing installation
  // against the same pinned inventory, without loading any of its assemblies.
  foreach(string file in Directory.GetFileSystemEntries(path)){
   string name=Path.GetFileName(file);
   if(name!=Installation.Reader&&name!=Installation.Backup&&name!=Installation.Policy&&name!="lhm")
    throw new InvalidDataException();
   CheckProtected(file);
  }
  string libs=Installation.CheckDirectory(Path.Combine(path,"lhm"));
  var dependencies=Directory.GetFileSystemEntries(libs);
  if(dependencies.Length!=Dependencies().Length)throw new InvalidDataException();
  foreach(string file in dependencies)CheckProtected(file);
  CopyDependencies(libs,null);
  string backup=Path.Combine(path,Installation.Backup);
  string temp=Path.Combine(path,Guid.NewGuid().ToString("N")+".exe");
  bool pending=false;
  try{
   using(var embedded=Assembly.GetExecutingAssembly().GetManifestResourceStream(Installation.Reader)){
    if(embedded==null||embedded.Length==0)throw new InvalidDataException();
    using(var output=NewFile(temp)){pending=true;embedded.CopyTo(output);output.Flush(true);}
   }
   if(Installation.CompareVersion(temp)!=0)throw new InvalidDataException();
   RequireStopped();
   File.Replace(temp,reader,backup);
   pending=false;
  }finally{if(pending)File.Delete(temp);}
 }
 // An update may only retain the existing authorization. Only an explicitly
 // requested --install can grant a different set of verified channels.
 static void Update(int mask){
  RequireStopped();
  string path=Installation.CheckDirectory(Installation.DirectoryPath);
  CheckProtected(path);
  string app=Installation.CheckDirectory(AppDomain.CurrentDomain.BaseDirectory);
  CheckUnlinked(Path.Combine(app,"ABox.exe"));
  string reader=Path.Combine(path,Installation.Reader);
  int approved;
  using(var policy=File.Open(Installation.PolicyPath(),FileMode.Open,FileAccess.Read,FileShare.None))
  using(var input=new StreamReader(policy)){
   if(policy.Length>4096)throw new InvalidDataException();
   var lines=new[]{input.ReadLine(),input.ReadLine(),input.ReadLine()};
   approved=input.ReadLine()==null?Installation.Approval(FanLayout.Current,ControlBoard.Current.Identity,app,lines):0;
   if(mask==0&&approved==0)throw new InvalidDataException();
   int version=Installation.CompareVersion(reader);
   if(version>0)throw new InvalidOperationException("Refusing to downgrade the fan service.");
   if(version<0)UpgradeWorker(path,reader);
  }
  if(mask!=0&&mask!=approved)ReplacePolicy(mask);
 }
 static void WritePolicy(FileStream file,int mask){
  string app=Installation.CheckDirectory(AppDomain.CurrentDomain.BaseDirectory);
  CheckUnlinked(Path.Combine(app,"ABox.exe"));
  string board=ControlBoard.Current.Identity;
  if(board.IndexOfAny(new[]{'\r','\n'})>=0)throw new InvalidDataException();
  byte[] policy=System.Text.Encoding.UTF8.GetBytes(board+"\n"+app+"\n"+mask.ToString(CultureInfo.InvariantCulture));
  if(policy.Length>4096)throw new InvalidDataException();
  file.Write(policy,0,policy.Length);file.Flush(true);
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern bool MoveFileEx(string source,string destination,uint flags);
 static void ReplacePolicy(int mask){
  // Commit with a single same-directory rename. The previous policy stays in
  // place on validation, permission, sharing or service-state failures.
  string target=Installation.PolicyPath();
  CheckUnlinked(Path.Combine(Installation.DirectoryPath,Installation.Reader));
  string temp=target+"."+Guid.NewGuid().ToString("N");
  bool pending=false;
  try{
   using(var stream=NewFile(temp)){pending=true;WritePolicy(stream,mask);}
   RequireStopped();
   const uint replaceExisting=1,writeThrough=8;
   if(!MoveFileEx(temp,target,replaceExisting|writeThrough))throw new Win32Exception();
   pending=false;
  }finally{if(pending)File.Delete(temp);}
 }
#endif
 static void Install(IntPtr manager,int mask){
  string path=Installation.DirectoryPath;
#if FAN_SERVICE
  ControlBoard.RequireCurrent();
  if(!Installation.ValidMask(FanLayout.Current,mask))throw new InvalidDataException();
  Installation.CheckDirectory(Path.GetDirectoryName(path));
  if(Installation.Installed){Update(mask);return;}
#else
  CheckUnlinked(Path.GetDirectoryName(path));
#endif
  if(Directory.Exists(path)||File.Exists(path))throw new IOException("Existing installation.");
  string stage=path+"."+Guid.NewGuid().ToString("N");
  CreateDirectory(stage);
  bool moved=false,registered=false;
  try{
   CopyPayload(stage);
#if FAN_SERVICE
   using(var stream=NewFile(Path.Combine(stage,Installation.Policy)))WritePolicy(stream,mask);
#endif
   Directory.Move(stage,path);moved=true;
   // Own process, demand start, normal error handling. LocalSystem is required by the driver.
   var service=Checked(CreateService(manager,Installation.Name,Title,Delete|WriteDac,16,3,1,
    Installation.Image,null,IntPtr.Zero,null,null,null));
   try{
    if(!SetServiceObjectSecurity(service,4,Access(Installation.Owner)))throw new Win32Exception();
    registered=true;
   }finally{if(!registered)DeleteService(service);CloseServiceHandle(service);}
  }finally{if(!registered)Clean(moved?path:stage);}
 }
 static void Remove(IntPtr manager){
  if(!Installation.Installed)throw new InvalidOperationException();
#if FAN_SERVICE
  Installation.CheckDirectory(Installation.DirectoryPath);
#else
  CheckUnlinked(Installation.DirectoryPath);
#endif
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
   bool install=args.Length>0&&args[0]=="--install";
   int mask=0;
#if FAN_SERVICE
   if(install){
    if(args.Length!=3||!Int32.TryParse(args[2],NumberStyles.None,CultureInfo.InvariantCulture,out mask)||
       mask<=0||mask>=(1<<FanPort.Last))return 64;
   }else if(args.Length!=2||(args[0]!="--remove"&&args[0]!="--update"))return 64;
#else
   if(args.Length!=2||(!install&&args[0]!="--remove"))return 64;
#endif
   using(var user=WindowsIdentity.GetCurrent()){
    if(!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)||
     args[1]!=user.User.Value||!user.Name.StartsWith(Environment.MachineName+@"\",StringComparison.OrdinalIgnoreCase))return 5;
   }
#if FAN_SERVICE
   if(args[0]=="--update"){
    ControlBoard.RequireCurrent();
    Update(0);return 0;
   }
#endif
   var manager=Checked(OpenSCManager(null,null,install?3u:1u));
   try{if(install)Install(manager,mask);else Remove(manager);}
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
