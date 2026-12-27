namespace AWall {
using System;
using System.IO;
using System.Linq;
using System.Text;

internal interface IUsbLightPort:IDisposable {
 int ProductId{get;}
 bool IsAura{get;}
 void Open();
 void Send(byte[] report);
 byte[] Receive();
}

// Only the normal operating profile. Never issue shutdown-profile, firmware,
// calibration, KeepLedSetting or Windows Dynamic Lighting configuration commands.
internal sealed class UsbLightSession:ILightControl {
 internal static readonly string[] AuraZones={"全部接口","主板 / RGB","ARGB 1","ARGB 2","ARGB 3"};
 internal static readonly string[] FusionZones={"全部接口","LED 1","LED 2","LED 3","LED 4","LED 5","LED 6","LED 7","LED 8"};
 readonly IUsbLightPort port;
 readonly LightEffect[] applied;
 readonly int[] channels=new int[4];
 int fixedCount,available;
 public bool Enabled{get;private set;}
 public bool Suspended{get;private set;}
 public bool NeedsRecovery{get;private set;}
 internal int AvailableMask{get{return available;}}
 internal UsbLightSession(IUsbLightPort transport){
  port=transport;
  applied=new LightEffect[port.IsAura?4:8];
 }
 public void Enable(){Enabled=true;}
 static byte[] Aura(int command){var r=new byte[65];r[0]=0xEC;r[1]=(byte)command;return r;}
 static byte[] Fusion(int command){var r=new byte[64];r[0]=0xCC;r[1]=(byte)command;return r;}
 static void Require(bool ok){
  if(!ok)throw new InvalidDataException("灯光控制器回复或灯区布局不受支持，已停止直控。");
 }
 byte[] QueryAura(int cmd,int response){
  port.Send(Aura(cmd));
  var data=port.Receive();
  Require(data!=null&&data.Length==65&&data[0]==0xEC&&data[1]==response);
  return data;
 }
 // Firmware revisions can exchange the indices of fixed and ARGB channels.
 // Select by the controller's own channel descriptions, never by PID alone.
 int IdentifyAura(){
  var firmware=Encoding.ASCII.GetString(QueryAura(0x82,2),2,16);
  Require(firmware.StartsWith("AULA",StringComparison.Ordinal)||firmware.StartsWith("AURA",StringComparison.Ordinal));
  var config=QueryAura(0xB0,0x30);
  int headers=config[6];
  fixedCount=config[31];
  Require(headers<=3&&fixedCount+headers>0&&fixedCount+headers<=16);
  int expected=((1<<headers)-1)<<1;
  if(fixedCount>0)expected|=1;
  int found=0;
  for(int index=0;index<16;index++){
   var select=Aura(0x31);select[2]=(byte)index;port.Send(select);
   var reply=QueryAura(0xB1,0x31);
   Require(reply[2]==index);
   int type=reply[3]&0xF0,number=reply[3]&15;
   if(reply[3]==0)break;
   if(type==0x10&&fixedCount>0){
    channels[0]|=1<<index;found|=1;
   }else{
    Require(type==0x20&&number<headers&&channels[number+1]==0);
    channels[number+1]=1<<index;found|=2<<number;
   }
   if(found==expected&&index+1>=headers+fixedCount)break;
  }
  Require(found==expected);
  return found;
 }
 int IdentifyFusion(){
  port.Send(Fusion(0x60));
  var info=port.Receive();
  Require(info!=null&&info.Length==64&&info[1]==1&&(info[0]==0xCC||(port.ProductId==0x8297&&info[0]==0)));
  var name=Encoding.ASCII.GetString(info,12,28).Split('\0')[0];
  bool known=port.ProductId==0x5702?
   (name.StartsWith("IT5702-",StringComparison.Ordinal)||name.StartsWith("IT5701-",StringComparison.Ordinal)):
   port.ProductId==0x8297&&name.StartsWith("IT8297",StringComparison.Ordinal);
  Require(known&&(name.Contains("-GIGABYTE")||name.Contains("-GB")));
  return 0xFF;
 }
 void Connect(){
  if(available!=0)return;
  // Called only after the user begins the trial or resumes a confirmed session.
  port.Open();
  available=port.IsAura?IdentifyAura():IdentifyFusion();
 }
 public void Apply(int zone,int mode,int color,int brightness){
  var effect=new LightEffect{Mode=mode,Color=color,Level=brightness};
  var effects=new LightEffect[applied.Length];
  for(int i=0;i<effects.Length;i++)if(zone==0||zone==i+1)effects[i]=effect;
  ApplySaved(effects,zone);
 }
 public void ApplySaved(LightEffect[] effects,int requiredZone=0){
  if(!Enabled||Suspended||NeedsRecovery)throw new InvalidOperationException("请重新启用 USB 灯光控制。");
  if(effects==null||effects.Length!=applied.Length||effects.Any(e=>e!=null&&!e.Valid)||
     requiredZone<0||requiredZone>applied.Length||(requiredZone!=0&&effects[requiredZone-1]==null))
   throw new ArgumentException("无效的 USB 灯区或灯效。");
  try{Connect();}catch{Release();throw;}
  if(requiredZone!=0&&(available&(1<<(requiredZone-1)))==0)throw new InvalidOperationException("控制器未报告所选灯区。");
  Render(effects,false);
  for(int i=0;i<applied.Length;i++)if(effects[i]!=null&&(available&(1<<i))!=0)applied[i]=effects[i];
 }
 void Render(LightEffect[] effects,bool dark){
  int mask=0;
  try{
   for(int i=0;i<effects.Length;i++){
    var e=effects[i];
    if(e==null||(available&(1<<i))==0)continue;
    bool off=dark||e.Mode==0;
    int color=off?0:e.Color;
    int mode=!off&&e.Mode==4?2:1;
    if(port.IsAura)SendAura(i,mode,color,e.Level);
    else SendFusion(i,mode,color,off?0:e.Level);
    mask|=1<<i;
   }
   if(mask==0)throw new InvalidOperationException("没有匹配的 USB 灯区。");
   var commit=port.IsAura?Aura(0x3F):Fusion(0x28);
   commit[2]=port.IsAura?(byte)0x55:(byte)mask;
   port.Send(commit);
  }catch{NeedsRecovery=true;throw;}
 }
 // ASUS effect selection is per controller channel. The color mask instead
 // addresses fixed LEDs first, followed by one color slot per ARGB header.
 void SendAura(int zone,int mode,int color,int level){
  for(int i=0;i<16;i++)if((channels[zone]&(1<<i))!=0){
   var effect=Aura(0x35);effect[2]=(byte)i;effect[5]=(byte)mode;port.Send(effect);
  }
  int start=zone==0?0:fixedCount+zone-1,count=zone==0?fixedCount:1;
  int mask=((1<<count)-1)<<start;
  var rgb=Aura(0x36);rgb[2]=(byte)(mask>>8);rgb[3]=(byte)mask;
  for(int i=start;i<start+count;i++)
   for(int j=0;j<3;j++)rgb[5+3*i+j]=(byte)((((color>>(16-8*j))&255)*level+2)/5);
  port.Send(rgb);
 }
 void SendFusion(int zone,int mode,int color,int level){
  var r=Fusion(0x20+zone);
  r[2]=(byte)(1<<zone);r[11]=(byte)mode;r[12]=(byte)(level*18);
  r[14]=(byte)color;r[15]=(byte)(color>>8);r[16]=(byte)(color>>16);
  if(mode==2){
   // Rise and fall 1200 ms each, then pause for 500 ms.
   r[22]=r[24]=0xB0;r[23]=r[25]=4;r[26]=0xF4;r[27]=1;r[31]=1;
  }
  port.Send(r);
 }
 public void Lock(){
  if(!Enabled||Suspended||NeedsRecovery)return;
  Render(applied,true);Suspended=true;
 }
 public void Unlock(){
  if(!Suspended||NeedsRecovery)return;
  Render(applied,false);Suspended=false;
 }
 // Neither protocol provides a reliable snapshot of the original lighting.
 public void Restore(){Release();}
 public void Release(){
  try{port.Dispose();}finally{
   Enabled=Suspended=NeedsRecovery=false;available=fixedCount=0;
   Array.Clear(channels,0,channels.Length);Array.Clear(applied,0,applied.Length);
  }
 }
}
}
