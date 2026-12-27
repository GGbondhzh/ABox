using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AWall {
public partial class MainWindow {
 sealed class SpaceBrowser {
  readonly MainWindow window;
  readonly DiagnosticPage page,chooser,results;
  readonly StackPanel drives=new StackPanel();
  readonly Dictionary<string,int> tags=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
  readonly Stack<DiskEntry> back=new Stack<DiskEntry>(),forward=new Stack<DiskEntry>();
  readonly SpaceMap map;
  readonly TextBlock path,state,info,detail,empty,categories;
  readonly Button prev,next,up,home,reload,stop,locate,hash,export,apply,clear;
  readonly ComboBox levels;
  readonly TextBox query,duplicates;
  readonly ListView table;
  readonly ListBox measure;
  readonly CheckBox live,whole;
  readonly Grid frame=new Grid();
  readonly Border free,unknown;
  readonly ScrollViewer scroll;
  readonly List<FileSystemWatcher> watchers=new List<FileSystemWatcher>();
  readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
  int changes,volumeRequest;
  DateTime lastScan;
  CancellationTokenSource job,projection;
  SpaceReport report;
  DiskEntry top,current,selected;
  string[] paths;
  bool library,logical,tagFilter,selecting;
  string expression="";

  public SpaceBrowser(MainWindow owner,DiagnosticPage visit,string volume){
   window=owner;page=visit;
   chooser=new DiagnosticPage(window);results=new DiagnosticPage(window);
   page.Body.Children.Add(chooser.Body);page.Body.Children.Add(results.Body);
   chooser.AddAction("选择文件夹…",delegate{string dir=StorageFolder();if(dir!=null)Scan(new[]{dir});});
   chooser.AddAction("分析壁纸库",()=>Scan(new[]{window.root,AppPaths.WeAssets,WebCdn.Root}.Where(d=>d==window.root||Directory.Exists(d)).ToArray(),true));
   chooser.AddAction("刷新磁盘",ListDrives);
   chooser.Body.Children.Add(window.BoxDivider());
   chooser.Body.Children.Add(window.BoxHeading("选择要扫描的磁盘"));
   chooser.Body.Children.Add(drives);
   chooser.Note("也可以拖入文件夹。扫描只读取文件信息，跳过目录链接和不可访问的项目。");
   results.AddAction("选择位置",Choose);
   reload=results.AddAction("重新扫描",()=>Scan(paths,library,true));
   stop=results.AddAction("停止",delegate{
    if(job!=null){live.IsChecked=false;job.Cancel();}
    if(projection!=null)projection.Cancel();
   });
   var nav=new DockPanel{Margin=new Thickness(0,0,6,8)};
   prev=Nav(nav,"\uE72B","后退",()=>Move(-1));next=Nav(nav,"\uE72A","前进",()=>Move(1));
   up=Nav(nav,"\uE74A","上一级",Parent);home=Nav(nav,"\uE80F","回到扫描根目录",()=>Zoom(top));
   path=window.BoxText("",14,"Text",true);Trim(path);nav.Children.Add(path);
   results.LeadActions(nav);
   var filters=new DockPanel{Margin=new Thickness(0,0,0,8)};
   measure=window.BoxSegments(new[]{"分配空间","逻辑大小"},0,i=>{if((i==1)!=logical)Project(expression,i==1);});
   Right(filters,measure);
   levels=new ComboBox{ItemsSource=Enumerable.Range(1,6).Select(n=>n+" 层").ToArray(),SelectedIndex=2,Width=76,ToolTip="显示层数"};
   AutomationProperties.SetName(levels,"显示层数");Right(filters,levels);
   clear=window.BoxButton("清除",delegate{query.Text="";Project("",logical);});Right(filters,clear);
   apply=window.BoxButton("筛选",Apply);Right(filters,apply);
   query=new TextBox{Style=window.TryFindResource("Field") as Style,MaxLength=256,VerticalContentAlignment=VerticalAlignment.Center,
    ToolTip="文件名或通配符  *.mp4;*.zip   排除  |*.tmp\n大小  >100MB   修改距今  >30days   标记  :red、:all\n用空格组合条件，按 Enter 筛选。"};
   AutomationProperties.SetName(query,"筛选文件");
   query.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter){Apply();e.Handled=true;}};
   var search=new Grid();search.Children.Add(query);
   var prompt=window.BoxText("文件名、*.mp4、>100MB",12,"Faint");prompt.Margin=new Thickness(10,0,0,0);
   prompt.IsHitTestVisible=false;Trim(prompt);search.Children.Add(prompt);
   query.TextChanged+=delegate{prompt.Visibility=query.Text.Length==0?Visibility.Visible:Visibility.Collapsed;};
   filters.Children.Add(search);results.Body.Children.Add(filters);
   var totals=new DockPanel{Margin=new Thickness(0,0,0,6)};
   whole=new CheckBox{Content="显示空闲空间",VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed};
   whole.SetResourceReference(ForegroundProperty,"Text");
   whole.Checked+=delegate{VolumeLayout();};whole.Unchecked+=delegate{VolumeLayout();};Right(totals,whole);
   info=window.BoxText("",13,"Text",true);Trim(info);totals.Children.Add(info);results.Body.Children.Add(totals);
   map=new SpaceMap(tags){Pick=Pick,Menu=Menu,Navigate=Move,Height=340};
   for(int i=0;i<3;i++)frame.ColumnDefinitions.Add(new ColumnDefinition());
   frame.SetResourceReference(BackgroundProperty,"FieldBack");frame.Children.Add(map);
   unknown=VolumeTile(1,"#BEC9D8");free=VolumeTile(2,"#A6E4BC");
   empty=window.BoxText("",14,"Muted");empty.HorizontalAlignment=HorizontalAlignment.Center;empty.IsHitTestVisible=false;
   frame.Children.Add(empty);results.Body.Children.Add(frame);
   levels.SelectionChanged+=delegate{map.Show(current,levels.SelectedIndex+1,logical);map.Select(selected);};
   scroll=(ScrollViewer)window.views["diagnostics"];
   scroll.SizeChanged+=Resize;Resize(null,null);
   var summary=new DockPanel{Margin=new Thickness(0,6,0,6)};
   live=new CheckBox{Content="自动刷新",VerticalAlignment=VerticalAlignment.Center,ToolTip="监听文件变化，间隔至少 15 秒重新扫描。大磁盘建议手动刷新。"};
   live.SetResourceReference(ForegroundProperty,"Text");
   live.Checked+=delegate{Watch();};live.Unchecked+=delegate{Unwatch();};
   Right(summary,live);
   state=window.BoxText("",12,"Muted");summary.Children.Add(state);results.Body.Children.Add(summary);
   categories=results.Note("");categories.Visibility=Visibility.Collapsed;
   detail=results.Note("单击展开，双击放大，右键定位或标记文件。");Trim(detail);
   var actions=new WrapPanel();
   locate=window.BoxButton("定位所选项",()=>Reveal(selected));actions.Children.Add(locate);
   export=window.BoxButton("导出当前列表",Export);actions.Children.Add(export);
   hash=window.BoxButton("比对相同内容",Compare);actions.Children.Add(hash);
   hash.ToolTip="读取本次扫描范围内的等长文件，筛选不影响比对范围。";
   results.Body.Children.Add(actions);
   table=window.StorageTable(results,"磁盘占用",222,new[]{"名称","类型","分配空间","逻辑大小"},
    new[]{"Name","Type","Allocated","Logical"},new[]{310,100,130,130});
   table.SelectionChanged+=delegate{if(!selecting)Select(table.SelectedItem as DiskEntry);};
   table.MouseDoubleClick+=delegate{if(selected!=null)Pick(selected,true);};
   table.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter&&selected!=null){Pick(selected,true);e.Handled=true;}};
   duplicates=results.Output("");duplicates.Visibility=Visibility.Collapsed;
   results.Note("黄色为文件夹，蓝色为文件，灰色为合并的小项。硬链接只计一次分配空间，≈ 表示估算。筛选按逻辑大小和修改时间判断。");
   page.Body.AllowDrop=true;
   page.Body.PreviewDragOver+=delegate(object s,DragEventArgs e){
    e.Effects=job==null&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
   };
   page.Body.PreviewDrop+=delegate(object s,DragEventArgs e){
    e.Handled=true;var drop=e.Data.GetData(DataFormats.FileDrop) as string[];
    if(job==null&&drop!=null&&drop.Length==1&&Directory.Exists(drop[0]))Scan(drop);
    else window.SetStatus("请拖入一个文件夹。");
   };
   window.PreviewKeyDown+=Keys;
   timer.Tick+=delegate{
    if(job==null&&projection==null&&window.IsVisible&&window.WindowState!=WindowState.Minimized&&
      (DateTime.UtcNow-lastScan).TotalSeconds>=15&&Interlocked.Exchange(ref changes,0)>0)Scan(paths,library,true);
   };
   page.OnLeave(delegate{
    scroll.SizeChanged-=Resize;window.PreviewKeyDown-=Keys;
    Unwatch();if(job!=null)job.Cancel();if(projection!=null)projection.Cancel();
    results.Leave();chooser.Leave();
   });
   if(volume==null)Choose();else Scan(new[]{volume});
  }
  Border VolumeTile(int column,string color){
   var label=window.BoxText("",13,"Text",true);
   label.Foreground=Theme.Hex("#17283B");label.TextAlignment=TextAlignment.Center;Trim(label);
   var block=new Border{Background=Theme.Hex(color),CornerRadius=new CornerRadius(3),Margin=new Thickness(1),Child=label,ClipToBounds=true};
   Grid.SetColumn(block,column);frame.Children.Add(block);return block;
  }
  void VolumeLayout(){
   bool disk=report!=null&&report.Capacity>0&&current==top&&current!=null&&!logical&&expression.Length==0;
   whole.Visibility=disk?Visibility.Visible:Visibility.Collapsed;
   whole.IsEnabled=disk&&report.Unaccounted>=0;
   bool show=whole.IsEnabled&&whole.IsChecked==true;
   frame.ColumnDefinitions[0].Width=new GridLength(show?current.Physical:1,GridUnitType.Star);
   frame.ColumnDefinitions[1].Width=new GridLength(show?report.Unaccounted:0,GridUnitType.Star);
   frame.ColumnDefinitions[2].Width=new GridLength(show?report.Free:0,GridUnitType.Star);
   if(!disk)return;
   string rest="未归类 "+StorageSize.Format(report.Unaccounted),available="空闲 "+StorageSize.Format(report.Free);
   ((TextBlock)free.Child).Text=available;free.ToolTip=available;
   ((TextBlock)unknown.Child).Text=rest;unknown.ToolTip=rest+"，可能包括文件系统开销、无权读取的项目和扫描期间的变化。";
   whole.ToolTip=whole.IsEnabled?"全盘 "+StorageSize.Format(report.Capacity)+"    "+rest+"    "+available:
    "文件统计超过当前已用空间，请重新扫描。";
  }
  static void Right(DockPanel row,FrameworkElement item){
   item.Margin=new Thickness(7,0,0,0);DockPanel.SetDock(item,Dock.Right);row.Children.Add(item);
  }
  static void Trim(TextBlock label){label.TextWrapping=TextWrapping.NoWrap;label.TextTrimming=TextTrimming.CharacterEllipsis;}
  Button Nav(DockPanel row,string glyph,string name,Action click){
   var button=window.BoxButton("",click);
   button.Content=window.BoxGlyph(glyph,14,"Text");button.Width=32;button.Padding=new Thickness(0);
   button.Margin=new Thickness(0,0,5,0);button.ToolTip=name;AutomationProperties.SetName(button,name);
   row.Children.Add(button);return button;
  }
  void Resize(object sender,SizeChangedEventArgs e){map.Height=Math.Max(210,scroll.ActualHeight-250);}
  void Choose(){
   if(job!=null){job.Cancel();job=null;}
   if(projection!=null){projection.Cancel();projection=null;}
   live.IsChecked=false;
   results.Body.Visibility=Visibility.Collapsed;chooser.Body.Visibility=Visibility.Visible;
   report=null;paths=null;tags.Clear();SetTree(null,null);duplicates.Clear();scroll.ScrollToTop();ListDrives();
  }
  async void ListDrives(){
   int request=++volumeRequest;
   drives.Children.Clear();drives.Children.Add(window.BoxText("正在读取磁盘…",13,"Muted"));
   try{
    var list=await Task.Run(()=>BenchVolume.List());
    if(!page.Active||request!=volumeRequest)return;
    drives.Children.Clear();
    foreach(var volume in list){
     var button=window.BoxButton("",()=>Scan(new[]{volume.Root}));
     button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.Padding=new Thickness(16,13,16,13);
     button.Margin=new Thickness(0,0,0,10);
     var line=new DockPanel();
     var glyph=window.BoxGlyph("\uEDA2",25);glyph.Margin=new Thickness(0,0,14,0);line.Children.Add(glyph);
     var arrow=window.BoxGlyph("\uE76C",14,"Faint");arrow.Margin=new Thickness(20,0,0,0);DockPanel.SetDock(arrow,Dock.Right);line.Children.Add(arrow);
     var panel=new StackPanel();
     var title=new DockPanel();
     long used=volume.Capacity-volume.Available;
     string caption=volume.Root.Substring(0,2)+"    "+(100.0*used/volume.Capacity).ToString("0.#")+"%";
     title.Children.Add(window.BoxText(caption,16,"Text",true));
     string stats="已用 "+StorageSize.Format(used)+"    可用 "+StorageSize.Format(volume.Available)+"    共 "+StorageSize.Format(volume.Capacity);
     var sizes=window.BoxText(stats,12,"Muted");sizes.TextAlignment=TextAlignment.Right;title.Children.Add(sizes);panel.Children.Add(title);
     panel.Children.Add(new ProgressBar{Style=window.TryFindResource("DiskUsage") as Style,Maximum=volume.Capacity,Value=used,Margin=new Thickness(0,10,0,0)});
     line.Children.Add(panel);button.Content=line;
     AutomationProperties.SetName(button,"扫描 "+caption+" "+stats);drives.Children.Add(button);
    }
    if(list.Length==0)drives.Children.Add(window.BoxText("没有可用的磁盘，请选择文件夹。"));
   }catch(Exception e){if(page.Active&&request==volumeRequest){drives.Children.Clear();drives.Children.Add(window.BoxText(e.Message));}}
  }
  void Watch(){
   if(paths==null)return;
   try{
    foreach(string root in paths.Where(Directory.Exists)){
     var watcher=new FileSystemWatcher(root){IncludeSubdirectories=true,InternalBufferSize=32768,
      NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite};
     watchers.Add(watcher);
     FileSystemEventHandler mark=delegate{Interlocked.Exchange(ref changes,1);};
     watcher.Created+=mark;watcher.Deleted+=mark;watcher.Changed+=mark;
     watcher.Renamed+=delegate{Interlocked.Exchange(ref changes,1);};
     watcher.Error+=delegate{Interlocked.Exchange(ref changes,1);};
     watcher.EnableRaisingEvents=true;
    }
    timer.Start();
   }catch(Exception e){live.IsChecked=false;state.Text="无法监听变化，请手动刷新。"+e.Message;}
  }
  void Unwatch(){
   timer.Stop();
   foreach(var watcher in watchers)watcher.Dispose();
   watchers.Clear();Interlocked.Exchange(ref changes,0);
  }
  void Controls(){
   bool ready=report!=null&&job==null&&projection==null,loaded=current!=null;
   prev.IsEnabled=back.Count>0;next.IsEnabled=forward.Count>0;
   up.IsEnabled=home.IsEnabled=loaded&&current!=top;
   stop.IsEnabled=job!=null||projection!=null;reload.IsEnabled=!stop.IsEnabled;
   locate.IsEnabled=selected!=null&&selected.GroupStart<0;
   hash.IsEnabled=ready;export.IsEnabled=ready&&loaded;
   query.IsEnabled=apply.IsEnabled=clear.IsEnabled=measure.IsEnabled=ready;
  }
  internal async void Scan(string[] roots,bool libraryMode=false,bool refresh=false){
   if(!page.Active||job!=null||roots==null||(refresh&&projection!=null))return;
   if(projection!=null){projection.Cancel();projection=null;}
   if(!refresh){
    live.IsChecked=false;whole.IsChecked=false;
    paths=roots;library=libraryMode;tags.Clear();expression=query.Text="";logical=tagFilter=false;
    report=null;measure.SelectedIndex=0;
    chooser.Body.Visibility=Visibility.Collapsed;results.Body.Visibility=Visibility.Visible;
    SetTree(null,null);
    categories.Visibility=Visibility.Collapsed;scroll.ScrollToTop();
   }
   var owner=job=new CancellationTokenSource();var token=owner.Token;
   duplicates.Visibility=Visibility.Collapsed;duplicates.Clear();Controls();
   if(report==null)empty.Text="正在读取目录…";
   state.Text="正在统计文件…";
   var previews=new HashSet<string>(window.items.Where(x=>x.Type!="image"&&!String.IsNullOrEmpty(x.Preview)).Select(x=>x.Preview),StringComparer.OrdinalIgnoreCase);
   Action<int,DiskEntry> progress=(count,preview)=>window.Dispatcher.BeginInvoke(new Action(delegate{
    if(!page.Active||job!=owner||token.IsCancellationRequested)return;
    state.Text="已扫描 "+count.ToString("N0")+" 个文件   ·   "+preview.Allocated+"   ·   正在统计…";
    if(report==null)SetTree(preview,current==null?null:current.FullName);
   }));
   try{
    var filter=Filter(expression);
    var data=await Task.Run(()=>SpaceReport.Scan(roots,previews,token,progress),token);
    if(!page.Active||job!=owner)return;
    token.ThrowIfCancellationRequested();
    var tree=data.Root;
    if(filter.Active||logical){
     state.Text="正在整理视图…";
     bool byLength=logical;
     tree=await Task.Run(()=>data.Root.Project(filter,byLength,token),token);
     if(!page.Active||job!=owner)return;
     token.ThrowIfCancellationRequested();
    }
    report=data;
    state.Text="文件 "+data.Walk.Files.ToString("N0")+"   ·   重复硬链接 "+data.Links+"   ·   估算 "+data.Estimates+
     "   ·   跳过重解析点 "+data.Walk.Skipped+"   ·   未统计 "+data.Walk.Errors;
    categories.Visibility=library?Visibility.Visible:Visibility.Collapsed;
    if(library)categories.Text=String.Join("    ",data.Categories.OrderByDescending(x=>x.Value).Select(x=>x.Key+" "+StorageSize.Format(x.Value)));
    SetTree(tree,current==null?null:current.FullName);
   }catch(OperationCanceledException){
    if(page.Active&&job==owner){
     if(report==null){SetTree(null,null);empty.Text="扫描已停止，可重新扫描或选择其他位置。";}
     state.Text=report==null?"已停止扫描。":"已停止刷新，保留上次结果。";
    }
   }catch(Exception e){if(page.Active&&job==owner){
    if(report==null){SetTree(null,null);empty.Text="请重新扫描或选择其他位置。";}
    state.Text="扫描失败。"+e.GetBaseException().Message;
   }}
   finally{
    owner.Dispose();
    if(page.Active&&job==owner){job=null;lastScan=DateTime.UtcNow;Controls();}
   }
  }
  SpaceFilter Filter(string text){
   return new SpaceFilter(text,new Dictionary<string,int>(tags,StringComparer.OrdinalIgnoreCase),DateTime.UtcNow);
  }
  void Apply(){Project(query.Text.Trim(),logical);}
  async void Project(string text,bool byLength){
   if(report==null||job!=null)return;
   if(projection!=null)projection.Cancel();
   var owner=projection=new CancellationTokenSource();var token=owner.Token;
   var root=report.Root;
   try{
    var filter=Filter(text);
    var tree=root;
    if(filter.Active||byLength){
     info.Text="正在整理视图…";Controls();
     tree=await Task.Run(()=>root.Project(filter,byLength,token),token);
    }
    if(!page.Active||projection!=owner)return;
    token.ThrowIfCancellationRequested();
    expression=text;tagFilter=filter.UsesTags;logical=byLength;
    SetTree(tree,current==null?null:current.FullName);
   }catch(OperationCanceledException){if(page.Active&&projection==owner){query.Text=expression;Show(current);}}
   catch(Exception e){if(page.Active&&projection==owner)info.Text=e.GetBaseException().Message;}
   finally{owner.Dispose();if(page.Active&&projection==owner){projection=null;measure.SelectedIndex=logical?1:0;Controls();}}
  }
  void SetTree(DiskEntry tree,string previous){
   top=tree;back.Clear();forward.Clear();
   var dir=tree;
   while(previous!=null&&dir!=null&&!String.Equals(previous,dir.FullName,StringComparison.OrdinalIgnoreCase)){
    var child=dir.Children.FirstOrDefault(d=>d.Folder&&(String.Equals(previous,d.FullName,StringComparison.OrdinalIgnoreCase)||
     DirectoryWalk.Inside(previous,d.FullName)));
    if(child==null)break;
    dir=child;
   }
   Show(dir);
  }
  void Show(DiskEntry dir){
   current=dir;selected=null;
   table.ItemsSource=dir==null?null:dir.Children;
   map.Show(dir,levels.SelectedIndex+1,logical);
   VolumeLayout();
   path.Text=dir!=null?dir.FullName:paths==null?"":library?"壁纸库":paths[0];path.ToolTip=path.Text;
   info.Text=dir==null?"":(expression.Length==0?"":"筛选结果   ·   ")+"分配空间 "+dir.Allocated+"     逻辑大小 "+dir.Logical+
    "     "+dir.Children.Count.ToString("N0")+" 项";
   empty.Text=dir==null||dir.Bytes(logical)>0?"":expression.Length>0&&dir.Children.Count==0?"没有符合条件的文件。":
    "没有可绘制的占用空间，请检查访问权限或切换大小类型。";
   Select(null);
  }
  void Zoom(DiskEntry dir){
   if(dir==null||!dir.Folder||dir==current)return;
   if(current!=null)back.Push(current);
   forward.Clear();Show(dir);scroll.ScrollToTop();
  }
  void Move(int delta){
   var source=delta<0?back:forward;
   if(source.Count==0)return;
   (delta<0?forward:back).Push(current);Show(source.Pop());scroll.ScrollToTop();
  }
  void Parent(){if(current!=null&&current!=top)Zoom(current.Parent);}
  void Select(DiskEntry entry){
   selected=entry;map.Select(entry);
   detail.Text=entry==null?"单击展开，双击放大，右键定位或标记文件。":entry.FullName+"    ·    分配空间 "+entry.Allocated+"    ·    逻辑大小 "+entry.Logical;
   detail.ToolTip=entry==null?detail.Text:entry.FullName+"\n分配空间 "+(entry.Estimated?"≈ ":"")+entry.Physical.ToString("N0")+
    " 字节    逻辑大小 "+entry.Length.ToString("N0")+" 字节";Controls();
  }
  void Pick(DiskEntry entry,bool zoom){
   if(entry.GroupStart>=0){
    Zoom(entry.Parent);
    if(entry.GroupStart<current.Children.Count){
     table.SelectedIndex=entry.GroupStart;table.ScrollIntoView(table.SelectedItem);table.BringIntoView();
    }
    return;
   }
   if(zoom&&entry.Folder){Zoom(entry);return;}
   selecting=true;table.SelectedItem=entry.Parent==current?entry:null;selecting=false;
   Select(entry);
   if(zoom)Reveal(entry);
  }
  void Reveal(DiskEntry entry){
   try{if(entry!=null&&entry.GroupStart<0)window.RevealStoragePath(entry.FullName);}
   catch(Exception e){window.SetStatus(e.Message);}
  }
  void Tag(DiskEntry entry,int color){
   if(entry==null||entry.Folder||entry.GroupStart>=0||job!=null||projection!=null)return;
   if(color==0)tags.Remove(entry.FullName);else tags[entry.FullName]=color;
   if(tagFilter)Project(expression,logical);else map.Redraw();
  }
  void Menu(DiskEntry entry){
   if(entry.GroupStart>=0){Pick(entry,false);return;}
   Pick(entry,false);
   var menu=new ContextMenu{PlacementTarget=map};
   Action<string,Action> add=(title,action)=>{
    var item=new MenuItem{Header=title};
    item.Click+=delegate{try{action();}catch(Exception e){window.SetStatus(e.Message);}};
    menu.Items.Add(item);
   };
   if(entry.Folder)add("放大此目录",()=>Zoom(entry));
   add("在资源管理器中定位",()=>Reveal(entry));
   add("复制完整路径",()=>Clipboard.SetText(entry.FullName));
   if(!entry.Folder){
    menu.Items.Add(new Separator());
    string[] titles={"清除标记","红色标记","黄色标记","绿色标记","蓝色标记"};
    for(int i=1;i<=5;i++){int tag=i%5;add(titles[tag]+"    Ctrl+"+tag,()=>Tag(entry,tag));}
    add("只看已标记文件",delegate{query.Text=":all";Apply();});
   }
   menu.IsOpen=true;
  }
  void Keys(object sender,KeyEventArgs e){
   if(!results.Body.IsVisible||query.IsKeyboardFocusWithin)return;
   var key=e.Key==Key.System?e.SystemKey:e.Key;
   if(Keyboard.Modifiers==ModifierKeys.Control&&key>=Key.D0&&key<=Key.D4)Tag(map.Hover??selected,key-Key.D0);
   else if(key==Key.Back||(Keyboard.Modifiers==ModifierKeys.Alt&&key==Key.Left))Move(-1);
   else if(Keyboard.Modifiers==ModifierKeys.Alt&&key==Key.Right)Move(1);
   else if(Keyboard.Modifiers==ModifierKeys.Alt&&key==Key.Up)Parent();
   else if(key==Key.F5&&job==null)Scan(paths,library,true);
   else return;
   e.Handled=true;
  }
  void Export(){
   if(current==null)return;
   var dialog=new SaveFileDialog{Title="导出当前列表",Filter="文本文件|*.txt",FileName="ABox-磁盘占用-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt"};
   if(dialog.ShowDialog(window)!=true||current==null)return;
   using(var writer=new StreamWriter(dialog.FileName,false,new UTF8Encoding(true))){
    writer.WriteLine("类型\t分配空间 (B)\t逻辑大小 (B)\t路径");
    foreach(var row in current.Children)writer.WriteLine(row.Type+"\t"+(row.Estimated?"≈":"")+row.Physical+"\t"+row.Length+"\t"+row.FullName);
   }
   window.SetStatus("已导出当前目录的占用列表。");
  }
  async void Compare(){
   if(report==null||job!=null)return;
   var owner=job=new CancellationTokenSource();var token=owner.Token;
   var data=report;
   Controls();duplicates.Visibility=Visibility.Visible;duplicates.Text="正在对扫描范围内等长、非空文件计算 SHA-256…";
   Interlocked.Increment(ref window.storageHashBusy);
   try{
    int skipped=0;
    var copies=await Task.Run(()=>data.FindCopies(path=>FileDigest.Sha256(path,token,null),token,out skipped),token);
    if(!page.Active||job!=owner)return;
    duplicates.Text="相同内容 "+copies.Count+" 组，跳过变化或不可读文件 "+skipped+" 个。已识别的硬链接不参与比对。"+
     (copies.Count>100?"仅展示前 100 组。":"")+"\r\n"+
     String.Join("\r\n",copies.Take(100).Select((group,i)=>"\r\n第 "+(i+1)+" 组 · "+group.Length+" 个文件\r\n"+String.Join("\r\n",group.Take(50))+(group.Length>50?"\r\n…":"")));
    duplicates.BringIntoView();
   }catch(OperationCanceledException){if(job==owner)duplicates.Text="已取消比对。";}
   catch(Exception e){if(job==owner)duplicates.Text=e.GetBaseException().Message;}
   finally{
    Interlocked.Decrement(ref window.storageHashBusy);owner.Dispose();
    if(page.Active&&job==owner){job=null;Controls();}
   }
  }
 }
}
}
