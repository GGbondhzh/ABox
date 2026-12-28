using System;
using System.Globalization;
using System.Linq;

namespace AWall {
public partial class MainWindow {
 void RegisterAiHardware(AiActions ai){
  ai.Add("fan_status","查看风扇","查询调速状态、可编辑接口 channel、接线角色、温度、实时转速和曲线。",false,AiFanStatus);
  AiHardwareEdit(ai,"fan_resume","恢复已验证的风扇调速","仅恢复已授权且接线、校准均通过的原接口组。首次启用必须手动完成。",AiFanResume);
  AiHardwareEdit(ai,"fan_profile","切换风扇模式","切换全部接口的静音、均衡、性能或自定义模式。bios 交还控制。未接管时只保存曲线，不会启动调速。",AiFanChange,
   "name:模式:silent|balanced|performance|custom|bios");
  AiHardwareEdit(ai,"fan_curve","调整风扇自定义曲线","先查 fan_status。指定接口 channel 或总览分组 scope，二选一。fans 不含泵，case 是机箱风扇。至少改一点，未填点保持不变，曲线不可下降，泵最低 90%，85°C 固定 100%。",AiFanChange,
   "channel?:单路接口号:1..13","scope?:总览分组:cpu|case|pump|fans|all","p35?:35°C 占空比 %:20..100","p55?:55°C 占空比 %:20..100","p70?:70°C 占空比 %:20..100");

  ai.Add("lighting_status","查看主板灯光","查询灯控授权、灯区编号、各区已保存的灯效和联动设置。",false,AiLightStatus);
  const string zone="zone?:灯区编号（0 为全部）:0..8";
  AiHardwareEdit(ai,"lighting_set","设置主板灯效","灯区默认当前所选。只给 zone 切换编辑目标。常亮 solid，呼吸 breath。启用后手动应用会停止壁纸跟随，未启用只保存预览。",AiLightSet,
   zone,"color?:颜色:color","mode?:灯效:solid|breath","brightness?:亮度档位（每档 20%）:1..5");
  AiHardwareEdit(ai,"lighting_off","关闭所选灯光","关闭指定灯区，保留灯控并停止壁纸跟随。",AiLightOff,"zone:灯区编号（0 为全部）:0..8");
  AiHardwareEdit(ai,"lighting_resume","恢复已验证的灯控","仅恢复上次已验证设备保存的灯效，不套用未应用的预览。",AiLightResume);
  AiHardwareEdit(ai,"lighting_restore","停用并释放灯控","关闭自动恢复并交还整台设备的灯控。仅关灯请使用 lighting_off。",AiLightRestore);
  AiHardwareEdit(ai,"lighting_link","设置灯光联动","跟随壁纸主色只作用于所选灯区。锁屏关灯作用于受控接口，解锁后恢复。",AiLightLink,
   "follow?:跟随壁纸主色:on|off","lock?:锁屏关灯:on|off");
  ai.Add("monitor_status","查看显示器亮度","查询物理显示器编号、亮度百分比和 DDC/CI 支持情况。",false,a=>{
   var items=MonitorControl.Read().Take(32).Select(x=>new{display=x.Display,name=AiMonitorName(x.Name),brightness=x.Brightness,error=x.Error}).ToArray();
   return CommandResult.Success("物理显示器亮度",items);
  });
  ai.Add("monitor_brightness","调整显示器亮度","调整支持 DDC/CI 的显示器，默认第 1 台。",true,a=>commands.Execute("monitor.brightness",a),
   "display?:显示器编号:1..32","value:亮度 %:0..100").Preview=AiMonitorPreview;
 }

 // The chat runner repeats the same preview immediately before applying the approved change.
 void AiHardwareEdit(AiActions ai,string name,string label,string description,Func<CommandArgs,bool,CommandResult> change,params string[] fields){
  ai.Add(name,label,description,true,a=>change(a,true),fields).Preview=a=>{
   CheckAiHardware();
   return change(a,false).Message;
  };
 }
 void CheckAiHardware(){
  if(testMode||boxStopped||exiting||updateState=="updating"||Dispatcher.HasShutdownStarted)
   throw new InvalidOperationException("当前无法修改硬件设置。");
 }
 static string AiMonitorName(string name){
  return new string((name??"").Where(ch=>!Char.IsControl(ch)&&Char.GetUnicodeCategory(ch)!=UnicodeCategory.Format&&ch!='\u2028'&&ch!='\u2029').Take(96).ToArray());
 }
 string AiMonitorPreview(CommandArgs a){
  CheckAiHardware();
  int display=Int32.Parse(a.Get("display")??"1",CultureInfo.InvariantCulture);
  var item=MonitorControl.Read().FirstOrDefault(x=>x.Display==display);
  if(item==null||String.IsNullOrEmpty(item.Device))throw new InvalidOperationException("未找到显示器 "+display+"。");
  if(!item.Brightness.HasValue)throw new InvalidOperationException(item.Error??"请检查 DDC/CI 设置。");
  if(a.Has("device")&&a.Get("device")!=item.Device)throw new InvalidOperationException("显示器布局已变化，请重新确认。");
  // The model cannot supply a device path. Bind the physical-monitor check to our original enumeration.
  a.Set("device",item.Device);
  return "显示器 "+display+" · "+AiMonitorName(item.Name)+"，将立即调整并回读亮度。";
 }

 CommandResult AiFanStatus(CommandArgs a){
  var readings=BoardTelemetry.Read();
  var active=fanClient.Active;
  bool mismatch=fanBoard&&fanLayout.Mismatch(readings.Detail);
  var sample=mismatch?null:readings.Detail;
  return CommandResult.Success("风扇控制与曲线",new{
   state=fanClient.State,running=active!=null,pending=fanClient.Pending,resume=fanSettings.Enabled,profile=fanSettings.Mode,
   supported=fanBoard,verifiedSession=fanSettings.Confirmed,controllerMismatch=mismatch,cpuC=readings.Cpu,boardC=readings.Board,degrees=FanCurve.Degrees,
   ports=!fanBoard?null:fanLayout.Ports.Select(p=>{
    int ch=fanSettings.Role(p);
    var running=active==null?null:active.FirstOrDefault(x=>x.Channel==ch);
    return new{name=p.Name,channel=ch,kind=ch==0?null:FanPort.IsPump(ch)?"pump":FanPort.IsCpu(ch)?"cpu":"case",
     verified=fanSettings.Verified(ch),editable=FanModeSelectable&&!mismatch&&ch>0&&!fanSettings.FixedPump(ch)&&(!fanClient.Busy||running!=null),
     rpm=p.Rpm(sample),duty=p.Duty(sample),target=fanClient.Target(p),floor=fanClient.Floor(p),
     draft=ch==0?null:fanSettings.For(ch).ToString(),active=running==null?null:running.Curve.ToString(),
     skip=running!=null?null:mismatch?"控制器不匹配":fanSettings.Skip(fanLayout,p,sample)};
   }).ToArray()
  });
 }
 static bool AiFanGroup(string scope,int ch){
  switch(scope){
   case "all":return true;
   case "cpu":return FanPort.IsCpu(ch);
   case "case":return FanSettings.Kind(ch)==2;
   case "pump":return FanPort.IsPump(ch);
   case "fans":return !FanPort.IsPump(ch);
   default:return false;
  }
 }
 static FanCurve AiFanPoints(FanCurve source,int channel,CommandArgs a){
  var points=FanCurve.Degrees.Select((t,i)=>a.Get("p"+t)??source[i].ToString(CultureInfo.InvariantCulture));
  var next=FanCurve.Parse(String.Join(",",points));
  if(next==null||next[0]<FanCurve.MinimumFor(channel))
   throw new InvalidOperationException("占空比应随温度持平或上升。风扇最低 20%，水泵最低 90%，85°C 固定全速。");
  return next;
 }
 CommandResult AiFanChange(CommandArgs a,bool apply){
  string name=a.Get("name");
  if(name=="bios"){
   if(!apply)return CommandResult.Success("停止本次调速并关闭自动接管。请在风扇页核对交还状态和转速。");
   return commands.Execute("fan.profile",a);
  }
  if(!fanBoard)throw new InvalidOperationException("此主板仅支持风扇监测。");
  if(!FanModeSelectable||fanDrag!=null||sensorSetupBusy||fanClient.Pending||fanClient.State=="unconfirmed")
   throw new InvalidOperationException("请先在风扇页确认调速状态，等待校准、编辑或交还完成。");
  if(fanLayout.Mismatch(BoardTelemetry.Read().Detail))throw new InvalidOperationException("风扇控制器与当前主板不匹配。");
  var active=fanClient.Active;
  if(fanSettings.Enabled!=(active!=null)||active!=null&&(!fanSettings.Confirmed||FanApproval.Mask(active)!=fanSettings.ResumeMask))
   throw new InvalidOperationException("接管状态与已验证接口不一致，请先在风扇页检查接线、授权和校准。");
  var channels=active!=null?active.Select(x=>x.Channel).ToArray():
   fanLayout.Ports.Select(fanSettings.Role).Where(ch=>ch!=0&&!fanSettings.FixedPump(ch)).ToArray();
  if(channels.Any(ch=>fanLayout.Find(ch)==null||fanSettings.Role(fanLayout.Find(ch))!=ch||fanSettings.FixedPump(ch)))
   throw new InvalidOperationException("接线类型已变化，请先在风扇页核对。");

  // Work on a detached settings copy. Never enroll, calibrate or change a wiring role from chat.
  var next=ControlSettings.Read<FanSettings>(fanSettings.Encode(),fanSettings.Revision);
  if(next.Roles!=fanSettings.Roles||next.VerifiedChannels!=fanSettings.VerifiedChannels||next.ResumeMask!=fanSettings.ResumeMask)
   throw new InvalidOperationException("主板标识或接线状态已变化，请在风扇页重新验证。");
  next.Choose(name??"custom");
  int[] targets=channels;
  bool seed=name==null&&fanSettings.Mode!="custom";
  if(name==null){
   if(a.Has("channel")==a.Has("scope")||!(a.Has("p35")||a.Has("p55")||a.Has("p70")))
    throw new InvalidOperationException("请指定一个接口或总览分组，并给出至少一个温度点的占空比。");
   int selected=Int32.Parse(a.Get("channel")??"0",CultureInfo.InvariantCulture);
   targets=channels.Where(ch=>selected!=0?ch==selected:AiFanGroup(a.Get("scope"),ch)).ToArray();
   next.Selected=selected;
   // Changing one output must not revive a different, previously saved custom curve on the others.
   foreach(int ch in channels){
    if(!targets.Contains(ch)){
     if(seed)next.PortProfiles[ch-1]=fanSettings.Mode;
     continue;
    }
    var curve=AiFanPoints(fanSettings.For(ch),ch,a);
    next.PortProfiles[ch-1]=null;
    next.Custom[ch-1]=curve.ToString();
   }
  }
  if(targets.Length==0)throw new InvalidOperationException("没有匹配的可编辑接口。请核对接口编号、接线类型和当前接管范围。");
  if(!next.Valid||fanSettings.Enabled&&!next.Confirmed)throw new InvalidOperationException("风扇曲线或接管范围无效。");
  string effect=active==null?"仅保存预览，调速需在风扇页手动启用并验证。":"立即下发至已接管接口，保留校准下限。";
  string curves=String.Join("；",targets.GroupBy(ch=>next.For(ch).ToString()).Select(g=>
   String.Join("、",g.Select(ch=>fanLayout.Find(ch).Name))+"  "+g.Key+"%"));
  if(!apply)return CommandResult.Success(effect+(seed?"切换至自定义，按当前预设更新所选接口的草稿，其他接口保持当前曲线。":"")+
   "\n35 / 55 / 70 / 85°C 对应 PWM\n"+curves);
  fanSettings=next;
  UpdateFanDraft(true);
  return CommandResult.Success(fanClient.Running?"曲线已提交，等待调速助手确认。":"曲线预览已更新，未启用风扇控制。");
 }

 CommandResult AiFanResume(CommandArgs a,bool apply){
  if(!fanBoard||FanInUse||fanDrag!=null||sensorSetupBusy||fanClient.State=="unconfirmed")
   throw new InvalidOperationException("请先在风扇页核对接管状态，当前不能恢复调速。");
  var group=fanSettings.Plan(fanLayout,BoardTelemetry.Read().Detail);
  RequireFanRestart(group);
  FanConflict.Check(false);
  string missing=FanClient.Missing();
  if(missing!="")throw new InvalidOperationException(missing);
  if(!apply)return CommandResult.Success("按以下 PWM 曲线恢复调速并开启下次自动接管（35 / 55 / 70 / 85°C）。\n"+
   String.Join("；",group.Select(x=>fanLayout.Find(x.Channel).Name+"  "+x.Curve+"%")));
  EnableFan(automatic:true,verifiedRestart:true);
  if(!FanInUse)return CommandResult.Fail(fanFailure??"未能恢复风扇控制。");
  return CommandResult.Success("已请求恢复风扇调速，请稍后查看接管状态和转速。");
 }
 CommandResult AiLightResume(CommandArgs a,bool apply){
  CheckAiLighting(false);
  if(LightsEnabled||lightReleaseOnly||!lightSettings.Confirmed)
   throw new InvalidOperationException("仅可恢复已停用且完成验证的灯控。请在灯光页检查状态。");
  var saved=lightSettings.Applied;
  if(lightSettings.Follow&&(lightZoneIndex==0?saved.Any(e=>e==null):saved[lightZoneIndex-1]==null))
   throw new InvalidOperationException("壁纸联动目标包含未保存的灯区，请在灯光页手动核对。");
  if(!apply){
   string effects=String.Join("；",saved.Select((e,i)=>e==null?null:LightZones[i+1]+" "+
    (e.Mode==0?"关闭":"#"+e.Color.ToString("X6")+(e.Mode==4?" 呼吸 ":" 常亮 ")+e.Level*20+"%")).Where(x=>x!=null));
   return CommandResult.Success("恢复已保存的灯效并开启自动恢复。"+(UseUsb?"停用后可能保留最后的灯效。":"")+
    (lightSettings.Follow?LightZones[lightZoneIndex]+"将跟随主屏壁纸。":"")+(lightSettings.OnLock?"锁屏时关灯。":"")+"\n"+effects);
  }
  if(!views.ContainsKey("lighting"))views.Add("lighting",PageScroll(BuildLightingPage()));
  EnableLights(automatic:true,verifiedRestart:true);
  if(lightAttempt==null&&!LightsReady)return CommandResult.Fail("未能恢复灯控，请在灯光页检查设备。");
  return CommandResult.Success(LightsReady?"已恢复灯控。":"正在检测设备并恢复已保存的灯效，请稍后查看灯控状态。");
 }
 static object AiLightEffect(LightEffect e){
  return e==null?null:new{mode=e.Mode==0?"off":e.Mode==4?"breath":"solid",color="#"+e.Color.ToString("X6"),brightness=e.Level};
 }
 CommandResult AiLightStatus(CommandArgs a){
  return CommandResult.Success(LightKey==null?"此主板暂不支持灯光控制。":"主板灯控状态",new{
   supported=LightKey!=null,backend=LightBackend,enabled=LightsEnabled,ready=LightsReady,verified=lightSettings.Confirmed,
   resume=lightSettings.Enabled,verifying=lightAttempt!=null,locked=LightsEnabled&&lights.Suspended,recovery=LightsEnabled&&lights.NeedsRecovery,
   selected=lightZoneIndex,preview=AiLightEffect(lightSettings.Preview),follow=lightSettings.Follow,offOnLock=lightSettings.OnLock,
   zones=LightZones.Select((name,i)=>new{zone=i,name,available=i==0||!UseUsb||UsbMask==0||(UsbMask&(1<<(i-1)))!=0,
    saved=i==0?null:AiLightEffect(lightSettings.Applied[i-1])}).ToArray()
  });
 }
 void CheckAiLighting(bool requireReady){
  if(LightKey==null)throw new InvalidOperationException("此主板暂不支持灯光控制。");
  if(lightScanning||lightStopping||lightAttempt!=null)throw new InvalidOperationException("请等待灯光检测、验证或停用完成。");
  if(requireReady&&(!LightsReady||!lightSettings.Confirmed||!lightSettings.Enabled||lightHex==null||lightLock==null||lightFollow==null))
   throw new InvalidOperationException("请先在灯光页手动启用并完成验证。锁屏或通信异常时不能调整灯光。");
 }
 int AiLightZone(CommandArgs a){
  int zone=a.Has("zone")?Int32.Parse(a.Get("zone"),CultureInfo.InvariantCulture):lightZoneIndex;
  if(zone<0||zone>=LightZones.Length||zone!=0&&UseUsb&&UsbMask!=0&&(UsbMask&(1<<(zone-1)))==0)
   throw new InvalidOperationException("此设备没有该灯区。请先查询可用接口。");
  return zone;
 }
 CommandResult AiLightSet(CommandArgs a,bool apply){
  CheckAiLighting(LightsEnabled);
  bool edit=a.Has("color")||a.Has("mode")||a.Has("brightness");
  if(!edit&&!a.Has("zone"))throw new InvalidOperationException("请指定要调整的灯区或灯效。");
  int zone=AiLightZone(a);
  var prior=lightSettings.Preview;
  if(edit&&LightsReady&&zone>0){
   var saved=lightSettings.Applied[zone-1];
   if(saved!=null&&saved.Mode!=0)prior=saved;
  }
  int color;
  if(!LightEffect.ParseColor(a.Get("color")??prior.Color.ToString("X6"),out color))throw new InvalidOperationException("颜色应为六位十六进制。");
  var effect=new LightEffect{Color=color,Mode=!a.Has("mode")?prior.Mode:a.Get("mode")=="breath"?4:2,
   Level=a.Has("brightness")?Int32.Parse(a.Get("brightness"),CultureInfo.InvariantCulture):prior.Level};
  if(!effect.Valid)throw new InvalidOperationException("灯光模式或亮度超出范围。");
  bool send=edit&&LightsReady;
  string mode=effect.Mode==4?"呼吸":"常亮";
  string details=LightZones[zone]+" · #"+color.ToString("X6")+" · "+mode+" · "+(effect.Level*20)+"%";
  string impact=!edit?"切换编辑接口，不立即应用灯效。"+(lightSettings.Follow?"后续壁纸联动将改用此接口。":""):
   send?"立即应用灯效并停止壁纸跟随。":"仅保存预览，需在灯光页手动启用并完成验证。";
  if(!apply)return CommandResult.Success(details+"\n"+impact);
  if(send)return commands.Execute("lighting.color",new CommandArgs().Set("zone",zone.ToString())
   .Set("color",color.ToString("X6")).Set("mode",effect.Mode==4?"breath":"solid").Set("brightness",effect.Level.ToString()));
  lightRevision++;lightLastFile=null;
  lightSettings.Zone=lightZoneIndex=zone;
  lightSettings.Preview=effect;lightLevel=effect.Level;lightModeId=effect.Mode;
  if(lightHex!=null)lightHex.Text="#"+color.ToString("X6");
  SaveControl(LightKey,lightSettings);UpdateLights();
  return CommandResult.Success(details+"。"+impact);
 }
 CommandResult AiLightOff(CommandArgs a,bool apply){
  CheckAiLighting(true);
  int zone=AiLightZone(a);
  if(!apply)return CommandResult.Success(LightZones[zone]+"，同时停止壁纸跟随，保留灯控。");
  return commands.Execute("lighting.off",new CommandArgs().Set("zone",zone.ToString()));
 }
 CommandResult AiLightRestore(CommandArgs a,bool apply){
  CheckAiLighting(false);
  if(!apply)return CommandResult.Success("关闭自动恢复。"+(UseUsb||lightReleaseOnly?"仅释放设备，灯光可能保持当前效果。":"尝试恢复原灯效。"));
  return commands.Execute("lighting.restore");
 }
 CommandResult AiLightLink(CommandArgs a,bool apply){
  CheckAiLighting(true);
  if(!a.Has("follow")&&!a.Has("lock"))throw new InvalidOperationException("请指定灯光联动设置。");
  bool follow=a.Flag("follow",lightSettings.Follow),onLock=a.Flag("lock",lightSettings.OnLock);
  if(!apply)return CommandResult.Success((a.Has("follow")&&follow?LightZones[AiLightZone(a)]+"将跟随主屏壁纸主色。":"")+
   (a.Has("lock")&&onLock?"锁屏关闭受控灯光，解锁后恢复。":""));
  lightLock.IsChecked=lightSettings.OnLock=onLock;
  lightFollow.IsChecked=lightSettings.Follow=follow;
  SaveControl(LightKey,lightSettings);
  if(a.Has("follow")){lightRevision++;lightLastFile=null;LightingWallpaperChanged();}
  return CommandResult.Success("已更新灯光联动。");
 }
}
}
