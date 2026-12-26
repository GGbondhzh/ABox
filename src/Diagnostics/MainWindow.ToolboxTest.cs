using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 // Offscreen regression test. Does not activate the tray, apply wallpaper, install hooks or exercise hardware writes.
 internal static int TestToolbox(){
  var dir=Path.GetFullPath(Path.Combine(AppPaths.BaseDir,"..","test-artifacts","abox"));
  Directory.CreateDirectory(dir);
  var log=new StringBuilder();MainWindow window=null;
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  try{
   window=new MainWindow(true);
   window.started=true;
   bool probe=Environment.GetCommandLineArgs().Contains("--probe-devices");
   string[] expected={"app.page","app.update.check","app.update.status","wallpaper.status","hardware.status","lighting.status","fan.status","file.hash.status","monitor.status","tool.open","scene.apply"};
   foreach(string id in expected)if(!window.commands.Has(id))throw new InvalidOperationException("Missing "+id);
   if(window.commands.Execute("app.update.check").Ok||!window.commands.Execute("app.update.status").Ok)
    throw new InvalidOperationException("Unexpected update action during offline test");
   if(window.commands.Execute("lighting.off").Ok||window.commands.Execute("monitor.brightness",new CommandArgs().Set("value","101")).Ok)
    throw new InvalidOperationException("Unsafe command accepted");
   foreach(string id in SceneRule.Ids){
    var r=window.commands.Execute("scene.apply",new CommandArgs().Set("name",id).Set("preview","on"));
    if(!r.Ok)throw new InvalidOperationException(r.Message);
   }
   // Check the file tool against the standard SHA-256 test vector without touching a user's file.
   string fixture=Path.Combine(dir,"sha256-abc.txt");
   File.WriteAllText(fixture,"abc",Encoding.ASCII);
   var digest=ComputeFileSha256(fixture,System.Threading.CancellationToken.None,new Progress<int>());
   if(digest!="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
    throw new InvalidOperationException("SHA-256 mismatch");
   try{
    ComputeFileSha256(fixture,new System.Threading.CancellationToken(true),new Progress<int>());
    throw new InvalidOperationException("Cancellation ignored");
   }catch(OperationCanceledException){}
   log.AppendLine("OK SHA-256 and cancellation");
   var panel=(FrameworkElement)window.Content;
   HardwareSampler.WaitForCommand("hardware.status");
   window.TestLocalNavigation();
   log.AppendLine("OK local navigation, direct routes, cached panes and settings return");
   foreach(bool compact in new[]{false,true}){
    window.darkNow=compact;
    window.Resources.MergedDictionaries[0]=Theme.Palette(compact,false);
    ((System.Windows.Controls.Panel)panel).Background=(Brush)window.FindResource("WindowBg");
    int width=compact?960:1120,height=compact?580:710;
    foreach(string key in PageIds.Where(id=>id!="local").Concat(LocalIds)){
     window.GoToPage(key);
     if(probe&&!compact&&(key=="lighting"||key=="tools"))window.ProbeView(key,log);
     window.RefreshHomeWallpaper();window.RenderHardware();
     panel.Measure(new Size(width,height));panel.Arrange(new Rect(0,0,width,height));
     panel.UpdateLayout();
     window.Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(delegate{}));
     panel.UpdateLayout();
     if(window.activePage!=key||window.workspace.ActualWidth<=0)throw new InvalidOperationException("Invalid view "+key);
     if(LocalIds.Contains(key)&&(window.localContent.ActualWidth<=0||window.localTabs.SelectedIndex!=Array.IndexOf(LocalIds,key)))
      throw new InvalidOperationException("Missing local pane "+key);
     if(key=="home"&&(window.homeTitle.ActualWidth<=0||window.homeCards.ActualWidth<=0))
      throw new InvalidOperationException("Missing dashboard");
     var frame=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
     frame.Render(panel);
     var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frame));
     string file=key+(compact?"-compact":"")+".png";
     using(var target=File.Create(Path.Combine(dir,file)))encoder.Save(target);
     log.AppendLine("OK "+file);
    }
   }
   log.AppendLine("PASS "+window.commands.List().Count+" commands");
   return 0;
  }catch(Exception e){log.AppendLine(e.ToString());return 1;}
  finally{
   File.WriteAllText(Path.Combine(dir,"test.txt"),log.ToString());
   if(window!=null)window.Exit();else app.Shutdown();
  }
 }
 void TestLocalNavigation(){
  if(!navigation.ContainsKey("local")||LocalIds.Any(navigation.ContainsKey))
   throw new InvalidOperationException("Expected a single local sidebar entry");
  foreach(string style in new[]{"Segments","ValueSlider","Switch","Field"})
   if(!(TryFindResource(style) is Style))throw new InvalidOperationException("Missing style "+style);
  Func<string,bool> open=name=>commands.Execute("app.page",new CommandArgs().Set("name",name)).Ok;
  if(!open("local")||activePage!="hardware"||views.ContainsKey("lighting")||views.ContainsKey("fans"))
   throw new InvalidOperationException("Local entry should open only the hardware pane");
  var toolbar=localTabs;
  for(int i=0;i<LocalIds.Length;i++){
   var id=LocalIds[i];
   if(!open(id)||activePage!=id||workspace.Content!=localPage||localContent.Content!=views[id]||toolbar.SelectedIndex!=i)
    throw new InvalidOperationException("Direct route failed for "+id);
   var pane=localContent.Content;
   int next=(i+1)%LocalIds.Length;
   toolbar.SelectedIndex=next;
   if(activePage!=LocalIds[next]||localContent.Content!=views[LocalIds[next]])throw new InvalidOperationException("Pane switch failed");
   toolbar.SelectedIndex=i;
   ShowSettings(true);ShowSettings(false);
   if(activePage!=id||localContent.Content!=pane)throw new InvalidOperationException("Lost pane on return from settings");
   GoToPage("home");
   if(!open("local")||activePage!=id||localTabs!=toolbar||localContent.Content!=pane)
    throw new InvalidOperationException("Lost local selection or recreated pane");
  }
  if(open("nonexistent")||sensorButtons.Count!=2||LightsEnabled||fanClient.Busy||SensorLink.Active)
   throw new InvalidOperationException("Unexpected route or device state");
 }
 // Pump the dispatcher while the same read-only operations used by the two views complete.
 void ProbeView(string key,StringBuilder log){
  var frame=new DispatcherFrame();
  var timeout=System.Diagnostics.Stopwatch.StartNew();
  var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
  poll.Tick+=delegate{
   if((!monitorWorking&&!lightScanning)||timeout.ElapsedMilliseconds>6000)frame.Continue=false;
  };
  Dispatcher.BeginInvoke(new Action(delegate{
   if(key=="lighting")ScanLights();else RefreshMonitors();
   poll.Start();
  }));
  try{Dispatcher.PushFrame(frame);}finally{poll.Stop();}
  if(monitorWorking||lightScanning||LightsEnabled)throw new InvalidOperationException("Unexpected probe state "+key);
  log.AppendLine(key=="lighting"?"HID: "+lightInfo.Text:"Monitor rows: "+monitorRows.Children.Count);
 }
}
}
