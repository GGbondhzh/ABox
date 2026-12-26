using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace AWall {
// The build embeds the same manifest as tools/Restore-Lhm.ps1. Validate and hold
// the files for the lifetime of the helper before LHM loads the driver backend.
internal sealed class LhmLibrary : IDisposable {
 readonly List<FileStream> handles=new List<FileStream>();
 public Assembly Load(){
  var app=Assembly.GetExecutingAssembly();
  string baseDir=AppDomain.CurrentDomain.BaseDirectory;
  string dir=Path.Combine(baseDir,"lhm");
  if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("不允许使用链接的 lhm 目录。");
  using(var manifest=new StreamReader(app.GetManifestResourceStream("ABox.lhm.lock")))
  using(var sha=SHA256.Create()){
   string line;
   while((line=manifest.ReadLine())!=null){
    if(line.Length==0)continue;
    string[] fields=line.Split(' ');
    string file=fields[0]+".dll";
    string path=Path.Combine(dir,file);
    if(File.Exists(Path.Combine(baseDir,file))||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
     throw new InvalidDataException(file+" 存在重复路径或链接，已停止加载。");
    var stream=File.OpenRead(path);handles.Add(stream);
    if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=fields[4])
     throw new InvalidDataException(file+" 与依赖清单不符，请重新还原控制库。");
   }
  }
  if(handles.Count!=16||Directory.GetFileSystemEntries(dir).Length!=handles.Count)
   throw new InvalidDataException("lhm 目录中有未知文件或缺少依赖。");
  return Assembly.LoadFrom(Path.Combine(dir,"LibreHardwareMonitorLib.dll"));
 }
 public void Dispose(){foreach(var handle in handles)handle.Dispose();handles.Clear();}
}
}
