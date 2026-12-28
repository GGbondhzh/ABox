using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace AWall {
// The MCP server and in-app chat share a fixed, typed subset of the command bus.
// Models never supply a command name, file path or additional pipe arguments.
internal sealed class AiCommandTool {
 static readonly string[] Scenes={"daily","gaming","cinema","focus"};
 static readonly AiCommandTool[] Tools={
  new AiCommandTool("hardware.status","查询硬件状态","读取 CPU、内存、GPU 负载、显存用量和磁盘概况。"),
  new AiCommandTool("hardware.temperature","查询硬件温度","读取 CPU、主板、显卡和物理磁盘温度（摄氏度）。"),
  new AiCommandTool("hardware.history","查询近期读数","查询最近至多 31 次硬件负载和温度采样。"),
  new AiCommandTool("wallpaper.status","查询壁纸状态","查看各显示器当前壁纸、暂停与加载状态。"),
  new AiCommandTool("scene.list","查看场景列表","列出 ABox 快捷场景、动作和触发条件。"),
  new AiCommandTool("scene.apply","预览场景","仅预览指定场景将执行哪些动作，不更改设备或桌面。"),
  new AiCommandTool("wallpaper.pause","暂停动态壁纸","暂停正在播放的动态壁纸。",true),
  new AiCommandTool("wallpaper.resume","继续播放动态壁纸","继续播放已暂停的动态壁纸。",true),
  new AiCommandTool("wallpaper.next","切换到下一张壁纸","将壁纸切换到轮播列表中的下一张。",true)
 };
 public static IEnumerable<AiCommandTool> Allowed(bool allowWallpaper){
  return Tools.Where(t=>!t.Write||allowWallpaper);
 }

 public readonly string Name,Command,Label;
 public readonly bool Write;
 public readonly object McpSchema,ChatSchema;
 AiCommandTool(string command,string label,string description,bool write=false){
  Command=command;Label=label;Write=write;
  bool scene=command=="scene.apply";
  Name=scene?"abox_scene_preview":"abox_"+command.Replace('.','_');
  var properties=new Map();
  if(scene)properties["name"]=new {type="string",@enum=Scenes};
  var schema=new {type="object",properties,required=scene?new[]{"name"}:new string[0],additionalProperties=false};
  McpSchema=new {name=Name,description,inputSchema=schema,
   annotations=new {readOnlyHint=!write,destructiveHint=false,idempotentHint=command!="wallpaper.next",openWorldHint=false}};
  ChatSchema=new {type="function",function=new {name=Name,description,parameters=schema}};
 }

 public Dictionary<string,string> Prepare(Map args,out string error){
  error=null;
  var pipeArgs=new Dictionary<string,string>();
  if(Command=="scene.apply"){
   object value;
   if(args.Count!=1||!args.TryGetValue("name",out value)||!Scenes.Contains(value as string)){
    error="仅接受 name 参数，取值为 daily、gaming、cinema 或 focus。";return null;
   }
   pipeArgs.Add("name",(string)value);
   pipeArgs.Add("preview","on");
  }else if(args.Count!=0){error="此工具不接受参数。";return null;}
  return pipeArgs;
 }

 // Drop local paths and internal identifiers before returning the result to either client.
 public bool Clean(Map response,out string error){
  object value;
  if(!response.TryGetValue("ok",out value)||!true.Equals(value)){
   error=response.TryGetValue("message",out value)?value as string:null;
   if(String.IsNullOrEmpty(error))error="ABox 命令未完成。";
   return false;
  }
  error=null;
  var data=response.TryGetValue("data",out value)?value as Map:null;
  if(data!=null&&Command=="wallpaper.status"&&data.TryGetValue("displays",out value)){
   var displays=value as IEnumerable;
   if(displays!=null)foreach(var display in displays.OfType<Map>())display.Remove("file");
  }
  if(data!=null&&Command=="hardware.status"){
   data.Remove("BoardSensors");data.Remove("Volumes");
  }
  return true;
 }
}
}
