using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AWall {
internal sealed class IndexedFile {
 internal IndexedFile(FileInfo file) {
  FullName=file.FullName;Name=file.Name;Extension=file.Extension;Length=file.Length;Written=file.LastWriteTimeUtc;
 }
 internal long Length;
 internal DateTime Written;
 public string FullName {get;private set;}
 public string Name {get;private set;}
 public string Extension {get;private set;}
 public string Size {get{return StorageSize.Format(Length);}}
 public string Modified {get{return Written.ToLocalTime().ToString("yyyy-MM-dd HH:mm");}}
}

// Single worker owns the index. FileSystemWatcher callbacks only coalesce paths under gate.
// No names are persisted or sent to another process, and the watcher dies with this page.
internal sealed class FileIndex : IDisposable {
 internal readonly string Root;
 internal readonly DirectoryWalk Walk=new DirectoryWalk();
 readonly object gate=new object();
 readonly Dictionary<string,IndexedFile> files=new Dictionary<string,IndexedFile>(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<string,ulong> folders=new Dictionary<string,ulong>(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<ulong,string> journalParents=new Dictionary<ulong,string>();
 // A case-only rename still needs its new spelling, even on a case-insensitive volume.
 readonly HashSet<string> pending=new HashSet<string>(StringComparer.Ordinal);
 FileSystemWatcher watcher;
 ReadOnlyJournal journal;
 bool rebuild,listenFailed;
 DateTime nextCheck;
 internal bool UsingJournal {get{return journal!=null;}}
 internal bool Watching {get{return watcher!=null;}}
 internal int Count {get{return files.Count;}}
 internal FileIndex(string root,bool useJournal) {
  Root=DirectoryWalk.Canonical(root);
  if((File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)throw new IOException("请直接选择原始文件夹。");
  if(useJournal)try{journal=new ReadOnlyJournal(Root);}catch(Exception e){if(!DirectoryWalk.Unavailable(e))throw;}
 }
 void Record(string path) {
  if(!DirectoryWalk.Inside(path,Root))return;
  lock(gate){
   if(rebuild)return;
   if(pending.Count>=4096){rebuild=true;pending.Clear();return;}
   pending.Add(path);
  }
 }
 void Listen() {
  if(watcher!=null)watcher.Dispose();
  watcher=null;
  try{
   var next=new FileSystemWatcher(Root){IncludeSubdirectories=true,InternalBufferSize=32768,
    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite};
   next.Created+=Changed;next.Changed+=Changed;next.Deleted+=Changed;
   next.Renamed+=(s,e)=>{Record(e.OldFullPath);Record(e.FullPath);};
   next.Error+=delegate{lock(gate){rebuild=true;listenFailed=true;}};
   watcher=next;
   watcher.EnableRaisingEvents=true;
  }catch(Exception e){
   if(watcher!=null)watcher.Dispose();
   watcher=null;
   if(!DirectoryWalk.Unavailable(e))throw;
  }
 }
 void Changed(object sender,FileSystemEventArgs e){Record(e.FullPath);}
 void IndexFolder(DirectoryInfo folder) {
  ulong id=0;long bytes;uint serial;
  if(journal!=null)id=FileMetrics.Inspect(folder.FullName,out serial,out bytes);
  folders[folder.FullName]=id;
  if(id!=0)journalParents[id]=folder.FullName;
 }
 void IndexFile(FileInfo file){files[file.FullName]=new IndexedFile(file);}
 void Reset(CancellationToken token) {
  files.Clear();folders.Clear();journalParents.Clear();
  Walk.Files=Walk.Errors=Walk.Skipped=0;
  Walk.Visit(Root,IndexFolder,IndexFile,token);
  nextCheck=DateTime.UtcNow.AddSeconds(30);
 }
 internal void Start(CancellationToken token) {
  Listen();
  Reset(token);
  Update(token);
 }
 internal bool Update(CancellationToken token) {
  token.ThrowIfCancellationRequested();
  bool invalid=false;
  if(journal!=null&&!journal.Replay(Root,journalParents,Record)){
   journal.Dispose();journal=null;
   invalid=true;
  }
  string[] changes;bool reset,relisten;
  lock(gate){
   reset=rebuild||invalid||(watcher==null&&DateTime.UtcNow>=nextCheck);
   relisten=listenFailed||(watcher==null&&reset);
   rebuild=listenFailed=false;
   changes=pending.ToArray();pending.Clear();
  }
  if(reset){
   if(relisten)Listen();
   Reset(token);return true;
  }
  if(changes.Length==0)return false;
  // Refresh the final state of each affected path, including an entire renamed directory.
  // Sorting by length lets us skip children already covered by a parent refresh.
  var covered=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(string path in changes.OrderBy(x=>x.Length)){
   token.ThrowIfCancellationRequested();
   string parent=Path.GetDirectoryName(path);
   if(!folders.ContainsKey(parent))continue;
   bool handled=false;
   for(string dir=parent;dir!=null;dir=Path.GetDirectoryName(dir)){
    if(covered.Contains(dir)){handled=true;break;}
   }
   if(handled)continue;
   files.Remove(path);
   if(folders.ContainsKey(path)){
    foreach(var old in files.Keys.Where(x=>DirectoryWalk.Inside(x,path)).ToArray())files.Remove(old);
    foreach(var old in folders.Keys.Where(x=>String.Equals(x,path,StringComparison.OrdinalIgnoreCase)||DirectoryWalk.Inside(x,path)).ToArray()){
     journalParents.Remove(folders[old]);folders.Remove(old);
    }
   }
   try{
    var attr=File.GetAttributes(path);
    if((attr&FileAttributes.ReparsePoint)!=0)continue;
    if((attr&FileAttributes.Directory)!=0){Walk.Visit(path,IndexFolder,IndexFile,token);covered.Add(path);}
    else IndexFile(new FileInfo(path));
   }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
    catch(Exception e){if(!DirectoryWalk.Unavailable(e))throw;Walk.Errors++;}
  }
  return true;
 }
 internal IndexedFile[] Search(string text,int page,int size,CancellationToken token,out int total) {
  var matches=new[]{new List<IndexedFile>(),new List<IndexedFile>(),new List<IndexedFile>(),new List<IndexedFile>()};
  string term=text.Trim();total=0;
  foreach(var entry in files.Values){
   token.ThrowIfCancellationRequested();
   string name=entry.Name;
   int at=name.IndexOf(term,StringComparison.OrdinalIgnoreCase);
   if(at<0&&entry.FullName.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)continue;
   int rank=at<0?3:at>0?2:name.Length==term.Length?0:1;
   if(matches[rank].Count<(page+1)*size)matches[rank].Add(entry);
   total++;
  }
  return matches.SelectMany(x=>x).Skip(page*size).Take(size).ToArray();
 }
 public void Dispose(){
  if(watcher!=null)watcher.Dispose();
  if(journal!=null)journal.Dispose();
 }
}
}
