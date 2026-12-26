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
 readonly Stopwatch clock=new Stopwatch();
 readonly List<double> intervals=new List<double>();
 readonly Rectangle bounds;
 readonly uint hz;
 int pattern;double previous;
 public static uint RefreshRate(string device){
  var mode=new Mode{Size=220};
  return EnumDisplaySettings(device,-1,ref mode)&&mode.Hz>1?mode.Hz:0;
 }
 public ScreenPatterns(Screen display,int initial){
  bounds=display.Bounds;hz=RefreshRate(display.DeviceName);
  AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
  ShowInTaskbar=false;TopMost=true;Bounds=bounds;BackColor=Color.Black;
  DoubleBuffered=true;pattern=initial;
  Shown+=delegate{Bounds=bounds;clock.Start();Activate();Invalidate();};
  Deactivate+=delegate{if(!IsDisposed&&Visible)Close();};
 }
 public string Result(){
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
   pattern=(pattern+(key==Keys.Left||key==Keys.Up?-1:1)+Names.Length)%Names.Length;
   previous=0;Invalidate();return true;
  }
  return base.ProcessCmdKey(ref msg,key);
 }
 protected override void OnMouseDown(MouseEventArgs e){if(e.Button==MouseButtons.Right)Close();}
 protected override void OnPaint(PaintEventArgs e){
  double t=clock.Elapsed.TotalMilliseconds;
  Draw(e.Graphics,ClientSize.Width,ClientSize.Height,pattern,t/1000.0);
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
 internal static void Draw(Graphics g,int w,int h,int index,double seconds){
  if(index<Solids.Length){g.Clear(Solids[index]);return;}
  g.Clear(Color.Black);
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
