# Run with Windows PowerShell. All mutations are confined to new test fixtures.
param([switch]$ReadOnlyProbe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$files = @(
    'src\Core\StorageSize.cs'
    'src\Core\FileDigest.cs'
    'src\Platform\Storage\FileMetrics.cs'
    'src\Platform\Storage\ProcessInventory.cs'
    'src\Platform\Storage\InstalledInventory.cs'
    'src\Features\Storage\DirectoryAnalysis.cs'
    'src\Features\Storage\SpaceFilter.cs'
    'src\Features\Storage\FileIndex.cs'
)
$sources = foreach ($file in $files) {
    $body = Get-Content -LiteralPath (Join-Path $root $file) -Raw -Encoding UTF8
    'namespace AWall {' + [Environment]::NewLine + $body.Replace('namespace AWall {', '')
}
$sources += @'
namespace AWall {
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
public static class StorageTests {
 [DllImport("kernel32.dll")] static extern bool DeviceIoControl(SafeFileHandle file,uint code,IntPtr input,int inputSize,IntPtr output,int outputSize,out int used,IntPtr overlap);
 static void Require(bool value,string label){if(!value)throw new Exception(label);}
 static readonly CancellationToken None=CancellationToken.None;
 static void CheckSpace(string dir) {
  string sparse=Path.Combine(dir,"large.bin");
  using(var f=File.Create(sparse)){
   int bytes;
   Require(DeviceIoControl(f.SafeFileHandle,0x900C4,IntPtr.Zero,0,IntPtr.Zero,0,out bytes,IntPtr.Zero),"Cannot mark sparse fixture");
   f.SetLength(32*1024*1024);
  }
  var result=SpaceReport.Scan(new[]{dir,Path.Combine(dir,"part")},null,None,null);
  Require(result.Walk.Files==4&&result.Walk.Errors==0&&result.Walk.Skipped==1,"Reparse point or overlapping root");
  Require(result.Links==1&&result.Estimates==0,"Hard link identity");
  var file=result.Top.Children.Single().Children.Single(e=>e.Name=="large.bin");
  Require(file.Length==32*1024*1024&&file.Physical<file.Length,"Sparse allocation");
  Require(result.Top.Length==file.Length+3*8192&&result.Top.Physical==file.Physical+2*8192,"Allocation double counted");
  int skipped;
  var copies=result.FindCopies(path=>FileDigest.Sha256(path,None,null),None,out skipped);
  Require(copies.Count==1&&copies[0].Length==2&&skipped==0,"Identical content vs links");
  var dirMap=new DiskEntry{Children=new List<DiskEntry>()};
  foreach(int size in new[]{400,370,100,89,29,6,5,1})dirMap.Add(new DiskEntry{Physical=size});
  var boxes=SpaceTile.Layout(dirMap,120,60).ToList();
  Require(boxes.Count==6&&Math.Abs(boxes.Sum(t=>t.Width*t.Height)-7200)<0.001,"Treemap coverage");
  var other=boxes.Single(t=>t.Entry.GroupStart>=0).Entry;
  Require(other.Parent==dirMap&&other.GroupStart==5&&other.Physical==dirMap.Children.Skip(5).Sum(t=>t.Physical),"Grouped files");
  foreach(var a in boxes){
   Require(a.X>=0&&a.Y>=0&&a.X+a.Width<120.001&&a.Y+a.Height<60.001,"Out of bounds");
   foreach(var b in boxes)if(a!=b)Require(a.X+a.Width<=b.X+0.001||b.X+b.Width<=a.X+0.001||
    a.Y+a.Height<=b.Y+0.001||b.Y+b.Height<=a.Y+0.001,"Treemap overlap");
  }
  var now=DateTime.UtcNow;
  var root=new DiskEntry{FullName=dir,Children=new List<DiskEntry>()};
  var first=new DiskEntry{FullName=Path.Combine(dir,"one"),Children=new List<DiskEntry>()};
  var second=new DiskEntry{FullName=Path.Combine(first.FullName,"two"),Children=new List<DiskEntry>()};
  root.Add(first);first.Add(second);
  var movie=new DiskEntry{FullName=Path.Combine(second.FullName,"clip.MP4"),Length=3<<20,Physical=4096,WriteTime=now.AddDays(-800).Ticks};
  var image=new DiskEntry{FullName=Path.Combine(second.FullName,"skip.png"),Length=2<<20,Physical=8192,WriteTime=movie.WriteTime};
  second.Add(image);second.Add(movie);
  var tags=new Dictionary<string,int>{{movie.FullName,1},{image.FullName,1}};
  var filter=new SpaceFilter("*.mp4;*.png |skip* >1MB >2years :red",tags,now);
  var filtered=root.Project(filter,true,None);
  Require(filter.UsesTags&&filtered.Physical==4096&&filtered.Length==movie.Length&&
   filtered.Children.Single().Children.Single().Children.Single().FullName==movie.FullName,"Filter composition");
  Require(!new SpaceFilter("|:all",tags,now).Accept(movie)&&new SpaceFilter("cl?p.* <4MiB <3years",tags,now).Accept(movie),"Tag exclusions and glob");
  bool invalid=false;
  try{new SpaceFilter(">1widgets",tags,now);}catch(FormatException){invalid=true;}
  Require(invalid,"Invalid unit");
  var all=root.Project(new SpaceFilter("",tags,now),true,None);
  Require(all.Children[0].Children[0].Children[0].FullName==movie.FullName&&second.Children[0]==image&&
   root.Physical==12288&&movie.Parent==second,"Logical sort mutated source");
  var nested=SpaceTile.Tree(root,500,250,1,false,second).ToList();
  Require(SpaceTile.Tree(root,500,250,1,false,null).Count()==1&&nested.Count==4&&nested.Last().Level==2&&
   nested.Last().Y>=40&&nested.Last().X>=6,"Expand nested folder");
  int budget=2;
  var preview=root.Preview(3,ref budget);
  Require(preview.Children[0].Parent==preview&&preview.Children[0]!=first&&preview.Physical==root.Physical&&
   preview.Children[0].Children[0].Children.Count==0,"Bounded preview");
  bool cancelled=false;
  try{root.Project(filter,true,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
  Require(cancelled,"Filter cancellation");
  cancelled=false;
  try{SpaceReport.Scan(new[]{dir},null,new CancellationToken(true),null);}catch(OperationCanceledException){cancelled=true;}
  Require(cancelled,"Scan cancellation");
  Console.WriteLine("F05 OK. NTFS links, sparse allocation, junction, content hash, nested treemap, grouping, preview, filters, tags, cancellation.");
 }
 static void CheckSearch(string dir) {
  var sub=Path.Combine(dir,"folder");
  var renamed=Path.Combine(dir,"moved");
  Directory.CreateDirectory(sub);
  foreach(var name in new[]{"target","target.txt","some-target.log"})File.WriteAllText(Path.Combine(sub,name),"x");
  using(var index=new FileIndex(dir,true)){
   index.Start(None);
   Require(index.Watching,"Watcher");
   int total;
   var rows=index.Search("TARGET",0,2,None,out total);
   Require(total==3&&rows.Length==2&&rows[0].Name=="target"&&rows[1].Name=="target.txt","Query ranking");
   Require(index.Search("target",1,2,None,out total).Single().Name=="some-target.log","Paging");
   Directory.Move(sub,renamed);
   File.Delete(Path.Combine(renamed,"target.txt"));
   File.WriteAllText(Path.Combine(renamed,"target2"),"x");
   for(int tries=0;tries<50;tries++){
    Thread.Sleep(50);index.Update(None);
    rows=index.Search("target",0,9,None,out total);
    if(total==3&&rows.All(x=>x.FullName.StartsWith(renamed)&&x.Name!="target.txt"))break;
   }
   Require(total==3&&rows.All(x=>x.FullName.StartsWith(renamed)&&x.Name!="target.txt"),"Incremental move/create/delete");
   bool cancelled=false;
   try{index.Search("x",0,2,new CancellationToken(true),out total);}catch(OperationCanceledException){cancelled=true;}
   Require(cancelled,"Query cancellation");
   Require(ReadOnlyJournal.Current(1,1,2,2,100,200,110)&&!ReadOnlyJournal.Current(1,1,2,3,100,200,110)&&
    !ReadOnlyJournal.Current(1,1,2,2,100,200,90)&&!ReadOnlyJournal.Current(1,2,2,2,100,200,110),"Journal cursor");
   Console.WriteLine("F06 OK. Search, paging, live changes, cancellation, journal rotation. NTFS journal readable: "+index.UsingJournal);
  }
 }
 static void CheckProcesses(bool probe) {
  var first=new ProcessReading{Id=10,Created=2,Stamp=123,CpuTicks=0};
  var next=new ProcessReading{Id=10,Created=2,Stamp=123+Stopwatch.Frequency,CpuTicks=TimeSpan.TicksPerSecond};
  Require(ProcessInventory.Cpu(null,first,4)==null&&ProcessInventory.Cpu(first,next,4)==25,"CPU baseline or scaling");
  next.Created=3;Require(ProcessInventory.Cpu(first,next,4)==null,"PID reuse");
  next.Id=11;Require(ProcessInventory.ValidParent(next,first)&&!ProcessInventory.ValidParent(first,next),"Parent validity");
  if(probe)using(var current=Process.GetCurrentProcess()){
   int id=current.Id;var inventory=new ProcessInventory();
   var rows=inventory.Read(new[]{id,id},DateTime.UtcNow.ToFileTimeUtc());
   Require(rows.Count(x=>x.Shared)==1&&rows.Single(x=>x.Id==id).Resident>0,"Shared accounting");
   Thread.Sleep(150);
   Require(inventory.Read(new int[0],DateTime.UtcNow.ToFileTimeUtc()).Single(x=>x.Id==id).Load.HasValue,"CPU measurement");
  }
  Console.WriteLine("F15 OK. Parent lifetime, CPU normalization, PID reuse.");
 }
 static void CheckDrivers(string dir,bool probe) {
  var a=InstalledInventory.Identity(RegistryHive.LocalMachine,RegistryView.Registry32,"same");
  var b=InstalledInventory.Identity(RegistryHive.LocalMachine,RegistryView.Registry64,"same");
  Require(a!=b,"Architecture collision");
  var list=new InstalledInventory();string path=Path.Combine(dir,"baseline.json");
  foreach(var slot in new[]{"#1","#2"})list.Drivers.Add(new DisplayPackage{
   Key=InstalledInventory.DeviceKey("PCI-SECRET"+slot),Name="GPU",Slot=slot,Version="1.0",Vendor="ABox"});
  Require(list.Compare(path).Contains("\u6ca1\u6709\u57fa\u7ebf"),"Initial state");
  list.SaveBaseline(path);
  list.Drivers.Reverse();list.Drivers[0].Version="2.0";
  string difference=list.Compare(path);
  Require(difference.Contains("#2")&&!difference.Contains("#1")&&difference.Contains("2.0"),"Driver identity");
  Require(!list.ExportDrivers().Contains("SECRET")&&!list.ExportDrivers().Contains(list.Drivers[0].Key),"Export identity");
  if(probe){
   var current=InstalledInventory.Read();
   Require(current.Programs.Count>0&&current.DriverError==null,"Read-only inventory: "+current.DriverError);
   Console.WriteLine("Installed entries: "+current.Programs.Count+"; display drivers: "+current.Drivers.Count);
  }
  Console.WriteLine("F16 OK. Registry views, per-device baseline, redacted export.");
 }
 public static void Run(string dir,bool probe){
  CheckSpace(dir);CheckSearch(dir);CheckProcesses(probe);CheckDrivers(dir,probe);
 }
}
}
'@
Add-Type -TypeDefinition ($sources -join [Environment]::NewLine) -Language CSharp -ReferencedAssemblies 'System.dll','System.Core.dll','System.Management.dll','System.Web.Extensions.dll'
$dir = Join-Path $root ('test-artifacts\storage-' + [Guid]::NewGuid().ToString('N'))
$part = Join-Path $dir 'part'
New-Item -ItemType Directory -Path $part -Force | Out-Null
$file = Join-Path $dir 'primary.mp4'
[IO.File]::WriteAllBytes($file, (New-Object byte[] 8192))
New-Item -ItemType HardLink -Path (Join-Path $part 'link.mp4') -Value $file | Out-Null
Copy-Item -LiteralPath $file -Destination (Join-Path $dir 'duplicate.mp4')
$loop = Join-Path $part 'loop'
New-Item -ItemType Junction -Path $loop -Value $dir | Out-Null
try {
    [AWall.StorageTests]::Run($dir, $ReadOnlyProbe.IsPresent)
} finally {
    # Detach only the test junction, never recurse into the target.
    [IO.Directory]::Delete($loop, $false)
}
