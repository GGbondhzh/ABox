using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace AWall {
public partial class MainWindow {
 CancellationTokenSource diskBenchmarkWork;
 bool exitAfterBenchmark;
 DiagnosticPage benchmarkPage;
 Border benchmarkOverlay;
 void CloseBenchmark(){
  if(benchmarkPage==null)return;
  var page=benchmarkPage;benchmarkPage=null;
  page.Leave();
  shellLayers.Children.Remove(benchmarkOverlay);benchmarkOverlay=null;
  shellLayers.Children[0].IsEnabled=true;
 }
 void OpenBenchmark(string[] letters){
  if(benchmarkPage!=null||selectedDiagnostic==null)return;
  var page=new DiagnosticPage(this);
  BuildDiskBenchmark(page,letters);
  var content=new DockPanel();
  var header=new DockPanel{Margin=new Thickness(0,0,0,12)};
  var close=BoxButton("关闭",CloseBenchmark);
  DockPanel.SetDock(close,Dock.Right);header.Children.Add(close);
  var source=BoxButton("版本与来源",delegate{});
  source.Margin=new Thickness(0,0,8,0);
  DockPanel.SetDock(source,Dock.Right);header.Children.Add(source);
  header.Children.Add(BoxText("磁盘测速",18,"Text",true));
  DockPanel.SetDock(header,Dock.Top);content.Children.Add(header);
  var description=DiagnosticText(DiagnosticCatalog.Current.Describe(DiagnosticCatalog.Current.features.Single(f=>f.id=="F07")));
  description.Visibility=Visibility.Collapsed;page.Body.Children.Insert(0,description);
  source.Click+=delegate{
   bool show=description.Visibility!=Visibility.Visible;
   description.Visibility=show?Visibility.Visible:Visibility.Collapsed;
   source.Content=show?"收起来源":"版本与来源";
  };
  var scroll=PageScroll(page.Body);scroll.Padding=new Thickness(0);content.Children.Add(scroll);
  var card=BoxCard(content);card.MaxWidth=850;card.MaxHeight=690;
  card.VerticalAlignment=VerticalAlignment.Center;card.Margin=new Thickness(22);
  card.Resources[typeof(ComboBox)]=FindResource("DiagnosticChoice");
  var overlay=new Border{Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(108,0,0,0)),Child=card};
  overlay.KeyDown+=(sender,e)=>{
   if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;CloseBenchmark();}
  };
  benchmarkPage=page;benchmarkOverlay=overlay;
  shellLayers.Children[0].IsEnabled=false;shellLayers.Children.Add(overlay);
  overlay.Loaded+=delegate{close.Focus();};
 }
 void BuildDiskBenchmark(DiagnosticPage page,string[] letters){
  var history=new DiagnosticPage(this);
  var view=new BenchmarkView(this,page,letters,history.Body,BuildTestReports(history,"F07"));
  page.Body.Children.Add(view);page.Body.Children.Add(history.Body);
  history.Body.Visibility=Visibility.Collapsed;
  DevicesChanged+=view.RefreshTargets;
  page.OnLeave(delegate{DevicesChanged-=view.RefreshTargets;view.Stop();history.Leave();});
  view.RefreshTargets();
 }
 sealed class BenchmarkView : StackPanel {
  readonly MainWindow window;
  readonly DiagnosticPage page;
  readonly string[] preferredLetters;
  readonly Action<string> selectSaved;
  readonly ComboBox count,size,volume,unit,profile,seconds,interval;
  readonly TextBlock status,readTitle,writeTitle;
  readonly Button all,save,copy,showHistory,reads,writes;
  readonly Button[] tests=new Button[4],cells=new Button[8];
  readonly TextBlock[] scores=new TextBlock[8];
  readonly ColumnDefinition[] fills=new ColumnDefinition[8],spaces=new ColumnDefinition[8];
  readonly ProgressBar progress;
  readonly List<DiskBenchmark.Round> rounds=new List<DiskBenchmark.Round>();
  DiskBenchmark plan;
  CancellationTokenSource job;
  int enumeration,activeCell=-1;
  bool refreshPending,loading;
  DiskBenchmark.Workload[] Profile {get{return profile.SelectedIndex==1?DiskBenchmark.Nvme:DiskBenchmark.Standard;}}

  public BenchmarkView(MainWindow owner,DiagnosticPage visit,string[] letters,StackPanel history,Action<string> saved){
   window=owner;page=visit;preferredLetters=letters;selectSaved=saved;
   var top=Columns(120,76,100,0,98);Children.Add(top);
   all=window.BoxButton("全部测速",delegate{
    if(job!=null)Stop();else Start(Enumerable.Range(0,8).ToArray());
   },true);
   all.FontSize=15;all.FontWeight=FontWeights.SemiBold;
   Put(top,all,0);
   count=Choice("测试轮数",Enumerable.Range(1,9).Select(n=>n+" 次").ToArray(),2);
   size=Choice("测试文件大小",DiskBenchmark.Sizes.Select(DiskBenchmark.Size).ToArray(),6);
   volume=Choice("目标卷、已用比例和容量",null,-1);
   unit=Choice("显示单位",DiskBenchmark.Units,0);
   Put(top,count,1);Put(top,size,2);Put(top,volume,3);Put(top,unit,4);
   var header=Columns(120,0,0);Children.Add(header);
   profile=Choice("测试配置",new[]{"默认","NVMe"},0);Put(header,profile,0);
   readTitle=window.BoxText("",15,"Text",true);readTitle.TextAlignment=TextAlignment.Center;
   writeTitle=window.BoxText("",15,"Text",true);writeTitle.TextAlignment=TextAlignment.Center;
   reads=ColumnButton(readTitle,0);writes=ColumnButton(writeTitle,4);
   Put(header,reads,1);Put(header,writes,2);
   for(int i=0;i<4;i++){
    int row=i;
    var line=Columns(120,0,0);Children.Add(line);
    var button=tests[i]=window.BoxButton("",()=>Start(new[]{row,row+4}));
    button.SetResourceReference(BackgroundProperty,"VideoBack");
    button.SetResourceReference(ForegroundProperty,"VideoFore");
    button.Padding=new Thickness(4,2,4,2);
    Put(line,button,0);Put(line,Cell(i),1);Put(line,Cell(i+4),2);
   }
   progress=new ProgressBar{Style=window.TryFindResource("DiskUsage") as Style,Maximum=1,Height=4,Margin=new Thickness(0,5,0,5)};
   Children.Add(progress);
   status=window.BoxText("",12,"Muted");status.Margin=new Thickness(0,2,0,9);Children.Add(status);
   var footer=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};Children.Add(footer);
   seconds=Choice("每轮时间",DiskBenchmark.Durations.Select(s=>s+" 秒").ToArray(),2);
   interval=Choice("项目间隔",DiskBenchmark.Intervals.Select(s=>s+" 秒").ToArray(),2);
   Action<FrameworkElement> add=element=>{element.Margin=new Thickness(0,0,9,4);footer.Children.Add(element);};
   seconds.Width=interval.Width=80;
   add(window.BoxText("每轮",12,"Muted"));add(seconds);add(window.BoxText("间隔",12,"Muted"));add(interval);
   copy=window.BoxButton("复制结果",delegate{Clipboard.SetText(plan.Summary(rounds));window.SetStatus("已复制测速记录。");});
   save=window.BoxButton("保存档案",Save);
   showHistory=window.BoxButton("导入与历史",delegate{
    bool show=history.Visibility!=Visibility.Visible;
    history.Visibility=show?Visibility.Visible:Visibility.Collapsed;
    showHistory.Content=show?"收起历史":"导入与历史";
    if(show)history.BringIntoView();
   });
   add(copy);add(save);add(showHistory);
   foreach(var option in new[]{volume,profile,count,size,seconds,interval})option.SelectionChanged+=delegate{if(!loading)Reset();};
   unit.SelectionChanged+=delegate{Render(activeCell);};
   loading=true;Reset();
  }
  static Grid Columns(params int[] widths){
   var grid=new Grid{Margin=new Thickness(-3,0,-3,0)};
   foreach(int width in widths)grid.ColumnDefinitions.Add(new ColumnDefinition{Width=width==0?
    new GridLength(1,GridUnitType.Star):new GridLength(width)});
   return grid;
  }
  static void Put(Grid grid,FrameworkElement item,int column){
   item.Margin=new Thickness(3);Grid.SetColumn(item,column);grid.Children.Add(item);
  }
  static ComboBox Choice(string label,string[] items,int selected){
   var choice=new ComboBox{ToolTip=label,ItemsSource=items,SelectedIndex=selected,MinHeight=34};
   AutomationProperties.SetName(choice,label);return choice;
  }
  Button ColumnButton(TextBlock label,int first){
   var button=window.BoxButton("",()=>Start(Enumerable.Range(first,4).ToArray()));
   button.Content=label;
   button.ToolTip=first==0?"测试全部读取项目":"测试全部写入项目";
   button.Style=window.TryFindResource("PlainButton") as Style;
   AutomationProperties.SetName(button,button.ToolTip.ToString());
   return button;
  }
  Button Cell(int index){
   var button=cells[index]=window.BoxButton("",()=>Start(new[]{index}));
   button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
   button.Style=window.TryFindResource("PlainButton") as Style;
   button.SetResourceReference(BackgroundProperty,"FieldBack");
   button.Padding=new Thickness(0);button.MinHeight=48;
   var grid=new Grid{Height=46};
   fills[index]=new ColumnDefinition();spaces[index]=new ColumnDefinition();
   grid.ColumnDefinitions.Add(fills[index]);grid.ColumnDefinitions.Add(spaces[index]);
   var fill=new Border{CornerRadius=new CornerRadius(8)};
   fill.SetResourceReference(BackgroundProperty,"VideoFore");fill.Opacity=0.25;
   grid.Children.Add(fill);
   var score=scores[index]=window.BoxText("—",28,"Text",true);
   score.TextWrapping=TextWrapping.NoWrap;score.TextAlignment=TextAlignment.Right;
   score.Margin=new Thickness(3,0,13,1);
   Grid.SetColumnSpan(score,2);grid.Children.Add(score);button.Content=grid;
   return button;
  }
  void Render(int active){
   activeCell=active;
   int u=unit.SelectedIndex;
   readTitle.Text="读取 ("+DiskBenchmark.Units[u]+")";
   writeTitle.Text="写入 ("+DiskBenchmark.Units[u]+")";
   var results=Enumerable.Range(0,8).Select(i=>DiskBenchmark.Best(rounds,i)).ToArray();
   double scale=results.Where(r=>r!=null).Select(r=>r.Value(u)).DefaultIfEmpty(0).Max();
   for(int i=0;i<8;i++){
    var best=results[i];var score=scores[i];
    string name=DiskBenchmark.Label(Profile[i%4],i);
    bool running=i==active;
    score.Text=best!=null?best.Display(u):running?"…":"—";
    score.SetResourceReference(TextBlock.ForegroundProperty,running?"Accent":best==null?"Faint":"Text");
    cells[i].SetResourceReference(BorderBrushProperty,running?"Accent":"ButtonLine");
    cells[i].ToolTip=best==null?"单独测试  "+name:name+"   ·   最佳整轮 #"+best.Number+"\n"+best.Summary+"\n点击重新测试这一项";
    AutomationProperties.SetName(cells[i],name+" "+score.Text+" "+DiskBenchmark.Units[u]);
    double fraction=best==null||scale<=0?0:best.Value(u)/scale;
    fills[i].Width=new GridLength(fraction,GridUnitType.Star);
    spaces[i].Width=new GridLength(1-fraction,GridUnitType.Star);
   }
  }
  void Controls(){
   bool idle=job==null,ready=!loading&&volume.SelectedItem!=null;
   all.Content=idle?"全部测速":"停止";
   all.IsEnabled=!idle||ready;
   all.Style=window.TryFindResource(idle?"PrimaryButton":"DangerButton") as Style;
   foreach(var option in new[]{count,size,profile,seconds,interval})option.IsEnabled=idle;
   volume.IsEnabled=idle&&!loading;
   foreach(var button in tests.Concat(cells).Concat(new[]{reads,writes})){
    button.IsEnabled=ready;button.IsHitTestVisible=button.Focusable=idle;
   }
   copy.IsEnabled=save.IsEnabled=idle&&rounds.Count>0;
   showHistory.IsEnabled=idle;
  }
  void Reset(){
   rounds.Clear();plan=null;progress.Value=0;
   for(int i=0;i<4;i++){
    var work=Profile[i];
    var label=window.BoxText(work.Kind+"\n"+work.Queue,13,"VideoFore",true);
    label.TextAlignment=TextAlignment.Center;tests[i].Content=label;
    tests[i].ToolTip=work.Description+"\n点击测试这一行的读取和写入";
    AutomationProperties.SetName(tests[i],work.Description);
   }
   status.Text=loading?"正在列出可用的本地卷…":volume.Items.Count==0?"没有可用的本地卷。":volume.SelectedItem==null?"当前磁盘没有匹配的可测速卷，请手动选择目标卷。":
    "点行名、列名或单个格子可分项测试。每项先预热一轮，显示吞吐量最高的完整一轮。";
   Controls();Render(-1);
  }
  public async void RefreshTargets(){
   if(job!=null){refreshPending=true;return;}
   int request=++enumeration;
   var last=volume.SelectedItem as BenchVolume;
   loading=true;Controls();
   try{
    var list=await Task.Run(()=>BenchVolume.List());
    if(request!=enumeration||!page.Active)return;
    var same=list.FirstOrDefault(v=>last!=null&&v.Volume==last.Volume&&v.Root==last.Root&&v.Capacity==last.Capacity);
    var preferred=preferredLetters==null?list.FirstOrDefault():
     list.FirstOrDefault(v=>preferredLetters.Contains(v.Root.Substring(0,2),StringComparer.OrdinalIgnoreCase));
    volume.ItemsSource=list;volume.SelectedItem=same??preferred;
    loading=false;
    if(same==null)Reset();else Controls();
   }catch(Exception e){
    if(request!=enumeration||!page.Active)return;
    volume.ItemsSource=null;loading=false;Reset();status.Text="读取卷列表失败。"+e.GetBaseException().Message;
   }
  }
  void Save(){
   string file=DiagnosticHistory.Save("F07","ABox "+plan.Target.Root.Substring(0,1)+" 盘",plan.Report(rounds));
   selectSaved(file);save.IsEnabled=false;window.SetStatus("已保存全部实测轮次，可在“导入与历史”中对比。");
  }
  public void Stop(){
   if(job==null)return;
   job.Cancel();all.IsEnabled=false;status.Text="正在停止并清理临时文件…";
  }
  async void Start(int[] indices){
   if(job!=null||loading||!page.Active||window.testMode)return;
   if(window.diskBenchmarkWork!=null||window.updateState=="updating"){status.Text="请等待上次测速清理或应用更新完成。";return;}
   var target=volume.SelectedItem as BenchVolume;
   if(target==null)return;
   var run=new DiskBenchmark(target,profile.SelectedIndex==1,count.SelectedIndex+1,DiskBenchmark.Sizes[size.SelectedIndex],
    DiskBenchmark.Durations[seconds.SelectedIndex],DiskBenchmark.Intervals[interval.SelectedIndex],indices);
   if(MessageBox.Show(window,run.Confirmation(),"确认磁盘测速",MessageBoxButton.OKCancel,MessageBoxImage.Information,
     MessageBoxResult.Cancel)!=MessageBoxResult.OK||!page.Active||loading||volume.SelectedItem!=target||
     window.diskBenchmarkWork!=null||window.updateState=="updating")return;
   var owner=job=window.diskBenchmarkWork=new CancellationTokenSource();
   plan=run;rounds.RemoveAll(r=>indices.Contains(r.Cell));progress.Value=0;
   status.Text="正在准备测试文件…";Controls();Render(-1);
   var updates=new Progress<DiskBenchmark.Step>(step=>{
    if(!page.Active||job!=owner)return;
    if(step.Result!=null)rounds.Add(step.Result);
    if(owner.IsCancellationRequested)return;
    status.Text=step.Message;
    progress.BeginAnimation(ProgressBar.ValueProperty,null);
    progress.Value=step.Fraction;
    if(step.Cell>=0&&step.Result==null){
     double end=Math.Min(1,step.Fraction+0.95/(indices.Length*(run.Count+1)));
     progress.BeginAnimation(ProgressBar.ValueProperty,new DoubleAnimation(step.Fraction,end,TimeSpan.FromSeconds(run.Seconds)));
    }
    if(step.Cell>=0||step.Fraction>=0.05)Render(step.Cell);
   });
   try{
    await Task.Run(()=>run.Run(owner.Token,updates));
    status.Text="测试完成   ·   "+target.Root+"   ·   显示最佳整轮，悬停查看 IOPS 和延迟。";
    progress.Value=1;
   }catch(OperationCanceledException){status.Text="已停止。保留已完成的实测轮次。";}
   catch(Exception e){status.Text="测速失败。"+e.GetBaseException().Message;}
   finally{
    progress.BeginAnimation(ProgressBar.ValueProperty,null);
    job=window.diskBenchmarkWork=null;owner.Dispose();
    if(window.exitAfterBenchmark)window.Exit();
    else if(page.Active){Controls();Render(-1);if(refreshPending){refreshPending=false;RefreshTargets();}}
   }
  }
 }
}
}
