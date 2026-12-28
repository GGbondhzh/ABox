using System;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Media;

namespace AWall {
internal sealed class OsdStyle {
 public static readonly string[] Names={"帧率","帧时间","CPU 负载","CPU 温度","GPU 负载","GPU 温度","GPU 功耗","内存负载","已用内存","已用显存","主板温度","记录时长","时间"};
 public List<int> Order=Enumerable.Range(0,Names.Length).ToList();
 public List<int> Enabled=Enumerable.Range(0,8).Concat(new[]{11}).ToList();
 public int X=0,Y=0,Margin=16,Size=14,Radius=8,Opacity=80,Columns=2,Padding=10;
 public string Font="Segoe UI",Text="#FFFFFF",Accent="#7FFFD4",Background="#0D141C",Screen="";
 public bool Bold=false;
 public int DockEdge=0; // 0 grid, 1 top, 2 bottom
 public string Encode(){return new JavaScriptSerializer().Serialize(this);}
 public static OsdStyle Decode(string json){
  try{
   var s=new JavaScriptSerializer().Deserialize<OsdStyle>(json);
   if(s.DockEdge<0||s.DockEdge>2||s.Order.Count!=Names.Length||!s.Order.OrderBy(i=>i).SequenceEqual(Enumerable.Range(0,Names.Length))||
      !s.Enabled.Any(i=>s.Order.Contains(i))||s.X<0||s.X>100||s.Y<0||s.Y>100||s.Margin<0||s.Margin>100||
      s.Size<10||s.Size>36||s.Radius<0||s.Radius>32||s.Opacity<0||s.Opacity>100||s.Columns<1||s.Columns>6||
      s.Padding<0||s.Padding>32||String.IsNullOrWhiteSpace(s.Font))return new OsdStyle();
   foreach(string color in new[]{s.Text,s.Accent,s.Background})ColorConverter.ConvertFromString(color);
   return s;
  }catch(Exception){return new OsdStyle();}
 }
 public IEnumerable<Tuple<string,string>> Values(GameRecorder rec,FrameCapture live,HardwareSample h,bool preview){
  var frames=rec==null?live:rec.Frames;
  double? ms=frames==null?null:frames.Interval;
  foreach(int i in Order.Where(Enabled.Contains)){
   string label=Names[i],v=null;
   if(i==0||i==1){
    if(ms.HasValue)v=i==0?(1000/ms.Value).ToString("0.#")+" FPS":ms.Value.ToString("0.0")+" ms";
    else if(preview)v=i==0?"120 FPS":"8.3 ms";
    else if(frames!=null&&i==0)v=frames.Display;
    else continue;
   }else if(i==11){
    if(rec==null&&!preview)continue;
    v=rec==null?"00:12:34":TimeSpan.FromSeconds(rec.Elapsed).ToString(@"hh\:mm\:ss");
   }else if(i==12)v=DateTime.Now.ToString("HH:mm:ss");
   else if(i==4||i==5||i==6||i==9){
    if(h!=null&&h.Gpus.Count>0){
     for(int n=0;n<h.Gpus.Count;n++){
      var g=h.Gpus[n];
      double? value=i==4?g.Utilization:i==5?g.Celsius:i==6?g.Watts:g.MemoryUsedBytes/1073741824.0;
      yield return Tuple.Create(label+(h.Gpus.Count>1?" #"+(n+1):""),Format(value,i==4?"%":i==5?" °C":i==6?" W":" GB"));
     }
     continue;
    }
   }else if(h!=null){
    if(i==2)v=Format(h.CpuPercent,"%");
    if(i==3)v=Format(h.CpuCelsius," °C");
    if(i==7)v=Format(h.MemoryPercent,"%");
    if(i==8)v=Format((h.MemoryTotalBytes/1073741824.0)-(h.MemoryAvailableBytes/1073741824.0)," GB");
    if(i==10)v=Format(h.BoardCelsius," °C");
   }
   yield return Tuple.Create(label,v??"—");
  }
 }
 static string Format(double? n,string unit){return n.HasValue?n.Value.ToString(unit==" GB"?"0.0":"0")+unit:"—";}
}
}
