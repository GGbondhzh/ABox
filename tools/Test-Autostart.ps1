# Only exercises the command planner with simulated paths. Never opens the registry.
$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Platform\Autostart.cs') -Encoding UTF8 -Raw
$source += @'

namespace AWall {
public static class AutostartTests {
 const string Desktop="D:\\My \u5de5\u5177 [1]\\bin-desktop\\ABox.exe";
 const string Dev="D:\\My \u5de5\u5177 [1]\\bin\\ABox.exe";
 const string Old="D:\\My \u5de5\u5177 [1]\\bin\\AWall.exe";
 static string Quote(string path){return "\""+path+"\"";}
 static string Cmd(string path){return Quote(path)+" --autostart";}
 static bool Exists(string path){return !path.StartsWith(@"C:\Moved")&&!path.StartsWith(@"Z:\")&&path!=@"C:\Foreign\bin\ABox.exe";}
 static void Check(string input,string exe,bool? on,string expected,string target){
  string old;
  string next=Autostart.Plan(input,exe,on,Exists,out old);
  if(next!=expected||old!=target)throw new Exception("Unexpected plan for "+input+" -> "+next+" (old "+old+")");
 }
 static void Protected(string value){
  Check(value,Desktop,null,value,null);
  foreach(bool on in new[]{true,false}){
   try{string old;Autostart.Plan(value,Desktop,on,Exists,out old);}
   catch(InvalidOperationException){continue;}
   throw new Exception("Unprotected startup entry: "+value);
  }
 }
 public static void Run(){
  foreach(string empty in new string[]{null,""}){
   Check(empty,Desktop,null,empty,null);
   Check(empty,Desktop,false,empty,null);
   Check(empty,Desktop,true,Cmd(Desktop),null);
  }
  Check(Cmd(Desktop),Desktop,null,Cmd(Desktop),Desktop);
  Check(Cmd(Desktop),Desktop,false,null,Desktop);
  Check(Quote(Desktop),Desktop,null,Cmd(Desktop),Desktop);
  Check(Cmd(Desktop),Dev,null,Cmd(Desktop),Desktop);
  Check(Quote(Desktop),Dev,null,Cmd(Desktop),Desktop);
  Check(Cmd(Old),Desktop,null,Cmd(Desktop),Old);
  Check(Old+" --autostart",Desktop,null,Cmd(Desktop),Old);
  Check(Cmd(Dev),Desktop,null,Cmd(Desktop),Dev);
  Check(Quote(Old),Desktop,true,Cmd(Desktop),Old);
  Check(Cmd(Old.ToUpperInvariant()),Desktop,null,Cmd(Desktop),Old.ToUpperInvariant());
  Check(Quote(Old)+" --connect-sensors",Desktop,null,Quote(Desktop)+" --connect-sensors --autostart",Old);
  Check(Cmd(Old)+" --connect-sensors",Desktop,null,Cmd(Desktop)+" --connect-sensors",Old);
  const string plain=@"C:\Repo\bin\AWall.exe";
  Check(plain+" --autostart",plain,null,Cmd(plain),plain);
  Check(plain,plain,null,Cmd(plain),plain);
  const string moved=@"C:\Moved\bin\AWall.exe";
  Check(Cmd(moved),Desktop,null,Cmd(Desktop),moved);
  Protected(Cmd(@"C:\Other\bin\ABox.exe"));
  Protected(Cmd(@"C:\Foreign\bin\ABox.exe")); // Parent still exists.
  Protected(Cmd(@"C:\Moved\unrelated\ABox.exe"));
  Protected(Cmd(@"Z:\Offline\bin\ABox.exe"));
  Protected(@"C:\Moved Other\bin\AWall.exe --autostart");
  Protected(Cmd(@"\\server\share\bin\AWall.exe"));
  Protected(Cmd(@"C:\Moved\bin\Other.exe"));
  Protected(Cmd(@"C:\Moved\bin\..\bin\ABox.exe"));
  Protected(Cmd(@"bin\ABox.exe"));
  Protected(Cmd(Old)+" --custom \"keep me\"");
  Protected(Quote(Old)+" --cmd app.quit");
  Protected("\""+Old+" --autostart");
  Protected("other.exe --autostart");
 }
}
}
'@
Add-Type -TypeDefinition $source -Language CSharp
[AWall.AutostartTests]::Run()
Write-Output 'Autostart offline tests passed.'
