using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;

namespace AWall {
// One wallpaper surface per display: a HostWindow plus the cheapest engine for what it shows.
//   MP4      -> MfVideoPlayer (Media Foundation hardware decode; WebView2 video.html when the codec is missing)
//   PKG/HTML -> one WebView2 controller in a shared slim environment (PKG entries streamed from PkgArchive)
// Load() replaces the content in place: the same decoder or the same browser page takes the next item,
// so a switch never starts a second browser or decoder for the same screen.
public sealed class Player : IDisposable {
 static Player(){Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR","FF000000",EnvironmentVariableTarget.Process);}
 public static string VideoBackend="builtin"; // builtin (Media Foundation) | webview2
 public static string PkgQuality="high";      // high | medium | low | off (WebWallGL post-processing)
 // .localhost never leaves the machine: .local names went to mDNS first (every page on the bare host stalled 2 s),
 // and other made-up names went through DNS / proxy lookups that slowed each PKG entry request by seconds.
 const string AppHost="awall.localhost";
 const string WebViewArgs="--autoplay-policy=no-user-gesture-required --disable-features=CalculateNativeWinOcclusion,Translate,OptimizationHints,MediaRouter,DialMediaRouteProvider,InterestFeedContentSuggestions,AutofillServerCommunication,BackForwardCache,SpareRendererForSitePerProcess --disable-background-networking --disable-component-update --disable-sync --disable-default-apps --disable-extensions --disable-domain-reliability --disable-client-side-phishing-detection --disable-speech-api --no-first-run --mute-audio";

 // ---- Shared WebView2 environments. Each is a slot with a reference count. A browser that refuses a new
 // controller (0x8007139F, seen while another of its WebViews lives under the shell's WorkerW) is retired:
 // later players get a fresh slot in another profile folder; a retired slot drains after its last player.
 sealed class EnvSlot {public Task<CoreWebView2Environment> Task;public string Profile;public int Refs;public bool Retired,Drained;}
 static readonly object envLock=new object();
 static EnvSlot currentEnv;
 static readonly HashSet<string> busyProfiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

 static EnvSlot AcquireEnvironment(){
  lock(envLock){
   if(currentEnv!=null&&!currentEnv.Retired){currentEnv.Refs++;return currentEnv;}
   int n=0;string profile;do{profile=Path.Combine(AppPaths.Data,"WebView2","shared-"+n++);}while(busyProfiles.Contains(profile));
   busyProfiles.Add(profile);
   var slot=new EnvSlot(){Profile=profile,Refs=1,Task=CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions(WebViewArgs))};
   currentEnv=slot;
   slot.Task.ContinueWith(t=>{if(t.Status!=TaskStatus.RanToCompletion)lock(envLock){slot.Retired=slot.Drained=true;if(currentEnv==slot)currentEnv=null;busyProfiles.Remove(slot.Profile);}},TaskContinuationOptions.ExecuteSynchronously);
   return slot;
  }
 }
 static void ReleaseEnvironment(EnvSlot slot,bool retire){
  if(slot==null)return;
  lock(envLock){
   if(retire)slot.Retired=true;
   if(slot.Refs>0)slot.Refs--;
   if(currentEnv==slot&&(retire||slot.Refs==0))currentEnv=null;
   if(slot.Refs>0||slot.Drained)return;
   slot.Drained=true;
  }
  slot.Task.ContinueWith(t=>{
   if(t.Status!=TaskStatus.RanToCompletion){lock(envLock)busyProfiles.Remove(slot.Profile);return;}
   int done=0;Action free=delegate{if(Interlocked.Exchange(ref done,1)==0)lock(envLock)busyProfiles.Remove(slot.Profile);};
   new Timer(delegate{free();},null,15000,Timeout.Infinite);
   try{t.Result.BrowserProcessExited+=delegate{free();};}catch{free();}
  },TaskContinuationOptions.ExecuteSynchronously);
 }

 // ---- Shared Wallpaper Engine assets (small bounded cache, cleared when no PKG plays)
 static readonly object assetLock=new object();
 static Task<byte[]> materialIndex;
 static readonly Dictionary<string,byte[]> assetCache=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
 static long assetBytes;
 static Task<byte[]> MaterialIndex(){
  lock(assetLock){
   if(materialIndex==null||materialIndex.IsFaulted)materialIndex=Task.Run(delegate{
    var dir=Path.Combine(AppPaths.WeAssets,"materials");
    var names=Directory.Exists(dir)?Directory.GetFiles(dir,"*.tex",SearchOption.AllDirectories).Select(x=>x.Substring(dir.Length+1,x.Length-dir.Length-5).Replace('\\','/')).ToArray():new string[0];
    return Encoding.UTF8.GetBytes(new JavaScriptSerializer(){MaxJsonLength=int.MaxValue}.Serialize(new{names=names}));
   });
   return materialIndex;
  }
 }
 static Task<byte[]> ReadAsset(string path){
  lock(assetLock){byte[] hit;if(assetCache.TryGetValue(path,out hit))return Task.FromResult(hit);}
  return Task.Run(delegate{
   if(!File.Exists(path))return null;
   var bytes=File.ReadAllBytes(path);
   lock(assetLock)if(bytes.Length<=512*1024&&!assetCache.ContainsKey(path)&&assetBytes+bytes.Length<=8L*1024*1024){assetCache[path]=bytes;assetBytes+=bytes.Length;}
   return bytes;
  });
 }
 public static void ClearAssetCache(){lock(assetLock){assetCache.Clear();assetBytes=0;}}

 // ---- Instance
 public readonly Forms.Screen Monitor;
 public readonly HostWindow Host;
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly HashSet<string> warnings=new HashSet<string>();
 readonly Dictionary<string,object> pendingProps=new Dictionary<string,object>();
 readonly Dictionary<int,PkgArchive> archives=new Dictionary<int,PkgArchive>();
 Item item;string log="";
 MfVideoPlayer video;
 EnvSlot envSlot;CoreWebView2Controller controller;CoreWebView2 core;Task webInit;
 string page,propsScript,mediaHost;bool booted;string loadMessage;int loadId;
 TaskCompletionSource<bool> pending;
 bool disposed,occluded,suspended,pauseBusy,propsBusy;bool? paused,appliedPause;
 double lastU=-1,lastV=-1;DispatcherTimer suspendTimer;
 // The page draws its own cover (frozen frame, then the preview) while a scene loads: a desktop cover window cannot
 // sit above WebView2 / swap-chain content. A browser that replaces a playing video stays parked outside the
 // window until its first frame, so the video stays on screen until then.
 Task<byte[]> cover;bool parked;string previewFile;
 static string Mime(string file){string x=Path.GetExtension(file).ToLowerInvariant();return x==".png"?"image/png":x==".gif"?"image/gif":x==".webp"?"image/webp":x==".bmp"?"image/bmp":"image/jpeg";}

 public Item Item {get {return item;}}
 public bool Ready,Failed;
 public string LastError="";
 public int Warnings {get {return warnings.Count;}}
 public bool IsClosed {get {return disposed;}}
 public IntPtr Handle {get {return Host.Hwnd;}}
 public IntPtr ParentHandle {get {return Host.ParentHandle;}}
 public bool NeedsPointer {get {return core!=null&&Ready&&item!=null&&item.Type!="video";}}
 // UI thread only. The player owns this environment slot, which may serve several monitors.
 // The native video path is in-process. Never attribute unrelated msedgewebview2 processes.
 internal int[] RenderProcessIds() {
  if(!disposed&&core!=null&&envSlot!=null&&envSlot.Task.Status==TaskStatus.RanToCompletion)
   try{return envSlot.Task.Result.GetProcessInfos().Select(p=>p.ProcessId).ToArray();}catch{}
  return new int[0];
 }
 public event Action<string> Report;   // status text
 public event Action<Player> Broken;   // failed after it was ready

 public Player(Forms.Screen monitor,bool overlay=false){
  Monitor=monitor;
  Host=new HostWindow(monitor.Bounds.Width,monitor.Bounds.Height,overlay?HostWindow.Kind.Overlay:HostWindow.Kind.Player);
  Host.Resized+=delegate(int w,int h){if(video!=null)video.Resize(w,h);PlaceWeb();};
  Host.ShowOffscreen();
 }

 void PlaceWeb(){if(controller!=null)try{controller.Bounds=new Rectangle(parked?Host.Width:0,0,Host.Width,Host.Height);}catch{}}
 static string Kind(Item x){return x.Type=="video"?"MP4":x.Type=="web"?"网页":"PKG";}
 static bool IsPkg(Item x){return x.Type=="scene"&&Path.GetExtension(x.File).Equals(".pkg",StringComparison.OrdinalIgnoreCase);}
 static string LogPath(Item x){
  string file=x.File??"",dir=Path.GetFileName(Path.GetDirectoryName(file)??"");
  string name=dir==""||new[]{"pkg","mp4","html"}.Contains(dir.ToLowerInvariant())?Path.GetFileNameWithoutExtension(file):dir;
  name=new string((name==""?"unknown":name).Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
  return Path.Combine(AppPaths.Data,(x.Type=="video"?"video-":x.Type=="web"?"web-":"scene-")+name+".log");
 }
 void Write(string line){if(log!="")AppLog.Write(log,DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")+" "+line);}
 void Say(string message){var e=Report;if(e!=null&&!disposed)e(message);}
 void Warn(string message){if(disposed||!warnings.Add(message))return;Write("warn "+message);Say(Kind(item)+" 警告 "+warnings.Count+" 条："+message);}
 void Break(string message){
  if(!dispatcher.CheckAccess()){dispatcher.BeginInvoke(new Action(delegate{Break(message);}));return;}
  if(disposed)return;Write("ERROR "+message);
  if(pending!=null){pending.TrySetException(new InvalidOperationException(message));return;}
  if(!Ready)return;
  Ready=false;Failed=true;LastError=message;Say(Kind(item)+" 播放失败："+message);
  var e=Broken;if(e!=null)e(this);
 }

 // ---- Loading
 internal VideoRun VideoRun {get;private set;}
 internal Task<string> ObserveVideo(){
  // Observing a paused page must not resume the WebView or cancel the occlusion timer.
  if(!Ready||disposed||suspended||VideoRun==null)return Task.FromResult("null");
  if(video!=null)return video.Stats();
  return core==null?Task.FromResult("null"):core.ExecuteScriptAsync("window.awallStats&&window.awallStats()");
 }
 // Shows `next` on this surface; completes once its first frame is presented, throws when it cannot load.
 public async Task Load(Item next){
  if(disposed)throw new ObjectDisposedException("Player");
  bool showing=Ready;
  VideoRun=next.Type=="video"?new VideoRun():null;
  item=next;log=LogPath(next);Ready=Failed=false;LastError="";warnings.Clear();appliedPause=null;
  try{
   if(next.Type=="video"&&VideoBackend!="webview2"){
    try{
     // The swap chain sits under the browser window, so the page keeps showing until the video's first frame.
     if(video==null){video=new MfVideoPlayer(Host.Hwnd,Host.Width,Host.Height);video.Broke+=Break;}
     await video.Open(next.File);
     if(disposed)throw new ObjectDisposedException("Player");
     video.Pause(paused==true); // may still be paused from a browser that was parked over it
     CloseWeb();
     VideoRun.FirstFrame("Media Foundation");
     Loaded("MP4 首帧已就绪（Media Foundation）。");return;
    }catch(Exception e){if(disposed)throw;VideoRun.Failed(e.Message);Write("NATIVE-MF fallback to WebView2: "+e.Message);}
   }
   cover=showing?Freeze():null;
   parked=video!=null;if(parked){video.Pause(true);PlaceWeb();}
   await LoadWeb(next);
   if(parked){parked=false;PlaceWeb();}
   CloseVideo();
   if(VideoRun!=null)VideoRun.FirstFrame("WebView2");
   if(page=="index")try{core.PostWebMessageAsJson("{\"type\":\"reveal\"}");}catch{}
   Loaded(Kind(next)+" 首帧已就绪"+(warnings.Count>0?"；诊断警告 "+warnings.Count+" 条。":"。"));
  }catch(Exception e){
   if(!disposed){Failed=true;LastError=e.Message;Write("ERROR "+e.Message);}
   throw;
  }
 }
 // What the screen shows right now, as a JPEG for the page's cover (captured here, encoded off the UI thread).
 Task<byte[]> Freeze(){
  Bitmap frame=null;try{frame=Host.Capture();}catch{}
  if(frame==null)return null;
  return Task.Run(delegate{
   using(frame)using(var ms=new MemoryStream())using(var p=new EncoderParameters(1)){
    p.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,88L);
    frame.Save(ms,ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==ImageFormat.Jpeg.Guid),p);return ms.ToArray();
   }
  });
 }
 void Loaded(string message){
  Ready=true;Write("READY "+Host.Width+"x"+Host.Height+(video!=null?" native-mf":""));
  if(paused.HasValue)Pause(paused.Value);
  if(item.Type=="web"&&pendingProps.Count>0)FlushProperties();
  Say(message);
 }

 async Task EnsureWeb(){
  if(webInit==null)webInit=CreateWeb();
  await webInit;
  if(disposed)throw new ObjectDisposedException("Player");
 }
 async Task CreateWeb(){
  for(int attempt=1;;attempt++){
   envSlot=AcquireEnvironment();var slot=envSlot;
   var env=await slot.Task;if(disposed)return;
   try{controller=await env.CreateCoreWebView2ControllerAsync(Host.Hwnd);break;}
   catch(System.Runtime.InteropServices.COMException ex){
    if(ex.HResult!=unchecked((int)0x8007139F)||attempt>=2)throw;
    Write("INIT environment refused controller (0x8007139F); retrying in a fresh environment");
    envSlot=null;ReleaseEnvironment(slot,true);
   }
  }
  if(disposed){controller.Close();controller=null;return;}
  controller.DefaultBackgroundColor=Color.Black;PlaceWeb();controller.IsVisible=true;
  core=controller.CoreWebView2;
  try{core.MemoryUsageTargetLevel=CoreWebView2MemoryUsageTargetLevel.Low;core.IsMuted=true;}catch{}
  var s=core.Settings;
  s.AreDefaultContextMenusEnabled=s.AreDevToolsEnabled=s.IsStatusBarEnabled=s.AreHostObjectsAllowed=s.IsZoomControlEnabled=false;
  try{s.IsGeneralAutofillEnabled=s.IsPasswordAutosaveEnabled=s.IsPinchZoomEnabled=s.IsBuiltInErrorPageEnabled=false;}catch{}
  core.SetVirtualHostNameToFolderMapping(AppHost,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene"),CoreWebView2HostResourceAccessKind.DenyCors);
  core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
  core.WebResourceRequested+=Resource;
  core.PermissionRequested+=(o,e)=>e.State=CoreWebView2PermissionState.Deny;
  core.NewWindowRequested+=(o,e)=>e.Handled=true;
  core.DownloadStarting+=(o,e)=>e.Cancel=true;
  core.NavigationStarting+=(o,e)=>{if(!Local(e.Uri))e.Cancel=true;};
  core.ProcessFailed+=(o,e)=>Break("WebView2: "+e.ProcessFailedKind);
  core.WebMessageReceived+=OnMessage;
  core.NavigationCompleted+=(o,e)=>{
   Write("NAV completed ok="+e.IsSuccess+" status="+e.WebErrorStatus);
   if(page=="web"&&!e.IsSuccess&&pending!=null)pending.TrySetException(new InvalidOperationException("网页加载失败："+e.WebErrorStatus));
   if(page=="web"&&e.IsSuccess&&Ready&&paused.HasValue){appliedPause=null;Pause(paused.Value);}
  };
  string shim=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene","web-shim.js");
  if(!File.Exists(shim))throw new FileNotFoundException("缺少 scene\\web-shim.js，请重新构建。",shim);
  await core.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(shim,Encoding.UTF8));
 }
 static bool Local(string uri){Uri u;return Uri.TryCreate(uri,UriKind.Absolute,out u)&&u.Scheme=="https"&&(u.Host==AppHost||u.Host.EndsWith("."+AppHost,StringComparison.OrdinalIgnoreCase));}

 async Task LoadWeb(Item next){
  await EnsureWeb();
  EnsureResumed();
  int id=++loadId;var tcs=new TaskCompletionSource<bool>();pending=tcs;
  try{
   // Every load gets its own media host, so nothing cached for the previous item can answer for this one.
   string host="m"+id+"."+AppHost,old=mediaHost;mediaHost=host;
   core.SetVirtualHostNameToFolderMapping(host,Path.GetDirectoryName(next.File),CoreWebView2HostResourceAccessKind.Allow);
   if(old!=null)try{core.ClearVirtualHostNameToFolderMapping(old);}catch{}
   lock(archives)archives.Clear();
   if(next.Type=="web"){
    if(propsScript!=null)core.RemoveScriptToExecuteOnDocumentCreated(propsScript);
    propsScript=await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__awallProps="+WebProperties.Json(WebProperties.Values(next))+";");
    if(disposed||pending!=tcs)throw new OperationCanceledException();
    page="web";booted=false;Write("WEB navigate "+next.File);
    core.Navigate("https://"+host+"/"+Uri.EscapeDataString(Path.GetFileName(next.File)));
   }else{
    PkgArchive archive=null;previewFile=HostWindow.Sharp(next.Preview,Host.Width,Host.Height)?next.Preview:null;
    if(IsPkg(next)){var index=MaterialIndex();archive=await Task.Run(delegate{return PkgArchive.Open(next.File);});if(disposed||pending!=tcs)throw new OperationCanceledException();}
    if(archive!=null)lock(archives)archives[id]=archive;
    string project=Path.ChangeExtension(next.File,".json");
    loadMessage=new JavaScriptSerializer().Serialize(new{type="load",id=id,mediaBase="https://"+host,quality=PkgQuality,
     video=next.Type=="video"?Path.GetFileName(next.File):null,pkg=IsPkg(next)?Path.GetFileName(next.File):null,
     project=IsPkg(next)&&File.Exists(project)?Path.GetFileName(project):null,streamPkg=archive!=null,pkgId=archive!=null?id:0,fonts=archive!=null?archive.Fonts.ToArray():null,
     cover=cover!=null?"https://pkg."+AppHost+"/cover/"+id:null,preview=previewFile!=null?"https://pkg."+AppHost+"/preview/"+id:null});
    string want=next.Type=="video"?"video":"index";
    if(page==want&&booted)core.PostWebMessageAsJson(loadMessage);
    else{page=want;booted=false;Write("NAV start "+want);core.Navigate("https://"+AppHost+"/"+want+".html"+(want=="index"?"?localAssets=1"+(cover!=null?"&cover="+Uri.EscapeDataString("https://pkg."+AppHost+"/cover/"+id):""):""));}
   }
   if(await Task.WhenAny(tcs.Task,Task.Delay(60000))!=tcs.Task)throw new TimeoutException(Kind(next)+" 加载超时");
   await tcs.Task;
  }finally{if(pending==tcs)pending=null;}
 }

 void OnMessage(object sender,CoreWebView2WebMessageReceivedEventArgs e){
  if(disposed||!Local(e.Source))return;
  try{
   var msg=new JavaScriptSerializer(){MaxJsonLength=4*1024*1024}.Deserialize<Dictionary<string,object>>(e.WebMessageAsJson);
   string type=Convert.ToString(msg["type"]);
   if(page=="web"&&type!="ready"&&type!="diagnostic")return; // third-party pages may only report these
   var val=msg.ContainsKey("value")?msg["value"]:null;var d=val as Dictionary<string,object>;
   if(type=="boot"&&page!="web"){booted=true;Write("BOOT");if(pending!=null&&loadMessage!=null)core.PostWebMessageAsJson(loadMessage);}
   else if(type=="ready"){if(pending!=null&&(page=="web"||(d!=null&&d.ContainsKey("id")&&Convert.ToInt32(d["id"])==loadId))){Write("READY-INFO "+new JavaScriptSerializer().Serialize(val));pending.TrySetResult(true);}}
   else if(type=="error")Break(d!=null&&d.ContainsKey("message")?Convert.ToString(d["message"]):Convert.ToString(val));
   else if(type=="diagnostic"&&d!=null){
    string level=Convert.ToString(d["level"]),message=Convert.ToString(d["message"]);
    if(level=="warn")Warn(message);else Write(level+" "+message);
   }
  }catch(Exception ex){Write("MESSAGE "+ex.Message);}
 }

 // ---- WebView2 resources: shared WE assets, streamed PKG entries, allowlisted CDN libraries
 void Respond(CoreWebView2WebResourceRequestedEventArgs e,byte[] bytes,string mime,int code,string cache){
  if(core==null)return;
  e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(bytes??new byte[0]),code,code==200?"OK":code==302?"Found":code==403?"Forbidden":"Not Found","Content-Type: "+mime+"\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: "+cache);
 }
 void Resource(object s,CoreWebView2WebResourceRequestedEventArgs e){
  try{
   var uri=new Uri(e.Request.Uri);
   if(Local(e.Request.Uri)){
    if(uri.Host=="pkg."+AppHost&&uri.AbsolutePath.StartsWith("/cover/",StringComparison.Ordinal)){if(cover!=null)Deferred(e,cover,"image/jpeg","no-store");else Respond(e,null,"text/plain",404,"no-store");return;}
    if(uri.Host=="pkg."+AppHost&&uri.AbsolutePath.StartsWith("/preview/",StringComparison.Ordinal)){string pf=previewFile;if(pf!=null)Deferred(e,Task.Run(delegate{return File.ReadAllBytes(pf);}),Mime(pf),"no-store");else Respond(e,null,"text/plain",404,"no-store");return;}
    if(uri.Host=="pkg."+AppHost){PkgEntry(e,uri.AbsolutePath.TrimStart('/'));return;}
    if(uri.Host!=AppHost||!uri.AbsolutePath.StartsWith("/api/local-assets",StringComparison.Ordinal))return;
    string rel=Uri.UnescapeDataString(uri.AbsolutePath.Substring(17)).TrimStart('/');
    if(rel==""){Respond(e,Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new{ok=Directory.Exists(AppPaths.WeAssets),roots=new[]{new{id="we",dir="local"}}})),"application/json",200,"no-store");return;}
    if(rel=="we/materials/index.json"){Deferred(e,MaterialIndex(),"application/json","max-age=31536000, immutable");return;}
    string root=AppPaths.WeAssets.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
    var path=rel.StartsWith("we/",StringComparison.Ordinal)?Path.GetFullPath(Path.Combine(root,rel.Substring(3).Replace('/',Path.DirectorySeparatorChar))):"";
    if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)){Respond(e,null,"text/plain",404,"no-store");return;}
    Deferred(e,ReadAsset(path),"application/octet-stream","max-age=31536000, immutable");return;
   }
   if(uri.Scheme=="data"||uri.Scheme=="blob"||uri.Scheme=="about")return;
   if(item!=null&&item.Type=="web"&&WebCdn.Allowed(uri)&&e.Request.Method=="GET"){Cdn(e,uri);return;}
   if(item!=null&&item.Type=="web")Warn("已拦截外部资源 "+uri.Host+"（只放行 jsdelivr / unpkg / cdnjs 的库文件）");
   Respond(e,null,"text/plain",403,"no-store");
  }catch(Exception ex){Write("RESOURCE ERR "+e.Request.Uri+" "+ex.Message);try{Respond(e,null,"text/plain",404,"no-store");}catch{}}
 }
 void PkgEntry(CoreWebView2WebResourceRequestedEventArgs e,string tail){
  int slash=tail.IndexOf('/'),id;PkgArchive archive=null;
  string name=slash>0?Uri.UnescapeDataString(tail.Substring(slash+1)):"";
  if(slash>0&&int.TryParse(tail.Substring(0,slash),out id))lock(archives)archives.TryGetValue(id,out archive);
  if(archive==null||!archive.Has(name)){Respond(e,null,"text/plain",404,"no-store");return;} // missing optional files cost no disk I/O
  Deferred(e,Task.Run(delegate{return archive.Read(name);}),"application/octet-stream","no-store");
 }
 async void Deferred(CoreWebView2WebResourceRequestedEventArgs e,Task<byte[]> work,string mime,string cache){
  CoreWebView2Deferral deferral=null;
  try{deferral=e.GetDeferral();byte[] bytes=null;try{bytes=await work;}catch(Exception ex){Write("DEFERRED "+ex.Message);}if(!disposed)Respond(e,bytes,bytes==null?"text/plain":mime,bytes==null?404:200,cache);}
  catch(Exception ex){Write("DEFERRED ERR "+ex.Message);}
  finally{if(deferral!=null)try{deferral.Complete();}catch{}}
 }
 async void Cdn(CoreWebView2WebResourceRequestedEventArgs e,Uri uri){
  CoreWebView2Deferral deferral=null;
  try{
   deferral=e.GetDeferral();var entry=await WebCdn.Get(uri);if(disposed||core==null)return;
   if(entry.Error!=null){Warn("CDN 资源不可用 "+uri.Host+uri.AbsolutePath+"："+entry.Error);Respond(e,null,"text/plain",404,"no-store");}
   else if(entry.Location!=null)e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(),302,"Found","Location: "+entry.Location+"\r\nAccess-Control-Allow-Origin: *");
   else{if(entry.Downloaded)Write("CDN downloaded "+uri.AbsoluteUri+" "+entry.Body.Length+" bytes");Respond(e,entry.Body,entry.Mime,200,"max-age=31536000, immutable");}
  }catch(Exception ex){Write("CDN "+uri.AbsoluteUri+" "+ex.Message);}
  finally{if(deferral!=null)try{deferral.Complete();}catch{}}
 }

 // ---- Desktop placement
 public void Attach(){Host.Attach(Monitor,false);if(video!=null)video.Resize(Host.Width,Host.Height);}
 public void Present(){Host.Present(Monitor);}

 // ---- Playback, occlusion, properties, pointer
 public async void Pause(bool value){
  if(paused!=value&&VideoRun!=null)VideoRun.Segment++;
  paused=value;
  if(video!=null){video.Pause(value);return;}
  if(disposed||!Ready||core==null||pauseBusy)return;
  if(!value)EnsureResumed();
  pauseBusy=true;
  try{
   while(!disposed&&Ready&&core!=null&&appliedPause!=paused){
    bool want=paused.Value;
    if(suspended&&want){appliedPause=true;break;}
    await core.ExecuteScriptAsync("window.awallPause&&window.awallPause("+(want?"true":"false")+")");
    appliedPause=want;
   }
  }catch(Exception ex){Write("PAUSE "+ex.Message);}
  finally{pauseBusy=false;}
 }
 // Desktop fully hidden (fullscreen app, lock, idle overlay): after 2.5 s hide and suspend the renderer.
 public void SetOccluded(bool value){
  if(disposed||occluded==value)return;
  occluded=value;StopSuspendTimer();
  if(core==null)return;
  if(!value){EnsureResumed();return;}
  suspendTimer=new DispatcherTimer(TimeSpan.FromMilliseconds(2500),DispatcherPriority.Background,async delegate{
   StopSuspendTimer();
   if(disposed||!occluded||!Ready||core==null||suspended||pending!=null)return;
   try{controller.IsVisible=false;bool ok=await core.TrySuspendAsync();if(!disposed&&occluded&&ok){suspended=true;Write("SUSPENDED");}else if(!disposed&&!occluded)EnsureResumed();}catch{}
  },dispatcher);
 }
 void StopSuspendTimer(){if(suspendTimer!=null){suspendTimer.Stop();suspendTimer=null;}}
 void EnsureResumed(){
  StopSuspendTimer();if(disposed||core==null)return;
  if(suspended){suspended=false;try{core.Resume();}catch{}Write("RESUMED");}
  try{if(!controller.IsVisible)controller.IsVisible=true;}catch{}
 }
 public void SetProperty(string name,object value){if(disposed||item==null||item.Type!="web")return;pendingProps[name]=value;FlushProperties();}
 async void FlushProperties(){
  if(propsBusy||!Ready||disposed||core==null||pendingProps.Count==0)return;
  EnsureResumed();propsBusy=true;
  try{while(pendingProps.Count>0&&!disposed&&core!=null){var batch=new Dictionary<string,object>(pendingProps);pendingProps.Clear();await core.ExecuteScriptAsync("window.awallProperties&&window.awallProperties("+WebProperties.Json(batch)+")");}}
  catch(Exception ex){Write("PROPERTY "+ex.Message);}
  finally{propsBusy=false;}
 }
 public void Pointer(double u,double v){
  if(!NeedsPointer||disposed||paused==true||suspended||(Math.Abs(u-lastU)<0.0005&&Math.Abs(v-lastV)<0.0005))return;
  lastU=u;lastV=v;var c=System.Globalization.CultureInfo.InvariantCulture;
  try{core.PostWebMessageAsJson("{\"type\":\"pointer\",\"u\":"+u.ToString("0.####",c)+",\"v\":"+v.ToString("0.####",c)+"}");}catch{}
 }

 // ---- Frames, stats, tests
 // Saves the current frame; the format follows the extension (.png, otherwise JPEG).
 public async Task<string> Snapshot(string path){
  if(disposed||!Ready)throw new InvalidOperationException(item==null?"播放器尚未加载。":Kind(item)+" 尚未显示首帧。");
  bool png=Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase);
  if(video!=null){
   using(var bmp=await video.CaptureFrame()){
    if(png)bmp.Save(path,ImageFormat.Png);
    else using(var p=new EncoderParameters(1)){p.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,90L);bmp.Save(path,ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==ImageFormat.Jpeg.Guid),p);}
   }
   return path;
  }
  EnsureResumed();
  using(var file=File.Create(path))await core.CapturePreviewAsync(png?CoreWebView2CapturePreviewImageFormat.Png:CoreWebView2CapturePreviewImageFormat.Jpeg,file);
  return path;
 }
 public Task<string> Stats(){if(video!=null)return video.Stats();if(core==null)return Task.FromResult("null");EnsureResumed();return core.ExecuteScriptAsync("window.awallStats&&window.awallStats()");}
 public async Task SeekNearEnd(){
  if(video!=null){await video.SeekNearEnd();return;}
  if(core!=null&&page=="video"){EnsureResumed();await core.ExecuteScriptAsync("if(isFinite(video.duration)&&video.duration>0.2)video.currentTime=Math.max(0,video.duration-0.2)");}
 }

 // ---- Teardown
 void CloseVideo(){if(video!=null){video.Dispose();video=null;}}
 void CloseWeb(){
  if(controller==null&&webInit==null)return;
  StopSuspendTimer();var c=controller;controller=null;core=null;webInit=null;page=null;booted=false;suspended=false;propsScript=null;mediaHost=null;
  lock(archives)archives.Clear();
  if(c!=null)try{c.Close();}catch{}
  var slot=envSlot;envSlot=null;ReleaseEnvironment(slot,false);
 }
 public void Close(){Dispose();}
 public void Dispose(){
  if(disposed)return;
  disposed=true;Ready=false;Report=null;Broken=null;
  if(pending!=null)pending.TrySetException(new ObjectDisposedException("Player"));
  CloseVideo();CloseWeb();
  Host.Dispose();
 }
}
}
