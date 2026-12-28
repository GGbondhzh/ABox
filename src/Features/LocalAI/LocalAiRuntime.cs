using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace AWall {
internal sealed class LocalAiStatus {
 public string ModelPath="",Alias="",Detail="";
 public int Port=8080;
 public bool Installed,Running,Owned,Loaded,Loading,Vision,MiniInstalled,ModelAvailable;
}

// Called on a worker thread. The selected directory contains the Basalt and MiniSkydive installations.
// Only explicit Start/SelectModel/LaunchMiniSkydive operations may run an executable.
internal sealed class LocalAiRuntime {
 readonly string engine,exe,config,mini,miniPython,miniConfig;
 static readonly Encoding Utf8=new UTF8Encoding(false,true);

 public LocalAiRuntime(string root){
  if(String.IsNullOrWhiteSpace(root)||!Path.IsPathRooted(root)||root.StartsWith(@"\\"))return;
  root=Path.GetFullPath(root);
  engine=Path.Combine(root,"Basalt");
  exe=Path.Combine(engine,"bin","basalt.exe");
  config=Path.Combine(engine,"basalt_config.json");
  mini=Path.Combine(root,"MiniSkydive");
  miniConfig=Path.Combine(mini,"local.toml");
  miniPython=Path.Combine(mini,"MiniSkydive-Windows",".venv","Scripts","python.exe");
 }
 static object Get(Map obj,string key){
  object value;
  return obj!=null&&obj.TryGetValue(key,out value)?value:null;
 }
 static string Text(Map obj,string key){return Convert.ToString(Get(obj,key));}
 static Map ReadJson(string json){return new JavaScriptSerializer().DeserializeObject(json) as Map;}
 static string Serialize(object obj){return new JavaScriptSerializer().Serialize(obj);}
 static InvalidOperationException Error(string text){return new InvalidOperationException(text);}
 static void Run(string action,Action work){
  try{work();}
  catch(InvalidOperationException){throw;}
  catch(Exception e){throw new InvalidOperationException(action+"失败。"+e.Message,e);}
 }
 static string Origin(int port){return "http://127.0.0.1:"+port;}
 Map ReadSettings(LocalAiStatus state,out Map entry){
  Map settings=File.Exists(config)?ReadJson(File.ReadAllText(config,Utf8)):new Map {
   {"version",2},{"server",new Map{{"host","127.0.0.1"},{"port",8080},{"image-remote-only",true}}},
   {"models",new[]{new Map{{"kv","int8"},{"max-context",32768},{"idle-unload",600},{"fit-max-tokens",true},{"reasoning-effort","none"}}}}
  };
  var models=Get(settings,"models") as object[];
  if(!object.Equals(Get(settings,"version"),2)||models==null||models.Length!=1||!(models[0] is Map))
   throw Error("需要 Basalt v2 单模型配置，未修改原配置。");
  var server=Get(settings,"server") as Map;
  if(settings.ContainsKey("server")&&server==null)throw Error("Basalt 的 server 配置无效。");
  foreach(string key in new[]{"host","web-host"})
   if(Get(server,key)!=null&&Text(server,key)!="127.0.0.1")throw Error("本地助手只可连接 127.0.0.1。");
  if(Get(server,"listen-fd")!=null)throw Error("本地助手不支持共享监听套接字。");
  if(Get(server,"port")!=null)state.Port=Convert.ToInt32(server["port"]);
  if(state.Port<=0||state.Port>65535)throw Error("Basalt 端口无效。");
  entry=(Map)models[0];
  var path=Text(entry,"model");
  if(!String.IsNullOrWhiteSpace(path))state.ModelPath=Path.GetFullPath(Path.Combine(engine,path));
  state.Alias=Text(entry,"alias");
  string vision=Convert.ToString(Get(entry,"vision")??Get(Get(settings,"engine") as Map,"vision"));
  state.Vision=vision.Length!=0&&vision!="off";
  return settings;
 }
 static Map Request(int port,string route,bool post){
  var req=(HttpWebRequest)WebRequest.Create(Origin(port)+route);
  req.Proxy=null;req.AllowAutoRedirect=false;req.KeepAlive=false;
  req.Timeout=req.ReadWriteTimeout=post?180000:3500;
  if(post){
   req.Method="POST";req.ContentType="application/json";req.ContentLength=2;
   using(var body=req.GetRequestStream())body.Write(new byte[]{123,125},0,2);
  }
  HttpWebResponse response;
  try{response=(HttpWebResponse)req.GetResponse();}
  catch(WebException e){
   response=e.Response as HttpWebResponse;
   if(response==null)throw Error("无法连接本机 Basalt 服务。"+e.Message);
  }
  using(response)
  using(var reader=new StreamReader(response.GetResponseStream(),Utf8)){
   if(response.StatusCode!=HttpStatusCode.OK&&!(route=="/health"&&response.StatusCode==HttpStatusCode.ServiceUnavailable))
    throw Error("Basalt 暂时无法完成操作（HTTP "+(int)response.StatusCode+"），请等推理结束后重试。");
   return ReadJson(reader.ReadToEnd());
  }
 }
 LocalAiStatus Inspect(LocalAiStatus state){
  state.Installed=File.Exists(exe);
  state.MiniInstalled=File.Exists(miniPython)&&File.Exists(miniConfig)&&File.Exists(Path.Combine(mini,"local.py"));
  if(!state.Installed){state.Detail="请选择包含 Basalt 的本地 AI 目录。";return state;}
  Map entry;
  ReadSettings(state,out entry);
  state.ModelAvailable=String.Equals(Path.GetExtension(state.ModelPath),".basalt",StringComparison.OrdinalIgnoreCase)
    &&!state.ModelPath.StartsWith(@"\\")&&File.Exists(state.ModelPath);
  int pid=LocalAiRuntimeJob.Listener(state.Port);
  if(pid==0){
   state.Detail=state.ModelAvailable?"服务未启动":state.ModelPath.Length==0?"请选择 .basalt 模型文件。":"模型文件不存在，请重新选择。";
   return state;
  }
  state.Running=true;
  if(!LocalAiRuntimeJob.Owns(pid,engine)){
   state.Detail="端口 "+state.Port+" 已被其他服务占用。";
   return state;
  }
  var health=Request(state.Port,"/health",false);
  if(Text(health,"service")!="basalt")throw Error("本机端口未返回 Basalt 状态。");
  state.Owned=true;
  state.Loaded=true.Equals(Get(health,"loaded"));
  state.Loading=true.Equals(Get(health,"loading"))||Text(health,"status")=="starting";
  if(Get(health,"images")!=null)state.Vision=true.Equals(health["images"]);
  string active=Text(health,"model");
  if(active.Length>0)state.Alias=active;
  string percent=Text(health,"percent");
  state.Detail=state.Loading?"模型加载中"+(percent.Length>0?" "+percent+"%":""):state.Loaded?"模型已就绪":"服务运行中，模型未加载";
  return state;
 }
 public LocalAiStatus Status(){
  var state=new LocalAiStatus();
  try{return Inspect(state);}
  catch(Exception e){state.Detail="获取状态失败。"+e.Message;return state;}
 }
 static void RequireModel(string path){
  if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path)||path.StartsWith(@"\\")||
     !String.Equals(Path.GetExtension(path),".basalt",StringComparison.OrdinalIgnoreCase)||!File.Exists(path))
   throw Error("请先选择本地 .basalt 模型文件。");
  using(var reader=new BinaryReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))){
   if(reader.BaseStream.Length<65536||Encoding.ASCII.GetString(reader.ReadBytes(8))!="BASALTMF")
    throw Error("模型文件无效或下载不完整。");
  }
 }
 void Validate(string file){
  var info=new ProcessStartInfo(exe,"config check \""+file+"\""){
   WorkingDirectory=engine,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true
  };
  using(var p=Process.Start(info)){
   var failure=p.StandardError.ReadToEndAsync();
   p.StandardOutput.ReadToEndAsync();
   if(!p.WaitForExit(20000)){
    try{p.Kill();}catch(InvalidOperationException){}
    throw Error("Basalt 配置校验超时。");
   }
   if(p.ExitCode!=0)throw Error("Basalt 配置未通过校验。"+failure.Result.Trim());
  }
 }
 public void Start(){Start(CancellationToken.None);}
 public void Start(CancellationToken cancel){Run("启动 Basalt",delegate{
  cancel.ThrowIfCancellationRequested();
  var state=Inspect(new LocalAiStatus());
  if(!state.Installed)throw Error(state.Detail);
  if(!state.Running){
   if(LocalAiRuntimeJob.Listener(state.Port)!=0)throw Error(state.Detail);
   RequireModel(state.ModelPath);
   Validate(config);
   cancel.ThrowIfCancellationRequested();
   LocalAiRuntimeJob.Start(exe,config,engine);
  }
  var wait=Stopwatch.StartNew();
  bool loading=false;
  while(wait.Elapsed.TotalSeconds<180){
   cancel.ThrowIfCancellationRequested();
   if(state.Running&&!state.Owned)throw Error(state.Detail);
   if(state.Running&&!state.Loading){
    if(state.Loaded)return;
    if(!loading){Request(state.Port,"/v1/load",true);loading=true;}
   }
   if(!LocalAiRuntimeJob.Exists())throw Error("Basalt 已退出，请检查模型兼容性、依赖和可用显存。");
   if(cancel.WaitHandle.WaitOne(450))cancel.ThrowIfCancellationRequested();
   state=Inspect(new LocalAiStatus());
  }
  throw Error("等待模型加载超时，请刷新状态。");
 });}
 void Unload(bool stop){
  var state=Inspect(new LocalAiStatus());
  if(!state.Running||!state.Owned)throw Error(state.Detail);
  if(state.Loading)throw Error("模型正在加载，请稍后重试。");
  if(state.Loaded){
   Request(state.Port,"/v1/unload",true);
   var after=Inspect(new LocalAiStatus());
   if(!after.Owned||after.Loading||after.Loaded)throw Error("没有确认显存释放，请刷新状态。");
  }
  if(!stop)return;
  LocalAiRuntimeJob.Stop(state.Port,engine);
  for(int i=0;i<50&&LocalAiRuntimeJob.Exists();i++)Thread.Sleep(100);
  if(LocalAiRuntimeJob.Exists())throw Error("服务尚未退出，请稍后重试。");
 }
 public void Stop(){Run("停止 Basalt",delegate{Unload(true);});}
 public void Release(){Run("释放显存",delegate{Unload(false);});}

 static string UpdateMini(string original,int port,string alias,bool qwen){
  var section=Regex.Match(original,@"(?ms)^\[llm\][^\n]*\n.*?(?=^\[|\z)");
  if(!section.Success)throw Error("MiniSkydive 配置缺少 [llm]。");
  var block=section.Value;
  var values=new[]{new[]{"base_url",Origin(port)+"/v1"},new[]{"model",alias},new[]{"dialect",qwen?"qwen4":"openai"}};
  foreach(var setting in values){
   var key=new Regex(@"(?m)^[ \t]*"+setting[0]+@"[ \t]*=[^\r\n]*");
   string line=setting[0]+" = "+Serialize(setting[1]);
   block=key.IsMatch(block)?key.Replace(block,delegate(Match m){return line;}):block+Environment.NewLine+line+Environment.NewLine;
  }
  return original.Substring(0,section.Index)+block+original.Substring(section.Index+section.Length);
 }
 public void SelectModel(string absolutePath,bool vision){Run("选择模型",delegate{
  if(!File.Exists(exe))throw Error("未找到 Basalt，请先设置本地 AI 目录。");
  RequireModel(absolutePath);
  var state=new LocalAiStatus();
  Map entry;
  Map settings=ReadSettings(state,out entry);
  string path=Path.GetFullPath(absolutePath);
  bool same=String.Equals(path,state.ModelPath,StringComparison.OrdinalIgnoreCase);
  bool qwen=Path.GetFileNameWithoutExtension(path).IndexOf("qwen4",StringComparison.OrdinalIgnoreCase)>=0;
  string alias=same&&!String.IsNullOrEmpty(state.Alias)?state.Alias:qwen?"qwen4":"local";
  entry["model"]=path.Replace('\\','/');entry["alias"]=alias;
  entry["vision"]=vision?"dynamic":"off";
  if(!same&&!qwen)entry.Remove("ple-io");
  var suffix="."+Guid.NewGuid().ToString("N")+".tmp";
  var temp=config+suffix;
  var miniTemp=miniConfig+suffix;
  bool updateMini=File.Exists(miniConfig);
  try{
   File.WriteAllText(temp,Serialize(settings),Utf8);
   Validate(temp);
   if(updateMini)File.WriteAllText(miniTemp,UpdateMini(File.ReadAllText(miniConfig,Utf8),state.Port,alias,qwen),Utf8);
   // Never stop the old server until both replacement files have been staged and checked.
   if(LocalAiRuntimeJob.Listener(state.Port)!=0)Unload(true);
   if(updateMini)File.Replace(miniTemp,miniConfig,miniConfig+".prev");
   try{
    if(File.Exists(config))File.Replace(temp,config,config+".prev");
    else File.Move(temp,config);
   }catch{
    if(updateMini)File.Replace(miniConfig+".prev",miniConfig,null);
    throw;
   }
  }finally{File.Delete(temp);if(updateMini)File.Delete(miniTemp);}
 });}
 public void LaunchMiniSkydive(){Run("启动 MiniSkydive",delegate{
  var state=Inspect(new LocalAiStatus());
  if(!state.MiniInstalled)throw Error("未找到 MiniSkydive 的本地授权启动器。");
  if(!state.Vision)throw Error("请先为模型开启图片输入。");
  if(!state.Loaded)Start();
  state=Inspect(new LocalAiStatus());
  if(!state.Owned||!state.Loaded||!state.Vision)throw Error("视觉模型尚未就绪。");
  // The launcher shows the consent prompt. Never pre-fill preview or desktop-control choices.
  using(var p=Process.Start(new ProcessStartInfo(miniPython,"-I -B -X utf8 local.py desktop"){
   WorkingDirectory=mini,UseShellExecute=false,CreateNoWindow=false
  })){}
 });}
}
}
