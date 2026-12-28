using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.Cryptography;

namespace AWall {
// PresentMon 2.6.1 --v1_metrics. Never sum the game and launcher/UI swap chains.
internal sealed class FrameWindow {
 readonly int pid;
 readonly Dictionary<string,List<double>> streams=new Dictionary<string,List<double>>();
 int interval=-1,columns;
 public FrameWindow(int id){pid=id;}
 public void Accept(string line){
  if(String.IsNullOrEmpty(line))return;
  var fields=line.Split(',');
  if(fields.Length>2&&fields[0]=="Application"&&fields[1]=="ProcessID"){
   interval=Array.FindIndex(fields,x=>String.Equals(x,"msBetweenPresents",StringComparison.OrdinalIgnoreCase));
   columns=fields.Length;return;
  }
  // Application names can contain commas. All other columns have fixed positions from the right.
  int offset=fields.Length-columns,id;
  double ms;
  if(interval<3||offset<0||!int.TryParse(fields[offset+1],out id)||id!=pid||
     !double.TryParse(fields[offset+interval],NumberStyles.Float,CultureInfo.InvariantCulture,out ms)||
     !(ms>0&&ms<=60000))return;
  lock(streams){
   List<double> frames;
   string key=fields[offset+2];
   if(!streams.TryGetValue(key,out frames)){
    if(streams.Count>=128)return;
    streams[key]=frames=new List<double>();
   }
   if(frames.Count<20000)frames.Add(ms);
  }
 }
 public double Take(){
  lock(streams){
   var primary=streams.Values.OrderByDescending(x=>x.Count).FirstOrDefault();
   double ms=primary==null?0:primary.Average();
   streams.Clear();return ms;
  }
 }
}

internal static class FrameHost {
 const string Expected="809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A";
 static ProcessStartInfo Command(string path,string args){
  return new ProcessStartInfo(path,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(path)};
 }
 static int Main(string[] args){
  Guid key;int pid;long ticks;
  if(args.Length!=3||!Guid.TryParseExact(args[0],"N",out key)||!int.TryParse(args[1],out pid)||pid<=0||!long.TryParse(args[2],out ticks))return 1;
  string session="ABoxFrames"+key.ToString("N");
  string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"PresentMon","PresentMon.exe");
  try{
   using(var target=Process.GetProcessById(pid))
   using(var map=MemoryMappedFile.OpenExisting(session))
   using(var view=map.CreateViewAccessor(0,24))
   using(var file=File.OpenRead(path))
   using(var hash=SHA256.Create()){
    if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=Expected)return 2;
    if(target.StartTime.ToUniversalTime().Ticks!=ticks||view.ReadInt32(0)!=1)return 3;
    var frames=new FrameWindow(pid);
    var info=Command(path,"--process_id "+pid+" --session_name "+session+
      " --output_stdout --no_console_stats --v1_metrics --no_track_gpu --no_track_input --no_track_display --terminate_on_proc_exit --timed 86400 --terminate_after_timed");
    info.RedirectStandardOutput=true;
    using(var child=Process.Start(info)){
     try{
      child.OutputDataReceived+=(s,e)=>frames.Accept(e.Data);
      child.BeginOutputReadLine();
      int heartbeat=view.ReadInt32(4),idle=0;
      while(!child.WaitForExit(1000)){
       if(view.ReadInt32(0)!=1||target.HasExited)break;
       int next=view.ReadInt32(4);
       idle=next==heartbeat?idle+1:0;heartbeat=next;
       if(idle>=15)break;
       view.Write(8,frames.Take());
       view.Write(16,Stopwatch.GetTimestamp());
      }
     }finally{
      if(!child.HasExited){
       using(var stop=Process.Start(Command(path,"--session_name "+session+" --terminate_existing_session")))stop.WaitForExit(3000);
       if(!child.WaitForExit(3000))child.Kill();
      }
     }
    }
   }
   return 0;
  }catch(Exception){return 4;}
 }
}
}
