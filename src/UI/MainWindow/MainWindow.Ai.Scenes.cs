using System;
using System.Collections.Generic;
using System.Globalization;

namespace AWall {
public partial class MainWindow {
 const string AiSceneName="name:场景:daily|gaming|cinema|focus";
 const string AiWallModes="keep|resume|pause|next",AiIconModes="keep|show|hide",AiLightModes="keep|off|color";
 const string AiFanModes="keep|release|silent|balanced|performance|custom";

 void RegisterAiScenes(AiActions ai){
  ai.Add("scene_get","查询场景设置","读取单个场景的全部动作、触发条件及快捷键实际绑定状态。",false,
   a=>AiSceneSettings(AiSceneIndex(a)),AiSceneName);
  ai.Add("scene_edit","保存自动化场景","仅修改指定字段并保存。keep 取消此类动作。at 使用 24 小时制 HH:mm，如 09:00。at 或 process 传 off 关闭触发。保存后触发器生效。",true,
   a=>SaveSceneRule(AiSceneIndex(a),AiSceneDraft(a)),AiSceneName,
   "wallpaper?:壁纸:"+AiWallModes,"icons?:桌面图标:"+AiIconModes,"light?:全部接口灯光:"+AiLightModes,
   "color?:指定灯光颜色:color","fan?:风扇预览或释放控制:"+AiFanModes,
   "monitor?:调整显示器亮度:on|off","display?:显示器编号:1..32","brightness?:亮度百分比:0..100",
   "at?:每日定时:text","process?:切入进程:text","hotkey?:全局快捷键:on|off")
   .Preview=delegate(CommandArgs a){
    var draft=AiSceneDraft(a);
    string error=draft.Validate();
    if(error!=null)throw new InvalidOperationException(error);
    return AiSceneEffect(AiSceneIndex(a),draft,true);
   };
  ai.Add("scene_run","立即执行场景","实际运行一个已保存场景。查询或预览时使用 abox_scene_preview。",true,
   a=>commands.Execute("scene.apply",a),AiSceneName)
   .Preview=delegate(CommandArgs a){
    int i=AiSceneIndex(a);
    return AiSceneEffect(i,rules[i],false);
   };
 }
 static int AiSceneIndex(CommandArgs args){return Array.IndexOf(SceneRule.Ids,args.Get("name"));}
 CommandResult AiSceneSettings(int i){
  var r=rules[i];
  return CommandResult.Success(SceneRule.Names[i]+"场景 · "+r.Summary(),new{
   name=SceneRule.Ids[i],wallpaper=AiWallModes.Split('|')[r.Wall],icons=AiIconModes.Split('|')[r.Icons],
   light=AiLightModes.Split('|')[r.Light],color=r.Light==2?"#"+r.Color:null,fan=AiFanModes.Split('|')[r.Fan],
   monitor=r.Brightness.HasValue,display=r.Display,brightness=r.Brightness,
   at=r.At,process=r.Process,hotkey=r.Hotkey,shortcut=HotkeyText(i),bound=boundKeys[i]
  });
 }
 SceneRule AiSceneDraft(CommandArgs a){
  int i=AiSceneIndex(a);
  if(a.ToDictionary().Count<=1)throw new InvalidOperationException("请指定要修改的场景动作或触发条件。");
  if(i==editingScene&&sceneDraftChanged!=null&&sceneDraftChanged())
   throw new InvalidOperationException("此场景有未保存的更改，请先在自动化页面保存或放弃更改。");
  var draft=rules[i].Copy();
  if(a.Has("wallpaper"))draft.Wall=Array.IndexOf(AiWallModes.Split('|'),a.Get("wallpaper"));
  if(a.Has("icons"))draft.Icons=Array.IndexOf(AiIconModes.Split('|'),a.Get("icons"));
  if(a.Has("fan"))draft.Fan=Array.IndexOf(AiFanModes.Split('|'),a.Get("fan"));
  if(a.Has("light"))draft.Light=Array.IndexOf(AiLightModes.Split('|'),a.Get("light"));
  if(a.Has("color")){
   if(a.Has("light")&&draft.Light!=2)throw new InvalidOperationException("保持或关闭灯光时不能同时设置颜色。");
   draft.Color=a.Get("color");draft.Light=2;
  }
  if(a.Has("monitor")){
   if(a.Flag("monitor",false))draft.Brightness=draft.Brightness??60;
   else if(a.Has("display")||a.Has("brightness"))throw new InvalidOperationException("关闭亮度调整时不能指定屏幕或亮度。");
   else draft.Brightness=null;
  }
  if(a.Has("brightness"))draft.Brightness=Int32.Parse(a.Get("brightness"),CultureInfo.InvariantCulture);
  if(a.Has("display")){
   if(!draft.Brightness.HasValue)throw new InvalidOperationException("请同时指定亮度百分比。");
   draft.Display=Int32.Parse(a.Get("display"),CultureInfo.InvariantCulture);
  }
  if(a.Has("at"))draft.At=String.Equals(a.Get("at"),"off",StringComparison.OrdinalIgnoreCase)?"":a.Get("at");
  if(a.Has("process"))draft.Process=String.Equals(a.Get("process"),"off",StringComparison.OrdinalIgnoreCase)?"":a.Get("process");
  if(a.Has("hotkey"))draft.Hotkey=a.Flag("hotkey",false);
  return draft;
 }
 string AiSceneEffect(int i,SceneRule r,bool saving){
  string text=SceneRule.Names[i]+"场景 · "+r.Summary();
  if(r.Brightness.HasValue)text+="。亮度调整目标为屏幕 "+r.Display;
  if(r.Fan==1)text+="。将请求释放风扇控制";
  if(r.Light!=0)text+="。灯光影响已授权的全部接口";
  if(i==1&&r.Process.Length>0&&LoadSetting("game.record")=="on")
   text+="。切入 "+r.Process+" 时还会记录游戏数据";
  if(!saving)return text+"。部分动作失败时，其余动作仍会执行。";
  var triggers=new List<string>();
  if(r.At.Length!=0)triggers.Add("每天 "+r.At);
  if(r.Process.Length!=0)triggers.Add("切入 "+r.Process);
  if(r.Hotkey)triggers.Add(HotkeyText(i));
  return text+"。\n"+(triggers.Count>0?"保存后在 ABox 运行时触发，无需再次确认。触发条件为 "+String.Join(" 或 ",triggers):"保存后仅手动运行。");
 }
}
}
