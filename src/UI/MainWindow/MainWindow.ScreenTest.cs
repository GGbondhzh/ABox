using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
 void BuildDisplayTests(DiagnosticPage p,bool allPatterns){
  p.Note("选择目标屏幕。坏点测试用方向键、空格或左键切换纯色，观察固定亮点、暗点或色点。漏光测试请在暗处正视纯黑画面，观察边缘和四角。Esc 或右键退出。");
  var display=MediaChoice(p,"目标屏幕");
  var controls=new DockPanel{HorizontalAlignment=HorizontalAlignment.Left};
  p.Body.Children.Remove(display);p.Body.Children.Add(controls);
  display.HorizontalAlignment=HorizontalAlignment.Stretch;
  display.MinWidth=175;
  ComboBox pattern=null;
  if(allPatterns){
   pattern=MediaChoice(p,"初始图案");
   pattern.ItemsSource=ScreenPatterns.Names;pattern.SelectedIndex=0;
  }
  var result=p.Note(allPatterns?"运动图案测量应用绘制和桌面合成的间隔。面板响应、坏点和漏光需目视判断。":"测试需目视判断，不会改变屏幕亮度或分辨率。");
  Forms.Screen[] screens=null;
  Action refresh=delegate{
   int index=display.SelectedIndex;
   bool all=index>=0&&index==screens.Length;
   string prior=index<0||all?null:screens[index].DeviceName;
   screens=Forms.Screen.AllScreens.OrderBy(s=>s.DeviceName).ToArray();
   display.Items.Clear();
   foreach(var screen in screens){
    var bounds=screen.Bounds;
    uint hz=ScreenPatterns.RefreshRate(screen.DeviceName);
    display.Items.Add(screen.DeviceName.Replace(@"\\.\DISPLAY","屏幕 ")+(screen.Primary?" · 主屏":"")+"   "+bounds.Width+" × "+bounds.Height+"   ("+bounds.X+", "+bounds.Y+")   "+
     (hz==0?"刷新率未知":hz+" Hz"));
   }
   if(screens.Length>0){
    display.Items.Add("全部显示器");
    display.SelectedIndex=all?screens.Length:Math.Max(0,Array.FindIndex(screens,s=>s.DeviceName==prior));
   }
  };
  refresh();
  ScreenPatterns test=null;
  Action<ScreenPatterns.TestMode> start=mode=>{
   if(testMode||test!=null||display.SelectedIndex<0||(mode==ScreenPatterns.TestMode.All&&pattern.SelectedIndex<0))return;
   var selected=display.SelectedIndex==screens.Length?screens:new[]{screens[display.SelectedIndex]};
   var current=Forms.Screen.AllScreens;
   if(current.Length!=screens.Length||screens.Any(s=>!current.Any(c=>c.DeviceName==s.DeviceName&&c.Bounds==s.Bounds))){
    refresh();result.Text="布局已变化，请重新选择屏幕。";return;
   }
   using(var view=new ScreenPatterns(selected,mode,pattern==null?0:pattern.SelectedIndex)){
    test=view;
    try{view.ShowDialog();result.Text=view.Result();}
    finally{test=null;refresh();}
   }
  };
  if(allPatterns)p.AddAction("全屏验屏",()=>start(ScreenPatterns.TestMode.All));
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
  foreach(var button in new[]{BoxButton("坏点测试",()=>start(ScreenPatterns.TestMode.Pixels)),
                              BoxButton("漏光测试",()=>start(ScreenPatterns.TestMode.Bleed))}){
   button.Margin=new Thickness(8,4,0,8);buttons.Children.Add(button);
  }
  DockPanel.SetDock(buttons,Dock.Right);
  controls.Children.Add(buttons);controls.Children.Add(display);
  p.AddAction("刷新屏幕",refresh);
  p.OnLeave(delegate{if(test!=null&&!test.IsDisposed)test.Close();});
  p.Body.Children.Add(BoxDivider());
 }
 void BuildScreenTest(DiagnosticPage p){
  BuildDisplayTests(p,true);
  p.Note("使用选定设备播放半秒 440 Hz 低振幅短音。请先确认音量合适，耳听判断方向。不会更改系统音量、静音或默认设备。");
  var output=MediaChoice(p,"音频输出设备");
  var status=p.Note("正在读取 WASAPI 输出…");
  var buttons=new WrapPanel();p.Body.Children.Add(buttons);
  Button left=null,right=null;
  CancellationTokenSource current=null;
  Action cancel=delegate{if(current!=null)current.Cancel();};
  Action changed=delegate{
   cancel();
   var device=output.SelectedItem as StereoProbe.Endpoint;
   left.IsEnabled=right.IsEnabled=device!=null&&device.Reason==null;
   status.Text=device==null?"没有可用的音频输出。":device.Reason??"请选择要测试的声道。";
  };
  Func<int,Task> play=async delegate(int side){
   if(testMode)return;
   var device=output.SelectedItem as StereoProbe.Endpoint;
   if(device==null||device.Reason!=null)return;
   cancel();var token=current=new CancellationTokenSource();
   string label=side==0?"左":"右";
   status.Text="正在播放"+label+"声道…";
   try{
    await Task.Run(()=>StereoProbe.Play(device.Id,side,token.Token));
    if(p.Active&&current==token&&!token.IsCancellationRequested)status.Text=label+"声道短音已发送。请听辨实际方向。";
   }catch(OperationCanceledException){}
   catch(Exception e){if(p.Active&&current==token&&!token.IsCancellationRequested)status.Text=e.GetBaseException().Message;}
   finally{if(current==token)current=null;token.Dispose();}
  };
  left=BoxButton("左声道",async delegate{await play(0);});
  right=BoxButton("右声道",async delegate{await play(1);});
  buttons.Children.Add(left);buttons.Children.Add(right);
  buttons.Children.Add(BoxButton("停止",delegate{cancel();status.Text="已停止。";}));
  Button reload=null;
  Action enumerate=async delegate{
   cancel();reload.IsEnabled=left.IsEnabled=right.IsEnabled=false;output.ItemsSource=null;
   status.Text="正在读取 WASAPI 输出…";
   try{
    var items=await Task.Run(()=>StereoProbe.Enumerate());
    if(!p.Active)return;
    output.ItemsSource=items;output.SelectedIndex=items.Length==0?-1:0;changed();
   }catch(Exception e){if(p.Active)status.Text="无法读取输出设备 · "+e.GetBaseException().Message;}
   finally{reload.IsEnabled=true;}
  };
  reload=BoxButton("刷新输出设备",enumerate);buttons.Children.Add(reload);
  output.SelectionChanged+=delegate{changed();};enumerate();
  p.OnLeave(cancel);
 }
}
}
