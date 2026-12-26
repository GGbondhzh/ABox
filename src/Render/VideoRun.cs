using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AWall {
// New run even when the same MediaEngine instance opens a different source.
internal sealed class VideoRun {
 static int serial;
 public readonly int Id=Interlocked.Increment(ref serial);
 public string Backend="等待首帧",FirstError;
 public int Segment;
 public string Codec {get;set;}
 public void Failed(string reason){if(FirstError==null)FirstError=reason;}
 public void FirstFrame(string backend){Backend=backend;Segment++;}
 // Read ISO BMFF sample descriptions, skipping media payloads. A missing entry is not an H.264 default.
 public static string ReadCodec(string path){
  try{
   using(var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
   using(var reader=new BinaryReader(stream)){
    int budget=4096;return Find(reader,stream.Length,0,ref budget)??"未知";
   }
  }catch(Exception){return "未知";}
 }
 static long Size(BinaryReader reader,int bytes){
  long size=0;
  checked{for(int i=0;i<bytes;i++)size=(size<<8)+reader.ReadByte();}
  return size;
 }
 static readonly string[] Container={"moov","trak","mdia","minf","stbl","stsd"};
 static string Find(BinaryReader reader,long end,int depth,ref int budget){
  var stream=reader.BaseStream;
  while(stream.Position<=end-8&&--budget>0){
   long pos=stream.Position,length=Size(reader,4);string type=Encoding.ASCII.GetString(reader.ReadBytes(4));
   if(length==1)length=Size(reader,8);
   else if(length==0)length=end-pos;
   if(length<stream.Position-pos||length>end-pos)break;
   long next=pos+length;
   if(type==Container[depth]){
    if(type=="stsd"&&next-stream.Position>=16){
     stream.Seek(4,SeekOrigin.Current);
     if(Size(reader,4)>0&&Size(reader,4)>=8){
      string tag=Encoding.ASCII.GetString(reader.ReadBytes(4));
      switch(tag){
       case "avc1":case "avc3":return "H.264 ("+tag+")";
       case "hvc1":case "hev1":return "HEVC ("+tag+")";
       case "av01":return "AV1";
       case "vp09":return "VP9";
       case "mp4v":return "MPEG-4 Visual";
      }
     }
    }else if(depth<Container.Length-1){
     string found=Find(reader,next,depth+1,ref budget);if(found!=null)return found;
    }
   }
   stream.Position=next;
  }
  return null;
 }
}
internal sealed class VideoDelta {
 int run=-1,segment;
 long shown,lost,ticks;
 public string Update(VideoRun source,Dictionary<string,object> stats){
  object fps;
  string rate=stats.TryGetValue("fps",out fps)?Convert.ToDouble(fps).ToString("0.#")+" FPS   ·   ":"";
  if(Convert.ToBoolean(stats["paused"])||Convert.ToBoolean(stats["mediaPaused"])){run=-1;return "已暂停 · 计数分段";}
  if(!stats.ContainsKey("rendered")||!stats.ContainsKey("dropped")){run=-1;return rate+"未提供帧计数";}
  long a=Convert.ToInt64(stats["rendered"]),b=Convert.ToInt64(stats["dropped"]),now=Stopwatch.GetTimestamp();
  if(run!=source.Id||segment!=source.Segment||shown>a||lost>b){
   run=source.Id;segment=source.Segment;shown=a;lost=b;ticks=now;return rate+"已建立本段基线";
  }
  double span=(now-ticks)/(double)Stopwatch.Frequency;
  if(rate==""&&span>0)rate=((a-shown)/span).ToString("0.#")+" FPS（段均）   ·   ";
  return rate+span.ToString("0.#")+" 秒内呈现 "+(a-shown)+" 帧   ·   丢弃 "+(b-lost)+" 帧";
 }
}
}
