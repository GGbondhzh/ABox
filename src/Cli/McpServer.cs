using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace AWall {
// A local stdio client owns this process. Reuse ABox's same-user pipe, never a shell.
// Only these tools can produce commands. The request supplies neither a command nor pipe arguments.
internal sealed class McpServer {
 const string Prefix="io.modelcontextprotocol/";
 const string Current="2026-07-28",Legacy="2025-11-25";
 static readonly string[] Versions={Current,Legacy,"2025-06-18","2025-03-26","2024-11-05"};
 static readonly string[] Scenes={"daily","gaming","cinema","focus"};
 static readonly object Info=new {name="abox",version="1.0.0"};
 static readonly object Capabilities=new {tools=new Map()};
 readonly Stopwatch lastCall=new Stopwatch();
 bool initialized;

 sealed class Tool {
  public readonly string Name,Command;
  public readonly object Schema;
  public Tool(string command,string description,bool write=false){
   Command=command;
   bool scene=command=="scene.apply";
   Name=scene?"abox_scene_preview":"abox_"+command.Replace('.','_');
   var properties=new Map();
   if(scene)properties["name"]=new {type="string",@enum=Scenes};
   Schema=new {name=Name,description,
    inputSchema=new {type="object",properties,required=scene?new[]{"name"}:new string[0],additionalProperties=false},
    annotations=new {readOnlyHint=!write,destructiveHint=false,idempotentHint=command!="wallpaper.next",openWorldHint=false}};
  }
 }
 readonly List<Tool> tools=new List<Tool>{
  new Tool("hardware.status","读取 CPU、内存、GPU 负载、显存用量和磁盘概况。"),
  new Tool("hardware.temperature","读取 CPU、主板、显卡和物理磁盘温度（摄氏度）。"),
  new Tool("hardware.history","查询最近至多 31 次硬件负载和温度采样。"),
  new Tool("wallpaper.status","查看各显示器当前壁纸、暂停与加载状态。"),
  new Tool("scene.list","列出 ABox 快捷场景、动作和触发条件。"),
  new Tool("scene.apply","仅预览指定场景将执行哪些动作，不更改设备或桌面。")
 };
 McpServer(bool allowWallpaper){
  if(!allowWallpaper)return;
  tools.Add(new Tool("wallpaper.pause","暂停正在播放的动态壁纸。",true));
  tools.Add(new Tool("wallpaper.resume","继续播放已暂停的动态壁纸。",true));
  tools.Add(new Tool("wallpaper.next","将壁纸切换到轮播列表中的下一张。",true));
 }

 public static int Run(bool allowWallpaper){
  var server=new McpServer(allowWallpaper);
  using(var input=new StreamReader(Console.OpenStandardInput(),CommandPipe.Encoding))
  using(var output=new StreamWriter(Console.OpenStandardOutput(),CommandPipe.Encoding){AutoFlush=true,NewLine="\n"}){
   string line;
   while((line=ReadFrame(input))!=null){
    object reply;
    var request=CommandPipe.ParseResponse(line);
    try{reply=request==null?Error(null,-32700,"Parse error"):server.Handle(request);}
    catch(Exception){reply=Error(Get(request,"id"),-32603,"Internal error");}
    if(reply!=null)output.WriteLine(CommandPipe.Serialize(reply));
   }
  }
  return 0;
 }
 // A malformed line on a long-lived stdio connection must not terminate the server
 // or turn the remainder of an oversized request into a second request.
 static string ReadFrame(TextReader input){
  var buffer=new StringBuilder();
  int c;
  while((c=input.Read())>=0&&c!='\n'){
   if(buffer.Length<=CommandPipe.MaxRequestChars)buffer.Append((char)c);
  }
  if(c<0&&buffer.Length==0)return null;
  return buffer.Length>CommandPipe.MaxRequestChars?"":buffer.ToString();
 }
 static object Get(Map map,string key){
  object value;
  return map!=null&&map.TryGetValue(key,out value)?value:null;
 }
 static object Error(object id,int code,string message,object data=null){
  return new {jsonrpc="2.0",id,error=new {code,message,data}};
 }
 static object Success(object id,Map result,bool modern){
  if(modern)result["resultType"]="complete";
  return new {jsonrpc="2.0",id,result};
 }
 object Handle(Map request){
  var id=Get(request,"id");
  string method=Get(request,"method") as string;
  if(Get(request,"jsonrpc") as string!="2.0"||String.IsNullOrEmpty(method))
   return Error(null,-32600,"Invalid request");
  // Notifications, including notifications/initialized, never run tools or receive replies.
  if(!request.ContainsKey("id"))return null;
  if(!(id is string||id is int||id is long))return Error(null,-32600,"Invalid request ID");
  var parameters=Get(request,"params") as Map;
  if(parameters==null&&request.ContainsKey("params"))return Error(id,-32602,"Invalid params");
  var meta=Get(parameters,"_meta") as Map;
  string version=Get(meta,Prefix+"protocolVersion") as string;
  // Handshake-based clients and clients sending independent, versioned requests share the same tools.
  bool modern=method=="server/discover"||(meta!=null&&meta.ContainsKey(Prefix+"protocolVersion"));
  if(modern){
   if(version==null||!(Get(meta,Prefix+"clientCapabilities") is Map))return Error(id,-32602,"Missing MCP request metadata");
   if(version!=Current)return Error(id,-32022,"Unsupported protocol version",new {supported=Versions,requested=version});
  }else if(method=="initialize"){
   string requested=Get(parameters,"protocolVersion") as string;
   if(requested==null)return Error(id,-32602,"Missing protocolVersion");
   initialized=true;
   return Success(id,new Map{{"protocolVersion",requested!=Current&&Versions.Contains(requested)?requested:Legacy},
    {"capabilities",Capabilities},{"serverInfo",Info}},false);
  }else if(!initialized&&method!="ping")return Error(id,-32602,"Initialize first or supply MCP request metadata");

  switch(method){
   case "server/discover":
    return Success(id,new Map{{"supportedVersions",Versions},{"capabilities",Capabilities},
     {"_meta",new Map{{Prefix+"serverInfo",Info}}}},true);
   case "ping":return Success(id,new Map(),modern);
   case "tools/list":return Success(id,new Map{{"tools",tools.Select(t=>t.Schema).ToArray()}},modern);
   case "tools/call":
    string name=Get(parameters,"name") as string;
    Tool tool=tools.FirstOrDefault(t=>t.Name==name);
    if(tool==null)return Error(id,-32602,"Unknown tool");
    var args=Get(parameters,"arguments") as Map;
    if(args==null&&parameters.ContainsKey("arguments"))return Error(id,-32602,"Invalid arguments");
    return Success(id,Call(tool,args??new Map()),modern);
   default:return Error(id,-32601,"Method not found");
  }
 }
 static Map ToolError(string message){
  return new Map{{"isError",true},{"content",new[]{new {type="text",text=message}}}};
 }
 Map Call(Tool tool,Map args){
  var pipeArgs=new Dictionary<string,string>();
  if(tool.Command=="scene.apply"){
   string scene=Get(args,"name") as string;
   if(args.Count!=1||!Scenes.Contains(scene))return ToolError("仅接受 name 参数，取值为 daily、gaming、cinema 或 focus。");
   pipeArgs.Add("name",scene);
   pipeArgs.Add("preview","on");
  }else if(args.Count!=0)return ToolError("此工具不接受参数。");

  // The desktop dispatches requests on its UI thread. Pace sequential calls even for a busy client.
  if(lastCall.IsRunning)Thread.Sleep((int)Math.Max(0,100-lastCall.ElapsedMilliseconds));
  lastCall.Restart();
  string error;
  var response=CommandClient.Send(tool.Command,pipeArgs,1500,out error);
  if(response==null)return ToolError(error);
  if(!true.Equals(Get(response,"ok")))return ToolError(Get(response,"message") as string??"ABox 命令未完成。");
  var data=Get(response,"data") as Map;
  if(data!=null&&tool.Command=="wallpaper.status"){
   var displays=Get(data,"displays") as IEnumerable;
   if(displays!=null)foreach(var display in displays.OfType<Map>())display.Remove("file");
  }
  if(data!=null&&tool.Command=="hardware.status"){
   data.Remove("BoardSensors"); // Omit internal sensor IDs and local volume paths.
   data.Remove("Volumes");
  }
  return new Map{{"isError",false},{"structuredContent",response},
   {"content",new[]{new {type="text",text=CommandPipe.Serialize(response)}}}};
 }
}
}
