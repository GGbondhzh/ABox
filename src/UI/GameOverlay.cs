using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AWall {
internal sealed class GameOverlay : Window {
 [StructLayout(LayoutKind.Sequential)] struct PointXY {public int X,Y;}
 [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int id);
 [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window,ref PointXY point);
 [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window,int index);
 [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window,int index,int value);
 [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
 readonly TextBlock headline=new TextBlock{FontSize=17,FontWeight=FontWeights.SemiBold,Foreground=Brushes.Aquamarine};
 readonly TextBlock details=new TextBlock{FontSize=13,Foreground=Brushes.White,LineHeight=21};
 public GameOverlay(){
  WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;
  ResizeMode=ResizeMode.NoResize;SizeToContent=SizeToContent.WidthAndHeight;
  ShowActivated=false;ShowInTaskbar=false;Topmost=true;IsHitTestVisible=false;
  var rows=new StackPanel();rows.Children.Add(headline);rows.Children.Add(details);
  Content=new Border{Child=rows,Padding=new Thickness(13,8,13,8),CornerRadius=new CornerRadius(7),
   Background=new SolidColorBrush(Color.FromArgb(205,13,20,28))};
 }
 protected override void OnSourceInitialized(EventArgs e){
  base.OnSourceInitialized(e);
  var hwnd=new WindowInteropHelper(this).Handle;
  // Transparent to mouse input, tool window, never activate.
  SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x20|0x80|0x08000000);
 }
 static string FormatMetric(double? value,string unit){
  return value.HasValue?value.Value.ToString("0")+unit:"—";
 }
 public void Refresh(GameRecorder recorder,bool resident,FrameCapture live){
  var window=GetForegroundWindow();int pid;var point=new PointXY{X=16,Y=16};
  if(!resident&&(GetWindowThreadProcessId(window,out pid)==0||pid!=recorder.ProcessId||!ClientToScreen(window,ref point))){
   if(IsVisible)Hide();return;
  }
  headline.Text=recorder==null?(live==null?"ABox   实时监控":live.Display):recorder.Frames==null?"ABox   "+TimeSpan.FromSeconds(recorder.Elapsed).ToString(@"hh\:mm\:ss"):recorder.Frames.Display;
  var sample=HardwareSampler.Current;
  details.Text="等待硬件数据";
  if(sample!=null){
   details.Text="CPU    "+FormatMetric(sample.CpuPercent,"%")+"    "+FormatMetric(sample.CpuCelsius," °C");
   foreach(var gpu in sample.Gpus.Where(g=>g.Utilization.HasValue||g.Celsius.HasValue||g.Watts.HasValue))
    details.Text+="\nGPU    "+FormatMetric(gpu.Utilization,"%")+"    "+FormatMetric(gpu.Celsius," °C")+"    "+FormatMetric(gpu.Watts," W");
   details.Text+="\nRAM    "+FormatMetric(sample.MemoryPercent,"%");
  }
  var helper=new WindowInteropHelper(this);
  SetWindowPos(helper.EnsureHandle(),new IntPtr(-1),point.X,point.Y,0,0,0x11);
  if(!IsVisible)Show();
 }
}
}
