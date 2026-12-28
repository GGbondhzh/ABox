using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AWall {
public partial class MainWindow {
 void RegisterAiWallpaper(AiActions ai){
  const string title="title:完整素材标题:text",kind="type?:素材类型:video|scene|web|image",start="start?:起始序号:1..1000000";
  ai.Add("wallpaper_search","搜索壁纸素材","按标题片段、类型（视频 video、场景 scene、网页 web、图片 image）或是否加入轮播列表筛选。用 next 作为 start 翻页。",false,
   AiWallpaperSearch,"query?:标题关键词:text",kind,"listed?:已加入轮播列表:on|off",start);
  ai.Add("wallpaper_settings","查看壁纸设置","查看视频后端、场景画质、全屏暂停、轮播、桌面图标和闲置遮罩设置。",false,
   a=>CommandResult.Success("当前壁纸和桌面设置。",new {
    backend=Player.VideoBackend,quality=Player.PkgQuality,pauseWhenCovered=wallpaper.PauseWhenCovered,
    rotation=new {enabled=wallpaper.RotationOn,minutes=wallpaper.RotationMinutes,order=wallpaper.RotationRandom?"random":"sequential",
     listCount=wallpaper.RotationListCount,wholeLibrary=wallpaper.RotationListCount==0},
    overlay=new {enabled=overlay.Enabled,minutes=overlay.Minutes,active=overlay.Active,staging=overlay.Staging},
    iconsVisible=DesktopIcons.Visible
   }));
  ai.Add("wallpaper_properties","查看壁纸参数","查看库中网页壁纸声明的参数、当前值、默认值与可选范围。用 next 作为 start 翻页。",false,
   AiWallpaperProperties,title,start);
  ai.Add("wallpaper_apply","应用壁纸","先搜索素材，按完整标题应用。display 从左到右编号，从 1 开始，省略时应用到所有显示器。",true,
   a=>CommandResult.Success(AiWallpaperApply(a,true)),title,kind,"display?:显示器编号:1..64").Preview=a=>AiWallpaperApply(a,false);
  ai.Add("wallpaper_stop","停止动态壁纸并清除恢复布局","停止所有屏幕的动态壁纸，取消下次启动时恢复布局。",true,
   a=>commands.Execute("wallpaper.stop"));
  ai.Add("wallpaper_lock_snapshot","将当前主屏壁纸快照设为 Windows 锁屏图片","同步静态锁屏图片，不会立即锁屏。",true,
   a=>commands.Execute("wallpaper.lock-snapshot")).Preview=a=>{
    if(!wallpaper.CanSyncLock||current==null)throw new InvalidOperationException("请先加载壁纸。");
    return "将替换 Windows 锁屏图片，使用壁纸《"+current.Title+"》的静态画面。";
   };
  ai.Add("wallpaper_rotation","设置壁纸轮播","要开始轮播或定时换壁纸，请指定 on=on。只改间隔或顺序时保持当前开关。未添加轮播项时轮播整个素材库。",true,
   a=>commands.Execute("rotation.set",a),
   "on?:轮播:on|off","minutes?:间隔分钟数:5|15|30|60|180","order?:顺序:sequential|random").Preview=a=>
    !a.Flag("on",wallpaper.RotationOn)?"修改后轮播为关闭状态。":
    wallpaper.RotationListCount==0?"将在整个素材库中轮播。":"将在列表中的 "+wallpaper.RotationListCount+" 项素材中轮播。";
  ai.Add("wallpaper_rotation_item","调整轮播列表","按完整标题加入或移出轮播列表。on=on 加入，off 移出。",true,
   a=>CommandResult.Success(AiRotationItem(a,true)),title,kind,"on:加入列表:on|off").Preview=a=>AiRotationItem(a,false);
  ai.Add("wallpaper_backend","切换视频壁纸播放器","MP4 使用原生硬解 builtin 或 webview2。播放中的视频会重新加载。",true,
   a=>{SetVideoBackend(a.Get("backend"));return CommandResult.Success("视频播放器已设为"+VideoBackendLabel+"。");},
   "backend:视频播放器:builtin|webview2").Preview=a=>
    "将使用"+(a.Get("backend")=="builtin"?"原生硬解":"WebView2")+"。切换时正在播放的视频会重新加载。";
  ai.Add("wallpaper_quality","设置 PKG 壁纸画质","PKG 场景画质 high 原画质，medium 均衡，low 省电，off 关闭特效。",true,
   a=>commands.Execute("pkg.quality",a),"level:画质:high|medium|low|off").Preview=a=>
    "画质设为“"+PkgQualityLabel(a.Get("level"))+"”，正在播放的 PKG 场景会重新加载。";
  ai.Add("wallpaper_pause_covered","设置全屏时暂停壁纸","更改全屏应用遮挡时自动暂停的开关。",true,
   a=>{wallpaper.SetPauseWhenCovered(a.Flag("on",false));return CommandResult.Success(wallpaper.PauseWhenCovered?"已开启全屏暂停。":"已关闭全屏暂停。");},
   "on:全屏时暂停:on|off");
  ai.Add("wallpaper_overlay","设置桌面锁屏遮罩","设置闲置遮罩开关或闲置分钟数。遮罩不会锁定 Windows。",true,
   a=>commands.Execute("overlay.set",a),
   "on?:启用闲置遮罩:on|off","minutes?:闲置分钟数:1..1440");
  ai.Add("wallpaper_overlay_show","显示或关闭桌面遮罩","立即显示或关闭壁纸遮罩，移动鼠标或按键退出。",true,
   a=>commands.Execute("overlay.show",a),"on:立即显示遮罩:on|off");
  ai.Add("desktop_icons","设置桌面图标可见性","显示或隐藏桌面图标，退出 ABox 后恢复。",true,
   a=>commands.Execute("desktop.icons",a),"visible:显示桌面图标:on|off");
  ai.Add("wallpaper_property_set","修改网页壁纸参数","先查询参数。按 name 更改一项，value 用字符串传入数字、#RRGGBB、true/false 或已声明的选项值。",true,
   a=>CommandResult.Success(AiWallpaperProperty(a,true)),title,"name:参数名:text","value:新值:text").Preview=a=>AiWallpaperProperty(a,false);
 }

 // Never use FindItem here. The public command also accepts file paths, whereas chat
 // may only select an existing library entry by its literal title and optional type.
 static bool AiLibraryEntry(Item x){
  if(String.IsNullOrWhiteSpace(x.Title)||String.IsNullOrEmpty(x.File)||!Path.IsPathRooted(x.File)||
     x.File.StartsWith(@"\\",StringComparison.Ordinal)||x.File.StartsWith("//",StringComparison.Ordinal))return false;
  string ext=Path.GetExtension(x.File).ToLowerInvariant();
  return x.Type=="image"?Item.IsImageFile(x.File):x.Type=="web"?ext==".html"||ext==".htm":
   x.Type=="video"?ext==".mp4":x.Type=="scene"&&ext==".pkg";
 }
 IEnumerable<Item> AiWallpapers(string type){
  return items.Where(x=>(type==null||x.Type==type)&&AiLibraryEntry(x));
 }
 Item AiWallpaperItem(CommandArgs a,string type=null){
  var matches=AiWallpapers(type??a.Get("type")).Where(x=>String.Equals(x.Title,a.Get("title"),StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
  if(matches.Length==0)throw new InvalidOperationException("素材库中没有匹配的完整标题，请先搜索壁纸。");
  if(matches.Length>1)throw new InvalidOperationException("有同名素材，请指定类型。类型仍相同的请在素材库中选择。");
  return matches[0];
 }
 CommandResult AiWallpaperSearch(CommandArgs a){
  var query=a.Get("query")??"";
  var matches=AiWallpapers(a.Get("type")).Where(x=>x.Title.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0&&
   (!a.Has("listed")||wallpaper.InRotation(x)==a.Flag("listed",false))).ToList();
  return AiWallpaperPage(a,"找到 "+matches.Count+" 项壁纸。",matches.Count,
   matches.Select(x=>new {title=x.Title,type=x.Type,listed=wallpaper.InRotation(x)}));
 }
 static CommandResult AiWallpaperPage(CommandArgs a,string message,int total,IEnumerable<object> results){
  int start=a.Has("start")?int.Parse(a.Get("start"),CultureInfo.InvariantCulture):1;
  var rows=new List<object>();
  int length=0;
  foreach(var row in results.Skip(start-1).Take(12)){
   length+=WebProperties.Json(row).Length;
   if(length>8500){
    if(rows.Count==0)return CommandResult.Fail("这一项内容过长，请在素材库中查看。");
    break;
   }
   rows.Add(row);
  }
  int? next=start+rows.Count<=total?(int?)(start+rows.Count):null;
  return CommandResult.Success(message,new {total,start,next,items=rows});
 }
 string AiWallpaperApply(CommandArgs a,bool execute){
  var item=AiWallpaperItem(a);
  if(!File.Exists(item.File))throw new InvalidOperationException("素材已不可用，请在素材库中重新选择。");
  string device,error;
  if(!TryDisplay(a.Get("display"),out device,out error))throw new InvalidOperationException(error);
  string target=device==null?"所有显示器":"显示器 "+a.Get("display");
  if(!execute)return "将《"+item.Title+"》（"+item.Badge+"）应用到"+target+"。"+
   (item.Type=="image"?"图片会设为 Windows 系统壁纸。":item.Type=="web"?"会加载该素材的网页内容。":"");
  ApplyItem(item,device);
  return "正在为"+target+"加载《"+item.Title+"》。";
 }
 string AiRotationItem(CommandArgs a,bool execute){
  var item=AiWallpaperItem(a);
  bool add=a.Flag("on",false);
  if(add&&!File.Exists(item.File))throw new InvalidOperationException("轮播素材已不可用。");
  if(wallpaper.InRotation(item)==add)return add?"该素材已在轮播列表中。":"该素材不在轮播列表中。";
  string note=!add&&wallpaper.RotationListCount==1?"列表清空后将轮播整个素材库。":"";
  if(!execute)return "将 "+item.Badge+" 素材"+(add?"加入":"移出")+"轮播列表。"+note;
  wallpaper.ToggleRotationItem(item);
  return (add?"已加入":"已移出")+"轮播列表。"+note;
 }

 static List<WebProperty> AiDeclaredProperties(Item item){
  if(!File.Exists(item.File))throw new InvalidOperationException("网页壁纸文件已不可用。");
  string error;
  var props=WebProperties.Parse(item,out error);
  if(error!=null)throw new InvalidOperationException("无法读取该网页壁纸的参数声明。");
  return props;
 }
 CommandResult AiWallpaperProperties(CommandArgs a){
  var item=AiWallpaperItem(a,"web");
  var props=AiDeclaredProperties(item);
  var saved=WebProperties.Values(item,props);
  return AiWallpaperPage(a,"该网页壁纸有 "+props.Count+" 个可调参数。",props.Count,props.Select(p=>{
   var row=new Dictionary<string,object>{{"name",p.Name},{"label",p.Label},{"type",p.Type},{"value",saved[p.Name]},{"default",p.Default}};
   if(p.Type=="slider"){row["min"]=p.Min;row["max"]=p.Max;row["step"]=p.Step;}
   if(p.Type=="combo")row["options"]=p.Options.Select(x=>new {value=x.Key,label=x.Value}).ToArray();
   return row;
  }));
 }
 static object AiPropertyValue(WebProperty prop,string text){
  if(prop.Type=="slider"){
   double value;
   if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)||Double.IsInfinity(value)||
      !(value>=prop.Min&&value<=prop.Max))throw new InvalidOperationException("参数超出壁纸声明的范围。");
   double ticks=(value-prop.Min)/prop.Step;
   if(Double.IsInfinity(ticks)||Double.IsNaN(ticks)||(value!=prop.Max&&Math.Abs(ticks-Math.Round(ticks))>1e-7))
    throw new InvalidOperationException("请按壁纸声明的步长调整参数。");
   return value;
  }
  if(prop.Type=="bool"&&(text=="on"||text=="off"))return text=="on";
  if(prop.Type=="color"&&text.Length==6)text="#"+text;
  var normalized=prop.Normalize(text);
  if(normalized==null)throw new InvalidOperationException("参数值不符合壁纸声明的类型或可选值。");
  return normalized;
 }
 string AiWallpaperProperty(CommandArgs a,bool execute){
  // The manual editor owns a debounced copy of the entire settings dictionary.
  if(propsWindow!=null)throw new InvalidOperationException("请先关闭壁纸参数编辑窗口，以免覆盖正在编辑的设置。");
  var item=AiWallpaperItem(a,"web");
  var props=AiDeclaredProperties(item);
  var prop=props.FirstOrDefault(p=>p.Name==a.Get("name"));
  if(prop==null)throw new InvalidOperationException("该壁纸没有声明这个参数，请先查看壁纸参数。");
  var value=AiPropertyValue(prop,a.Get("value"));
  if(!execute)return "会保存此参数，播放中的相同壁纸也会更新。";
  var saved=WebProperties.Values(item,props);
  saved[prop.Name]=value;
  WebProperties.Save(item,saved);
  wallpaper.SetWebProperty(item,prop.Name,value);
  return "该壁纸的参数已保存。";
 }
}
}
