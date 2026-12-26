using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace AWall {
// Shared-mode WASAPI only, on the selected endpoint. Never set master, session or endpoint volume.
internal static class StereoProbe {
 [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]class Enumerator {}
 [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IDevices {
  void EnumAudioEndpoints(int flow,uint mask,out ICollection endpoints);
  void Skip();
  void GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out IEndpoint endpoint);
 }
 [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface ICollection {
  void GetCount(out uint count);
  void Item(uint index,out IEndpoint endpoint);
 }
 [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IEndpoint {
  void Activate(ref Guid iid,uint context,IntPtr arguments,[MarshalAs(UnmanagedType.IUnknown)]out object instance);
  void OpenPropertyStore(uint access,out IProperties store);
  void GetId([MarshalAs(UnmanagedType.LPWStr)]out string id);
 }
 [StructLayout(LayoutKind.Sequential)]struct PropertyKey {public Guid Format;public uint Id;}
 [StructLayout(LayoutKind.Explicit,Size=24)]struct PropertyValue {
  [FieldOffset(0)]public ushort Type;
  [FieldOffset(8)]public IntPtr Text;
 }
 [DllImport("ole32.dll")]static extern int PropVariantClear(ref PropertyValue value);
 [ComImport,Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IProperties {void Skip();void Skip2();void GetValue(ref PropertyKey key,out PropertyValue value);}
 [ComImport,Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IClient {
  void Initialize(int shared,uint flags,long duration,long period,IntPtr format,IntPtr session);
  void GetBufferSize(out uint size);
  void Skip1();
  void GetCurrentPadding(out uint padding);
  void Skip2();
  void GetMixFormat(out IntPtr format);
  void Skip3();void Start();void Stop();void Reset();void Skip4();
  void GetService(ref Guid id,[MarshalAs(UnmanagedType.IUnknown)]out object result);
 }
 [ComImport,Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IRenderer {void GetBuffer(uint frames,out IntPtr buffer);void ReleaseBuffer(uint frames,uint flags);}
 internal sealed class Endpoint {
  public string Id,Name,Reason;
  public int Channels,Rate;
  public override string ToString(){return Name+" · "+Channels+" 声道 · "+Rate+" Hz";}
 }
 static void Release(object value){if(value!=null)Marshal.ReleaseComObject(value);}
 static string Name(IEndpoint device){
  IProperties props;device.OpenPropertyStore(0,out props);
  try{
   var key=new PropertyKey{Format=new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),Id=14};
   PropertyValue value;props.GetValue(ref key,out value);
   try{return value.Type==31?Marshal.PtrToStringUni(value.Text):"音频输出";}
   finally{PropVariantClear(ref value);}
  }finally{Release(props);}
 }
 static void Visit(IEndpoint device,Endpoint endpoint,Action<IClient,IntPtr> play){
  object obj;var id=typeof(IClient).GUID;device.Activate(ref id,23,IntPtr.Zero,out obj);
  IntPtr mix=IntPtr.Zero;
  try{
   var client=(IClient)obj;
   client.GetMixFormat(out mix);
   int kind=(ushort)Marshal.ReadInt16(mix),channels=(ushort)Marshal.ReadInt16(mix,2);
   endpoint.Rate=Marshal.ReadInt32(mix,4);endpoint.Channels=channels;
   bool floating=kind==3;int mask=channels==2?3:0;
   if(kind==65534&&Marshal.ReadInt16(mix,16)>=22){
    mask=Marshal.ReadInt32(mix,20);
    floating=(Guid)Marshal.PtrToStructure(IntPtr.Add(mix,24),typeof(Guid))==new Guid("00000003-0000-0010-8000-00aa00389b71");
   }
   if(channels<2||(mask&3)!=3)endpoint.Reason="该设备缺少左、右前置声道，无法判断声道方向。";
   else if(channels>32||endpoint.Rate<8000||endpoint.Rate>384000||!floating||Marshal.ReadInt16(mix,14)!=32||Marshal.ReadInt16(mix,12)!=4*channels)
    endpoint.Reason="仅支持 32 位浮点共享混音格式。";
   else if(play!=null)play(client,mix);
  }finally{if(mix!=IntPtr.Zero)Marshal.FreeCoTaskMem(mix);Release(obj);}
 }
 public static Endpoint[] Enumerate(){
  var list=new List<Endpoint>();
  var devices=(IDevices)new Enumerator();ICollection all=null;
  try{
   devices.EnumAudioEndpoints(0,1,out all);
   uint count;all.GetCount(out count);
   for(uint i=0;i<count;i++){
    IEndpoint device=null;
    try{
     all.Item(i,out device);
     string id;device.GetId(out id);
     var output=new Endpoint{Id=id,Name=Name(device)};
     list.Add(output);
     try{Visit(device,output,null);}catch(COMException ex){output.Reason="混音格式不可用 · "+ex.Message;}
    }catch(COMException){}finally{Release(device);}
   }
   return list.ToArray();
  }finally{Release(all);Release(devices);}
 }
 internal static float[] Tone(int rate,int channels,int side){
  if(channels<2||channels>32||side<0||side>1||rate<8000||rate>384000)throw new ArgumentOutOfRangeException();
  int frames=rate/2;
  var samples=new float[channels*frames];
  for(int i=0;i<frames;i++){
   double gain=Math.Min(1,Math.Min(i,frames-1-i)*40.0/rate);
   samples[i*channels+side]=(float)(0.045*gain*Math.Sin(2*Math.PI*440*i/rate));
  }
  return samples;
 }
 public static void Play(string key,int side,CancellationToken cancel){
  var devices=(IDevices)new Enumerator();IEndpoint device=null;
  try{
   cancel.ThrowIfCancellationRequested();
   devices.GetDevice(key,out device);
   var output=new Endpoint();
   Visit(device,output,delegate(IClient client,IntPtr format){
    var tone=Tone(output.Rate,output.Channels,side);
    var id=typeof(IRenderer).GUID;
    client.Initialize(0,0,1000000,0,format,IntPtr.Zero);
    uint capacity;client.GetBufferSize(out capacity);
    if(capacity==0)throw new InvalidOperationException("音频缓冲区不可用。");
    object service;client.GetService(ref id,out service);
    bool started=false;
    try{
     var renderer=(IRenderer)service;
     int offset=0;
     var clock=System.Diagnostics.Stopwatch.StartNew();
     while(true){
      cancel.ThrowIfCancellationRequested();
      if(clock.ElapsedMilliseconds>2500)throw new TimeoutException("音频设备超时。");
      uint padding;client.GetCurrentPadding(out padding);
      if(offset==tone.Length&&padding==0)break;
      uint frames=Math.Min(capacity-padding,(uint)((tone.Length-offset)/output.Channels));
      if(frames>0){
       int count=(int)frames*output.Channels;
       IntPtr data;renderer.GetBuffer(frames,out data);
       Marshal.Copy(tone,offset,data,count);
       renderer.ReleaseBuffer(frames,0);offset+=count;
      }
      if(!started){cancel.ThrowIfCancellationRequested();client.Start();started=true;}
      Thread.Sleep(5);
     }
    }finally{try{if(started)client.Stop();}finally{Release(service);}}
   });
   if(output.Reason!=null)throw new InvalidOperationException(output.Reason);
  }finally{Release(device);Release(devices);}
 }
}
}
