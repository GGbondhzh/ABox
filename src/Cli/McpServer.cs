using System;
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
 static readonly object Info=new {name="abox",version="1.0.0"};
 static readonly object Capabilities=new {tools=new Map()};
 readonly Stopwatch lastCall=new Stopwatch();
 bool initialized;

 readonly AiCommandTool[] tools;
 McpServer(bool allowWallpaper){tools=AiCommandTool.Allowed(allowWallpaper).ToArray();}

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
   case "tools/list":return Success(id,new Map{{"tools",tools.Select(t=>t.McpSchema).ToArray()}},modern);
   case "tools/call":
    string name=Get(parameters,"name") as string;
    var tool=tools.FirstOrDefault(t=>t.Name==name);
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
 Map Call(AiCommandTool tool,Map args){
  string error;
  var pipeArgs=tool.Prepare(args,out error);
  if(pipeArgs==null)return ToolError(error);

  // The desktop dispatches requests on its UI thread. Pace sequential calls even for a busy client.
  if(lastCall.IsRunning)Thread.Sleep((int)Math.Max(0,100-lastCall.ElapsedMilliseconds));
  lastCall.Restart();
  var response=CommandClient.Send(tool.Command,pipeArgs,1500,out error);
  if(response==null||!tool.Clean(response,out error))return ToolError(error);
  return new Map{{"isError",false},{"structuredContent",response},
   {"content",new[]{new {type="text",text=CommandPipe.Serialize(response)}}}};
 }
}
}
