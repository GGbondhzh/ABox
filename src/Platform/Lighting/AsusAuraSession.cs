using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace AWall {
// Aura SDK v3.1 COM automation. Only use motherboard and motherboard-strip
// device types. A scan checks registration without taking SDK ownership.
internal sealed class AsusAuraSession:ILightControl {
 internal static readonly string[] Zones={"主板与灯带","主板","主板灯带"};
 const string ProgId="aura.sdk.1";
 const uint Motherboard=0x10000,Strip=0x11000;
 sealed class Device {
  public int Zone;
  public object Com;
  public readonly List<object> Leds=new List<object>();
 }
 readonly List<Device> targets=new List<Device>();
 readonly List<object> owned=new List<object>();
 readonly Stopwatch elapsed=new Stopwatch();
 readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
 readonly Action<string> error;
 object sdk;
 LightEffect[] applied=new LightEffect[2];
 public bool Enabled{get;private set;}
 public bool Suspended{get;private set;}
 public bool NeedsRecovery{get;private set;}
 internal static void Detect(){
  ControlBoard.RequireCurrent();
  if(!ControlBoard.Current.Asus||Type.GetTypeFromProgID(ProgId,false)==null)
   throw new NotSupportedException("未找到 ASUS Aura SDK，请安装带 Lighting Service 和主板 HAL 的 Armoury Crate。");
 }
 internal AsusAuraSession(Action<string> onError){
  error=onError;
  timer.Tick+=delegate{
   try{Render(true);}
   catch(Exception e){timer.Stop();NeedsRecovery=true;error("Aura 输出中断，请停用灯控。"+e.GetBaseException().Message);}
  };
 }
 public void Enable(){Enabled=true;}
 object Keep(object value){
  if(value==null||!Marshal.IsComObject(value))throw new InvalidOperationException("Aura 未返回有效设备。");
  owned.Add(value);return value;
 }
 void Acquire(){
  if(sdk!=null)return;
  if(!ControlBoard.Current.Asus)throw new NotSupportedException("仅在华硕主板上使用 Aura。");
  try{
   sdk=Keep(Activator.CreateInstance(Type.GetTypeFromProgID(ProgId,true)));
   ((dynamic)sdk).SwitchMode();
   foreach(uint kind in new[]{Motherboard,Strip}){
    var collection=(IEnumerable)Keep((object)((dynamic)sdk).Enumerate(kind));
    foreach(object item in collection){
     var target=new Device{Zone=kind==Motherboard?1:2,Com=Keep(item)};
     if((uint)((dynamic)item).Type!=kind)continue;
     var lights=(IEnumerable)Keep((object)((dynamic)item).Lights);
     foreach(object led in lights)target.Leds.Add(Keep(led));
     if(target.Leds.Count>0)targets.Add(target);
    }
   }
   if(targets.Count==0)throw new InvalidOperationException("Aura 没有返回主板或主板灯带，请检查同步设置。");
   elapsed.Restart();
  }catch{Release();throw;}
 }
 public void Apply(int zone,int mode,int color,int brightness){
  var effect=new LightEffect{Mode=mode,Color=color,Level=brightness};
  if(zone<0||zone>2||!effect.Valid)throw new ArgumentException("无效的 Aura 灯区或颜色。");
  var next=(LightEffect[])applied.Clone();
  for(int i=0;i<2;i++)if(zone==0||zone==i+1)next[i]=effect;
  Set(next,zone);
 }
 public void ApplySaved(LightEffect[] effects,int requiredZone=0){
  if(effects==null||effects.Length<2)throw new InvalidOperationException("缺少 Aura 灯效。");
  Set(new[]{effects[0],effects[1]},requiredZone);
 }
 void Set(LightEffect[] effects,int zone){
  if(!Enabled||Suspended||NeedsRecovery||effects.Any(e=>e!=null&&!e.Valid))
   throw new InvalidOperationException("请先启用或恢复 Aura 灯控。");
  Acquire();
  if(!targets.Any(d=>(zone==0||zone==d.Zone)&&effects[d.Zone-1]!=null))
   throw new InvalidOperationException("Aura 未报告所选灯区。");
  applied=effects;
  Render(false);
 }
 void Render(bool animatedOnly){
  try{
   double pulse=.6+.4*Math.Cos(elapsed.Elapsed.TotalSeconds*Math.PI/1.6);
   foreach(var target in targets){
    var e=applied[target.Zone-1];
    if(e==null||(animatedOnly&&e.Mode!=4))continue;
    int color=Suspended||e.Mode==0?0:e.Color;
    double scale=Suspended?0:(e.Level/5.0)*(e.Mode==4?pulse:1);
    // Named channels avoid the different packed color orders used by Aura APIs.
    byte r=(byte)Math.Round((color>>16)*scale),g=(byte)Math.Round(((color>>8)&255)*scale),
         b=(byte)Math.Round((color&255)*scale);
    foreach(dynamic led in target.Leds){led.Red=r;led.Green=g;led.Blue=b;}
    ((dynamic)target.Com).Apply();
   }
   timer.IsEnabled=!Suspended&&targets.Any(d=>applied[d.Zone-1]!=null&&applied[d.Zone-1].Mode==4);
  }catch{timer.Stop();NeedsRecovery=true;throw;}
 }
 public void Lock(){
  if(!Enabled||Suspended||NeedsRecovery)return;
  Suspended=true;Render(false);
 }
 public void Unlock(){
  if(!Suspended||NeedsRecovery)return;
  Suspended=false;Render(false);
 }
 public void Restore(){Release();}
 public void Release(){
  timer.Stop();elapsed.Reset();
  // IAuraSdk2 offers explicit release. Older automation interfaces release
  // when their final reference is dropped. Never replay a synthetic HID state.
  try{
   if(sdk!=null)try{((dynamic)sdk).ReleaseControl(0u);}
   catch(Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
   catch(COMException ex){
    // DISP_E_MEMBERNOTFOUND / DISP_E_UNKNOWNNAME on older Aura versions.
    if(ex.ErrorCode!=unchecked((int)0x80020003)&&ex.ErrorCode!=unchecked((int)0x80020006))throw;
   }
  }finally{
   for(int i=owned.Count-1;i>=0;i--){
    try{Marshal.ReleaseComObject(owned[i]);}catch(InvalidComObjectException){}
   }
   targets.Clear();owned.Clear();sdk=null;applied=new LightEffect[2];
   Enabled=Suspended=NeedsRecovery=false;
  }
 }
}
}
