using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace AWall {
// The one pure-Win32 window AWall puts on screen (no WPF MIL target, exact physical pixels):
//   Player  - black desktop child that hosts a D3D swap chain or a WebView2 controller
//   Cover   - layered desktop child showing a bitmap, faded with per-window alpha for transitions
//   Overlay - topmost full-screen window for the idle lock overlay (hides the cursor, reports input)
public sealed class HostWindow : IDisposable {
 public enum Kind {Player,Cover,Overlay}
 const int WM_PAINT=0x000F,WM_ERASEBKGND=0x0014,WM_SIZE=0x0005,WM_SETCURSOR=0x0020,WM_WINDOWPOSCHANGING=0x0046;
 const int WS_POPUP=unchecked((int)0x80000000),WS_CLIPCHILDREN=0x02000000,WS_CLIPSIBLINGS=0x04000000;
 const int WS_EX_LAYERED=0x80000,WS_EX_TRANSPARENT=0x20,WS_EX_TOOLWINDOW=0x80,WS_EX_NOACTIVATE=0x08000000;
 [StructLayout(LayoutKind.Sequential)] struct PaintStruct {public IntPtr Hdc;public int Erase;public Native.Rect Paint;public int Restore,IncUpdate;[MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] public byte[] Reserved;}
 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int cmd);
 [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr h,out PaintStruct ps);
 [DllImport("user32.dll")] static extern bool EndPaint(IntPtr h,ref PaintStruct ps);
 [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h,IntPtr r,bool erase);
 [DllImport("user32.dll")] static extern bool UpdateWindow(IntPtr h);
 [DllImport("user32.dll")] static extern int FillRect(IntPtr dc,ref Native.Rect r,IntPtr brush);
 [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
 [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h,uint key,byte alpha,uint flags);
 [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
 [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int index);
 [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
 [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
 [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
 [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
 [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr d,int x,int y,int w,int h,IntPtr s,int sx,int sy,int sw,int sh,uint rop);
 [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc,int mode);
 [DllImport("dwmapi.dll")] static extern int DwmFlush();

 sealed class Win : Forms.NativeWindow {
  readonly HostWindow owner;public Win(HostWindow owner){this.owner=owner;}
  protected override void WndProc(ref Forms.Message m){if(!owner.Handle(ref m))base.WndProc(ref m);}
 }

 readonly Win window;
 readonly Kind kind;
 IntPtr bitmap;int bitmapW,bitmapH;
 bool disposed,presented;
 public int Width,Height;
 public IntPtr Hwnd {get {return window.Handle;}}
 public IntPtr ParentHandle;
 public bool IsDisposed {get {return disposed;}}
 public event Action<int,int> Resized;
 public event Action UserActivity;

 public HostWindow(int width,int height,Kind kind){
  this.kind=kind;Width=Math.Max(1,width);Height=Math.Max(1,height);
  window=new Win(this);
  var cp=new Forms.CreateParams(){Caption="AWall"+kind,X=-32000,Y=-32000,Width=Width,Height=Height,
   Style=WS_POPUP|(kind==Kind.Cover?0:WS_CLIPCHILDREN|WS_CLIPSIBLINGS),
   ExStyle=WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|(kind==Kind.Cover?WS_EX_LAYERED|WS_EX_TRANSPARENT:0)};
  window.CreateHandle(cp);
  if(kind==Kind.Cover)SetAlpha(0);
 }

 // SW_SHOWNOACTIVATE, then paint synchronously so the first composed frame is never blank.
 public void ShowOffscreen(){if(!disposed){ShowWindow(Hwnd,4);UpdateWindow(Hwnd);}}
 public void SetAlpha(byte alpha){if(!disposed&&kind==Kind.Cover)SetLayeredWindowAttributes(Hwnd,0,alpha,2);}

 // Takes ownership of `image` (already sized to the monitor by LoadCover / Capture).
 public void SetImage(Bitmap image){
  if(image==null)return;
  try{if(disposed)return;var old=bitmap;bitmapW=image.Width;bitmapH=image.Height;bitmap=image.GetHbitmap(Color.Black);if(old!=IntPtr.Zero)DeleteObject(old);}
  finally{image.Dispose();}
  if(!disposed)InvalidateRect(Hwnd,IntPtr.Zero,false);
 }

 // Desktop child under the shell's wallpaper WorkerW (Player / Cover).
 public void Attach(Forms.Screen monitor,bool bottom){
  if(disposed)throw new ObjectDisposedException("HostWindow");
  DesktopHost.Attach(Hwnd,monitor,bottom);ParentHandle=DesktopHost.Parent();
 }
 public void Present(Forms.Screen monitor){
  presented=true;
  if(kind!=Kind.Overlay){Attach(monitor,false);DesktopHost.Raise(Hwnd);ShowOffscreen();return;}
  long ex=Native.GetLong(Hwnd,-20).ToInt64();Native.SetLong(Hwnd,-20,new IntPtr(ex&~(long)WS_EX_NOACTIVATE));
  var b=monitor.Bounds;Native.SetWindowPos(Hwnd,new IntPtr(-1),b.Left,b.Top,b.Width,b.Height,0x0060); // TOPMOST, SHOWWINDOW|FRAMECHANGED
  InvalidateRect(Hwnd,IntPtr.Zero,false);
 }
 public void Raise(){if(!disposed)DesktopHost.Raise(Hwnd);}

 // What this window currently shows, composed by DWM (works for D3D / WebView2 content; ~20 ms at 4K).
 public Bitmap Capture(){
  if(disposed)return null;
  var frame=new Bitmap(Width,Height,PixelFormat.Format32bppRgb);
  using(var g=Graphics.FromImage(frame)){IntPtr dc=g.GetHdc();bool ok;try{ok=PrintWindow(Hwnd,dc,2);}finally{g.ReleaseHdc(dc);}if(ok)return frame;}
  frame.Dispose();return null;
 }

 bool Handle(ref Forms.Message m){
  switch(m.Msg){
   case WM_ERASEBKGND:{Native.Rect rc;if(bitmap==IntPtr.Zero&&Native.GetClientRect(m.HWnd,out rc))FillRect(m.WParam,ref rc,GetStockObject(4));m.Result=new IntPtr(1);return true;}
   case WM_PAINT:if(bitmap==IntPtr.Zero)return false;Paint(m.HWnd);return true;
   case WM_SIZE:{long lp=m.LParam.ToInt64();int w=(int)(lp&0xFFFF),h=(int)((lp>>16)&0xFFFF);if(w>0&&h>0&&(w!=Width||h!=Height)){Width=w;Height=h;var e=Resized;if(e!=null)e(w,h);}return false;}
   case WM_WINDOWPOSCHANGING:
    // A player stays offscreen and at the bottom until presented, whatever its engine asks for.
    if(kind==Kind.Player&&!presented){var p=(Native.WindowPos)Marshal.PtrToStructure(m.LParam,typeof(Native.WindowPos));p.After=new IntPtr(1);p.Flags&=~0x0004u;if(ParentHandle==IntPtr.Zero){p.X=-32000;p.Y=-32000;p.Flags&=~0x0002u;}Marshal.StructureToPtr(p,m.LParam,false);}
    return false;
   case WM_SETCURSOR:if(kind!=Kind.Overlay||!presented)return false;SetCursor(IntPtr.Zero);m.Result=new IntPtr(1);return true;
   case 0x0100:case 0x0104:case 0x0201:case 0x0204:case 0x0207:case 0x020A: // key / button / wheel
    if(kind==Kind.Overlay&&presented){var e=UserActivity;if(e!=null)e();}return false;
  }
  return false;
 }

 void Paint(IntPtr hwnd){
  PaintStruct ps;IntPtr dc=BeginPaint(hwnd,out ps);
  try{
   IntPtr mem=CreateCompatibleDC(dc);if(mem==IntPtr.Zero)return;
   IntPtr old=SelectObject(mem,bitmap);SetStretchBltMode(dc,4); // HALFTONE
   StretchBlt(dc,0,0,Width,Height,mem,0,0,bitmapW,bitmapH,0x00CC0020);
   SelectObject(mem,old);DeleteDC(mem);
  }finally{EndPaint(hwnd,ref ps);}
 }

 public void Dispose(){
  if(disposed)return;disposed=true;Resized=null;UserActivity=null;
  try{window.DestroyHandle();}catch{}
  if(bitmap!=IntPtr.Zero){DeleteObject(bitmap);bitmap=IntPtr.Zero;}
 }

 // ---- Images
 // `path` scaled to cover w x h. Small previews (Wallpaper Engine thumbnails are 128-1024 px) are
 // turned into a soft colour field instead of a blocky upscale: the live wallpaper then "focuses in".
 // How much an image must be enlarged to cover w x h; 0 when it cannot be read.
 public static double CoverScale(string path,int w,int h){
  if(String.IsNullOrEmpty(path)||!File.Exists(path))return 0;
  try{using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var src=Image.FromStream(fs,false,false))return src.Width>0&&src.Height>0?Math.Max((double)w/src.Width,(double)h/src.Height):0;}
  catch{return 0;}
 }
 // Previews smaller than this would show up visibly soft, so a switch skips them and keeps the old frame instead.
 public const double SharpScale=1.35;
 public static bool Sharp(string path,int w,int h){double s=CoverScale(path,w,h);return s>0&&s<=SharpScale;}
 public static Bitmap LoadCover(string path,int w,int h){
  if(String.IsNullOrEmpty(path)||!File.Exists(path))return null;
  try{
   using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
   using(var src=Image.FromStream(fs,false,false)){
    int sw=src.Width,sh=src.Height;if(sw<=0||sh<=0)return null;
    double scale=Math.Max((double)w/sw,(double)h/sh);
    var crop=new RectangleF((float)((sw-w/scale)/2),(float)((sh-h/scale)/2),(float)(w/scale),(float)(h/scale));
    var frame=new Bitmap(w,h,PixelFormat.Format32bppRgb);
    using(var g=Graphics.FromImage(frame))using(var wrap=new ImageAttributes()){
     wrap.SetWrapMode(WrapMode.TileFlipXY);g.PixelOffsetMode=PixelOffsetMode.Half;
     g.InterpolationMode=scale>1?InterpolationMode.HighQualityBicubic:InterpolationMode.HighQualityBilinear;g.DrawImage(src,new Rectangle(0,0,w,h),crop.X,crop.Y,crop.Width,crop.Height,GraphicsUnit.Pixel,wrap);
    }
    return frame;
   }
  }catch{return null;}
 }

 // ---- Fades: a background thread paced by DWM composition (vsync), immune to UI-thread stalls.
 public static Task Fade(HostWindow[] covers,byte from,byte to,int ms){
  if(covers.Length==0||from==to){foreach(var c in covers)c.SetAlpha(to);return Task.FromResult(0);}
  return Task.Factory.StartNew(delegate{
   var clock=Stopwatch.StartNew();
   while(true){
    double t=Math.Min(1,clock.Elapsed.TotalMilliseconds/ms);
    double e=to>from?1-Math.Pow(1-t,3):t<0.5?4*t*t*t:1-Math.Pow(-2*t+2,3)/2; // ease-out in, ease-in-out out
    byte a=(byte)Math.Round(from+(to-from)*e);
    foreach(var c in covers)c.SetAlpha(a);
    if(t>=1)return;
    var frame=Stopwatch.StartNew();
    if(DwmFlush()!=0||frame.ElapsedMilliseconds<2)Thread.Sleep(8);
   }
  },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
 }
}
}
