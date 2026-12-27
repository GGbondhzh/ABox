using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace AWall {
// The space report and the live index use the same traversal and exclusion policy.
internal sealed class DirectoryWalk {
 internal int Skipped,Errors,Files;
 internal static string Canonical(string path) {
  var full=Path.GetFullPath(path);
  return full.Length==Path.GetPathRoot(full).Length?full:full.TrimEnd('\\');
 }
 internal static bool Inside(string path,string parent) {
  return path.StartsWith(parent.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
 }
 internal static bool Unavailable(Exception e) {
  return e is IOException||e is UnauthorizedAccessException||e is System.Security.SecurityException||
   e is ArgumentException||e is NotSupportedException||e is System.ComponentModel.Win32Exception;
 }
 internal void Visit(string root,Action<DirectoryInfo> folder,Action<FileInfo> file,CancellationToken token) {
  var pending=new Stack<DirectoryInfo>();
  pending.Push(new DirectoryInfo(root));
  while(pending.Count>0){
   token.ThrowIfCancellationRequested();
   var dir=pending.Pop();
   try{
    if((File.GetAttributes(dir.FullName)&FileAttributes.ReparsePoint)!=0){Skipped++;continue;}
    // Open the directory before registering it, so denied directories cannot enter the index.
    using(var entries=dir.EnumerateFileSystemInfos().GetEnumerator()){
     bool more=entries.MoveNext();
     folder(dir);
     while(more){
      token.ThrowIfCancellationRequested();
      var item=entries.Current;
      if((item.Attributes&FileAttributes.ReparsePoint)!=0)Skipped++;
      else if(item is DirectoryInfo)pending.Push((DirectoryInfo)item);
      else try{file((FileInfo)item);Files++;}catch(Exception e){if(!Unavailable(e))throw;Errors++;}
      more=entries.MoveNext();
     }
    }
   }catch(Exception e){if(!Unavailable(e))throw;Errors++;}
  }
 }
}

internal sealed class DiskEntry {
 internal DiskEntry Parent;
 internal List<DiskEntry> Children;
 internal long Length,Physical,WriteTime;
 internal bool Estimated,Link;
 internal int GroupStart=-1;
 internal bool Folder {get{return Children!=null;}}
 public string FullName {get;set;}
 public string Name {get{var name=Path.GetFileName(FullName);return String.IsNullOrEmpty(name)?FullName:name;}}
 public string Type {get;set;}
 public string Logical {get{return StorageSize.Format(Length);}}
 public string Allocated {get{return (Estimated?"≈ ":"")+StorageSize.Format(Physical);}}
 internal long Bytes(bool logical){return logical?Length:Physical;}
 internal string Size(bool logical){return logical?Logical:Allocated;}
 internal void Sort(bool logical){
  Children.Sort((a,b)=>{
   int bySize=b.Bytes(logical).CompareTo(a.Bytes(logical));
   return bySize!=0?bySize:StringComparer.OrdinalIgnoreCase.Compare(a.FullName,b.FullName);
  });
 }
 internal void Add(DiskEntry child) {
  child.Parent=this;Children.Add(child);
  for(var parent=this;parent!=null;parent=parent.Parent){
   parent.Length+=child.Length;parent.Physical+=child.Physical;parent.Estimated|=child.Estimated;
  }
 }
 // Snapshots share strings, never mutable lists or parent pointers with the scan worker.
 internal DiskEntry Preview(int levels,ref int budget){
  var copy=(DiskEntry)MemberwiseClone();
  copy.Parent=null;
  if(!Folder)return copy;
  copy.Children=new List<DiskEntry>();
  if(levels<=0)return copy;
  foreach(var child in Children){
   if(--budget<0)break;
   if(child.Physical<=0)continue;
   var entry=child.Preview(levels-1,ref budget);
   entry.Parent=copy;copy.Children.Add(entry);
  }
  copy.Sort(false);
  return copy;
 }
 internal DiskEntry Project(SpaceFilter filter,bool logical,CancellationToken token){
  token.ThrowIfCancellationRequested();
  if(!Folder&&!filter.Accept(this))return null;
  var copy=(DiskEntry)MemberwiseClone();
  copy.Parent=null;
  if(!Folder)return copy;
  copy.Children=new List<DiskEntry>();copy.Length=copy.Physical=0;copy.Estimated=false;
  foreach(var item in Children){
   var child=item.Project(filter,logical,token);
   if(child!=null&&(!filter.Active||!child.Folder||child.Children.Count>0))copy.Add(child);
  }
  copy.Sort(logical);
  return copy;
 }
}

internal sealed class SpaceReport {
 internal readonly DirectoryWalk Walk=new DirectoryWalk();
 internal readonly DiskEntry Top=new DiskEntry{Children=new List<DiskEntry>(),FullName="壁纸库"};
 internal readonly Dictionary<string,long> Categories=new Dictionary<string,long>();
 internal int Links,Estimates;
 internal long Capacity,Free;
 internal long Unaccounted {get{return Capacity-Free-Root.Physical;}}
 readonly List<DiskEntry> files=new List<DiskEntry>();
 internal DiskEntry Root {get{return Top.Children.Count==1?Top.Children[0]:Top;}}
 internal static SpaceReport Scan(IEnumerable<string> paths,HashSet<string> previews,CancellationToken token,Action<int,DiskEntry> progress) {
  var report=new SpaceReport();
  var identities=new Dictionary<uint,HashSet<ulong>>();
  var folders=new Dictionary<string,DiskEntry>(StringComparer.OrdinalIgnoreCase);
  var clock=Stopwatch.StartNew();
  var roots=new List<string>();
  foreach(var path in paths.Select(DirectoryWalk.Canonical).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>p.Length)){
   if(roots.Any(r=>DirectoryWalk.Inside(path,r)))continue;
   roots.Add(path);
   DiskEntry parent=null;
   report.Walk.Visit(path,dir=>{
    parent=new DiskEntry{FullName=dir.FullName,Type="文件夹",Children=new List<DiskEntry>()};
    string parentName=Path.GetDirectoryName(parent.FullName);
    DiskEntry owner;
    if(parentName==null||!folders.TryGetValue(parentName,out owner))owner=report.Top;
    folders.Add(parent.FullName,parent);owner.Add(parent);
   },file=>{
    long bytes;uint volume;
    var key=FileMetrics.Inspect(file.FullName,out volume,out bytes);
    HashSet<ulong> ids;
    if(!identities.TryGetValue(volume,out ids))identities[volume]=ids=new HashSet<ulong>();
    bool duplicate=key!=0&&!ids.Add(key);
    bool estimate=key==0||bytes<0;
    string category=Category(file,previews);
    var entry=new DiskEntry{FullName=file.FullName,Length=file.Length,Physical=duplicate?0:bytes<0?file.Length:bytes,
     WriteTime=file.LastWriteTimeUtc.Ticks,Type=duplicate?"硬链接":category,Link=duplicate,Estimated=estimate};
    if(duplicate)report.Links++;
    if(estimate)report.Estimates++;
    long total;
    report.Categories.TryGetValue(category,out total);report.Categories[category]=total+entry.Physical;
    parent.Add(entry);report.files.Add(entry);
    if(progress!=null&&report.files.Count%128==0&&clock.ElapsedMilliseconds>=500){
     int budget=1200;
     progress(report.files.Count,report.Root.Preview(3,ref budget));
     clock.Restart();
    }
   },token);
  }
  foreach(var dir in folders.Values){
   token.ThrowIfCancellationRequested();
   dir.Sort(false);
  }
  report.Top.Sort(false);
  if(roots.Count==1){
   string path=report.Top.FullName=roots[0];
   if(path.Length==3&&path==Path.GetPathRoot(path))try{
    var volume=new DriveInfo(path);
    report.Free=volume.TotalFreeSpace;
    report.Capacity=volume.TotalSize;
   }catch(Exception e){if(!DirectoryWalk.Unavailable(e))throw;}
  }
  return report;
 }
 static string Category(FileInfo file,HashSet<string> previews) {
  var path=file.FullName;
  if(path.IndexOf(@"\we-assets\",StringComparison.OrdinalIgnoreCase)>=0)return "共享依赖";
  if(path.IndexOf(@"\web-cache\",StringComparison.OrdinalIgnoreCase)>=0)return "缓存";
  if(previews!=null&&previews.Contains(path))return "预览";
  switch(file.Extension.ToLowerInvariant()){
   case ".mp4":return "MP4";
   case ".pkg":return "PKG";
   case ".html":return "网页";
   default:return "其他";
  }
 }
 internal List<string[]> FindCopies(Func<string,string> digest,CancellationToken token,out int skipped) {
  skipped=0;
  var groups=new List<string[]>();
  foreach(var group in files.Where(x=>!x.Link&&x.Length>0).GroupBy(x=>x.Length)){
   token.ThrowIfCancellationRequested();
   if(group.Count()<2)continue;
   var byHash=new Dictionary<string,List<string>>();
   foreach(var file in group){
    token.ThrowIfCancellationRequested();
    try{
     var info=new FileInfo(file.FullName);
     if(!info.Exists||info.Length!=file.Length||info.LastWriteTimeUtc.Ticks!=file.WriteTime||
      (info.Attributes&FileAttributes.ReparsePoint)!=0){skipped++;continue;}
     var hash=digest(file.FullName);
     info.Refresh();
     if(!info.Exists||info.Length!=file.Length||info.LastWriteTimeUtc.Ticks!=file.WriteTime){skipped++;continue;}
     List<string> matches;
     if(!byHash.TryGetValue(hash,out matches))byHash.Add(hash,matches=new List<string>());
     matches.Add(file.FullName);
    }catch(Exception e){if(!DirectoryWalk.Unavailable(e))throw;skipped++;}
   }
   groups.AddRange(byHash.Values.Where(g=>g.Count>1).Select(g=>g.ToArray()));
  }
  return groups;
 }
}

internal sealed class SpaceTile {
 internal double X,Y,Width,Height;
 internal DiskEntry Entry;
 internal int Level;
 internal bool Open;
 internal static IEnumerable<SpaceTile> Tree(DiskEntry dir,double width,double height,int depth,bool logical,DiskEntry expanded){
  var trail=new HashSet<DiskEntry>();
  for(var item=expanded;item!=null&&item!=dir;item=item.Parent)trail.Add(item);
  return Branch(dir,0,0,width,height,0,depth,logical,expanded,trail);
 }
 static IEnumerable<SpaceTile> Branch(DiskEntry dir,double x,double y,double width,double height,int level,int depth,bool logical,DiskEntry expanded,HashSet<DiskEntry> trail){
  foreach(var tile in Layout(dir,width,height,logical)){
   tile.X+=x;tile.Y+=y;tile.Level=level;
   var entry=tile.Entry;
   int limit=entry==expanded?Math.Max(level+2,depth+1):depth;
   tile.Open=entry.Folder&&entry.Children.Count>0&&(level+1<limit||trail.Contains(entry))&&tile.Width>=65&&tile.Height>=50;
   yield return tile;
   if(tile.Open)foreach(var nested in Branch(entry,tile.X+3,tile.Y+20,tile.Width-6,tile.Height-23,level+1,limit,logical,expanded,trail))
    yield return nested;
  }
 }
 // Squarified treemap. Add one area at a time until the worst aspect ratio increases.
 static double Worst(double side,double sum,double high,double low) {
  double factor=side*side/(sum*sum);
  return Math.Max(factor*high,1/(factor*low));
 }
 internal static IEnumerable<SpaceTile> Layout(DiskEntry dir,double width,double height,bool logical=false) {
  long total=dir.Bytes(logical);
  if(total<=0||width<1||height<1||!dir.Folder)yield break;
  double unit=width*height/total,x=0,y=0;
  var visible=dir.Children.TakeWhile(item=>item.Bytes(logical)*unit>=90).Take(384).ToList();
  long physical=dir.Physical-visible.Sum(item=>item.Physical);
  long length=dir.Length-visible.Sum(item=>item.Length);
  if((logical?length:physical)>0)visible.Add(new DiskEntry{FullName="其他小项",Type="合并项",Physical=physical,Length=length,
   Estimated=dir.Estimated,Parent=dir,GroupStart=visible.Count});
  visible.Sort((a,b)=>b.Bytes(logical).CompareTo(a.Bytes(logical)));
  for(int at=0;at<visible.Count;){
   double side=Math.Min(width,height),high=visible[at].Bytes(logical)*unit,sum=high;
   if(side<=0)yield break;
   double worst=Worst(side,sum,high,high);
   int end=at+1;
   while(end<visible.Count){
    double area=visible[end].Bytes(logical)*unit,score=Worst(side,sum+area,high,area);
    if(score>worst)break;
    worst=score;sum+=area;end++;
   }
   bool column=width>=height;
   double thick=sum/side,offset=0;
   for(;at<end;at++){
    var entry=visible[at];double size=entry.Bytes(logical)*unit/thick;
    yield return new SpaceTile{Entry=entry,X=x+(column?0:offset),Y=y+(column?offset:0),
     Width=column?thick:size,Height=column?size:thick};
    offset+=size;
   }
   if(column){x+=thick;width-=thick;}else{y+=thick;height-=thick;}
  }
 }
}
}
