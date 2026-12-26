using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AWall {
internal sealed class ToolPart {
 public string Role,PathName,Hash,FileVersion,ProductVersion,Company,Architecture,Declaration;
 public long Length;
 public static string LocalPath(string path){
  if(String.IsNullOrWhiteSpace(path)||path.Length<3||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0)
   throw new InvalidDataException("请选择本机文件。");
  path=Path.GetFullPath(path);
  string root=Path.GetPathRoot(path);
  if(new DriveInfo(root).DriveType==DriveType.Network)throw new InvalidDataException("请选择本机文件。");
  string current=root;
  foreach(string item in path.Substring(root.Length).Split('\\')){
   current=Path.Combine(current,item);
   if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
    throw new InvalidDataException("请直接选择原始文件，路径不能经过目录链接。");
  }
  if((File.GetAttributes(path)&FileAttributes.Directory)!=0)
   throw new InvalidDataException("请选择普通本地文件。");
  return path;
 }
 static string ArchitectureOf(Stream stream){
  var reader=new BinaryReader(stream);
  if(stream.Length<64||reader.ReadUInt16()!=0x5a4d)return null;
  stream.Position=60;
  var offset=reader.ReadUInt32();
  if(offset>stream.Length-6)return null;
  stream.Position=offset;
  if(reader.ReadUInt32()!=0x4550)return null;
  switch(reader.ReadUInt16()){
   case 0x14c:return "x86";case 0x8664:return "amd64";case 0xaa64:return "ARM64";
   case 0x1c4:return "ARM";default:return null;
  }
 }
 public static ToolPart Read(string role,string path,CancellationToken token){
  token.ThrowIfCancellationRequested();
  var part=new ToolPart{Role=role,PathName=LocalPath(path)};
  // Keep the file locked against replacement until version data and digest agree.
  using(var file=File.OpenRead(part.PathName)){
   part.Length=file.Length;
   if(role=="版本清单"){
    if(file.Length>8192)throw new InvalidDataException("版本清单应为 8 KiB 以内的纯文本。");
    part.Declaration=File.ReadAllText(path).Trim();
    if(part.Declaration.Any(c=>Char.IsControl(c)&&!Char.IsWhiteSpace(c)))throw new InvalidDataException("版本清单含二进制数据。");
   }else if(new[]{".exe",".dll"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase)){
    var info=FileVersionInfo.GetVersionInfo(path);
    part.Company=info.CompanyName;part.FileVersion=info.FileVersion;part.ProductVersion=info.ProductVersion;
    part.Architecture=ArchitectureOf(file);
   }
   part.Hash=FileDigest.Sha256(part.PathName,token,null);
  }
  return part;
 }
 public override string ToString(){
  Func<string,string> known=DiagnosticCatalog.Known;
  var text=Role+"  ·  "+PathName+"\r\n";
  if(Declaration!=null)text+="清单声明  "+known(Declaration)+"\r\n";
  if(new[]{".exe",".dll"}.Contains(Path.GetExtension(PathName),StringComparer.OrdinalIgnoreCase))
   text+="发布者（文件自述）  "+known(Company)+"    架构  "+known(Architecture)+
    "\r\n文件版本  "+known(FileVersion)+"    产品版本  "+known(ProductVersion)+"\r\n";
  var sample=DiagnosticCatalog.Current.samples.FirstOrDefault(s=>s.sha256==Hash);
  return text+Length+" B    SHA-256  "+Hash+(sample==null?"":"\r\n匹配离线样本  "+sample.rel);
 }
}

internal sealed class LocalTool {
 public List<ToolPart> Parts=new List<ToolPart>();
 public string Arguments;
 public string GetPath(string role){
  var part=Parts.FirstOrDefault(p=>p.Role==role);return part==null?null:part.PathName;
 }
 static string Shortcut(string path,out string args){
  // Read properties only. Never call Save, Run, Resolve or ShellExecute.
  object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")),link=null;
  try{
   link=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});
   args=(string)link.GetType().InvokeMember("Arguments",BindingFlags.GetProperty,null,link,null);
   return (string)link.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,link,null);
  }finally{
   if(link!=null)Marshal.FinalReleaseComObject(link);Marshal.FinalReleaseComObject(shell);
  }
 }
 public static LocalTool Read(string program,string manifest,string image,CancellationToken token){
  var tool=new LocalTool();
  if(program!=null){
   if(Path.GetExtension(program).Equals(".lnk",StringComparison.OrdinalIgnoreCase)){
    using(var guard=File.OpenRead(ToolPart.LocalPath(program))){
     tool.Parts.Add(ToolPart.Read("快捷方式",program,token));program=Shortcut(program,out tool.Arguments);
    }
   }
   if(!String.Equals(Path.GetExtension(program),".exe",StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException("工具目标必须为本机 EXE。");
   tool.Parts.Add(ToolPart.Read("程序",program,token));
  }
  if(manifest!=null)tool.Parts.Add(ToolPart.Read("版本清单",manifest,token));
  if(image!=null)tool.Parts.Add(ToolPart.Read("镜像",image,token));
  if(tool.Parts.Count==0)throw new InvalidDataException("请先选择文件。");
  return tool;
 }
 public string Compare(LocalTool previous){
  if(previous==null)return "首次登记";
  var changes=new List<string>();
  foreach(string role in Parts.Concat(previous.Parts).Select(p=>p.Role).Distinct()){
   var before=previous.Parts.SingleOrDefault(p=>p.Role==role);
   var after=Parts.SingleOrDefault(p=>p.Role==role);
   if(before==null||after==null||before.Hash!=after.Hash||before.PathName!=after.PathName)
    changes.Add(role+"  ·  旧 SHA-256  "+(before==null?"无":before.Hash)+"\r\n新 SHA-256  "+(after==null?"无":after.Hash));
  }
  if(previous.Arguments!=Arguments)changes.Add("快捷方式参数已变更");
  return changes.Count==0?"文件与所选档案一致。":"文件有变化，待复核。旧位置和分析结论不适用于新文件。\r\n"+String.Join("\r\n",changes);
 }
 public override string ToString(){
  return String.Join("\r\n\r\n",Parts)+(GetPath("程序")==null?"":"\r\n启动参数  "+(String.IsNullOrWhiteSpace(Arguments)?"无":Arguments));
 }
}

// Each confirmation creates a new immutable entry. An interrupted write never replaces a baseline.
internal static class DiagnosticHistory {
 static string Folder(string id){return Path.Combine(AppPaths.Data,"diagnostics",id);}
 public static string[] Entries(string id){
  string dir=Folder(id);
  return Directory.Exists(dir)?Directory.GetFiles(dir,"*.json").OrderByDescending(p=>p).ToArray():new string[0];
 }
 public static T Read<T>(string path){
  using(var stream=File.OpenRead(path)){
   if(stream.Length>16*1024*1024)throw new InvalidDataException("档案超出大小限制。");
   using(var reader=new StreamReader(stream))return new JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Deserialize<T>(reader.ReadToEnd());
  }
 }
 public static string Save(string id,string title,object value){
  var name=new string(title.Where(c=>!Path.GetInvalidFileNameChars().Contains(c)).Take(54).ToArray());
  string dir=Folder(id);Directory.CreateDirectory(dir);
  string file=Path.Combine(dir,DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss.fff")+" "+name+" "+Guid.NewGuid().ToString("N").Substring(0,6)+".json");
  var bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Serialize(value));
  if(bytes.Length>16*1024*1024)throw new InvalidDataException("档案超出大小限制。");
  using(var stream=new FileStream(file+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
   stream.Write(bytes,0,bytes.Length);
  File.Move(file+".partial",file);return file;
 }
}
}
