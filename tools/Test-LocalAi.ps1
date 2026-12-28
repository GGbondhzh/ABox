#requires -Version 5.1
# Offline integration test. Load the compiled chat engine and runtime without running Main.
# Model replies come from an ephemeral loopback listener. No write is ever approved.
[CmdletBinding()]
param([string]$Path)
$ErrorActionPreference = 'Stop'
if (!$Path) { $Path = Join-Path $PSScriptRoot '..\bin\ABox.exe' }
$exe = (Resolve-Path -LiteralPath $Path).ProviderPath
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath -Path $exe
    if ($LASTEXITCODE) { throw 'Local AI test failed in Windows PowerShell.' }
    return
}
if (![Environment]::Is64BitProcess) { throw 'Use 64-bit Windows PowerShell.' }

$source = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

public sealed class ABoxLocalAiTests {
 delegate string Ask(int port,string model,string question,bool wallpaper,Action<string> text,Action<string> trace,
                     Func<string,bool> confirm,CancellationToken token);
 readonly TcpListener server=new TcpListener(IPAddress.Loopback,0);
 readonly JavaScriptSerializer json=new JavaScriptSerializer();
 readonly List<string> updates=new List<string>(),events=new List<string>(),prompts=new List<string>();
 Ask ask;
 int port,checks;
 Map request;
 string answer;

 void Check(bool ok,string label){
  if(!ok)throw new InvalidOperationException("Local AI test failed: "+label);
  checks++;
 }
 static string Line(Stream s){
  var b=new StringBuilder();
  while(b.Length<8192){
   int c=s.ReadByte();
   if(c<0)throw new EndOfStreamException();
   if(c=='\n')return b.ToString().TrimEnd('\r');
   b.Append((char)c);
  }
  throw new InvalidDataException("Oversized HTTP header");
 }
 static void Send(Stream s,string text){
  var b=Encoding.UTF8.GetBytes(text);s.Write(b,0,b.Length);
 }
 void ReadRequest(Stream s){
  Check(Line(s).StartsWith("POST /v1/chat/completions HTTP/"),"loopback chat endpoint");
  string line;int length=0;
  while((line=Line(s))!=""){
   if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Substring(15));
   if(line.IndexOf("100-continue",StringComparison.OrdinalIgnoreCase)>=0)Send(s,"HTTP/1.1 100 Continue\r\n\r\n");
  }
  Check(length>0&&length<1024*1024,"request size");
  var bytes=new BinaryReader(s).ReadBytes(length);
  Check(bytes.Length==length,"complete request");
  request=(Map)json.DeserializeObject(Encoding.UTF8.GetString(bytes));
 }
 static IEnumerable<Map> Rows(Map map,string field){return ((IEnumerable)map[field]).Cast<Map>();}
 string Frame(object delta,string finish=null){
  return "data: "+json.Serialize(new{choices=new[]{new{delta,finish_reason=finish}}})+"\n\n";
 }
 string Reply(object message,string finish="stop"){
  return json.Serialize(new{choices=new[]{new{message,finish_reason=finish}}});
 }
 static object Call(string name,string args,string id="c1"){
  return new{id,type="function",function=new{name,arguments=args}};
 }
 const string Done="data: [DONE]\n\n";
 void Exchange(string question,string body,bool writes=false,bool stream=false,bool cancel=false,
               bool error=false,string status="200 OK",string model="mock"){
  request=null;answer=null;updates.Clear();events.Clear();prompts.Clear();
  using(var cts=new CancellationTokenSource(10000))
  using(var first=new ManualResetEventSlim()){
   var task=Task.Run<Exception>(delegate{
    try{
     answer=ask(port,model,question,writes,t=>{updates.Add(t);first.Set();},events.Add,
                label=>{prompts.Add(label);return false;},cts.Token);
     return null;
    }catch(Exception e){return e;}
   });
   try{
    var accept=server.AcceptTcpClientAsync();
    if(Task.WaitAny(new Task[]{accept,task},5000)!=0)
     throw new Exception("No request for "+question,task.IsCompleted?task.Result:null);
    using(var socket=accept.Result){
     socket.ReceiveTimeout=5000;
     var s=socket.GetStream();
     ReadRequest(s);
     Check((string)request["model"]==model&&true.Equals(request["stream"]),"model and streaming");
     Check((string)Rows(request,"messages").Last()["content"]==question,"current question");
     var names=Rows(request,"tools").Select(t=>(string)((Map)t["function"])["name"]).ToArray();
     Check(names.Length==(writes?9:6)&&names.Contains("abox_wallpaper_pause")==writes,"tools match permission");
     string extra=status.StartsWith("3")?"Location: http://127.0.0.1:"+port+"/redirect\r\n":"";
     string mime=stream?"text/event-stream":"application/json";
     Send(s,"HTTP/1.1 "+status+"\r\nConnection: close\r\n"+extra+"Content-Type: "+mime+"; charset=utf-8\r\n"+
            "Content-Length: "+(Encoding.UTF8.GetByteCount(body)*(cancel?32:1))+"\r\n\r\n"+body);
     if(cancel){
      // Keep the response incomplete to exercise interruption of a blocked read.
      // The UI coalesces updates. Keep sending visible deltas until one reaches the callback.
      for(int i=0;i<25&&!first.Wait(100);i++)Send(s,body);
      Check(first.IsSet,"partial text before end of stream");
      cts.Cancel();
      Check(task.Wait(3000),"cancel interrupts an open response");
     }
    }
    Check(task.Wait(4000),"bounded completion: "+question);
    Check(!server.Pending(),"no redirect or unexpected follow-up: "+question);
   }finally{if(!task.IsCompleted)cts.Cancel();}
   if(cancel)Check(task.Result is OperationCanceledException,"cancelled request");
   else if(error)Check(task.Result is InvalidOperationException&&prompts.Count==0,"rejected: "+question);
   else if(task.Result!=null)throw new Exception("Unexpected failure: "+question,task.Result);
  }
 }
 void ExerciseRuntime(Assembly app){
  // Status sees our own listener as a foreign service. Never call any lifecycle
  // method or SelectModel, which could launch Basalt even for a config check.
  var type=app.GetType("AWall.LocalAiRuntime",true);
  var root=Path.Combine(Path.GetTempPath(),"ABox-test-"+Guid.NewGuid().ToString("N"));
  var engine=Path.Combine(root,"Basalt");
  var bin=Path.Combine(engine,"bin");
  var exe=Path.Combine(bin,"basalt.exe");
  var config=Path.Combine(engine,"basalt_config.json");
  var model=Path.Combine(engine,"fake.basalt");
  var runtime=Activator.CreateInstance(type,new object[]{root});
  Func<Map> status=()=>json.Deserialize<Map>(json.Serialize(type.GetMethod("Status").Invoke(runtime,null)));
  var state=status();
  Check(!(bool)state["Installed"]&&!(bool)state["Running"]&&!(bool)state["MiniInstalled"],"empty AI root");
  Directory.CreateDirectory(bin);
  try{
   File.WriteAllBytes(exe,new byte[0]);
   var entry=new{model="fake.basalt",alias="test",vision="dynamic"};
   var loopback=new{host="127.0.0.1",port};
   File.WriteAllText(config,json.Serialize(new{version=2,server=loopback,models=new[]{entry}}));
   state=status();
   Check((bool)state["Installed"]&&(bool)state["Running"]&&!(bool)state["Owned"]&&!(bool)state["Loaded"]&&
         !server.Pending(),"foreign listener is never queried or claimed");
   Check((int)state["Port"]==port&&(string)state["Alias"]=="test"&&(bool)state["Vision"]&&
         (string)state["ModelPath"]==model&&!(bool)state["ModelAvailable"],"relative missing model");
   foreach(var invalid in new object[]{
    new{version=2,server=new{host="0.0.0.0",port},models=new[]{entry}},
    new{version=2,server=new{port=65536},models=new[]{entry}},
    new{version=2,server=loopback,models=new[]{entry,entry}}}){
    string original=json.Serialize(invalid);
    File.WriteAllText(config,original);
    state=status();
    Check(!((bool)state["Running"]||(bool)state["Owned"])&&
          ((string)state["Detail"]).StartsWith("\u83b7\u53d6\u72b6\u6001\u5931\u8d25")&&
          File.ReadAllText(config)==original,"invalid configuration rejected unchanged: "+original);
   }
   var require=type.GetMethod("RequireModel",BindingFlags.Static|BindingFlags.NonPublic);
   Action<string,string> reject=(path,label)=>{
    bool rejected=false;
    try{require.Invoke(null,new object[]{path});}
    catch(TargetInvocationException ex){rejected=ex.InnerException is InvalidOperationException;}
    Check(rejected,"invalid model rejected: "+label);
   };
   reject("fake.basalt","relative path");
   reject(model,"missing file");
   reject(exe,"wrong extension");
   File.WriteAllText(model,"BASALTMF");
   reject(model,"truncated model");
   File.WriteAllBytes(model,new byte[65536]);
   reject(model,"invalid magic bytes");
  }finally{
   File.Delete(model);File.Delete(config);File.Delete(exe);
   Directory.Delete(bin);Directory.Delete(engine);Directory.Delete(root);
  }
 }
 void Exercise(Assembly app){
  var chat=app.GetType("AWall.LocalAiChat",true);
  ask=(Ask)Delegate.CreateDelegate(typeof(Ask),Activator.CreateInstance(chat,true),chat.GetMethod("Ask"));
  server.Start();port=((IPEndPoint)server.LocalEndpoint).Port;
  ExerciseRuntime(app);
  Exchange("first",Frame(new{reasoning_content="hidden"})+Frame(new{content="\u4f60"})+
           Frame(new{content="\u597d"},"stop")+Done,stream:true);
  Check(answer=="\u4f60\u597d"&&updates.Last()==answer&&
        !updates.Any(v=>v.Contains("hidden")),"UTF-8 stream, cumulative text, private reasoning ignored");
  Exchange("second",Reply(new{role="assistant",content="second answer"}));
  Check(answer=="second answer"&&Rows(request,"messages").Skip(1).Select(m=>(string)m["content"])
        .SequenceEqual(new[]{"first","\u4f60\u597d","second"}),"successful history, JSON fallback");

  var pause=Call("abox_wallpaper_pause","{}");
  Exchange("disabled",Reply(new{tool_calls=new[]{pause}},"tool_calls"),error:true);
  Exchange("unknown",Reply(new{tool_calls=new[]{pause,Call("not_allowed","{}","c2")}},"tool_calls"),writes:true,error:true);
  Exchange("bad arguments",Reply(new{tool_calls=new[]{Call("abox_scene_preview","{\"name\":\"gaming\",\"preview\":\"off\"}")}},"tool_calls"),error:true);
  Exchange("duplicate ID",Reply(new{tool_calls=new[]{pause,pause}},"tool_calls"),writes:true,error:true);
  var fragmented=Frame(new{tool_calls=new[]{new{index=0,id="c1",type="function",function=new{name="abox_wallpaper_",arguments="{"}}}})+
                 Frame(new{tool_calls=new[]{new{index=0,function=new{name="pause",arguments="}"}}}},"tool_calls")+Done;
  Exchange("decline",fragmented,writes:true,stream:true);
  Check(prompts.Count==1&&answer.Contains("\u53d6\u6d88")&&events.Contains(answer),"one prompt, decline, no dispatch");
  Exchange("truncated",fragmented.Replace(Done,""),writes:true,stream:true,error:true);
  Exchange("interrupted",Frame(new{content="partial"}),stream:true,cancel:true);
  Exchange("invalid JSON","{",error:true);
  Exchange("empty",Reply(new{content=""}),error:true);
  Exchange("length",Reply(new{content="incomplete"},"length"),error:true);
  Exchange("unavailable","{}",error:true,status:"503 Service Unavailable");
  Exchange("redirect","{}",error:true,status:"307 Temporary Redirect");
  Exchange("recover",Reply(new{content="ok"}));
  Check(Rows(request,"messages").Skip(1).Select(m=>(string)m["content"])
        .SequenceEqual(new[]{"first","\u4f60\u597d","second","second answer","recover"})&&answer=="ok",
        "failed and declined turns do not enter history");
  Exchange("other model",Reply(new{content="ok"}),model:"mock2");
  Check(Rows(request,"messages").Count()==2,"model changes clear history");

  // Inspect the scene mapping without sending anything over the desktop command pipe.
  var tool=app.GetType("AWall.AiCommandTool",true);
  var allowed=(IEnumerable)tool.GetMethod("Allowed").Invoke(null,new object[]{false});
  object preview=allowed.Cast<object>().Single(x=>(string)tool.GetField("Name").GetValue(x)=="abox_scene_preview");
  var args=new object[]{new Map{{"name","gaming"}},null};
  var mapped=(Dictionary<string,string>)tool.GetMethod("Prepare").Invoke(preview,args);
  Check(args[1]==null&&mapped.Count==2&&mapped["name"]=="gaming"&&mapped["preview"]=="on","forced preview");
 }
 public static int Run(string path){
  var tests=new ABoxLocalAiTests();
  try{tests.Exercise(Assembly.Load(File.ReadAllBytes(path)));return tests.checks;}
  finally{tests.server.Stop();}
 }
}
'@
if (!('ABoxLocalAiTests' -as [type])) {
    Add-Type -TypeDefinition $source -Language CSharp -ReferencedAssemblies 'System.dll','System.Core.dll','System.Web.Extensions.dll'
}
$checks = [ABoxLocalAiTests]::Run($exe)
Write-Output "Local AI checks passed ($checks). Simulated model, no desktop or hardware actions."
