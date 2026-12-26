using System;
using System.Collections.Generic;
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
 public string FullName {get;set;}
 public string Name {get{var name=Path.GetFileName(FullName);return String.IsNullOrEmpty(name)?FullName:name;}}
 public string Type {get;set;}
 public string Logical {get{return StorageSize.Format(Length);}}
 public string Allocated {get{return (Estimated?"≈ ":"")+StorageSize.Format(Physical);}}
 internal void Add(DiskEntry child) {
  child.Parent=this;Children.Add(child);Length+=child.Length;Physical+=child.Physical;Estimated|=child.Estimated;
 }
}

internal sealed class SpaceReport {
 internal readonly DirectoryWalk Walk=new DirectoryWalk();
 internal readonly DiskEntry Top=new DiskEntry{Children=new List<DiskEntry>(),FullName="壁纸库"};
 internal readonly Dictionary<string,long> Categories=new Dictionary<string,long>();
 internal int Links,Estimates;
 readonly List<DiskEntry> files=new List<DiskEntry>();
 internal static SpaceReport Scan(IEnumerable<string> paths,HashSet<string> previews,CancellationToken token,Action<int> progress) {
  var report=new SpaceReport();
  var identities=new HashSet<Tuple<uint,ulong>>();
  var folders=new Dictionary<string,DiskEntry>(StringComparer.OrdinalIgnoreCase);
  var order=new List<DiskEntry>();
  var roots=new List<string>();
  foreach(var path in paths.Select(DirectoryWalk.Canonical).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>p.Length)){
   if(roots.Any(r=>DirectoryWalk.Inside(path,r)))continue;
   roots.Add(path);
   DiskEntry parent=null;
   report.Walk.Visit(path,dir=>{
    parent=new DiskEntry{FullName=dir.FullName,Type="文件夹",Children=new List<DiskEntry>()};
    folders.Add(parent.FullName,parent);order.Add(parent);
   },file=>{
    long bytes;uint volume;
    var key=FileMetrics.Inspect(file.FullName,out volume,out bytes);
    bool duplicate=key!=0&&!identities.Add(Tuple.Create(volume,key));
    bool estimate=key==0||bytes<0;
    string category=Category(file,previews);
    var entry=new DiskEntry{FullName=file.FullName,Length=file.Length,Physical=duplicate?0:bytes<0?file.Length:bytes,
     WriteTime=file.LastWriteTimeUtc.Ticks,Type=duplicate?"硬链接":category,Link=duplicate,Estimated=estimate};
    if(duplicate)report.Links++;
    if(estimate)report.Estimates++;
    long total;
    report.Categories.TryGetValue(category,out total);report.Categories[category]=total+entry.Physical;
    parent.Add(entry);report.files.Add(entry);
    if(progress!=null&&report.files.Count%1024==0)progress(report.files.Count);
   },token);
  }
  // Reverse visitation order ensures that each directory already includes all of its children.
  for(int i=order.Count-1;i>=0;i--){
   token.ThrowIfCancellationRequested();
   var dir=order[i];DiskEntry parent;
   string parentName=Path.GetDirectoryName(dir.FullName);
   if(parentName==null||!folders.TryGetValue(parentName,out parent))parent=report.Top;
   dir.Children.Sort((a,b)=>b.Physical.CompareTo(a.Physical));
   parent.Add(dir);
  }
  report.Top.Children.Sort((a,b)=>b.Physical.CompareTo(a.Physical));
  if(roots.Count==1)report.Top.FullName=roots[0];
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
 // Squarified treemap. Add one area at a time until the worst aspect ratio increases.
 static double Worst(double side,double sum,double high,double low) {
  double factor=side*side/(sum*sum);
  return Math.Max(factor*high,1/(factor*low));
 }
 internal static IEnumerable<SpaceTile> Layout(DiskEntry dir,double width,double height) {
  if(dir.Physical<=0||width<1||height<1)yield break;
  var visible=dir.Children.TakeWhile(item=>item.Physical>=dir.Physical*0.012).Take(28).ToList();
  long other=dir.Physical-visible.Sum(item=>item.Physical);
  if(other>0)visible.Add(new DiskEntry{FullName="其他",Physical=other});
  visible.Sort((a,b)=>b.Physical.CompareTo(a.Physical));
  double unit=width*height/dir.Physical,x=0,y=0;
  for(int at=0;at<visible.Count;){
   double side=Math.Min(width,height),high=visible[at].Physical*unit,sum=high;
   double worst=Worst(side,sum,high,high);
   int end=at+1;
   while(end<visible.Count){
    double area=visible[end].Physical*unit,score=Worst(side,sum+area,high,area);
    if(score>worst)break;
    worst=score;sum+=area;end++;
   }
   bool column=width>=height;
   double thick=sum/side,offset=0;
   for(;at<end;at++){
    var entry=visible[at];double size=entry.Physical*unit/thick;
    yield return new SpaceTile{Entry=entry,X=x+(column?0:offset),Y=y+(column?offset:0),
     Width=column?thick:size,Height=column?size:thick};
    offset+=size;
   }
   if(column){x+=thick;width-=thick;}else{y+=thick;height-=thick;}
  }
 }
}
}
