using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AWall {
// MP4 through Windows Media Foundation (IMFMediaEngine) decoding on the GPU straight into a DXGI
// swap chain on the host HWND: no extra process, no external binaries. One MTA thread owns every
// COM object; it sleeps while paused and otherwise wakes once per DWM frame (not on a spin timer).
// Open() swaps the source of the same engine and swap chain, so MP4 -> MP4 needs no new decoder.
// All displays share one D3D11 device, released a few seconds after the last MP4 stops.
public sealed class MfVideoPlayer : IDisposable {
 [StructLayout(LayoutKind.Sequential)] struct NRect {public float L,T,R,B;}
 [StructLayout(LayoutKind.Sequential)] struct IRect {public int L,T,R,B;}
 [StructLayout(LayoutKind.Sequential)] struct SwapDesc {public uint W,H,RateN,RateD,Format,Scanline,Scaling,SampleCount,SampleQuality,Usage,Buffers;public IntPtr Window;public int Windowed;public uint Effect,Flags;}
 [StructLayout(LayoutKind.Sequential)] struct TexDesc {public uint W,H,Mips,Array,Format,SampleCount,SampleQuality,Usage,Bind,Cpu,Misc;}
 [StructLayout(LayoutKind.Sequential)] struct Mapped {public IntPtr Data;public uint RowPitch,DepthPitch;}

 [ComVisible(true),ComImport,Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaEngineNotify {[PreserveSig] int EventNotify(uint ev,UIntPtr p1,uint p2);}
 [ComImport,Guid("4d645ace-26aa-4688-9be1-df3516990b93"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaEngineClassFactory {[PreserveSig] int CreateInstance(uint flags,IntPtr attr,out IMFMediaEngine engine);}
 // Unused slots keep the vtable order.
 [ComImport,Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaEngine {
  void _GetError();void _SetErrorCode();void _SetSourceElements();
  [PreserveSig] int SetSource([MarshalAs(UnmanagedType.BStr)] string url);
  void _GetCurrentSource();void _GetNetworkState();void _GetPreload();void _SetPreload();void _GetBuffered();
  [PreserveSig] int Load();
  void _CanPlayType();void _GetReadyState();void _IsSeeking();
  [PreserveSig] double GetCurrentTime();
  [PreserveSig] int SetCurrentTime(double t);
  void _GetStartTime();
  [PreserveSig] double GetDuration();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool IsPaused();
  void _GetDefaultPlaybackRate();void _SetDefaultPlaybackRate();void _GetPlaybackRate();void _SetPlaybackRate();void _GetPlayed();void _GetSeekable();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool IsEnded();
  void _GetAutoPlay();
  [PreserveSig] int SetAutoPlay([MarshalAs(UnmanagedType.Bool)] bool v);
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool GetLoop();
  [PreserveSig] int SetLoop([MarshalAs(UnmanagedType.Bool)] bool v);
  [PreserveSig] int Play();
  [PreserveSig] int Pause();
  void _GetMuted();
  [PreserveSig] int SetMuted([MarshalAs(UnmanagedType.Bool)] bool v);
  void _GetVolume();void _SetVolume();void _HasVideo();void _HasAudio();
  [PreserveSig] int GetNativeVideoSize(out uint cx,out uint cy);
  void _GetVideoAspectRatio();
  [PreserveSig] int Shutdown();
  [PreserveSig] int TransferVideoFrame(IntPtr dst,ref NRect src,ref IRect dstRect,ref uint border);
  [PreserveSig] int OnVideoStreamTick(out long pts);
 }
 [ComImport,Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFAttributes {
  void _0();void _1();void _2();void _3();void _4();void _5();void _6();void _7();void _8();void _9();void _10();void _11();void _12();void _13();void _14();void _15();void _16();void _17();
  [PreserveSig] int SetUINT32([In] ref Guid key,uint v);
  void _19();void _20();void _21();void _22();void _23();
  [PreserveSig] int SetUnknown([In] ref Guid key,[MarshalAs(UnmanagedType.IUnknown)] object v);
 }
 [ComImport,Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface ID3D10Multithread {void Enter();void Leave();[PreserveSig] int SetMultithreadProtected(int on);}
 [ComImport,Guid("eb533d5d-2db6-40f8-97a9-494692014f07"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFDXGIDeviceManager {void _0();void _1();void _2();void _3();[PreserveSig] int ResetDevice([MarshalAs(UnmanagedType.IUnknown)] object device,uint token);}
 [ComVisible(true)] public sealed class Notify : IMFMediaEngineNotify {
  readonly MfVideoPlayer owner;public Notify(MfVideoPlayer owner){this.owner=owner;}
  public int EventNotify(uint ev,UIntPtr p1,uint p2){if(ev==5)owner.EngineError("原生解码器无法播放该视频（错误码 "+p1+" / 0x"+p2.ToString("X")+"）");return 0;}
 }

 [DllImport("mfplat.dll")] static extern int MFStartup(uint version,uint flags);
 [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IMFAttributes attrs,uint size);
 [DllImport("mfplat.dll")] static extern int MFCreateDXGIDeviceManager(out uint token,out IMFDXGIDeviceManager manager);
 [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,uint driver,IntPtr soft,uint flags,uint[] levels,uint count,uint sdk,out IntPtr device,out uint level,out IntPtr context);
 [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid,IntPtr outer,uint ctx,ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)] out object obj);
 [DllImport("kernel32.dll",EntryPoint="RtlMoveMemory")] static extern void Copy(IntPtr dst,IntPtr src,UIntPtr n);
 [DllImport("dwmapi.dll")] static extern int DwmFlush();

 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PtrOutFn(IntPtr self,out IntPtr result);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GuidOutFn(IntPtr self,ref Guid iid,out IntPtr result);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int UIntGuidOutFn(IntPtr self,uint n,ref Guid iid,out IntPtr result);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateSwapFn(IntPtr self,IntPtr device,ref SwapDesc desc,out IntPtr swap);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PresentFn(IntPtr self,uint sync,uint flags);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ResizeFn(IntPtr self,uint count,uint w,uint h,uint format,uint flags);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTexFn(IntPtr self,ref TexDesc desc,IntPtr init,out IntPtr tex);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyResFn(IntPtr self,IntPtr dst,IntPtr src);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapFn(IntPtr self,IntPtr res,uint sub,uint type,uint flags,out Mapped map);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ResFn(IntPtr self,IntPtr res,uint sub);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CtxFn(IntPtr self);
 static T Fn<T>(IntPtr obj,int slot) where T:class {return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),slot*IntPtr.Size),typeof(T));}
 static void Check(int hr,string what){if(hr<0)throw new InvalidOperationException(what+"失败 (0x"+hr.ToString("X")+")");}
 const uint Bgra=87;
 const int DeviceRemoved=unchecked((int)0x887A0005),DeviceReset=unchecked((int)0x887A0007);
 static Guid TextureIid=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

 // ---- Shared D3D11 device + DXGI device manager
 static readonly object shared=new object();
 static int users,generation;static bool mfStarted;
 static IntPtr sDevice,sContext,sFactory;static IMFDXGIDeviceManager sManager;static object sDeviceObj;

 static void Acquire(){
  lock(shared){
   generation++;
   if(sDevice==IntPtr.Zero){
    if(!mfStarted){Check(MFStartup(0x20070,0),"Media Foundation 初始化");mfStarted=true;}
    IntPtr dev,ctx,dxgi=IntPtr.Zero,adapter=IntPtr.Zero;uint level;
    Check(D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20|0x800,new uint[]{0xb100,0xb000,0xa100,0xa000},4,7,out dev,out level,out ctx),"D3D11 硬件视频设备初始化");
    try{
     var obj=Marshal.GetObjectForIUnknown(dev);((ID3D10Multithread)obj).SetMultithreadProtected(1);
     uint token;IMFDXGIDeviceManager manager;Check(MFCreateDXGIDeviceManager(out token,out manager),"DXGI DeviceManager 初始化");Check(manager.ResetDevice(obj,token),"DXGI ResetDevice");
     var iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");Check(Marshal.QueryInterface(dev,ref iid,out dxgi),"IDXGIDevice");
     Check(Fn<PtrOutFn>(dxgi,7)(dxgi,out adapter),"IDXGIDevice.GetAdapter");
     iid=new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369");IntPtr factory;Check(Fn<GuidOutFn>(adapter,6)(adapter,ref iid,out factory),"IDXGIAdapter.GetParent");
     sDevice=dev;sContext=ctx;sFactory=factory;sManager=manager;sDeviceObj=obj;dev=ctx=IntPtr.Zero;
    }finally{foreach(var p in new[]{adapter,dxgi,ctx,dev})if(p!=IntPtr.Zero)Marshal.Release(p);}
   }
   users++;
  }
 }
 static void DestroyShared(){
  if(sContext!=IntPtr.Zero)try{Fn<CtxFn>(sContext,110)(sContext);Fn<CtxFn>(sContext,111)(sContext);}catch{} // ClearState, Flush
  if(sManager!=null)try{Marshal.ReleaseComObject(sManager);}catch{}
  if(sDeviceObj!=null)try{Marshal.ReleaseComObject(sDeviceObj);}catch{}
  foreach(var p in new[]{sFactory,sContext,sDevice})if(p!=IntPtr.Zero)Marshal.Release(p);
  sManager=null;sDeviceObj=null;sFactory=sContext=sDevice=IntPtr.Zero;
 }
 static void Release(bool lost){
  int gen;
  lock(shared){if(users>0)users--;if(lost){DestroyShared();return;}if(users>0)return;gen=++generation;}
  // Keep the device a few seconds so MP4 -> other -> MP4 reuses it; then give back the driver heaps.
  Task.Delay(5000).ContinueWith(delegate{lock(shared){if(users==0&&generation==gen&&sDevice!=IntPtr.Zero)DestroyShared();}Native.TrimMemory(true);});
 }

 // ---- Instance (all fields below are touched only on the render thread unless noted)
 readonly IntPtr host;
 readonly ConcurrentQueue<Action> jobs=new ConcurrentQueue<Action>();
 readonly AutoResetEvent wake=new AutoResetEvent(false);
 readonly Thread thread;
 volatile bool disposed;volatile string engineError;
 Exception initError;bool acquired,deviceLost,paused,opened;
 IntPtr swap;IMFMediaEngine engine;Notify notify;PresentFn present;
 int width,height;uint videoW,videoH;long lastPts=long.MinValue;
 TaskCompletionSource<bool> opening;Stopwatch openClock;
 public event Action<string> Broke; // raised on the render thread

 public MfVideoPlayer(IntPtr host,int width,int height){
  this.host=host;this.width=Math.Max(1,width);this.height=Math.Max(1,height);
  thread=new Thread(Run){IsBackground=true,Name="AWall MF"};thread.SetApartmentState(ApartmentState.MTA);thread.Start();
 }

 void Post(Action job){jobs.Enqueue(job);wake.Set();}
 Task<T> Call<T>(Func<T> work){
  var tcs=new TaskCompletionSource<T>();
  if(disposed){tcs.SetException(new ObjectDisposedException("MfVideoPlayer"));return tcs.Task;}
  Post(delegate{try{if(engine==null)throw initError??new ObjectDisposedException("MfVideoPlayer");tcs.SetResult(work());}catch(Exception e){tcs.TrySetException(e);}});
  return tcs.Task;
 }
 void EngineError(string message){engineError=message;wake.Set();}

 // Completes when the first frame of `file` is on screen.
 public Task Open(string file){
  var tcs=new TaskCompletionSource<bool>();
  if(!File.Exists(file)){tcs.SetException(new FileNotFoundException("视频文件不存在",file));return tcs.Task;}
  Call<bool>(delegate{
   if(opening!=null)opening.TrySetException(new OperationCanceledException());
   engineError=null;opened=false;lastPts=long.MinValue;videoW=videoH=0;
   Check(engine.SetSource(Path.GetFullPath(file)),"视频源设置");engine.Load();engine.Play();
   opening=tcs;openClock=Stopwatch.StartNew();return true;
  }).ContinueWith(t=>{if(t.IsFaulted)tcs.TrySetException(t.Exception.GetBaseException());},TaskContinuationOptions.ExecuteSynchronously);
  return tcs.Task;
 }
 public void Pause(bool value){Post(delegate{paused=value;if(engine!=null&&opened){if(value)engine.Pause();else engine.Play();}});}
 public void Resize(int w,int h){if(w>0&&h>0)Post(delegate{if(swap!=IntPtr.Zero&&(w!=width||h!=height)&&Fn<ResizeFn>(swap,13)(swap,0,(uint)w,(uint)h,Bgra,0)>=0){width=w;height=h;lastPts=long.MinValue;}});}
 public Task SeekNearEnd(){return Call(delegate{double d=engine.GetDuration();if(d>0.3&&!double.IsInfinity(d)){engine.SetCurrentTime(d-0.2);lastPts=long.MinValue;}return true;});}
 public Task<string> Stats(){
  return Call(delegate{
   double d=engine.GetDuration(),t=engine.GetCurrentTime();
   var data=new Dictionary<string,object>{{"backend","native"},{"paused",paused},{"mediaPaused",engine.IsPaused()},{"time",double.IsNaN(t)?0:t},{"duration",double.IsNaN(d)||double.IsInfinity(d)?0:d},{"width",(int)videoW},{"height",(int)videoH},{"loop",engine.GetLoop()},{"ended",engine.IsEnded()}};
   ReadStatistics(data);
   return new JavaScriptSerializer().Serialize(data);
  });
 }
 [StructLayout(LayoutKind.Explicit,Size=24)]
 struct Statistic {
  [FieldOffset(0)]public ushort Type;
  [FieldOffset(8)]public uint Count;
  [FieldOffset(8)]public float Rate;
 }
 [DllImport("ole32.dll")]static extern int PropVariantClear(ref Statistic value);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)]delegate int ReadStat(IntPtr self,uint id,out Statistic value);
 // Query only on the engine's owner thread. Missing counters stay absent, never zero-filled.
 void ReadStatistics(Dictionary<string,object> data){
  var iid=new Guid("83015ead-b1e6-40d0-a98a-37145ffe1ad1");
  IntPtr unknown=Marshal.GetIUnknownForObject(engine),ext=IntPtr.Zero;
  try{
   if(Marshal.QueryInterface(unknown,ref iid,out ext)<0)return;
   var read=Fn<ReadStat>(ext,46); // IMFMediaEngineEx.GetStatistics after SetSourceFromByteStream
   foreach(uint id in new uint[]{0,1,4}){
    Statistic value;
    if(read(ext,id,out value)<0)continue;
    try{
     if(id==4&&value.Type==4&&value.Rate>=0&&!float.IsInfinity(value.Rate))data["fps"]=value.Rate;
     else if(id<2&&value.Type==19)data[id==0?"rendered":"dropped"]=value.Count;
    }finally{PropVariantClear(ref value);}
   }
  }finally{if(ext!=IntPtr.Zero)Marshal.Release(ext);Marshal.Release(unknown);}
 }

 void Run(){
  try{Init();}catch(Exception e){initError=e;}
  while(!disposed){
   Action job;while(jobs.TryDequeue(out job))job();
   if(disposed)break;
   if(opening!=null){
    string error=engineError;
    if(error!=null||openClock.ElapsedMilliseconds>15000){opening.TrySetException(new InvalidOperationException(error??"原生视频首帧输出超时"));opening=null;}
   }else if(opened&&engineError!=null){Fail(engineError);engineError=null;}
   if(engine==null||deviceLost||(paused&&opening==null)||(!opened&&opening==null)){wake.WaitOne(250);continue;}
   var frame=Stopwatch.StartNew();
   if(DwmFlush()!=0||frame.ElapsedMilliseconds<2)wake.WaitOne(10);
   try{Render();}catch(Exception e){Fail("视频渲染线程异常："+e.Message);}
  }
  if(opening!=null)opening.TrySetException(new ObjectDisposedException("MfVideoPlayer"));
  Shutdown();
 }

 void Init(){
  Acquire();acquired=true;
  var desc=new SwapDesc(){W=(uint)width,H=(uint)height,Format=Bgra,SampleCount=1,Usage=0x20,Buffers=2,Window=host,Windowed=1,Effect=3}; // FLIP_SEQUENTIAL
  var create=Fn<CreateSwapFn>(sFactory,10);
  if(create(sFactory,sDevice,ref desc,out swap)<0){desc.Effect=0;Check(create(sFactory,sDevice,ref desc,out swap),"DXGI SwapChain 创建");}
  present=Fn<PresentFn>(swap,8);
  IMFAttributes attrs;Check(MFCreateAttributes(out attrs,3),"MFCreateAttributes");
  try{
   notify=new Notify(this);
   var key=new Guid(0xc60381b8,0x83a4,0x41f8,0xa3,0xd0,0xde,0x05,0x07,0x68,0x49,0xa9);Check(attrs.SetUnknown(ref key,notify),"MF 回调设置");
   key=new Guid("065702da-1094-486d-8617-ee7cc4ee4648");Check(attrs.SetUnknown(ref key,sManager),"MF DXGI 设置");
   key=new Guid("5066893c-8cf9-42bc-8b8a-472212e52726");Check(attrs.SetUINT32(ref key,Bgra),"MF 输出格式设置");
   var clsid=new Guid("b44392da-499b-446b-a4cb-005fead0e6d5");var iid=new Guid("4d645ace-26aa-4688-9be1-df3516990b93");object factory;
   Check(CoCreateInstance(ref clsid,IntPtr.Zero,1,ref iid,out factory),"MediaEngineClassFactory 创建");
   try{IntPtr pAttrs=Marshal.GetIUnknownForObject(attrs);try{Check(((IMFMediaEngineClassFactory)factory).CreateInstance(0x4,pAttrs,out engine),"IMFMediaEngine 创建");}finally{Marshal.Release(pAttrs);}} // FORCEMUTE
   finally{Marshal.ReleaseComObject(factory);}
  }finally{Marshal.ReleaseComObject(attrs);}
  engine.SetMuted(true);engine.SetLoop(true);engine.SetAutoPlay(true);
 }

 NRect Crop(){
  var r=new NRect(){R=1,B=1};
  if(videoW==0||videoH==0)return r;
  double v=(double)videoW/videoH,t=(double)width/height;
  if(v>t){float pad=(float)(1-t/v)/2;r.L=pad;r.R=1-pad;}else if(v<t){float pad=(float)(1-v/t)/2;r.T=pad;r.B=1-pad;}
  return r;
 }
 // Copies the current frame (scaled to cover the window) into the back buffer.
 bool Transfer(IntPtr target){
  if(videoW==0)engine.GetNativeVideoSize(out videoW,out videoH);
  var src=Crop();var dst=new IRect(){R=width,B=height};uint black=0xFF000000;
  int hr=engine.TransferVideoFrame(target,ref src,ref dst,ref black);
  if(hr==DeviceRemoved||hr==DeviceReset){deviceLost=true;Fail("显卡设备已重置，需要恢复视频播放器。");}
  return hr>=0;
 }
 void Render(){
  long pts;
  if(engine.OnVideoStreamTick(out pts)!=0||pts==lastPts)return;
  lastPts=pts;
  IntPtr back;if(Fn<UIntGuidOutFn>(swap,9)(swap,0,ref TextureIid,out back)<0)return;
  bool ok;try{ok=Transfer(back);}finally{Marshal.Release(back);}
  if(!ok)return;
  int hr=present(swap,0,0);
  if(hr==DeviceRemoved||hr==DeviceReset){deviceLost=true;Fail("显卡设备已重置，需要恢复视频播放器。");return;}
  if(opening!=null){opened=true;var done=opening;opening=null;if(paused)engine.Pause();done.TrySetResult(true);}
 }
 void Fail(string message){var e=Broke;if(e!=null&&!disposed)e(message);}

 // Current frame read back to system memory (lock-screen snapshot, previews, tests).
 public Task<Bitmap> CaptureFrame(){
  return Call(delegate{
   IntPtr back=IntPtr.Zero,staging=IntPtr.Zero;
   try{
    Check(Fn<UIntGuidOutFn>(swap,9)(swap,0,ref TextureIid,out back),"获取视频帧缓冲");Transfer(back);
    var desc=new TexDesc(){W=(uint)width,H=(uint)height,Mips=1,Array=1,Format=Bgra,SampleCount=1,Usage=3,Cpu=0x20000};
    Check(Fn<CreateTexFn>(sDevice,5)(sDevice,ref desc,IntPtr.Zero,out staging),"创建截帧纹理");
    Fn<CopyResFn>(sContext,47)(sContext,staging,back);
    Mapped map;Check(Fn<MapFn>(sContext,14)(sContext,staging,0,1,0,out map),"读取截帧纹理");
    try{
     var bmp=new Bitmap(width,height,PixelFormat.Format32bppRgb);
     var data=bmp.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
     try{for(int y=0;y<height;y++)Copy(data.Scan0+y*data.Stride,map.Data+(int)(y*map.RowPitch),(UIntPtr)(uint)(width*4));}finally{bmp.UnlockBits(data);}
     return bmp;
    }finally{Fn<ResFn>(sContext,15)(sContext,staging,0);}
   }finally{if(staging!=IntPtr.Zero)Marshal.Release(staging);if(back!=IntPtr.Zero)Marshal.Release(back);}
  });
 }

 void Shutdown(){
  if(engine!=null){try{engine.Shutdown();}catch{}try{Marshal.ReleaseComObject(engine);}catch{}engine=null;}
  if(swap!=IntPtr.Zero){Marshal.Release(swap);swap=IntPtr.Zero;}
  if(acquired){acquired=false;Release(deviceLost);}
  notify=null;
 }

 public void Dispose(){
  if(disposed)return;disposed=true;Broke=null;wake.Set();
  if(Thread.CurrentThread!=thread)thread.Join(2000);
 }
}
}
