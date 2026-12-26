using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
 int storageHashBusy;
 void BuildStorageDiagnostics(DiagnosticPage p,string id) {
  switch(id){
   case "F05":BuildSpaceReport(p);break;
   case "F06":BuildFileSearch(p);break;
   case "F15":BuildProcessReport(p);break;
   case "F16":BuildInstalledReport(p);break;
  }
 }
 ListView StorageTable(DiagnosticPage p,string label,double height,string[] titles,string[] fields,int[] widths){
  var header=new Style(typeof(GridViewColumnHeader));
  header.Setters.Add(new Setter(BackgroundProperty,new DynamicResourceExtension("SegmentTrack")));
  header.Setters.Add(new Setter(ForegroundProperty,new DynamicResourceExtension("Text")));
  header.Setters.Add(new Setter(BorderBrushProperty,new DynamicResourceExtension("Line")));
  header.Setters.Add(new Setter(PaddingProperty,new Thickness(5,4,5,4)));
  header.Setters.Add(new Setter(HorizontalContentAlignmentProperty,HorizontalAlignment.Left));
  var view=new GridView{ColumnHeaderContainerStyle=header,AllowsColumnReorder=false};
  for(int i=0;i<fields.Length;i++)
   view.Columns.Add(new GridViewColumn{Header=titles[i],DisplayMemberBinding=new Binding(fields[i]),Width=widths[i]});
  var list=new ListView{Height=height,View=view,Margin=new Thickness(0,5,0,5),SelectionMode=SelectionMode.Single,
   BorderThickness=new Thickness(0),FontSize=12};
  list.SetResourceReference(BackgroundProperty,"FieldBack");
  list.SetResourceReference(ForegroundProperty,"Text");
  list.SizeChanged+=delegate{
   double scale=Math.Max(0,list.ActualWidth-18)/widths.Sum();
   for(int i=0;i<widths.Length;i++)view.Columns[i].Width=Math.Floor(widths[i]*scale);
  };
  VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
  AutomationProperties.SetName(list,label);p.Body.Children.Add(list);return list;
 }
 TextBox StorageFilter(DiagnosticPage p,string label){
  var line=new DockPanel{Margin=new Thickness(0,2,0,6)};
  var title=BoxText(label,12,"Muted");title.Margin=new Thickness(0,0,9,0);line.Children.Add(title);
  var field=new TextBox{Style=TryFindResource("Field") as Style,ToolTip=label};
  AutomationProperties.SetName(field,label);line.Children.Add(field);p.Body.Children.Add(line);return field;
 }
 static string StorageFolder(){
  using(var dialog=new Forms.FolderBrowserDialog{Description="选择要读取的文件夹",ShowNewFolderButton=false})
   return dialog.ShowDialog()==Forms.DialogResult.OK?dialog.SelectedPath:null;
 }
 void RevealStoragePath(string path){
  if(testMode||String.IsNullOrEmpty(path))return;
  var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
  using(Process.Start(new ProcessStartInfo(explorer,"/select,\""+path+"\""){UseShellExecute=false})){}
 }
 void BuildSpaceReport(DiagnosticPage p){
  var state=p.Note("选择任意文件夹，或分析当前壁纸库、共享素材和网页缓存。跳过重解析点。");
  var summary=p.Note("");
  var current=BoxText("",14,"Text",true);p.Body.Children.Add(current);
  var canvas=new Canvas{Height=175,ClipToBounds=true,Margin=new Thickness(0,6,0,6),Visibility=Visibility.Collapsed};
  p.Body.Children.Add(canvas);
  var table=StorageTable(p,"磁盘占用",218,new[]{"名称","类型","分配空间","逻辑长度"},
   new[]{"Name","Type","Allocated","Logical"},new[]{310,100,130,130});
  var detail=p.Note("单击矩形或双击表格下钻。硬链接仅在首次遇到时计入分配空间，≈ 表示估算。");
  var duplicates=p.Output("");duplicates.Visibility=Visibility.Collapsed;
  CancellationTokenSource job=null;
  SpaceReport report=null;
  DiskEntry selected=null;
  Action<DiskEntry> show=null;
  Button up=null;
  Action draw=delegate{
   canvas.Children.Clear();
   if(selected==null)return;
   int i=0;
   var colors=new[]{"#255D8D","#187467","#755491","#456C9C","#965143","#3B7080"};
   foreach(var tile in SpaceTile.Layout(selected,canvas.ActualWidth,canvas.Height)){
    var target=tile.Entry;
    var label=target.Name+"  ·  "+target.Allocated;
    var shape=new Border{Width=Math.Max(0,tile.Width-2),Height=Math.Max(0,tile.Height-2),CornerRadius=new CornerRadius(4),
     Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[(i++)%colors.Length])),
     ToolTip=label,ClipToBounds=true,Padding=new Thickness(5)};
    if(tile.Width>45&&tile.Height>24)shape.Child=new TextBlock{Text=label,Foreground=Brushes.White,
     FontSize=12,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis};
    Canvas.SetLeft(shape,tile.X);Canvas.SetTop(shape,tile.Y);
    if(target.Parent!=null){
     shape.Cursor=System.Windows.Input.Cursors.Hand;
     shape.MouseLeftButtonUp+=delegate{
      if(target.Children!=null)show(target);
      else{table.SelectedItem=target;table.ScrollIntoView(target);}
     };
    }
    canvas.Children.Add(shape);
   }
  };
  canvas.SizeChanged+=delegate{draw();};
  show=dir=>{
   selected=dir;
   current.Text=dir.FullName+"   ·   已分配 "+dir.Allocated+"   ·   逻辑大小 "+dir.Logical;
   up.IsEnabled=dir.Parent!=null&&(dir.Parent!=report.Top||report.Top.Children.Count>1);
   canvas.Visibility=dir.Physical>0?Visibility.Visible:Visibility.Collapsed;
   table.ItemsSource=dir.Children;draw();
  };
  table.MouseDoubleClick+=delegate{
   var entry=table.SelectedItem as DiskEntry;
   if(entry!=null&&entry.Children!=null)show(entry);
  };
  table.SelectionChanged+=delegate{
   var entry=table.SelectedItem as DiskEntry;
   detail.Text=entry==null?"单击矩形或双击表格下钻。硬链接仅在首次遇到时计入分配空间，≈ 表示估算。":
    entry.FullName+"   ·   "+entry.Length.ToString("N0")+" 字节   ·   "+(entry.Estimated?"估算 ":"已分配 ")+entry.Physical.ToString("N0")+" 字节";
  };
  Button scan=null,libraryScan=null,hash=null,cancel=null;
  Action<bool> working=busy=>{
   scan.IsEnabled=libraryScan.IsEnabled=!busy;cancel.IsEnabled=busy;hash.IsEnabled=!busy&&report!=null;
  };
  Action<string[]> start=async paths=>{
   if(job!=null||!p.Active)return;
   job=new CancellationTokenSource();var token=job.Token;
   report=null;selected=null;working(true);up.IsEnabled=false;
   table.ItemsSource=null;canvas.Visibility=duplicates.Visibility=Visibility.Collapsed;
   current.Text=summary.Text=detail.Text="";state.Text="正在统计…";
   var previews=new HashSet<string>(items.Where(x=>x.Type!="image"&&!String.IsNullOrEmpty(x.Preview)).Select(x=>x.Preview),StringComparer.OrdinalIgnoreCase);
   IProgress<int> progress=new Progress<int>(n=>{if(p.Active&&job!=null&&token==job.Token)state.Text="已统计 "+n.ToString("N0")+" 个文件…";});
   try{
    var result=await Task.Run(()=>SpaceReport.Scan(paths,previews,token,progress.Report),token);
    token.ThrowIfCancellationRequested();
    if(!p.Active)return;
    report=result;
    state.Text="文件 "+report.Walk.Files.ToString("N0")+"   ·   重复硬链接 "+report.Links+"   ·   估算 "+report.Estimates+
     "   ·   跳过重解析点 "+report.Walk.Skipped+"   ·   未统计 "+report.Walk.Errors;
    summary.Text=String.Join("    ",report.Categories.OrderByDescending(x=>x.Value).Select(x=>x.Key+" "+StorageSize.Format(x.Value)));
    show(report.Top.Children.Count==1?report.Top.Children[0]:report.Top);
    detail.Text="单击矩形或双击表格下钻。硬链接仅在首次遇到时计入分配空间，≈ 表示估算。";
   }catch(OperationCanceledException){state.Text="已取消扫描。";}
    catch(Exception e){state.Text="扫描失败。"+e.Message;}
   finally{job.Dispose();job=null;working(false);}
  };
  libraryScan=p.AddAction("分析壁纸库",()=>start(new[]{root,AppPaths.WeAssets,WebCdn.Root}.Where(path=>path==root||Directory.Exists(path)).ToArray()));
  scan=p.AddAction("选择目录…",delegate{var path=StorageFolder();if(path!=null)start(new[]{path});});
  up=p.AddAction("上一级",()=>{if(selected!=null&&selected.Parent!=null)show(selected.Parent);});
  up.IsEnabled=false;
  p.AddAction("定位所选项",delegate{var entry=table.SelectedItem as DiskEntry;if(entry!=null)RevealStoragePath(entry.FullName);});
  hash=p.AddAction("比对相同内容",async delegate{
   if(report==null||job!=null)return;
   job=new CancellationTokenSource();var token=job.Token;
   working(true);duplicates.Visibility=Visibility.Visible;duplicates.Text="正在对等长、非空文件计算 SHA-256…";
   Interlocked.Increment(ref storageHashBusy);
   try{
    int skipped=0;
    var copies=await Task.Run(()=>report.FindCopies(path=>FileDigest.Sha256(path,token,null),token,out skipped),token);
    if(!p.Active)return;
    duplicates.Text="相同内容 "+copies.Count+" 组，跳过变化或不可读文件 "+skipped+" 个。已识别的硬链接不参与比对。"+
     (copies.Count>100?"仅展示前 100 组。":"")+"\r\n"+
     String.Join("\r\n",copies.Take(100).Select((group,i)=>"\r\n第 "+(i+1)+" 组 · "+group.Length+" 个文件\r\n"+String.Join("\r\n",group.Take(50))+(group.Length>50?"\r\n…":"")));
   }catch(OperationCanceledException){duplicates.Text="已取消比对。";}
    catch(Exception e){duplicates.Text=e.Message;}
   finally{Interlocked.Decrement(ref storageHashBusy);job.Dispose();job=null;working(false);}
  });
  cancel=p.AddAction("取消",delegate{if(job!=null)job.Cancel();});
  working(false);
  p.OnLeave(delegate{if(job!=null)job.Cancel();});
 }

 void BuildFileSearch(DiagnosticPage p){
  p.Note("输入文件名、扩展名或路径。完整文件名优先，其次为前缀、子串和路径。离开此页会释放索引。");
  var input=StorageFilter(p,"搜索文件");
  var journal=new CheckBox{Content="尝试只读 NTFS 日志，权限不足时使用目录监听",Margin=new Thickness(0,2,0,6)};
  journal.SetResourceReference(ForegroundProperty,"Text");p.Body.Children.Add(journal);
  var state=p.Note("");
  var table=StorageTable(p,"文件搜索结果",284,new[]{"文件名","大小","修改时间","路径"},
   new[]{"Name","Size","Modified","FullName"},new[]{220,94,142,390});
  var detail=p.Note("选中后可在资源管理器中定位。");
  const int perPage=80;
  int page=0;
  string scope=root;
  table.SelectionChanged+=delegate{var hit=table.SelectedItem as IndexedFile;detail.Text=hit==null?scope:hit.FullName;};
  CancellationTokenSource lifetime=null,query=null;
  Action refresh=null;
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(950)};
  timer.Tick+=delegate{if(refresh!=null&&IsVisible&&WindowState!=WindowState.Minimized)refresh();};
  Button back=null,next=null;
  Action stop=delegate{
   timer.Stop();refresh=null;
   if(query!=null)query.Cancel();
   if(lifetime!=null)lifetime.Cancel();
  };
  Action<string> open=async path=>{
   stop();page=0;scope=path;
   table.ItemsSource=null;back.IsEnabled=next.IsEnabled=false;
   state.Text="正在建立索引…";detail.Text=scope;
   var owner=lifetime=new CancellationTokenSource();
   var token=owner.Token;
   bool advanced=journal.IsChecked==true;
   try{
    using(var index=await Task.Run(()=>new FileIndex(path,advanced),token)){
     await Task.Run(()=>index.Start(token),token);
     bool dirty=true;
     while(!token.IsCancellationRequested){
      var ready=new TaskCompletionSource<bool>();
      refresh=()=>ready.TrySetResult(true);
      string term=input.Text;
      int currentPage=page,total=0;
      using(var generation=CancellationTokenSource.CreateLinkedTokenSource(token)){
       query=generation;
       try{
        var results=await Task.Run(delegate{
         bool changed=index.Update(token);
         if(!dirty&&!changed)return null;
         var hits=index.Search(term,currentPage,perPage,generation.Token,out total);
         if(hits.Length==0&&currentPage>0){
          currentPage=Math.Max(0,(total-1)/perPage);
          hits=index.Search(term,currentPage,perPage,generation.Token,out total);
         }
         return hits;
        },token);
        generation.Token.ThrowIfCancellationRequested();
        if(results!=null){
         dirty=false;page=currentPage;
         table.ItemsSource=results;
         state.Text=(index.UsingJournal?"USN 只读  ·  ":"")+(index.Watching?"目录监听":"定时重扫")+
          "   ·   已索引 "+index.Count+"   ·   匹配 "+total+"   ·   第 "+(page+1)+" / "+Math.Max(1,(total+perPage-1)/perPage)+" 页   ·   未统计 "+index.Walk.Errors;
         back.IsEnabled=page>0;next.IsEnabled=(page+1)*perPage<total;
        }
       }catch(OperationCanceledException){dirty=true;}
       finally{if(query==generation)query=null;}
      }
      if(token.IsCancellationRequested)break;
      using(token.Register(()=>ready.TrySetCanceled())){
       timer.Start();
       await ready.Task;
       if(owner==lifetime)timer.Stop();
      }
      dirty=dirty||term!=input.Text||page!=currentPage;
     }
    }
   }catch(OperationCanceledException){}
    catch(Exception e){if(lifetime==owner)state.Text="无法索引此目录。"+e.Message;}
   finally{if(lifetime==owner){lifetime=null;refresh=null;timer.Stop();}owner.Dispose();}
  };
  Action request=delegate{
   if(query!=null)query.Cancel();
   if(refresh!=null)refresh();
  };
  input.TextChanged+=delegate{page=0;request();};
  journal.Click+=delegate{open(scope);};
  p.AddAction("壁纸库",()=>open(root));
  p.AddAction("选择目录…",delegate{var path=StorageFolder();if(path!=null)open(path);});
  p.AddAction("重新索引",()=>open(scope));
  p.AddAction("停止",delegate{stop();back.IsEnabled=next.IsEnabled=false;table.ItemsSource=null;state.Text="已停止索引和监听。";});
  back=p.AddAction("上一页",delegate{if(page>0){page--;request();}});
  next=p.AddAction("下一页",delegate{page++;request();});
  p.AddAction("定位文件",delegate{var hit=table.SelectedItem as IndexedFile;if(hit!=null)RevealStoragePath(hit.FullName);});
  p.OnLeave(stop);
  if(!testMode)open(root);
 }

 void BuildProcessReport(DiagnosticPage p){
  var state=p.Note("正在采样进程，第二次读数后显示 CPU。");
  var overview=BoxText("",14,"Text",true);p.Body.Children.Add(overview);
  p.Note("主程序和原生渲染共享资源。WebView2 只计入当前壁纸使用的环境，同一进程只计一次。工作集可能包含共享内存。");
  var filter=StorageFilter(p,"按进程名或 PID 搜索");
  var table=StorageTable(p,"进程资源",300,new[]{"进程","PID","CPU","工作集","专用字节","父进程","启动时间"},
   new[]{"Name","Id","Cpu","WorkingSet","PrivateBytes","ParentName","Started"},new[]{150,55,60,90,90,138,118});
  var detail=p.Note("首次采样、进程已退出或无权读取时，缺失项显示为 — 或未知。");
  var inventory=new ProcessInventory();
  var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
  var rows=new ProcessReading[0];
  bool running=false,onlyBox=false,byMemory=false;
  Action show=delegate{
   var term=filter.Text.Trim();
   var selected=table.SelectedItem as ProcessReading;
   var matches=rows.Where(r=>(!onlyBox||r.Shared)&&(r.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0||r.Id.ToString()==term));
   table.ItemsSource=(byMemory?matches.OrderByDescending(r=>r.Private):matches.OrderByDescending(r=>r.Load)).ToArray();
   if(selected!=null)table.SelectedItem=rows.FirstOrDefault(r=>r.Id==selected.Id&&r.Created==selected.Created);
  };
  table.SelectionChanged+=delegate{
   var row=table.SelectedItem as ProcessReading;
   detail.Text=row==null?"首次采样、进程已退出或无权读取时，缺失项显示为 — 或未知。":
    row.Name+"  ·  "+row.Id+"  ·  父进程 "+row.ParentName+"  ·  启动 "+row.Started+(row.Shared?"  ·  ABox 共享":"");
  };
  Action read=async delegate{
   if(running||!p.Active)return;
   running=true;
   try{
    long captured=DateTime.UtcNow.ToFileTimeUtc();
    int[] ids=wallpaper.Players.SelectMany(player=>player.RenderProcessIds()).Distinct().ToArray();
    var values=await Task.Run(()=>inventory.Read(ids,captured));
    if(!p.Active)return;
    rows=values;
    var shared=rows.Where(r=>r.Shared).ToList();
    string load=shared.Count==0||shared.Any(r=>!r.Load.HasValue)?"—":shared.Sum(r=>r.Load.Value).ToString("0.0")+"%";
    overview.Text="ABox 共享  "+shared.Count+" 个进程   ·   CPU "+load+"   ·   工作集 "+
     (shared.Any(x=>x.Resident<0)?"未知":StorageSize.Format(shared.Sum(x=>x.Resident)))+"   ·   专用 "+
     (shared.Any(x=>x.Private<0)?"未知":StorageSize.Format(shared.Sum(x=>x.Private)));
    state.Text=(wallpaper.Layout.Count==0?"当前无壁纸":String.Join("   ",wallpaper.Layout.Select(x=>x.Key+" "+x.Value.Title)))+
     "   ·   全部 "+rows.Length+" 个进程   ·   CPU 按 "+Environment.ProcessorCount+" 个逻辑处理器归一化";
    show();
   }catch(Exception e){state.Text=e.Message;}
   finally{running=false;}
  };
  p.AddAction("刷新",read);
  Button toggle=null,order=null,pause=null;
  toggle=p.AddAction("只看 ABox",delegate{onlyBox=!onlyBox;toggle.Content=onlyBox?"显示全部":"只看 ABox";show();});
  order=p.AddAction("按专用字节排序",delegate{byMemory=!byMemory;order.Content=byMemory?"按 CPU 排序":"按专用字节排序";show();});
  pause=p.AddAction("暂停刷新",delegate{timer.IsEnabled=!timer.IsEnabled;pause.Content=timer.IsEnabled?"暂停刷新":"继续刷新";});
  filter.TextChanged+=delegate{show();};
  timer.Tick+=delegate{if(IsVisible&&WindowState!=WindowState.Minimized)read();};p.OnLeave(timer.Stop);
  if(!testMode){timer.Start();read();}
 }

 void BuildInstalledReport(DiagnosticPage p){
  var state=p.Note("正在读取注册表和显示设备…");
  var summary=p.Output("");summary.MaxHeight=180;
  summary.Visibility=Visibility.Collapsed;
  p.Note("按设备实例比较显卡驱动，导出时省略实例标识。应用来自卸载注册表的 32 / 64 位视图，视图不代表实际程序架构。商店和便携应用可能未列出。");
  var filter=StorageFilter(p,"筛选应用名称、发布者或版本");
  var table=StorageTable(p,"应用清单",240,new[]{"名称","版本","发布者","视图","范围"},
   new[]{"Name","Version","Publisher","View","Scope"},new[]{233,121,180,75,92});
  var detail=p.Note("选择应用查看安装路径。");
  table.SelectionChanged+=delegate{
   var app=table.SelectedItem as InstalledProgram;
   detail.Text=app==null?"选择应用查看安装路径。":app.Name+"   ·   "+app.Version+"   ·   "+app.Publisher+"   ·   "+app.Location;
  };
  InstalledInventory snapshot=null;
  string path=Path.Combine(AppPaths.Data,"diagnostics","display-baseline.json");
  Action show=delegate{
   if(snapshot==null)return;
   var term=filter.Text.Trim();
   var matches=snapshot.Programs.Where(a=>(a.Name+" "+a.Publisher+" "+a.Version).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
   table.ItemsSource=matches;
   state.Text="应用 "+matches.Length+" / "+snapshot.Programs.Count+"   ·   无法读取 "+snapshot.Denied+"   ·   显卡驱动 "+snapshot.Drivers.Count;
  };
  Action compare=delegate{
   summary.Visibility=Visibility.Visible;
   string result;
   try{result=snapshot.Compare(path);}catch(Exception e){result="无法比较基线。"+e.Message;}
   summary.Text=snapshot.ExportDrivers()+"\r\n"+result;
  };
  Button save=null,export=null,refresh=null;
  Action read=async delegate{
   refresh.IsEnabled=save.IsEnabled=export.IsEnabled=false;
   state.Text="正在读取注册表和显示设备…";
   try{
    var result=await Task.Run(()=>InstalledInventory.Read());
    if(!p.Active)return;
    snapshot=result;show();compare();
    save.IsEnabled=export.IsEnabled=result.Drivers.Count>0;
   }catch(Exception e){state.Text=e.Message;}
   finally{refresh.IsEnabled=true;}
  };
  filter.TextChanged+=delegate{show();};
  refresh=p.AddAction("刷新清单",read);
  save=p.AddAction("设为驱动基线",delegate{
   if(testMode||snapshot==null)return;
   if(File.Exists(path)&&MessageBox.Show(this,"用本次驱动清单替换本地比较基线？","驱动基线",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
   snapshot.SaveBaseline(path);compare();
  });
  export=p.AddAction("导出驱动…",delegate{
   if(testMode||snapshot==null)return;
   var dialog=new Microsoft.Win32.SaveFileDialog{FileName="ABox-drivers-"+DateTime.Now.ToString("yyyyMMdd"),Filter="文本文件|*.txt"};
   if(dialog.ShowDialog(this)==true)File.WriteAllText(dialog.FileName,snapshot.ExportDrivers(),System.Text.Encoding.UTF8);
  });
  p.AddAction("系统已安装应用",delegate{
   if(!testMode)using(Process.Start(new ProcessStartInfo("ms-settings:appsfeatures"){UseShellExecute=true})){}
  });
  p.AddAction("设备管理器",delegate{
   if(!testMode)using(Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"devmgmt.msc")){UseShellExecute=true})){}
  });
  save.IsEnabled=export.IsEnabled=false;
  if(!testMode)read();
 }
}
}
