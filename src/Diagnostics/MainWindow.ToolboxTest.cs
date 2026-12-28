using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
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
   window.TestDeviceConfiguration();
   log.AppendLine("OK device configuration, disk mapping, usage updates, missing data and plain text");
   window.TestDiskHealth();
   log.AppendLine("OK disk selector, refresh, hidden serial number, raw formats and missing SMART");
   TestControlSettings();
   log.AppendLine("OK hardware controls, board and channel confirmation, saved profiles and disabled startup");
   HardwareSampler.WaitForCommand("hardware.status");
   window.TestLocalNavigation();
   log.AppendLine("OK local navigation, cached panes, read-only fan presets and group control in all four modes");
   foreach(bool compact in new[]{false,true}){
    window.darkNow=compact;
    window.Resources.MergedDictionaries[0]=Theme.Palette(compact,false);
    ((System.Windows.Controls.Panel)panel).Background=(Brush)window.FindResource("WindowBg");
    int width=compact?960:1120,height=compact?580:710;
    foreach(string key in PageIds.Where(id=>id!="local").Concat(LocalIds)){
     window.GoToPage(key);
     if(key=="ai")window.aiPane.RenderStatus(new LocalAiStatus{Installed=true,Running=true,Owned=true,
      Loaded=!compact,Vision=true,MiniInstalled=true,ModelAvailable=true,ModelPath="Qwen4-35B-A3B-STQ-3.000bpw-16GB.basalt"});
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
     if(key=="ai")window.aiPane.TestControls(panel,dir,width,height,compact,log);
     if(key=="hardware"){
      var scroll=(System.Windows.Controls.ScrollViewer)window.views[key];
      int fullHeight=height+(int)Math.Ceiling(scroll.ScrollableHeight);
      panel.Measure(new Size(width,fullHeight));panel.Arrange(new Rect(0,0,width,fullHeight));
      panel.UpdateLayout();
      string full=compact?"hardware-compact-full.png":"hardware-full.png";
      SaveToolboxFrame(panel,width,fullHeight,Path.Combine(dir,full));
      log.AppendLine("OK "+full);
     }
     log.AppendLine("OK "+file);
    }
   }
   window.TestDiagnosticViews(panel,dir,log,probe);
   log.AppendLine("PASS "+window.commands.List().Count+" commands");
   return 0;
  }catch(Exception e){log.AppendLine(e.ToString());return 1;}
  finally{
   File.WriteAllText(Path.Combine(dir,"test.txt"),log.ToString());
   if(window!=null)window.Exit();else app.Shutdown();
  }
 }
 void TestDiagnosticViews(FrameworkElement panel,string dir,StringBuilder log,bool probe){
  var catalog=DiagnosticCatalog.Current;
  if(catalog.features.Length!=13||catalog.samples.Length!=124||
   catalog.samples.Any(s=>s.sha256.Length!=64||!s.sha256.StartsWith(s.id.Substring(1),StringComparison.OrdinalIgnoreCase))||
   commands.Execute("diagnostics.open",new CommandArgs().Set("id","F00")).Ok)
   throw new InvalidOperationException("Invalid diagnostic catalog");
  foreach(int i in new[]{11,12,16,17,18,19}){
   var args=new CommandArgs().Set("id","F"+i);
   if(commands.Execute("diagnostics.open",args).Ok||commands.Execute("diagnostics.sources",args).Ok)
    throw new InvalidOperationException("Removed diagnostic still available F"+i);
  }
  foreach(int i in new[]{1,2,3,4,5,6,7,8,9,10,13,14,15}){
   string id="F"+i.ToString("00");var args=new CommandArgs().Set("id",id);
   var feature=catalog.features.Single(f=>f.id==id);
   var sources=commands.Execute("diagnostics.sources",args);
   if(!sources.Ok||feature.samples.Length==0||catalog.Sources(feature).Any(s=>!catalog.Describe(feature).Contains(s.sha256)))
    throw new InvalidOperationException("Missing sources "+id);
   var result=commands.Execute("diagnostics.open",args);
   if(!result.Ok||selectedDiagnostic==null||selectedDiagnostic.Body.Children.Count<2)
    throw new InvalidOperationException(id+" "+result.Message);
   if(probe&&new[]{1,2,4,9,13}.Contains(i)){
    var status=(System.Windows.Controls.TextBlock)selectedDiagnostic.Body.Children[1];
    var frame=new DispatcherFrame();
    var elapsed=System.Diagnostics.Stopwatch.StartNew();
    var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
    timer.Tick+=delegate{if(!status.Text.StartsWith("正在读取设备")||elapsed.ElapsedMilliseconds>12000)frame.Continue=false;};
    timer.Start();try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
    if(status.Text.StartsWith("读取设备失败")||status.Text.StartsWith("正在读取设备"))
     throw new InvalidOperationException(id+" "+status.Text);
   }
   if(i==7){
    if(benchmarkPage==null)throw new InvalidOperationException("Benchmark overlay missing");
    var view=TestElements<BenchmarkView>(benchmarkPage.Body).Single();
    var choices=TestElements<ComboBox>(view).ToArray();
    Func<string,ComboBox> choice=hint=>choices.Single(c=>Object.Equals(c.ToolTip,hint));
    var profile=choice("测试配置");var unit=choice("显示单位");
    var volumes=choice("目标卷、已用比例和容量");
    // Both test modes enumerate volumes asynchronously before applying profile changes.
    if(!volumes.IsEnabled){
     var frame=new DispatcherFrame();
     var elapsed=System.Diagnostics.Stopwatch.StartNew();
     var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
     timer.Tick+=delegate{if(volumes.IsEnabled||elapsed.ElapsedMilliseconds>6000)frame.Continue=false;};
     timer.Start();try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
     if(!volumes.IsEnabled)throw new InvalidOperationException("Volume enumeration timed out");
    }
    if(!Object.Equals(choice("测试轮数").SelectedItem,"3 次")||!Object.Equals(choice("测试文件大小").SelectedItem,"1 GiB"))
     throw new InvalidOperationException("Invalid benchmark defaults");
    profile.SelectedIndex=1;unit.SelectedIndex=2;
    var labels=TestElements<TextBlock>(view).Select(t=>t.Text).ToArray();
    if(!labels.Contains("RND4K\nQ32T16")||!labels.Contains("SEQ128K\nQ32T1")||!labels.Contains("读取 (IOPS)"))
     throw new InvalidOperationException("Benchmark NVMe profile or unit not applied");
    var history=TestElements<Button>(view).Single(b=>Object.Equals(b.Content,"导入与历史"));
    history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if(!Object.Equals(history.Content,"收起历史")||!TestElements<Button>(benchmarkPage.Body).Any(b=>Object.Equals(b.Content,"导入预览")))
     throw new InvalidOperationException("DiskSpd report history missing");
    history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    profile.SelectedIndex=0;unit.SelectedIndex=0;
    TestElements<Button>(view).Single(b=>Object.Equals(b.Content,"全部测速")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if(diskBenchmarkWork!=null)throw new InvalidOperationException("Benchmark started in test mode");
    log.AppendLine("OK benchmark profiles, units, history and offline guard");
   }
   panel.Measure(new Size(960,580));panel.Arrange(new Rect(0,0,960,580));panel.UpdateLayout();
   Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(delegate{}));panel.UpdateLayout();
   if(selectedDiagnostic.Body.ActualWidth<400)throw new InvalidOperationException("Layout missing "+id);
   SaveToolboxFrame(panel,960,580,Path.Combine(dir,id+".png"));
   if(i==5&&probe)TestSpaceView(panel,dir,log);
   if(i==4){
    if(probe){
     var view=TestElements<DiskHealthView>(selectedDiagnostic.Body).FirstOrDefault();
     if(view!=null){
      int fullHeight=Math.Min(4096,580+(int)Math.Ceiling(((ScrollViewer)views["diagnostics"]).ScrollableHeight));
      panel.Measure(new Size(960,fullHeight));panel.Arrange(new Rect(0,0,960,fullHeight));panel.UpdateLayout();
      SaveToolboxFrame(panel,960,fullHeight,Path.Combine(dir,"F04-full.png"));
      var last=view.Selector.Children.OfType<Button>().Last();
      last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Resources.MergedDictionaries[0]=Theme.Palette(false,false);
      ((Panel)panel).Background=(Brush)FindResource("WindowBg");
      panel.UpdateLayout();
      fullHeight=Math.Min(4096,fullHeight+(int)Math.Ceiling(((ScrollViewer)views["diagnostics"]).ScrollableHeight));
      panel.Measure(new Size(1120,fullHeight));panel.Arrange(new Rect(0,0,1120,fullHeight));panel.UpdateLayout();
      SaveToolboxFrame(panel,1120,fullHeight,Path.Combine(dir,"F04-light.png"));
      var letters=view.TargetLetters;
      var speed=TestElements<Button>(selectedDiagnostic.Body).Single(b=>Object.Equals(b.Content,"磁盘测速"));
      speed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      panel.Measure(new Size(1120,710));panel.Arrange(new Rect(0,0,1120,710));panel.UpdateLayout();
      var target=TestElements<ComboBox>(benchmarkPage.Body).Single(c=>Object.Equals(c.ToolTip,"目标卷、已用比例和容量"));
      var wait=new DispatcherFrame();
      var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
      var elapsed=System.Diagnostics.Stopwatch.StartNew();
      timer.Tick+=delegate{if(target.IsEnabled||elapsed.ElapsedMilliseconds>6000)wait.Continue=false;};
      timer.Start();try{Dispatcher.PushFrame(wait);}finally{timer.Stop();}
      var expected=target.Items.OfType<BenchVolume>().FirstOrDefault(v=>letters.Contains(v.Root.Substring(0,2)));
      if(!target.IsEnabled||target.SelectedItem!=expected)throw new InvalidOperationException("Wrong disk benchmark target");
      panel.UpdateLayout();SaveToolboxFrame(panel,1120,710,Path.Combine(dir,"F07-light.png"));
      TestElements<Button>(benchmarkOverlay).Single(b=>Object.Equals(b.Content,"关闭")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      if(benchmarkPage!=null||!speed.IsEnabled||!letters.SequenceEqual(view.TargetLetters))throw new InvalidOperationException("Lost disk after closing overlay");
      log.AppendLine("OK disk health to benchmark and back "+String.Join(",",letters));
      Resources.MergedDictionaries[0]=Theme.Palette(true,false);
      ((Panel)panel).Background=(Brush)FindResource("WindowBg");
      panel.Measure(new Size(960,580));panel.Arrange(new Rect(0,0,960,580));panel.UpdateLayout();
     }
    }
    var content=(System.Windows.Controls.StackPanel)diagnosticHost.Content;
    var header=(System.Windows.Controls.DockPanel)content.Children[0];
    ((System.Windows.Controls.Button)header.Children[1]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    panel.UpdateLayout();
    if(content.Children[1].Visibility!=Visibility.Visible)throw new InvalidOperationException("Source card did not open");
    SaveToolboxFrame(panel,960,580,Path.Combine(dir,"version.png"));
   }
   var page=selectedDiagnostic;CloseDiagnostic();
   if(page.Active||benchmarkPage!=null||diagnosticHost.Content!=diagnosticList)throw new InvalidOperationException("Cannot leave "+id);
   log.AppendLine("OK "+id+" "+feature.title+" + "+feature.samples.Length+" sources");
  }
 }
 void TestSpaceView(FrameworkElement panel,string dir,StringBuilder log){
  var source=Path.GetFullPath(Path.Combine(AppPaths.BaseDir,"..","src"));
  if(!Directory.Exists(source))source=AppPaths.BaseDir;
  OpenDiagnostic("F05",source);
  var body=selectedDiagnostic.Body;
  var table=TestElements<ListView>(body).Single();
  var map=TestElements<SpaceMap>(body).Single();
  var apply=TestElements<Button>(body).Single(b=>Object.Equals(b.Content,"筛选"));
  var stop=TestElements<Button>(body).Single(b=>Object.Equals(b.Content,"停止"));
  var field=TestElements<TextBox>(body).Single(t=>!t.IsReadOnly);
  Action wait=delegate{
   var frame=new DispatcherFrame();
   var elapsed=System.Diagnostics.Stopwatch.StartNew();
   var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
   timer.Tick+=delegate{if(!stop.IsEnabled||elapsed.ElapsedMilliseconds>12000)frame.Continue=false;};
   timer.Start();try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
   if(stop.IsEnabled||table.ItemsSource==null)throw new InvalidOperationException("Space report unavailable");
  };
  wait();
  panel.Measure(new Size(1120,758));panel.Arrange(new Rect(0,0,1120,758));panel.UpdateLayout();
  if(map.ActualWidth<600||map.ActualHeight<240)throw new InvalidOperationException("Treemap is too small");
  SaveToolboxFrame(panel,1120,758,Path.Combine(dir,"F05-map.png"));
  var folder=table.Items.Cast<DiskEntry>().First(e=>e.Folder&&e.Children.Count>0);
  var original=table.ItemsSource;
  map.Pick(folder,false);
  if(table.SelectedItem!=folder)throw new InvalidOperationException("Disk selection failed");
  map.Pick(folder,true);
  if(table.ItemsSource!=folder.Children)throw new InvalidOperationException("Disk zoom failed");
  map.Navigate(-1);
  if(table.ItemsSource!=original)throw new InvalidOperationException("Disk back failed");
  map.Navigate(1);map.Navigate(-1);
  var sizes=TestElements<ListBox>(body).Single(list=>!(list is ListView));
  sizes.SelectedIndex=1;wait();
  var entries=table.Items.Cast<DiskEntry>().ToArray();
  if(table.ItemsSource==original||!entries.SequenceEqual(entries.OrderByDescending(item=>item.Length)))
   throw new InvalidOperationException("Logical order failed");
  sizes.SelectedIndex=0;wait();
  field.Text="*.abox-nomatch";apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));wait();
  if(table.Items.Count!=0)throw new InvalidOperationException("Filter did not remove unmatched directories");
  field.Text="";apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));wait();
  if(table.ItemsSource!=original)throw new InvalidOperationException("Clearing filter did not restore original tree");
  Resources.MergedDictionaries[0]=Theme.Palette(false,false);
  ((Panel)panel).Background=(Brush)FindResource("WindowBg");
  panel.Measure(new Size(960,580));panel.Arrange(new Rect(0,0,960,580));panel.UpdateLayout();
  SaveToolboxFrame(panel,960,580,Path.Combine(dir,"F05-map-light.png"));
  var group=SpaceTile.Layout(folder.Parent,7,7).Single().Entry;
  map.Pick(group,false);
  if(group.GroupStart!=0||table.SelectedIndex!=0)throw new InvalidOperationException("Small item jump failed");
  Resources.MergedDictionaries[0]=Theme.Palette(true,false);
  ((Panel)panel).Background=(Brush)FindResource("WindowBg");
  log.AppendLine("OK space map, folder selection, zoom, history, size modes, grouped files, filters and layout");
 }
 void TestDiskHealth(){
  var first=new DiskReport(new Nvme.Drive{Disk=new DiskSample{Name="A",Identity="one"},Failure="unavailable"});
  var second=new DiskReport(new Nvme.Drive{Disk=new DiskSample{Name="B",Identity="two"},Serial="serial-test",
   Data=Nvme.Parse(new byte[512])});
  var direct=new DiskHealthView(this,"two");
  direct.Show(new[]{first,second},DateTime.Now);
  if(!TestElements<TextBlock>(direct).Any(t=>t.Text=="B"))throw new InvalidOperationException("Wrong initial disk");
  var view=new DiskHealthView(this);
  Func<string,bool> contains=value=>TestElements<TextBlock>(view).Any(t=>t.Text==value);
  view.Show(new[]{first,second},DateTime.Now);
  if(!contains("unavailable")||TestElements<ListBox>(view).Any())throw new InvalidOperationException("Missing unavailable state");
  ((Button)view.Selector.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  if(!contains("B")||!contains("原始值 (HEX)"))throw new InvalidOperationException("Disk selection failed");
  var serial=TestElements<Button>(view).Single(b=>Object.Equals(b.Content,"点击显示"));
  serial.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  if(!Object.Equals(serial.Content,"serial-test"))throw new InvalidOperationException("Local serial reveal failed");
  TestElements<ListBox>(view).Single().SelectedIndex=1;
  if(!contains("原始值 (DEC)"))throw new InvalidOperationException("Raw format did not change");
  view.Show(new[]{first,second},DateTime.Now);
  if(!contains("B")||!contains("原始值 (DEC)")||TestElements<Button>(view).Any(b=>Object.Equals(b.Content,"serial-test")))
   throw new InvalidOperationException("Refresh lost disk selection or exposed serial");
  view.Show(new[]{first},DateTime.Now);
  if(!contains("A")||contains("B"))throw new InvalidOperationException("Stale removed disk");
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
  foreach(string style in new[]{"Segments","ValueSlider","Switch","Field","DiskUsage"})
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
  if(TestElements<TextBlock>(views["hardware"]).Any(t=>t.Text=="主板传感器"||t.Text=="实时读数"||t.Text=="存储空间")||
     TestElements<TextBlock>(views["fans"]).Any(t=>t.Text=="主板传感器")||monitorOnce==null||monitorOnce.IsEnabled)
   throw new InvalidOperationException("Unexpected sensor control in a local pane or missing offline guard");
  if(open("nonexistent")||LightsEnabled||fanClient.Busy||SensorLink.Active)
   throw new InvalidOperationException("Unexpected route or device state");
  if(TestElements<Slider>(views["fans"]).Any()||fanLines.Length!=3||
     TestElements<TextBlock>(views["fans"]).Any(t=>t.Text.Contains("模拟 CPU")||t.Text.Contains("目标占空比")))
   throw new InvalidOperationException("Unexpected fan simulator or missing curve controls");
  if(fanPorts.Length!=7||fanPorts[6].IsEnabled||fanRun.IsEnabled)
   throw new InvalidOperationException("Unexpected fan port list or test mode could start control");
  var sample=new SensorPacket{Source="offline"};
  sample.Add(FanLayout.Mortar.SuperIo+"/fan/0","CPU Fan",909);
  sample.Add(FanLayout.Mortar.SuperIo+"/control/0","CPU Fan",55);
  sample.Add(FanLayout.Mortar.SuperIo+"/fan/1","Pump Fan #1",3234);
  sample.Add(FanLayout.Mortar.SuperIo+"/control/1","Pump Fan",100);
  sample.Add(FanLayout.Mortar.SuperIo+"/fan/10","System Fan #1",0);
  BoardTelemetry.Session(true);
  try{
   BoardTelemetry.Publish(sample,sample.FormatFans());
   RefreshFans();
   if(fanSpeeds[0].Text!="909 RPM"||fanSpeeds[1].Text!="3234 RPM"||fanDuties[1].Text!="100%"||
      fanSpeeds[2].Text!="0 RPM"||fanSpeeds[3].Text!="—"||fanRun.IsEnabled||fanChoices.Items.Count!=4)
    throw new InvalidOperationException("Fan telemetry or scope incorrect");
   Func<bool> groupReady=()=>Equals(fanRun.Content,"启用")&&fanSettings.Plan(fanLayout,sample)
    .Select(a=>a.Channel).SequenceEqual(new[]{FanPort.Cpu,FanPort.Pump});
   fanGraph.Measure(new Size(380,164));fanGraph.Arrange(new Rect(0,0,380,164));
   Func<int> handles=()=>fanGraph.Children.OfType<System.Windows.Shapes.Ellipse>()
    .Count(dot=>dot.Cursor==System.Windows.Input.Cursors.SizeNS);
   for(int i=0;i<3;i++){
    fanChoices.SelectedIndex=i;
    fanPorts[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if(!fanChoices.IsEnabled||fanSettings.Mode!=FanProfiles[i]||FanEditable||fanSettings.Selected!=0||
       fanPorts.Any(b=>b.IsEnabled)||TestElements<TextBox>(fanTable).Any()||fanGraph.Focusable||handles()!=0||!groupReady())
     throw new InvalidOperationException("Expected a read-only group preset "+FanProfiles[i]);
   }
   fanChoices.SelectedIndex=3;
   if(!FanEditable||!fanPorts[0].IsEnabled||fanLines.Sum(line=>line.Fields.Length)!=9||handles()!=9||!groupReady())
    throw new InvalidOperationException("Missing custom fan controls");
   fanLines[1].Fields[0].Text="93";
   fanChoices.SelectedIndex=2;
   if(fanSettings.For(FanPort.Pump)[0]!=100)throw new InvalidOperationException("Performance preset changed");
   fanChoices.SelectedIndex=3;
   if(fanSettings.For(FanPort.Pump)[0]!=93)throw new InvalidOperationException("Custom pump curve lost");
   int other=fanSettings.For(2)[0];
   fanPorts[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   if(fanSettings.Selected!=1||fanLines.Length!=1||fanLines[0].Channel!=1||!groupReady())
    throw new InvalidOperationException("Editing a stopped header changed the group");
   fanLines[0].Fields[0].Text="52";
   if(fanSettings.For(1)[0]!=52||fanSettings.For(2)[0]!=other)throw new InvalidOperationException("Single SYS edit leaked");
   fanPorts[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   if(fanSettings.Selected!=0||fanLines.Length!=4)throw new InvalidOperationException("Fan overview lost distinct curves");
   fanPorts[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   if(fanSettings.Selected!=FanPort.Cpu||!groupReady())throw new InvalidOperationException("Single-output activation available");
   TestFanEdits();
   fanChoices.SelectedIndex=1;
   if(fanSettings.Selected!=0||fanLines.Length!=3||!groupReady()||TestElements<TextBox>(fanTable).Any()||
      fanSettings.For(1).Name!="balanced"||fanSettings.For(FanPort.Cpu).Name!="balanced")
    throw new InvalidOperationException("Switching from a selected header did not restore the group preset");
   // A saved on state must still be switchable off after a failed startup.
   fanSettings.Accept(fanSettings.Plan(fanLayout,sample));
   RefreshFans();
   if(!Equals(fanRun.Content,"关闭自动接管")||!commands.Execute("fan.profile",new CommandArgs().Set("name","bios")).Ok||
      fanSettings.Enabled||fanSettings.Plan(fanLayout,null,true).Length!=0||!groupReady())
    throw new InvalidOperationException("Fan disable did not clear startup control");
  }finally{BoardTelemetry.Session(false);}
  foreach(string tab in new[]{"fans","lighting"}){
   var buttons=TestElements<Button>(views[tab]).Where(b=>b.Visibility==Visibility.Visible).ToArray();
   int expected=tab=="lighting"&&LightKey==null?0:1;
   if(buttons.Count(b=>Equals(b.Content,"启用"))!=expected||buttons.Any(b=>Equals(b.Content,"全部风扇"))||
      buttons.Any(b=>Equals(b.Content,"重新检测")||Equals(b.Content,"启用本次控制")||Equals(b.Content,"校准并启用"))||
      TestElements<TextBlock>(views[tab]).Any(t=>t.Text=="主板灯控"||t.Text=="ABox 未接管风扇"))
    throw new InvalidOperationException("Unexpected control actions "+tab);
  }
 }
 void TestFanEdits(){
  var start=fanDraft;
  fanDrag=fanLines.Single();fanDragPoint=0;fanDragStart=start[0];fanDragY=FanPointY(fanDragStart);
  MoveFanPoint(FanPointY(54));
  if(!fanChanged||fanChoices.IsEnabled||fanDraft[0]!=54||fanDrag.Fields[0].Text!="54")
   throw new InvalidOperationException("Fan drag did not update until release");
  MoveFanPoint(fanGraph.Height);
  if(fanDraft[0]!=FanCurve.Minimum||FanPointY(fanDraft[0])>fanGraph.Height-28)
   throw new InvalidOperationException("Fan drag or graph lower bound incorrect");
  FinishFanDrag();
  if(fanChanged||fanDrag!=null||!fanChoices.IsEnabled||fanDraft[0]!=FanCurve.Minimum)
   throw new InvalidOperationException("Fan drag state not committed");
  fanLines[0].Fields[0].Text="53";
  if(fanDraft[0]!=53||fanSettings.For(FanPort.Cpu)[0]!=53)
   throw new InvalidOperationException("Valid fan input not applied on change");
  fanLines[0].Fields[0].Text="101";
  EditFanNumber(fanLines[0],0,true);
  if(fanDraft[0]!=53||fanLines[0].Fields[0].Text!="53")
   throw new InvalidOperationException("Invalid fan input replaced the last valid value");
  // Simulate drawing between receipt of an acknowledgement and the next UI refresh.
  fanShown=new[]{new FanApproval(FanPort.Cpu,start)};
  DrawFans();
  var line=fanGraph.Children.OfType<System.Windows.Shapes.Polyline>().Single();
  if(line.Points.Count<2||line.Points[1].Y!=FanPointY(53))
   throw new InvalidOperationException("Stale fan feedback replaced a newer edit");
  ShowFanDraft();
 }
 static void TestControlSettings(){
  var fan=ControlSettings.Read<FanSettings>(null,"first");
  fan.Channel=4;fan.Curve="49,55,72,100";
  if(fan.Enabled||fan.Confirmed)throw new InvalidOperationException("Unconfirmed fan");
  fan.Accept(new[]{new FanApproval(4,fan.Draft)});
  var saved=fan.Encode();
  fan=ControlSettings.Read<FanSettings>(saved,"first");
  if(!fan.Enabled||!fan.Confirmed||fan.Channel!=4||fan.Draft.ToString()!=fan.Curve)
   throw new InvalidOperationException("Fan could not resume");
  fan.Enabled=false;
  fan=ControlSettings.Read<FanSettings>(fan.Encode(),"first");
  if(fan.Enabled||!fan.Confirmed)throw new InvalidOperationException("Explicit fan disable lost");
  fan.Channel=1;
  if(fan.Verified(1))throw new InvalidOperationException("Reused wiring check on a different fan");
  fan=ControlSettings.Read<FanSettings>(saved,"next");
  if(fan.Enabled||fan.Confirmed||fan.Channel!=4||fan.Curve!="49,55,72,100")
   throw new InvalidOperationException("Fan approval carried over to a different board or lost its draft");
  fan.Channel=FanPort.Cpu;fan.Profile="custom";fan.Edit(FanPort.Cpu,0,58);
  fan.Channel=FanPort.Pump;
  fan.Edit(FanPort.Pump,0,90);
  fan=ControlSettings.Read<FanSettings>(fan.Encode(),"next");
  if(fan.Confirmed||fan.Draft[0]!=90||fan.For(FanPort.Cpu)[0]!=58||fan.For(4)[0]!=49)
   throw new InvalidOperationException("CPU and pump settings mixed");
  fan.PumpCurve="55,60,70,100";
  if(fan.Valid)throw new InvalidOperationException("Unsafe pump curve");
  var light=ControlSettings.Read<LightSettings>(null,"first");
  light.Remember(1,new LightEffect{Mode=4,Color=0x33EE99,Level=2});
  light.Remember(3,new LightEffect{Mode=0});
  light.OnLock=light.Follow=true;
  if(light.Confirmed||light.Enabled)throw new InvalidOperationException("Unconfirmed lighting");
  light.Verified=light.Enabled=true;
  saved=light.Encode();
  light=ControlSettings.Read<LightSettings>(saved,"first");
  if(!light.Enabled||!light.Confirmed||!light.Follow||!light.OnLock||light.Zone!=3||light.Preview.Color!=0x33EE99||
     light.Applied[0].Mode!=4||light.Applied[0].Level!=2||light.Applied[1]!=null||light.Applied[2].Mode!=0)
   throw new InvalidOperationException("Light effect, zone or links lost");
  light.Enabled=false;
  light=ControlSettings.Read<LightSettings>(light.Encode(),"first");
  if(light.Enabled||!light.Confirmed)throw new InvalidOperationException("Explicit lighting disable lost");
  light=ControlSettings.Read<LightSettings>(saved,"next");
  if(light.Enabled||light.Confirmed||light.Applied[0].Color!=0x33EE99)
   throw new InvalidOperationException("Lighting approval survived an update or lost its effect");
  foreach(var malformed in new[]{"{", "null", "{\"Revision\":\"first\",\"Channel\":7,\"VerifiedChannels\":15,\"Enabled\":true}",
    "{\"Revision\":\"first\",\"Verified\":true,\"Applied\":[],\"Enabled\":true}"}){
   if(ControlSettings.Read<LightSettings>(malformed,"first").Enabled||ControlSettings.Read<FanSettings>(malformed,"first").Enabled)
    throw new InvalidOperationException("Invalid control state accepted");
  }
 }
 static IEnumerable<T> TestElements<T>(DependencyObject element) where T:DependencyObject{
  if(element is T)yield return (T)element;
  foreach(var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
   foreach(var match in TestElements<T>(child))yield return match;
 }
 void TestDeviceConfiguration(){
  var sample=new HardwareSample{CpuName="CPU 8-Core Processor",LogicalProcessors=16,CpuCelsius=53};
  sample.Gpus.Add(new GpuSample{Name="GPU A",MemoryTotalBytes=8UL<<30,Watts=120});
  sample.Gpus.Add(new GpuSample{Name="GPU B"});
  sample.Disks.Add(new DiskSample{Index=7,Name="SSD",TotalBytes=2000000000000});
  sample.Disks.Add(new DiskSample{Index=2,Name="SSD 2TB",TotalBytes=2000000000000});
  sample.Volumes.Add(new VolumeSample{Name=@"C:\",TotalBytes=100,FreeBytes=75});
  sample.Volumes.Add(new VolumeSample{Name=@"D:\",TotalBytes=100,FreeBytes=0});
  sample.Volumes.Add(new VolumeSample{Name=@"E:\",TotalBytes=100,FreeBytes=100});
  sample.Volumes.Add(new VolumeSample{Name=@"F:\",TotalBytes=100,FreeBytes=50});
  sample.Volumes.Add(new VolumeSample{Name=@"G:\",TotalBytes=0});
  var inventory=new DeviceInventory{CpuCores=8,Memory=new[]{"24 GB DDR5","24 GB DDR5"},InstalledBytes=48UL<<30,
   Displays=new[]{"Display 1","Display 2"},Network=new[]{"LAN","Wi-Fi"}};
  inventory.VolumeDisks[@"C:\"]=2;
  inventory.VolumeDisks[@"D:\"]=inventory.VolumeDisks[@"E:\"]=inventory.VolumeDisks[@"G:\"]=7;
  var sheet=new DeviceConfiguration(sample,inventory);
  var copy=sheet.ToString();
  if(String.Join(",",sheet.Rows.Select(r=>r.Key))!="处理器,主板,内存,显卡,显示器,硬盘,声卡,网卡"||
     !copy.Contains("CPU  (8 核心 16 线程)")||!copy.Contains("48 GB  ·  24 GB DDR5 × 2")||
     !copy.Contains("GPU A  (8 GiB)"+Environment.NewLine+"\tGPU B")||
     !copy.Contains("SSD  (2 TB)"+Environment.NewLine+"\tSSD 2 TB"+Environment.NewLine)||
     !copy.Contains("显示器\tDisplay 1"+Environment.NewLine+"\tDisplay 2")||!copy.Contains("声卡\t—")||
     copy.Contains("120 W")||copy.Contains("53 °C")||copy.Contains("C:")||copy.Contains("%"))
   throw new InvalidOperationException("Invalid device configuration");
  var modules=Enumerable.Range(0,2).Select(i=>new MemoryModule{Maker="Gloway 光威",Bytes=24UL<<30,Kind="DDR5",
   Configured=6000,RateUnit="MT/s",Profile="6400 MT/s · 32-39-39-102"}).ToArray();
  var compact=MemorySummary(modules,null).Split('\n');
  if(compact.Length!=2||!compact[0].Contains("光威 24+24 GiB DDR5")||!compact[0].Contains("6000 MT/s")||
     !compact[0].Contains("未读取")||!compact[1].Contains(modules[0].Profile)||
     !MemorySummary(modules,"30-38-38-76").Contains("时序 30-38-38-76"))throw new InvalidOperationException("Invalid memory summary");
  var table=new HardwareTable(this,BoxHeading("设备"));
  table.ShowDevices(sheet,sample,inventory);
  var bars=TestElements<ProgressBar>(table).ToArray();
  if(!bars.Select(b=>b.Value).SequenceEqual(new double[]{100,0,25}))
   throw new InvalidOperationException("Wrong volume order, capacity or disk association");
  sample.Volumes[0].FreeBytes=20;
  sample.Volumes.RemoveAt(2);
  table.ShowDevices(sheet,sample,inventory);
  if(!TestElements<ProgressBar>(table).SequenceEqual(new[]{bars[0],bars[2]})||bars[2].Value!=80)
   throw new InvalidOperationException("Stale usage after volume removal");
  sample.Disks.Clear();
  table.ShowDevices(new DeviceConfiguration(sample,inventory),sample,inventory);
  if(TestElements<ProgressBar>(table).Any())throw new InvalidOperationException("Stale usage after disk removal");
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
  log.AppendLine(key=="lighting"?"HID: "+lightDevice:"Monitor rows: "+monitorRows.Children.Count);
 }
}
}
