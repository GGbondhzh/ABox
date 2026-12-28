using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AWall {
// A native borderless client area in physical pixels. No DDC, gamma, wallpaper or mode change.
internal sealed class ScreenPatterns : Form {
 [StructLayout(LayoutKind.Explicit,Size=220)]
 struct Mode {
  [FieldOffset(68)]public ushort Size;
  [FieldOffset(184)]public uint Hz;
 }
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool EnumDisplaySettings(string device,int index,ref Mode mode);
 [DllImport("dwmapi.dll")]static extern int DwmFlush();
 public static readonly string[] Names={"黑","白","红","绿","蓝","近黑灰阶","灰阶渐变","单像素网格","运动标尺 · 960 像素/秒"};
 static readonly Color[] Solids={Color.Black,Color.White,Color.Red,Color.Lime,Color.Blue};
 public enum TestMode { All,Pixels,Bleed }
 readonly TestMode testMode;
 internal static int Step(TestMode mode,int current,int delta){
  int count=mode==TestMode.All?Names.Length:mode==TestMode.Pixels?Solids.Length:1;
  return (current+delta+count)%count;
 }
 readonly Stopwatch clock=new Stopwatch();
 readonly List<double> intervals=new List<double>();
 readonly Rectangle bounds;
 readonly Rectangle[] panels;
 readonly uint hz;
 int pattern;double previous;
 public static uint RefreshRate(string device){
  var mode=new Mode{Size=220};
  return EnumDisplaySettings(device,-1,ref mode)&&mode.Hz>1?mode.Hz:0;
 }
 public ScreenPatterns(Screen[] displays,TestMode mode,int initial){
  testMode=mode;
  bounds=displays.Select(d=>d.Bounds).Aggregate(Rectangle.Union);
  panels=displays.Select(d=>new Rectangle(d.Bounds.X-bounds.X,d.Bounds.Y-bounds.Y,d.Bounds.Width,d.Bounds.Height)).ToArray();
  hz=displays.Length==1?RefreshRate(displays[0].DeviceName):0;
  AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
  ShowInTaskbar=false;TopMost=true;Bounds=bounds;BackColor=Color.Black;
  DoubleBuffered=true;pattern=mode==TestMode.All?initial:mode==TestMode.Pixels?1:0;
  Shown+=delegate{Bounds=bounds;Cursor.Hide();cursorHidden=true;clock.Start();Activate();Invalidate();};
  Deactivate+=delegate{if(!IsDisposed&&Visible)Close();};
 }
 bool cursorHidden;
 protected override void Dispose(bool disposing){
  if(disposing&&cursorHidden){Cursor.Show();cursorHidden=false;}
  base.Dispose(disposing);
 }
 public string Result(){
  if(testMode==TestMode.Pixels)return "已退出坏点测试。请根据各纯色画面中位置固定的异常点判断。";
  if(testMode==TestMode.Bleed)return "已退出漏光测试。可在日常亮度下复查边缘和四角的亮斑。";
  if(intervals.Count==0)return "已退出验屏。未采集运动图案的帧间隔。";
  var values=intervals.OrderBy(t=>t).ToArray();
  string missed=hz==0?"未知":values.Sum(t=>Math.Max(0,Math.Round(t*hz/1000)-1)).ToString();
  return "运动图案 · 最近 "+values.Length+" 个呈现间隔   ·   "+(1000/values.Average()).ToString("0.#")+" FPS\r\n中位数 "+
   values[values.Length/2].ToString("0.##")+" ms   ·   P95 "+values[(int)Math.Ceiling(values.Length*0.95)-1].ToString("0.##")+
   " ms   ·   峰值 "+values.Last().ToString("0.##")+" ms   ·   按系统刷新率估算错过 "+missed+" 帧";
 }
 protected override void WndProc(ref Message m){
  if(m.Msg==0x7E&&Visible){BeginInvoke(new Action(Close));return;} // WM_DISPLAYCHANGE
  base.WndProc(ref m);
 }
 protected override bool ProcessCmdKey(ref Message msg,Keys key){
  if(key==Keys.Escape){Close();return true;}
  if(key==Keys.Left||key==Keys.Up||key==Keys.Right||key==Keys.Down||key==Keys.Space){
   SwitchPattern(key==Keys.Left||key==Keys.Up?-1:1);return true;
  }
  return base.ProcessCmdKey(ref msg,key);
 }
 void SwitchPattern(int delta){
  pattern=Step(testMode,pattern,delta);
  previous=0;Invalidate();
 }
 protected override void OnMouseDown(MouseEventArgs e){
  if(e.Button==MouseButtons.Right)Close();
  else if(e.Button==MouseButtons.Left)SwitchPattern(1);
 }
 protected override void OnPaint(PaintEventArgs e){
  double t=clock.Elapsed.TotalMilliseconds;
  DrawPanels(e.Graphics,panels,pattern,t/1000.0);
  if(pattern!=8||!Visible)return;
  // Schedule after the buffered blit. Synchronize to DWM before requesting the next paint.
  BeginInvoke(new Action(delegate{
   if(IsDisposed||!Visible||pattern!=8)return;
   if(DwmFlush()!=0)System.Threading.Thread.Sleep(10);
   double now=clock.Elapsed.TotalMilliseconds;
   if(previous>0&&now>previous){
    if(intervals.Count>=10000)intervals.RemoveRange(0,1000);
    intervals.Add(now-previous);
   }
   previous=now;Invalidate();
  }));
 }
 internal static void DrawPanels(Graphics g,Rectangle[] areas,int index,double seconds){
  if(index<Solids.Length){g.Clear(Solids[index]);return;}
  foreach(var area in areas){
   var state=g.Save();
   g.TranslateTransform(area.X,area.Y);
   g.SetClip(new Rectangle(Point.Empty,area.Size));
   Draw(g,area.Width,area.Height,index,seconds);
   g.Restore(state);
  }
 }
 internal static void Draw(Graphics g,int w,int h,int index,double seconds){
  if(index<Solids.Length){g.Clear(Solids[index]);return;}
  g.FillRectangle(Brushes.Black,0,0,w,h);
  if(index==5||index==6){
   int n=index==5?16:256;
   for(int i=0;i<n;i++){
    int x=i*w/n;
    using(var fill=new SolidBrush(Color.FromArgb(i,i,i)))g.FillRectangle(fill,x,0,(i+1)*w/n-x,h);
   }
  }else if(index==7){
   for(int x=0;x<w;x+=32)g.FillRectangle(Brushes.White,x,0,1,h);
   for(int y=0;y<h;y+=32)g.FillRectangle(Brushes.White,0,y,w,1);
  }else if(w>0){
   int x=(int)(seconds*960%w);
   for(int i=0;i<w;i+=120)g.FillRectangle(Brushes.Gray,i,h/4,1,h/2);
   g.FillRectangle(Brushes.White,x,0,24,h);
   if(x+24>w)g.FillRectangle(Brushes.White,0,0,x+24-w,h);
  }
 }
}
}
