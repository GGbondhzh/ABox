using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 void BuildVideoProbe(DiagnosticPage p){
  p.Note("当前视频壁纸 · 每两秒观察一次。原生播放器共享图形设备，无法从屏幕位置确认解码显卡。实际硬解状态未知。");
  var playback=p.Output("正在查询…");
  var deltas=new Dictionary<string,VideoDelta>();
  bool checking=false;
  Func<Task> update=async delegate{
   if(checking)return;
   checking=true;
   try{
    var lines=new List<string>();
    foreach(var player in wallpaper.Players.ToArray()){
     var run=player.VideoRun;
     if(run==null||!p.Active)continue;
     string name=player.Monitor.DeviceName;
     if(run.Codec==null){
      string path=player.Item.File;
      run.Codec=await Task.Run(()=>VideoRun.ReadCodec(path));
     }
     if(!p.Active||player.IsClosed||run!=player.VideoRun)continue;
     var segment=run.Segment;
     string label=name+" · 实例 #"+run.Id+" · "+run.Backend+" · "+run.Codec;
     if(!String.IsNullOrEmpty(run.FirstError))label+="\r\n原生回退原因 · "+run.FirstError;
     var read=player.ObserveVideo();
     if(await Task.WhenAny(read,Task.Delay(1200))!=read){lines.Add(label+"\r\n本次读取超时");deltas.Remove(name);continue;}
     if(run!=player.VideoRun||segment!=run.Segment||player.IsClosed)continue;
     var stats=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(await read);
     if(stats==null){lines.Add(label+"\r\n暂停、加载中或暂无数据");deltas.Remove(name);continue;}
     VideoDelta delta;
     if(!deltas.TryGetValue(name,out delta))deltas[name]=delta=new VideoDelta();
     lines.Add(label+" · "+stats["width"]+" × "+stats["height"]+"\r\n"+delta.Update(run,stats));
    }
    if(p.Active)playback.Text=lines.Count==0?"当前未检测到视频壁纸。":String.Join("\r\n\r\n",lines);
   }catch(Exception e){if(p.Active)playback.Text="播放器状态不可用 · "+e.GetBaseException().Message;}
   finally{checking=false;}
  };
  var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
  timer.Tick+=async delegate{if(IsVisible&&WindowState!=WindowState.Minimized)await update();};
  timer.Start();p.OnLeave(timer.Stop);
  p.AddAction("重新计数",async delegate{deltas.Clear();await update();});
  p.Body.Children.Add(BoxDivider());
  p.Note("驱动声明 · 选择分辨率后查询各显卡的 D3D11 视频解码配置。组合有可用配置时才显示支持，实际播放结果还取决于素材和解码器。");
  var dimensions=new uint[][]{new uint[]{1280,720},new uint[]{1920,1080},new uint[]{2560,1440},new uint[]{3840,2160},new uint[]{7680,4320}};
  var choice=MediaChoice(p,"查询分辨率");
  foreach(var d in dimensions)choice.Items.Add(d[0]+" × "+d[1]);
  choice.SelectedIndex=1;
  var result=DiagnosticText("等待查询。");
  Button probe=null;
  probe=BoxButton("查询解码能力",async delegate{
   probe.IsEnabled=false;
   try{
    result.Text="正在枚举驱动配置…";
    var size=dimensions[choice.SelectedIndex];
    string message=await Task.Run(()=>VideoCapabilities.Read(size[0],size[1]));
    if(p.Active)result.Text=message;
   }catch(Exception e){if(p.Active)result.Text=e.GetBaseException().Message;}
   finally{probe.IsEnabled=true;}
  });
  probe.HorizontalAlignment=HorizontalAlignment.Left;
  p.Body.Children.Add(probe);p.Body.Children.Add(result);
  Action show=async delegate{await update();};show();
 }
}
}
