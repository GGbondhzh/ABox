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
   TestDeviceConfiguration();
   log.AppendLine("OK device configuration, multiple devices, missing data and plain text");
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
     if(key=="hardware"&&!compact){
      window.ProbeView(key,log);
      HardwareSampler.WaitForCommand("hardware.status");
     }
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
     string file=key+(compact?"-compact":"")+".png";
     SaveToolboxFrame(panel,width,height,Path.Combine(dir,file));
     if(key=="hardware"&&!compact){
      var scroll=(System.Windows.Controls.ScrollViewer)window.views[key];
      int fullHeight=height+(int)Math.Ceiling(scroll.ScrollableHeight);
      panel.Measure(new Size(width,fullHeight));panel.Arrange(new Rect(0,0,width,fullHeight));
      panel.UpdateLayout();
      SaveToolboxFrame(panel,width,fullHeight,Path.Combine(dir,"hardware-full.png"));
      log.AppendLine("OK hardware-full.png");
     }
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
 static void SaveToolboxFrame(FrameworkElement panel,int width,int height,string path){
  var frame=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
  frame.Render(panel);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frame));
  using(var target=File.Create(path))encoder.Save(target);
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
  if(HasSensorCard(views["hardware"])||HasSensorCard(views["fans"])||monitorOnce==null||monitorOnce.IsEnabled)
   throw new InvalidOperationException("Unexpected sensor control in a local pane or missing offline guard");
  if(open("nonexistent")||LightsEnabled||fanClient.Busy||SensorLink.Active)
   throw new InvalidOperationException("Unexpected route or device state");
 }
 static bool HasSensorCard(DependencyObject element){
  var text=element as System.Windows.Controls.TextBlock;
  if(text!=null&&text.Text=="主板传感器")return true;
  return LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Any(HasSensorCard);
 }
 static void TestDeviceConfiguration(){
  var sample=new HardwareSample{CpuName="CPU 8-Core Processor",LogicalProcessors=16,CpuCelsius=53};
  sample.Gpus.Add(new GpuSample{Name="GPU A",MemoryTotalBytes=8UL<<30,Watts=120});
  sample.Gpus.Add(new GpuSample{Name="GPU B"});
  sample.Disks.Add(new DiskSample{Name="SSD",TotalBytes=2000000000000});
  sample.Disks.Add(new DiskSample{Name="SSD 2TB",TotalBytes=2000000000000});
  var inventory=new DeviceInventory{CpuCores=8,Memory=new[]{"24 GB DDR5","24 GB DDR5"},InstalledBytes=48UL<<30,
   Displays=new[]{"Display 1","Display 2"},Network=new[]{"LAN","Wi-Fi"}};
  var sheet=new DeviceConfiguration(sample,inventory);
  var copy=sheet.ToString();
  if(String.Join(",",sheet.Rows.Select(r=>r.Key))!="处理器,主板,内存,显卡,显示器,硬盘,声卡,网卡"||
     !copy.Contains("CPU  (8 核心 16 线程)")||!copy.Contains("48 GB  ·  24 GB DDR5 × 2")||
     !copy.Contains("GPU A  (8 GiB)"+Environment.NewLine+"\tGPU B")||
     !copy.Contains("SSD  (2 TB)"+Environment.NewLine+"\tSSD 2 TB"+Environment.NewLine)||
     !copy.Contains("显示器\tDisplay 1"+Environment.NewLine+"\tDisplay 2")||!copy.Contains("声卡\t—")||
     copy.Contains("120 W")||copy.Contains("53 °C"))
   throw new InvalidOperationException("Invalid device configuration");
 }
 // Pump the dispatcher while the same read-only operations used by the views complete.
 void ProbeView(string key,StringBuilder log){
  var frame=new DispatcherFrame();
  var timeout=System.Diagnostics.Stopwatch.StartNew();
  var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
  poll.Tick+=delegate{
   if((!monitorWorking&&!lightScanning&&!inventoryBusy)||timeout.ElapsedMilliseconds>6000)frame.Continue=false;
  };
  Dispatcher.BeginInvoke(new Action(delegate{
   if(key=="hardware")LoadInventory();
   else if(key=="lighting")ScanLights();
   else RefreshMonitors();
   poll.Start();
  }));
  try{Dispatcher.PushFrame(frame);}finally{poll.Stop();}
  if(monitorWorking||lightScanning||inventoryBusy||LightsEnabled)throw new InvalidOperationException("Unexpected probe state "+key);
  if(key=="hardware"){
   if(inventoryUpdated==default(DateTime))throw new InvalidOperationException("Missing inventory");
   LoadInventory();
   if(inventoryBusy)throw new InvalidOperationException("Expected cached inventory");
   log.AppendLine("OK asynchronous device inventory and cache");
   return;
  }
  log.AppendLine(key=="lighting"?"HID: "+lightInfo.Text:"Monitor rows: "+monitorRows.Children.Count);
 }
}
}
