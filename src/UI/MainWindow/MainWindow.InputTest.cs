using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 bool testingKeyboard;
 void BuildInputTest(DiagnosticPage p,bool keys){
  p.Note(keys?"测试区聚焦后，按键依次显示为未测、按下和已测。按设备单独统计，不记录字符和输入顺序。系统保留的组合可能无法观测。":"进入测试区后移动或点击鼠标。统计 Windows 收到的 Raw Input 包，合批同刻包没有独立时间戳。结果无法直接代表 USB 轮询频率。");
  var ms=SceneField("30","短间隔阈值（毫秒）",76);
  if(!keys){
   p.Body.Children.Add(Row("短间隔阈值","1–500 毫秒，从同一按钮释放到下次按下。快速双击也可能计入。",ms));
   p.Note("停顿超过一秒后开始新段。间隔统计使用最近 8192 个正间隔，波形与原始序列显示最近 256 包。");
  }
  var area=new Border{Padding=new Thickness(16),CornerRadius=new CornerRadius(10),Focusable=true,Cursor=keys?Cursors.Arrow:Cursors.Cross,
   Margin=new Thickness(0,8,0,8)};
  area.SetResourceReference(Border.BackgroundProperty,"FieldBack");
  var body=new StackPanel();area.Child=body;p.Body.Children.Add(area);
  var caption=BoxText("点击“开始测试”。离开此区域或切换窗口会停止采集。",14,"Accent",true);
  body.Children.Add(caption);
  var summary=BoxText("",13);summary.Margin=new Thickness(0,10,0,8);body.Children.Add(summary);
  var board=new StackPanel();body.Children.Add(board);
  var plot=new Canvas{Height=105,ClipToBounds=true};
  if(!keys)body.Children.Add(plot);
  var raw=keys?null:p.Output("停止采集后可查看原始序列。");
  if(keys)p.Note("蓝色表示按下，绿色表示曾经触发。灰色为未测。键帽名称按系统布局显示。");
  var caps=new Dictionary<int,Border>();
  if(keys)DrawKeyboard(board,caps);
  DiagnosticInput input=null;
  HwndSource source=null;
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(125)};
  Action redraw=delegate{
   if(input==null)return;
   var text=new StringBuilder();
   if(keys){
    var held=new HashSet<int>();var seen=new HashSet<int>();
    foreach(var pair in input.Keyboards){
     var state=pair.Value;held.UnionWith(state.Held);seen.UnionWith(state.Seen);
     text.AppendLine("键盘 "+pair.Key.ToInt64().ToString("X")+"   ·   已测 "+state.Seen.Count+"   ·   最大并发 "+state.Max+
      "   ·   重复 "+state.Repeats+"   ·   当前 "+(state.Held.Count==0?"—":String.Join(" + ",state.Held.Select(DiagnosticInput.Name))));
     var extra=state.Seen.Where(k=>!caps.ContainsKey(k)).Select(DiagnosticInput.Name).ToArray();
     if(extra.Length>0)text.AppendLine("其他键   "+String.Join("  ",extra));
    }
    foreach(var cap in caps){
     int key=cap.Key;var label=(TextBlock)cap.Value.Child;
     if(held.Contains(key)||seen.Contains(key)){
      cap.Value.Background=held.Contains(key)?Brushes.RoyalBlue:Brushes.SeaGreen;label.Foreground=Brushes.White;
     }else{cap.Value.SetResourceReference(Border.BackgroundProperty,"Card");label.SetResourceReference(ForegroundProperty,"Muted");}
    }
   }else{
    plot.Children.Clear();int series=0;
    foreach(var pair in input.Mice){
     var state=pair.Value;
     string device="鼠标 "+pair.Key.ToInt64().ToString("X");
     text.AppendLine(device+"   ·   "+state.Summary());
     var line=new System.Windows.Shapes.Polyline{Stroke=series++%2==0?Brushes.DodgerBlue:Brushes.DarkOrange,StrokeThickness=1.5};
     int index=0;
     foreach(var packet in state.Events){
      double x=plot.ActualWidth*index++/Math.Max(1,state.Events.Count-1);
      if(packet.Hz.HasValue)line.Points.Add(new Point(x,plot.Height*(1-Math.Min(1,packet.Hz.Value/8000))));
     }
     plot.Children.Add(line);
    }
    text.AppendLine("瞬时事件速率   ·   0 – 8000 次/秒");
   }
   summary.Text=text.ToString();
  };
  timer.Tick+=delegate{redraw();};
  HwndSourceHook hook=delegate(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled){
   if(input!=null&&area.IsKeyboardFocused&&IsActive)input.Message(msg,w,l);
   return IntPtr.Zero;
  };
  Action stop=delegate{
   if(input==null)return;
   testingKeyboard=false;timer.Stop();source.RemoveHook(hook);input.Dispose();
   redraw();
   if(!keys){
    var text=new StringBuilder("设备   ·   tick   ·   ΔX / ΔY   ·   按钮标志   ·   瞬时次数/秒   ·   边沿\r\n");
    foreach(var pair in input.Mice)foreach(var packet in pair.Value.Events.Reverse())
     text.AppendLine(pair.Key.ToInt64().ToString("X")+"   "+packet.Tick+"   "+packet.X+" / "+packet.Y+"   0x"+
      packet.Flags.ToString("X")+"   "+(packet.Hz.HasValue?packet.Hz.Value.ToString("0.##"):"—")+"   "+packet.Edges);
    raw.Text=text.ToString();
   }
   input=null;caption.Text="采集已停止。点击“开始测试”重新统计。";
  };
  p.AddAction("开始测试",delegate{
   if(testMode)return;
   stop();int threshold;
   if(!int.TryParse(ms.Text,out threshold)||threshold<1||threshold>500){caption.Text="请输入 1–500 毫秒。";return;}
   source=HwndSource.FromHwnd(windowHandle);
   if(source==null||!area.Focus()||!IsActive){caption.Text="请先激活 ABox。";return;}
   input=new DiagnosticInput(windowHandle,keys,threshold);
   if(!keys)raw.Text="停止后查看最近 256 包。";
   source.AddHook(hook);testingKeyboard=keys;timer.Start();redraw();
   caption.Text=keys?"请按键或组合键 · 点击外部停止":"在这里移动或点击 · 按空格暂停并查看原始序列";
  });
  p.AddAction("停止采集",stop);
  area.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
   if(input==null)return;
   if(!keys&&e.Key==Key.Space)stop();
   if(keys||e.Key==Key.Space)e.Handled=true;
  };
  area.LostKeyboardFocus+=delegate{stop();};
  EventHandler blur=delegate{stop();};Deactivated+=blur;
  DependencyPropertyChangedEventHandler hide=delegate{if(!IsVisible)stop();};IsVisibleChanged+=hide;
  p.OnLeave(delegate{Deactivated-=blur;IsVisibleChanged-=hide;stop();});
 }
 void DrawKeyboard(StackPanel host,Dictionary<int,Border> caps){
  var rows=new[]{
   "01 3B 3C 3D 3E 3F 40 41 42 43 44 57 58 137 46 245",
   "29 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 152 147 149",
   "0F 10 11 12 13 14 15 16 17 18 19 1A 1B 2B 153 14F 151",
   "3A 1E 1F 20 21 22 23 24 25 26 27 28 1C",
   "2A 2C 2D 2E 2F 30 31 32 33 34 35 36 148",
   "1D 15B 38 39 138 15C 15D 11D 14B 150 14D",
   "145 135 37 4A 47 48 49 4E 4B 4C 4D 4F 50 51 52 53 11C"
  };
  var keyboard=new StackPanel();
  foreach(var codes in rows){
   var row=new StackPanel{Orientation=Orientation.Horizontal};keyboard.Children.Add(row);
   foreach(var code in codes.Split(' ')){
    int k=Convert.ToInt32(code,16);
    string name=DiagnosticInput.Name(k);
    var label=BoxText(name,13,"Muted");label.TextWrapping=TextWrapping.NoWrap;
    label.HorizontalAlignment=HorizontalAlignment.Center;
    var key=new Border{Margin=new Thickness(2),Padding=new Thickness(5,2,5,2),CornerRadius=new CornerRadius(5),
     MinWidth=k==0x39?224:40,Height=38,Child=label,ToolTip=name+" · 0x"+code};
    key.SetResourceReference(Border.BackgroundProperty,"Card");
    row.Children.Add(key);caps[k]=key;
   }
  }
  host.Children.Add(new Viewbox{Child=keyboard,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left});
 }
}
}
