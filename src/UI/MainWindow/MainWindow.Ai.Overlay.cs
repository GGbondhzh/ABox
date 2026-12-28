using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using Screen=System.Windows.Forms.Screen;

namespace AWall {
public partial class MainWindow {
 // Stable tool identifiers follow OsdStyle.Names. The actual display order belongs to the user.
 static readonly string[] OverlayIds={"fps","frame_ms","cpu","cpu_temp","gpu","gpu_temp","gpu_power","ram",
  "ram_used","vram","board_temp","duration","time"};
 const string OverlayLayouts="free|top|bottom";

 void RegisterAiOverlay(AiActions ai){
  ai.Add("overlay_status","查看监控浮窗","查询 F03 样式、指标顺序、显示器和游戏记录开关。按需搜索系统字体。",false,
   AiOverlayStatus,"font?:字体关键词或 * 列出前 64 个:text");
  ai.Add("overlay_style","调整监控浮窗样式","常驻和游戏浮窗共用。free 自由布局，top 或 bottom 单行吸附。仅调整指定项。",true,
   a=>SaveAiOverlay(AiOverlayStyle(a)),"layout?:布局:"+OverlayLayouts,"screen?:常驻屏幕编号（0 主屏）:0..32",
   "x?:水平位置百分比:0..100","y?:自由布局垂直位置百分比:0..100","columns?:自由布局列数:1..6",
   "margin?:屏幕边距:0..100","padding?:内边距:0..32","radius?:圆角:0..32","font?:已安装字体:text",
   "size?:字号:10..36","bold?:加粗:on|off","accent?:指标名称颜色:color","text?:数值颜色:color",
   "background?:背景颜色:color","opacity?:背景不透明度百分比:0..100","reset?:恢复默认样式和指标:on|off")
   .Preview=delegate(CommandArgs a){
    var s=AiOverlayStyle(a);
    return "常驻和游戏内共用 · "+s.Font+" "+s.Size+" · "+(s.Screen==""?"主显示器":s.Screen)+
     " · "+new[]{"自由排列","顶部单行","底部单行"}[s.DockEdge];
   };
  string metrics=String.Join("、",OverlayIds.Select((id,i)=>id+"="+OsdStyle.Names[i].Replace(" ","")));
  ai.Add("overlay_metrics","调整浮窗显示指标","用逗号分隔指标名或 ID。show 只显示指定项，add/remove 增减，order 将指定项排到最前。可选 "+metrics+"。显卡温度即 gpu_temp。",true,
   a=>SaveAiOverlay(AiOverlayMetrics(a)),"show?:按顺序仅显示:text","add?:增加:text","remove?:隐藏:text","order?:优先排列:text")
   .Preview=a=>"显示顺序 · "+String.Join("、",OverlayLabels(AiOverlayMetrics(a)));
  ai.Add("overlay_monitor","设置游戏监控","切换 F03 监控浮窗、游戏识别及记录选项。FPS 采集仍需每场授权。",true,
   AiSaveMonitor,"resident?:常驻桌面浮窗:on|off","ingame?:记录时显示游戏内浮窗:on|off",
   "discover?:自动识别并记录游戏:on|off","frames?:自动采集 FPS（每场授权）:on|off",
   "summary?:游戏退出时弹出报告:on|off","record?:自动记录游戏场景指定的进程:on|off")
   .Preview=AiMonitorEffect;
 }
 static string[] OverlayLabels(OsdStyle s){
  return s.Order.Where(s.Enabled.Contains).Select(i=>OsdStyle.Names[i]).ToArray();
 }
 static IEnumerable<FontFamily> OverlayFonts(string name,bool exact){
  return Fonts.SystemFontFamilies.Where(f=>f.FamilyNames.Values.Concat(new[]{f.Source}).Any(n=>
   exact?n.Equals(name,StringComparison.OrdinalIgnoreCase):name=="*"||n.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0));
 }
 CommandResult AiOverlayStatus(CommandArgs a){
  var s=osdStyle;
  var screens=Screen.AllScreens;
  int selected=Array.FindIndex(screens,m=>m.DeviceName==s.Screen)+1;
  return CommandResult.Success("F03 浮窗 · "+String.Join("、",OverlayLabels(s)),new{
   metrics=s.Order.Where(s.Enabled.Contains).Select(i=>OverlayIds[i]).ToArray(),
   order=s.Order.Select(i=>OverlayIds[i]).ToArray(),available=OverlayIds.Select((id,i)=>new{id,label=OsdStyle.Names[i]}).ToArray(),
   layout=OverlayLayouts.Split('|')[s.DockEdge],screen=selected,x=s.X,y=s.Y,columns=s.Columns,
   margin=s.Margin,padding=s.Padding,radius=s.Radius,font=s.Font,size=s.Size,bold=s.Bold,
   accent=s.Accent,text=s.Text,background=s.Background,opacity=s.Opacity,
   screens=screens.Select((m,i)=>new{screen=i+1,primary=m.Primary,width=m.Bounds.Width,height=m.Bounds.Height}).ToArray(),
   fonts=a.Has("font")?OverlayFonts(a.Get("font"),false).Select(f=>f.Source).OrderBy(n=>n).Take(64).ToArray():null,
   resident=residentOsd,ingame=LoadSetting("game.osd")=="on",discover=discoverGames,frames=autoFrames,
   summary=gameSummary,record=LoadSetting("game.record")=="on",recording=GameRecordingActive,
   note="帧率与帧时间需每场授权。记录时长只在记录中显示。"
  });
 }
 OsdStyle AiOverlayCopy(){
  if(osdEditor!=null)throw new InvalidOperationException("请先保存或关闭监控浮窗编辑器。");
  return OsdStyle.Decode(osdStyle.Encode());
 }
 CommandResult SaveAiOverlay(OsdStyle style){
  SaveOsdStyle(style);DrawMonitor();
  return CommandResult.Success("已保存监控浮窗设置。");
 }
 static int OverlayNumber(CommandArgs a,string key,int current){
  return a.Has(key)?Int32.Parse(a.Get(key),CultureInfo.InvariantCulture):current;
 }
 OsdStyle AiOverlayStyle(CommandArgs a){
  var s=AiOverlayCopy();
  if(a.Flag("reset",false))s=new OsdStyle();
  if(a.Has("screen")){
   int n=OverlayNumber(a,"screen",0);
   var screens=Screen.AllScreens;
   if(n>screens.Length)throw new InvalidOperationException("未找到指定显示器，请先查看浮窗设置。");
   s.Screen=n==0?"":screens[n-1].DeviceName;
  }
  if(a.Has("layout"))s.DockEdge=Array.IndexOf(OverlayLayouts.Split('|'),a.Get("layout"));
  if(s.DockEdge!=0&&(a.Has("y")||a.Has("columns")))
   throw new InvalidOperationException("垂直位置和列数仅适用于自由排列，请将 layout 设为 free。");
  if(a.Has("font")){
   var match=OverlayFonts(a.Get("font"),true).FirstOrDefault();
   if(match==null)throw new InvalidOperationException("未找到此系统字体，请先查询可用字体。");
   s.Font=match.Source;
  }
  s.X=OverlayNumber(a,"x",s.X);s.Y=OverlayNumber(a,"y",s.Y);
  s.Margin=OverlayNumber(a,"margin",s.Margin);s.Padding=OverlayNumber(a,"padding",s.Padding);
  s.Columns=OverlayNumber(a,"columns",s.Columns);s.Radius=OverlayNumber(a,"radius",s.Radius);
  s.Opacity=OverlayNumber(a,"opacity",s.Opacity);s.Size=OverlayNumber(a,"size",s.Size);
  s.Bold=a.Flag("bold",s.Bold);
  if(a.Has("accent"))s.Accent="#"+a.Get("accent");
  if(a.Has("text"))s.Text="#"+a.Get("text");
  if(a.Has("background"))s.Background="#"+a.Get("background");
  return s;
 }
 static List<int> OverlaySelection(string value){
  var ids=new List<int>();
  foreach(var part in value.Split(',', '，', '、')){
   string token=part.Trim().Replace(" ","").Replace("显卡","GPU").Replace("处理器","CPU")
    .Replace("使用率","负载").Replace("占用率","负载").Replace("利用率","负载");
   int id=Array.FindIndex(OverlayIds,n=>n.Equals(token,StringComparison.OrdinalIgnoreCase));
   if(id<0)id=Array.FindIndex(OsdStyle.Names,n=>n.Replace(" ","").Equals(token,StringComparison.OrdinalIgnoreCase));
   if(id<0||ids.Contains(id))throw new InvalidOperationException("指标名称无效或重复，请查询可用指标并用逗号分隔。");
   ids.Add(id);
  }
  return ids;
 }
 OsdStyle AiOverlayMetrics(CommandArgs a){
  var s=AiOverlayCopy();
  if(a.Has("show")){
   if(a.Has("add")||a.Has("remove")||a.Has("order"))throw new InvalidOperationException("指定完整显示列表时请仅使用 show。");
   s.Enabled=OverlaySelection(a.Get("show"));
   s.Order=s.Enabled.Union(s.Order).ToList();
  }else{
   var add=a.Has("add")?OverlaySelection(a.Get("add")):new List<int>();
   var remove=a.Has("remove")?OverlaySelection(a.Get("remove")):new List<int>();
   if(add.Intersect(remove).Any())throw new InvalidOperationException("不能同时显示和隐藏同一指标。");
   s.Enabled=s.Enabled.Union(add).Except(remove).ToList();
   if(a.Has("order"))s.Order=OverlaySelection(a.Get("order")).Union(s.Order).ToList();
  }
  if(s.Enabled.Count==0)throw new InvalidOperationException("浮窗至少需要一项指标。");
  return s;
 }
 string AiMonitorEffect(CommandArgs a){
  if(a.Has("ingame")&&GameRecordingActive)throw new InvalidOperationException("记录期间不能调整游戏内浮窗。");
  var notes=new List<string>();
  if(a.Get("discover")=="off"&&automaticSession&&GameRecordingActive)notes.Add("将结束当前自动记录。");
  if(a.Flag("discover",discoverGames))notes.Add("识别游戏后会自动记录硬件数据。");
  if(a.Flag("record",LoadSetting("game.record")=="on"))
   notes.Add("切入游戏场景指定进程时会自动记录。"+(rules[1].Process.Length>0?"当前进程为 "+rules[1].Process+"。":""));
  if(a.Flag("frames",autoFrames))notes.Add("采集 FPS 仍需每场授权。");
  return String.Join("",notes);
 }
 CommandResult AiSaveMonitor(CommandArgs a){
  try{
   if(a.Has("resident")){AppSettings.Set("game.resident",a.Get("resident"));residentOsd=a.Flag("resident",false);}
   if(a.Has("ingame"))AppSettings.Set("game.osd",a.Get("ingame"));
   if(a.Has("frames")){AppSettings.Set("game.frames",a.Get("frames"));autoFrames=a.Flag("frames",false);}
   if(a.Has("summary")){AppSettings.Set("game.summary",a.Get("summary"));gameSummary=a.Flag("summary",false);}
   if(a.Has("record"))AppSettings.Set("game.record",a.Get("record"));
   if(a.Has("discover")){AppSettings.Set("game.discover",a.Get("discover"));SetGameDiscovery(a.Flag("discover",false));}
  }finally{ConfigureMonitor();}
  return CommandResult.Success("已保存游戏监控选项。");
 }
}
}
