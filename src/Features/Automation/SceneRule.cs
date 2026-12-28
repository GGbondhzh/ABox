using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AWall {
// Scenes contain structured choices, never arbitrary commands, executable paths or shell text.
internal sealed class SceneRule {
 public static readonly string[] Ids={"daily","gaming","cinema","focus"};
 public static readonly string[] Names={"日常","游戏","观影","专注"};
 public static readonly string[] WallOptions={"保持现状","继续播放","暂停播放","下一张"};
 public static readonly string[] IconOptions={"保持现状","显示图标","隐藏图标"};
 public static readonly string[] LightOptions={"保持现状","关闭灯光","指定颜色"};
 public static readonly string[] FanOptions={"保持现状","请求释放控制","静音预览","均衡预览","性能预览","自定义预览"};
 public int Wall,Icons,Light,Fan;
 public string Color="569AFF",At="",Process="";
 public bool Hotkey;
 public int? Brightness;
 public int Display=1;
 public SceneRule Copy(){return (SceneRule)MemberwiseClone();}
 public static SceneRule Default(int index){
  switch(index){
   case 0:return new SceneRule{Wall=1,Icons=1};
   case 1:return new SceneRule{Wall=2};
   case 2:return new SceneRule{Icons=2,Wall=2};
   default:return new SceneRule{Icons=2};
  }
 }
 public static SceneRule Load(int index){
  var json=AppSettings.Get("scene."+Ids[index]);
  try{
   if(!String.IsNullOrEmpty(json)){
    var parsed=new JavaScriptSerializer().Deserialize<SceneRule>(json);
    if(parsed!=null&&parsed.Validate()==null)return parsed;
   }
  }catch(Exception){
   // Framework type converters sometimes wrap invalid field values in System.Exception.
   // Discard this rule only. Defaults never register triggers.
  }
  return Default(index);
 }
 public string Validate(){
  if(Wall<0||Wall>=WallOptions.Length||Icons<0||Icons>=IconOptions.Length||Light<0||Light>=LightOptions.Length||Fan<0||Fan>=FanOptions.Length)
   return "场景选项无效。";
  if(Display<1||Display>32||Brightness<0||Brightness>100)return "请检查显示器编号和亮度。";
  Color=(Color??"").Trim().ToUpperInvariant();
  if(Color.StartsWith("#",StringComparison.Ordinal))Color=Color.Substring(1);
  if(Light==2&&!Regex.IsMatch(Color,@"\A[0-9A-F]{6}\z"))return "请填写六位灯光颜色，例如 569AFF。";
  At=(At??"").Trim();
  DateTime t;
  if(At.Length>0&&!DateTime.TryParseExact(At,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out t))
   return "请按 24 小时制填写时间，例如 21:30。";
  Process=(Process??"").Trim();
  if(Process.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
   Process=Process.Substring(0,Process.Length-4).Trim();
   if(Process.Length==0)return "请填写扩展名前的进程名。";
  }
  if(Process.Length>0&&!Regex.IsMatch(Process,@"\A[\p{L}\p{Nd}._() +\-]{1,100}\z"))return "只需要进程名，例如 notepad.exe。";
  if(Wall+Icons+Light+Fan==0&&!Brightness.HasValue)return "请至少选择一个场景动作。";
  return null;
 }
 public void Save(int index){AppSettings.Set("scene."+Ids[index],new JavaScriptSerializer().Serialize(this));}
 public string Summary(){
  var parts=new List<string>();
  if(Wall>0)parts.Add(WallOptions[Wall]);
  if(Icons>0)parts.Add(IconOptions[Icons]);
  if(Light>0)parts.Add(Light==2?"灯光 #"+Color:LightOptions[Light]);
  if(Brightness.HasValue)parts.Add("亮度 "+Brightness+"%");
  if(Fan>0)parts.Add(FanOptions[Fan]);
  return String.Join(" · ",parts);
 }
 public bool Entered(string previous,string current){
  return !String.IsNullOrEmpty(Process)&&Process.Equals(current,StringComparison.OrdinalIgnoreCase)&&
    !Process.Equals(previous,StringComparison.OrdinalIgnoreCase);
 }
 public bool Due(DateTime now,DateTime lastDay){
  return At.Length>0&&lastDay.Date!=now.Date&&At==now.ToString("HH:mm",CultureInfo.InvariantCulture);
 }
 // The same command table backs manual scenes, the scheduler, hotkeys and the CLI.
 public CommandResult Apply(CommandBus bus,bool hasWallpaper,bool preview){
  var log=new List<string>();bool ok=true,performed=false;
  Action<string,CommandArgs> perform=delegate(string command,CommandArgs args){
   performed=true;
   if(preview){log.Add(command);return;}
   var result=bus.Execute(command,args);
   if(!result.Ok)ok=false;
   log.Add((result.Ok?"":"未执行 · ")+result.Message);
  };
  if(Wall!=0){
   if(!hasWallpaper&&!preview)log.Add("未播放壁纸，已跳过");
   else perform(Wall==1?"wallpaper.resume":Wall==2?"wallpaper.pause":"wallpaper.next",null);
  }
  if(Icons!=0)perform("desktop.icons",new CommandArgs().Set("visible",Icons==1?"on":"off"));
  if(Light==1)perform("lighting.off",null);
  if(Light==2)perform("lighting.color",new CommandArgs().Set("color",Color));
  if(Fan!=0)perform("fan.profile",new CommandArgs().Set("name",new[]{"","bios","silent","balanced","performance","custom"}[Fan]));
  if(Brightness.HasValue)perform("monitor.brightness",new CommandArgs().Set("display",Display.ToString()).Set("value",Brightness.Value.ToString()));
  return new CommandResult{Ok=ok&&performed,Message=preview?Summary():String.Join("  ",log),Data=log};
 }
}
}
