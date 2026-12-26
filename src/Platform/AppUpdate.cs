using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace AWall {
internal sealed class UpdateInfo {
 public bool ok {get;set;}
 public string current {get;set;}
 public string latest {get;set;}
 public int count {get;set;}
 public string[] summary {get;set;}
 public string message {get;set;}
}

// The immutable revision of this running copy can differ from both HEAD and origin/main.
internal static class AppUpdate {
 static readonly DirectoryInfo Folder=new DirectoryInfo(AppPaths.BaseDir);
 static readonly string Root=Folder.Parent.FullName;
 internal static readonly string Revision=ReadRevision();
 static bool IsSha(string value){return Regex.IsMatch(value??"",@"\A[0-9a-f]{40}\z");}
 static string ReadRevision(){
  try{
   var sha=File.ReadAllText(AppPaths.InBase("ABox.revision")).Trim();
   if(IsSha(sha))return sha;
  }catch(IOException){}catch(UnauthorizedAccessException){}
  return "";
 }
 internal static string Short(string sha){return IsSha(sha)?sha.Substring(0,8):"本地构建";}
 internal static bool CanInstall{get{return Folder.Name=="bin"||Folder.Name=="bin-desktop";}}
 static ProcessStartInfo Script(string path,params string[] arguments){
  // No command-line shell. Only fixed switches, verified IDs, and local Windows paths.
  var args=new[]{path}.Concat(arguments).Select(x=>"\""+x+"\"");
  return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
   "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "+String.Join(" ",args)){
    WorkingDirectory=Root,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
 }
 static string Run(ProcessStartInfo info,int seconds){
  info.RedirectStandardOutput=info.RedirectStandardError=true;
  info.StandardOutputEncoding=info.StandardErrorEncoding=Encoding.UTF8;
  using(var p=Process.Start(info)){
   var output=p.StandardOutput.ReadToEndAsync();
   var errors=p.StandardError.ReadToEndAsync();
   if(!p.WaitForExit(seconds*1000)){
    try{p.Kill();}catch(InvalidOperationException){}
    throw new TimeoutException("操作超时，请检查网络后重试。");
   }
   string response=output.Result.Trim();
   if(p.ExitCode!=0&&!response.StartsWith("{",StringComparison.Ordinal)){
    string note=errors.Result.Trim();
    if(note.Length==0)note=response;
    if(note.Length>280)note=note.Substring(0,280);
    throw new InvalidOperationException(note.Length==0?"更新脚本执行失败。":note);
   }
   return response;
  }
 }
 internal static UpdateInfo Sync(string expected){
  if(!IsSha(Revision))throw new InvalidOperationException("当前构建缺少提交号，请在 Git 源码目录重新构建。");
  if(!File.Exists(Path.Combine(Root,"build.ps1")))
   throw new InvalidOperationException("未找到相邻的 ABox 源码目录。请从 GGbondhzh/ABox 克隆并构建后再更新。");
  var args=new[]{"-Root",Root,"-Revision",Revision};
  if(expected!=null){
   if(!IsSha(expected)||!CanInstall)throw new InvalidOperationException("请使用桌面版执行升级。");
   args=args.Concat(new[]{"-Apply","-Expected",expected}).ToArray();
  }
  var json=Run(Script(AppPaths.InBase("Sync-ABoxSource.ps1"),args),90);
  var result=new JavaScriptSerializer().Deserialize<UpdateInfo>(json);
  if(result==null||!result.ok)throw new InvalidOperationException(result==null?"未收到版本信息。":result.message);
  if(!IsSha(result.latest)||(expected!=null&&result.latest!=expected))throw new InvalidDataException("云端目标已改变，请重新检查。");
  return result;
 }
 static string Job(string job){return Path.Combine(Root,"research","abox-deploy",job);}
 static ProcessStartInfo InstallScript(string phase,string job,string sha){
  string[] args={"-Mode",phase,"-Root",Root,"-TargetName",Folder.Name,"-Expected",sha,"-JobId",job};
  if(phase=="Stage")return Script(AppPaths.InBase("Install-ABoxUpdate.ps1"),args);
  using(var app=Process.GetCurrentProcess())
   return Script(Path.Combine(Job(job),"install.ps1"),args.Concat(new[]{"-WaitForPid",app.Id.ToString()}).ToArray());
 }
 internal static string Prepare(string expected){
  if(!CanInstall||!IsSha(expected))throw new InvalidDataException("安装路径或提交号无效。");
  string job=Guid.NewGuid().ToString("N");
  Run(InstallScript("Stage",job,expected),420);
  if(File.ReadAllText(Path.Combine(Job(job),"staged"))!=expected)throw new InvalidDataException("更新包版本不符。");
  return job;
 }
 internal static void Handoff(string job,string expected){
  using(var worker=Process.Start(InstallScript("Swap",job,expected))){
   string ready=Path.Combine(Job(job),"ready");
   for(int i=0;i<150&&!worker.HasExited;i++){
    if(File.Exists(ready)&&File.ReadAllText(ready)==expected)return;
    Thread.Sleep(100);
   }
  }
  throw new InvalidOperationException("安装助手未能就绪，当前程序继续运行。");
 }
 internal static void Confirm(string job){File.WriteAllText(Path.Combine(Job(job),"proceed"),"ok");}
}
}
