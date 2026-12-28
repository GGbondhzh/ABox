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
 [StructLayout(LayoutKind.Sequential)] struct RectI {public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out RectI r);
 readonly System.Windows.Controls.Primitives.UniformGrid rows=new System.Windows.Controls.Primitives.UniformGrid();
 readonly StackPanel strip=new StackPanel{Orientation=Orientation.Horizontal};
 readonly Border panel=new Border();
 readonly Viewbox fit=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly};
 string lastLayout;
 public OsdStyle StyleData=new OsdStyle();
 public Action Moved;
 int spanX,spanY;
 public GameOverlay(){
  WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;
  ResizeMode=ResizeMode.NoResize;SizeToContent=SizeToContent.WidthAndHeight;
  ShowActivated=false;ShowInTaskbar=false;Topmost=true;IsHitTestVisible=false;
  panel.Child=rows;fit.Child=panel;Content=fit;
  MouseLeftButtonDown+=delegate{
   if(Moved==null)return;
   var before=System.Windows.Forms.Cursor.Position;
   try{DragMove();}catch(InvalidOperationException){return;}
   var after=System.Windows.Forms.Cursor.Position;
   if(spanX>0)StyleData.X=Clamp(StyleData.X+100.0*(after.X-before.X)/spanX);
   if(spanY>0){
    double delta=100.0*(after.Y-before.Y)/spanY;
    if(StyleData.DockEdge==0)StyleData.Y=Clamp(StyleData.Y+delta);
    else StyleData.DockEdge=(StyleData.DockEdge==1?0:100)+delta<50?1:2;
   }
   Moved();
  };
 }
 static int Clamp(double v){return (int)Math.Round(Math.Max(0,Math.Min(100,v)));}
 protected override void OnSourceInitialized(EventArgs e){
  base.OnSourceInitialized(e);
  var hwnd=new WindowInteropHelper(this).Handle;
  SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x80|(Moved==null?0x08000020:0));
 }
 public void Refresh(GameRecorder recorder,bool resident,FrameCapture live){
  var s=StyleData;
  var screen=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x=>x.DeviceName==s.Screen)??System.Windows.Forms.Screen.PrimaryScreen;
  var area=screen.WorkingArea;
  var point=new PointXY{X=area.Left,Y=area.Top};
  int width=area.Width,height=area.Height;
  if(!resident){
   var window=GetForegroundWindow();int pid;RectI bounds;point=new PointXY();
   if(GetWindowThreadProcessId(window,out pid)==0||pid!=recorder.ProcessId||!ClientToScreen(window,ref point)||!GetClientRect(window,out bounds)){
    if(IsVisible)Hide();return;
   }
   width=bounds.Right;height=bounds.Bottom;
  }
  var items=s.Values(recorder,live,HardwareSampler.Current,Moved!=null).ToList();
  if(items.Count==0){if(IsVisible)Hide();return;}
  IsHitTestVisible=Moved!=null;
  bool docked=s.DockEdge!=0;
  Panel cells=docked?(Panel)strip:rows;
  string layout=s.Encode()+"|"+String.Join("|",items.Select(i=>i.Item1));
  if(layout!=lastLayout){
   lastLayout=layout;
  panel.Child=cells;
  rows.Columns=Math.Min(s.Columns,items.Count);
  panel.Padding=docked?new Thickness(s.Padding,s.Padding/2.0,s.Padding,s.Padding/2.0):new Thickness(s.Padding);
  panel.CornerRadius=s.DockEdge==1?new CornerRadius(0,0,s.Radius,s.Radius):
   s.DockEdge==2?new CornerRadius(s.Radius,s.Radius,0,0):new CornerRadius(s.Radius);
  var bg=(Color)ColorConverter.ConvertFromString(s.Background);
  bg.A=(byte)Math.Max(Moved==null?0:1,255*s.Opacity/100);
  panel.Background=new SolidColorBrush(bg);
  var text=new SolidColorBrush((Color)ColorConverter.ConvertFromString(s.Text));
  var accent=new SolidColorBrush((Color)ColorConverter.ConvertFromString(s.Accent));
  var font=new FontFamily(s.Font);
  cells.Children.Clear();
  foreach(var item in items){
   var block=new TextBlock{FontSize=s.Size,FontFamily=font,Foreground=text,Margin=new Thickness(5,2,5,2),
    FontWeight=s.Bold?FontWeights.Bold:FontWeights.Normal};
   block.Inlines.Add(new System.Windows.Documents.Run(item.Item1+"  "){Foreground=accent});
   block.Inlines.Add(new System.Windows.Documents.Run(item.Item2));cells.Children.Add(block);
   }
  }else for(int i=0;i<items.Count;i++){
   var value=(System.Windows.Documents.Run)((TextBlock)cells.Children[i]).Inlines.LastInline;
   if(value.Text!=items[i].Item2)value.Text=items[i].Item2;
  }
  var helper=new WindowInteropHelper(this);var hwnd=helper.EnsureHandle();
  var scale=HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice;
  fit.MaxWidth=Math.Max(1,width/scale.M11);fit.MaxHeight=Math.Max(1,height/scale.M22);
  fit.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
  int freeX=Math.Max(0,width-(int)Math.Ceiling(fit.DesiredSize.Width*scale.M11));
  int freeY=Math.Max(0,height-(int)Math.Ceiling(fit.DesiredSize.Height*scale.M22));
  int mx=Math.Min(s.Margin,freeX/2),my=docked?0:Math.Min(s.Margin,freeY/2);
  spanX=freeX-2*mx;spanY=freeY-2*my;
  SetWindowPos(hwnd,new IntPtr(-1),point.X+mx+spanX*s.X/100,point.Y+(docked?(s.DockEdge==1?0:freeY):my+spanY*s.Y/100),0,0,0x11);
  if(!IsVisible)Show();
 }
}
}
