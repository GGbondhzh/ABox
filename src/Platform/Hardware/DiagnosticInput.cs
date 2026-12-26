using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AWall {
// Foreground only. Only the mouse usage or the keyboard usage is registered, never both.
internal sealed class DiagnosticInput : IDisposable {
 [StructLayout(LayoutKind.Sequential)]struct Device {public ushort Page,Usage;public uint Flags;public IntPtr Target;}
 [DllImport("user32.dll",SetLastError=true)]static extern bool RegisterRawInputDevices(Device[] devices,uint count,uint size);
 [DllImport("user32.dll")]static extern uint GetRawInputData(IntPtr handle,uint cmd,IntPtr buffer,ref uint size,uint header);
 [DllImport("user32.dll")]static extern uint GetRawInputBuffer(IntPtr buffer,ref uint size,uint header);
 [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetKeyNameText(int scan,StringBuilder name,int max);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint MapVirtualKey(uint code,uint map);
 readonly IntPtr target;
 readonly bool keyboard;
 IntPtr memory;
 const uint Capacity=65536,Header=24; // x64
 public readonly Dictionary<IntPtr,MouseSequence> Mice=new Dictionary<IntPtr,MouseSequence>();
 public readonly Dictionary<IntPtr,KeyState> Keyboards=new Dictionary<IntPtr,KeyState>();
 readonly int limit;
 public DiagnosticInput(IntPtr hwnd,bool keys,int threshold){
  target=hwnd;keyboard=keys;limit=threshold;
  memory=Marshal.AllocHGlobal((int)Capacity);
  if(!Register(false)){
   int error=Marshal.GetLastWin32Error();
   Marshal.FreeHGlobal(memory);memory=IntPtr.Zero;throw new Win32Exception(error);
  }
 }
 bool Register(bool remove){
  var entry=new Device{Page=1,Usage=(ushort)(keyboard?6:2),Flags=remove?1u:0x2000u,Target=remove?IntPtr.Zero:target};
  return RegisterRawInputDevices(new[]{entry},1,(uint)Marshal.SizeOf(typeof(Device)));
 }
 public void Dispose(){
  if(memory==IntPtr.Zero)return;
  Register(true);Marshal.FreeHGlobal(memory);memory=IntPtr.Zero;
  foreach(var state in Keyboards.Values)state.Held.Clear();
 }
 public void Message(int message,IntPtr w,IntPtr l){
  if(memory==IntPtr.Zero)return;
  if(message==0xFE){Mice.Remove(l);Keyboards.Remove(l);return;} // WM_INPUT_DEVICE_CHANGE
  if(message!=0xFF||w!=IntPtr.Zero||GetForegroundWindow()!=target)return;
  uint size=Capacity;
  uint bytes=GetRawInputData(l,0x10000003,memory,ref size,Header);
  if(bytes>=Header&&bytes<=Capacity)Read(memory,(int)bytes,Stopwatch.GetTimestamp());
  // WM_INPUT already dequeued above. Drain queued mouse packets separately, once per dispatch.
  if(keyboard)return;
  size=Capacity;
  uint count=GetRawInputBuffer(memory,ref size,Header);
  if(count==0||count==uint.MaxValue)return;
  long tick=Stopwatch.GetTimestamp();int cursor=0;
  for(uint i=0;i<count&&cursor+Header<=Capacity;i++){
   IntPtr block=IntPtr.Add(memory,cursor);
   int length=Marshal.ReadInt32(block,4);
   if(length<Header||length>Capacity-cursor)break;
   Read(block,length,tick);
   cursor+=(length+7)&~7;
  }
 }
 void Read(IntPtr p,int length,long tick){
  int kind=Marshal.ReadInt32(p);
  IntPtr id=Marshal.ReadIntPtr(p,8);
  if(Marshal.ReadIntPtr(p,16)!=IntPtr.Zero)return;
  IntPtr data=IntPtr.Add(p,(int)Header);
  if(kind==1&&keyboard&&length>=Header+16){
   int scan=(ushort)Marshal.ReadInt16(data);
   int flags=(ushort)Marshal.ReadInt16(data,2),vk=(ushort)Marshal.ReadInt16(data,6);
   if(vk==255||scan==255)return;
   if(scan==0)scan=(int)(MapVirtualKey((uint)vk,4)&255);
   int key=KeyState.Code(scan,flags,vk);
   if(key==0)return;
   KeyState state;if(!Keyboards.TryGetValue(id,out state))Keyboards.Add(id,state=new KeyState());
   state.Update(key,(flags&1)==0,vk==0x13);
  }
  if(kind==0&&!keyboard&&length>=Header+24){
   MouseSequence state;if(!Mice.TryGetValue(id,out state))Mice.Add(id,state=new MouseSequence(Stopwatch.Frequency,limit));
   state.Add(tick,Marshal.ReadInt32(data,12),Marshal.ReadInt32(data,16),(ushort)Marshal.ReadInt16(data,4));
  }
 }
 public static string Name(int key){
  switch(key){
   case 0x245:return "Pause";case 0x137:return "PrtSc";
   case 0x1D:return "左 Ctrl";case 0x11D:return "右 Ctrl";case 0x2A:return "左 Shift";case 0x36:return "右 Shift";
   case 0x38:return "左 Alt";case 0x138:return "右 Alt";case 0x11C:return "小键盘 Enter";
   case 0x145:return "Num";case 0x15B:return "左 Win";case 0x15C:return "右 Win";
  }
  var name=new StringBuilder(64);
  return GetKeyNameText((key&0x1ff)<<16,name,name.Capacity)>0?name.ToString():"0x"+key.ToString("X");
 }
}
internal sealed class KeyState {
 public readonly HashSet<int> Held=new HashSet<int>(),Seen=new HashSet<int>();
 public int Max,Repeats;
 public static int Code(int scan,int flags,int vk){
  if(vk==0x13)return 0x245; // E1 Pause has no reliable key-up
  if(vk==0x2C)return 0x137;
  if(vk==0x90)return 0x145;
  if(scan==0||((flags&2)!=0&&(scan==0x2A||scan==0x36)))return 0; // synthetic Shift
  return scan|((flags&2)!=0?0x100:(flags&4)!=0?0x200:0);
 }
 public void Update(int key,bool down,bool momentary){
  if(!down){Held.Remove(key);return;}
  Seen.Add(key);
  if(!Held.Add(key))Repeats++;
  Max=Math.Max(Max,Held.Count);
  if(momentary)Held.Remove(key);
 }
}
internal sealed class MouseSequence {
 internal struct Event {
  public long Tick;
  public int X,Y,Flags;
  public double? Hz;
  public string Edges;
 }
 public readonly Queue<Event> Events=new Queue<Event>();
 public readonly Queue<double> Intervals=new Queue<double>();
 readonly long frequency;
 readonly int threshold;
 readonly bool[] down=new bool[5];
 readonly long?[] released=new long?[5];
 static readonly string[] Names={"左","右","中","侧 1","侧 2"};
 long first,last,same;
 public long Count,Candidates;
 public int Segment;
 public string LastClick;
 public MouseSequence(long hz,int ms){frequency=hz;threshold=ms;}
 public double? Rate {get{return last>first?(Count-1)*(double)frequency/(last-first):(double?)null;}}
 public double SamePercent {get{return Count>1?100.0*same/(Count-1):0;}}
 public void Add(long tick,int x,int y,int flags){
  var packet=new Event{Tick=tick,X=x,Y=y,Flags=flags};
  if(Count==0||tick-last>frequency||tick<last){
   first=tick;Segment++;Count=same=0;
   Array.Clear(released,0,5);Array.Clear(down,0,5);
   Intervals.Clear();Events.Clear();
  }else if(tick==last)same++;
  else{
   double dt=(tick-last)*1000.0/frequency;
   packet.Hz=1000/dt;
   Intervals.Enqueue(dt);if(Intervals.Count>8192)Intervals.Dequeue();
  }
  Count++;last=tick;
  for(int i=0;i<5;i++){
   if((flags&(1<<(i*2)))!=0&&!down[i]){
    down[i]=true;packet.Edges+=Names[i]+"↓";
    if(released[i].HasValue){
     double delta=(tick-released[i].Value)*1000.0/frequency;
     packet.Edges+=" "+delta.ToString("0.###")+" ms";
     if(delta<threshold){packet.Edges+=" 候选";Candidates++;}
     LastClick=packet.Edges;
    }
   }
   if((flags&(2<<(i*2)))!=0&&down[i]){down[i]=false;released[i]=tick;packet.Edges+=Names[i]+"↑";}
  }
  Events.Enqueue(packet);if(Events.Count>256)Events.Dequeue();
 }
 public string Summary(){
  double[] values=Intervals.OrderBy(x=>x).ToArray();
  string times="未知";
  if(values.Length>0){
   int n=values.Length;
   times=((values[n/2]+values[(n-1)/2])/2).ToString("0.###")+" / "+values[(int)Math.Ceiling(n*0.95)-1].ToString("0.###")+" ms";
  }
  return "第 "+Segment+" 段   ·   "+Count+" 包   ·   "+(Rate.HasValue?Rate.Value.ToString("0.#"):"—")+" 次/秒   ·   同刻 "+SamePercent.ToString("0.#")+"%"+
   "\r\n间隔中位数 / P95   "+times+"   ·   短间隔候选 "+Candidates+"   ·   最近 "+(LastClick??"—");
 }
}
}
