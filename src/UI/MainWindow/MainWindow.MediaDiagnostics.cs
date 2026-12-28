using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 void BuildMediaDiagnostics(DiagnosticPage p,string id){
  switch(id){
   case "F03":BuildGameLog(p);break;
   case "F08":BuildVideoProbe(p);break;
   case "F10":BuildScreenTest(p);break;
  }
 }
 ComboBox MediaChoice(DiagnosticPage p,string title){
  var choice=new ComboBox{MinHeight=29,MinWidth=175,MaxWidth=660,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,4,0,8)};
  AutomationProperties.SetName(choice,title);
  p.Body.Children.Add(choice);return choice;
 }
 GameRecorder gameRecorder;
 bool GameRecordingActive {get{return gameRecorder!=null&&!gameRecorder.Done;}}
 DispatcherTimer gameWatch;
 string GameFans(){
  string state=fanClient.State;
  return "风扇曲线（35 / 55 / 70 / 85 °C）   ·   "+FanName()+"预览 "+(fanBoard?fanLayout.Find(fanSettings.PreviewChannel).Name+" ":"")+fanDraft+" %   ·   实际控制 "+state+
   (state=="active"?" "+fanClient.ActiveCurve:"");
 }
 GameOverlay gameOverlay;
 void BeginGameLog(int id,long started,string name,bool capture=false){
  if(gameRecorder!=null&&!gameRecorder.Done)return;
  if(id>0)name+="  ·  PID "+id+"  ·  进程启动 "+new DateTime(started,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
  if(gameOverlay!=null){gameOverlay.Close();gameOverlay=null;}
  gameRecorder=new GameRecorder(id,started,name,GameFans(),capture);
  if(id>0&&LoadSetting("game.osd")=="on")gameOverlay=new GameOverlay();
  if(gameWatch==null){
   gameWatch=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
   gameWatch.Tick+=delegate{
    if(gameRecorder.Done){if(gameOverlay!=null){gameOverlay.Close();gameOverlay=null;}gameWatch.Stop();SetStatus("监控记录结束 · "+gameRecorder.Status);}
    else {gameRecorder.Fan=GameFans();if(gameOverlay!=null)gameOverlay.Refresh(gameRecorder);}
   };
  }
  gameWatch.Start();
 }
 partial void StopGameRecording(){
  if(gameWatch!=null)gameWatch.Stop();
  if(gameOverlay!=null){gameOverlay.Close();gameOverlay=null;}
  if(gameRecorder!=null)gameRecorder.Stop("ABox 已退出");
 }
 void RecordGameScene(string name){
  if(testMode||LoadSetting("game.record")!="on"||String.IsNullOrEmpty(name))return;
  try{
   using(var process=Process.GetProcessById(SceneTriggers.ForegroundId()))
    if(String.Equals(process.ProcessName,name,StringComparison.OrdinalIgnoreCase))
     BeginGameLog(process.Id,process.StartTime.ToUniversalTime().Ticks,name);
  }catch(Exception ex){SetStatus("游戏记录未启动 · "+ex.Message);}
 }
 void BuildGameLog(DiagnosticPage p){
  p.Note("每 2 秒采样，收起 ABox 后继续。绑定的进程退出或单场达到 24 小时、120 MiB 时自动结束。");
  var process=MediaChoice(p,"游戏进程");
  var choices=new List<Tuple<int,long,string>>();
  Action reload=delegate{
   choices.Clear();process.Items.Clear();process.Items.Add("整机 · 手动结束");
   foreach(var item in Process.GetProcesses())using(item)try{
    if(item.MainWindowHandle!=IntPtr.Zero)choices.Add(Tuple.Create(item.Id,item.StartTime.ToUniversalTime().Ticks,item.ProcessName));
   }catch(Exception){}
   choices.Sort((first,second)=>String.Compare(first.Item3,second.Item3,StringComparison.OrdinalIgnoreCase));
   foreach(var item in choices)process.Items.Add(item.Item3+"   ·   PID "+item.Item1);
   process.SelectedIndex=0;
  };
  reload();
  var auto=new CheckBox{IsChecked=LoadSetting("game.record")=="on",Content="切入“自动化 → 游戏”中指定的应用时，自动记录该进程",Margin=new Thickness(0,4,0,6)};
  auto.SetResourceReference(ForegroundProperty,"Text");
  auto.Click+=delegate{SaveSetting("game.record",auto.IsChecked==true?"on":"off");};
  p.Body.Children.Add(auto);
  var overlay=new CheckBox{Content="记录时在游戏左上角显示监控浮窗（窗口化或无边框）",IsChecked=LoadSetting("game.osd")=="on"};
  var frames=new CheckBox{Content="本次手动记录采集 FPS 和帧时间（需管理员授权）",Margin=new Thickness(0,6,0,4)};
  foreach(var option in new[]{overlay,frames}){
   option.SetResourceReference(ForegroundProperty,"Text");p.Body.Children.Add(option);
  }
  overlay.Click+=delegate{SaveSetting("game.osd",overlay.IsChecked==true?"on":"off");};
  p.Note("选择游戏进程后可开启帧率采集。取消授权仍会记录硬件数据。");
  var status=p.Note("");
  var actions=new WrapPanel();p.Body.Children.Add(actions);
  var start=BoxButton("开始记录",delegate{
   if(process.SelectedIndex<=0)BeginGameLog(0,0,"整机");
   else{
    var target=choices[process.SelectedIndex-1];
    BeginGameLog(target.Item1,target.Item2,target.Item3,frames.IsChecked==true);frames.IsChecked=false;
   }
  },true);
  var stop=BoxButton("结束并保存",delegate{if(gameRecorder!=null)gameRecorder.Stop("手动结束");});
  actions.Children.Add(start);actions.Children.Add(stop);actions.Children.Add(BoxButton("刷新进程",reload));
  p.Body.Children.Add(BoxDivider());
  var hint=p.Note("选择一场或两场记录，按相对时间比较同一指标。间隔超过 4 秒或读数缺失时断开，均值只计有效区间。");
  var left=MediaChoice(p,"记录 A");var right=MediaChoice(p,"记录 B");
  var metric=MediaChoice(p,"对比指标");
  var chart=new Canvas{Height=146,ClipToBounds=true,Margin=new Thickness(0,6,0,4)};
  p.Body.Children.Add(chart);var legend=p.Note("");
  var report=p.Output("暂无历史记录。开始记录后，点“刷新记录”查看采样结果。");
  p.Note("本地记录保存在 "+GameLog.DirectoryPath);
  GameLog.Report a=null,b=null;
  Action draw=delegate{
   DrawGameChart(chart,a,b,metric.SelectedItem as string,legend);
  };
  chart.SizeChanged+=delegate{draw();};metric.SelectionChanged+=delegate{draw();};
  int generation=0;string[] paths=new string[0];
  Func<Task> load=async delegate{
   int n=++generation,l=left.SelectedIndex,r=right.SelectedIndex-1;
   var files=paths;if(l<0)return;
   try{
    var reports=await Task.Run(()=>new[]{GameLog.Read(files[l]),r<0?null:GameLog.Read(files[r])});
    if(!p.Active||n!=generation)return;
    a=reports[0];b=reports[1];
    report.Text="A   "+a.Describe()+(b==null?"":"\r\nB   "+b.Describe());
    string previous=metric.SelectedItem as string;metric.Items.Clear();
    foreach(var key in reports.Where(x=>x!=null).SelectMany(x=>x.Metrics.Keys).Distinct())metric.Items.Add(key);
    metric.SelectedIndex=previous!=null&&metric.Items.Contains(previous)?metric.Items.IndexOf(previous):(metric.Items.Count==0?-1:0);
    metric.Visibility=metric.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
    draw();
   }catch(Exception ex){if(p.Active&&generation==n){report.Text=ex.Message;a=b=null;draw();}}
  };
  bool loading=false;
  left.SelectionChanged+=async delegate{if(!loading)await load();};
  right.SelectionChanged+=async delegate{if(!loading)await load();};
  Action refresh=delegate{
   try{
    paths=GameLog.Files();loading=true;
    left.Items.Clear();right.Items.Clear();right.Items.Add("不对比");
    foreach(string f in paths){
     string label=Path.GetFileNameWithoutExtension(f);var parts=label.Split('-');DateTime stamp;
     if(parts.Length==5&&DateTime.TryParseExact(parts[0]+parts[1]+parts[2],"yyyyMMddHHmmssfff",CultureInfo.InvariantCulture,DateTimeStyles.None,out stamp))
      label=stamp.ToString("yyyy-MM-dd  HH:mm:ss")+"   ·   "+(parts[3]=="0"?"整机":"PID "+parts[3]);
     left.Items.Add("A · "+label);right.Items.Add("B · "+label);
    }
    hint.Visibility=left.Visibility=left.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
    right.Visibility=left.Items.Count<2?Visibility.Collapsed:Visibility.Visible;
    right.SelectedIndex=0;loading=false;
    if(left.Items.Count>0)left.SelectedIndex=0;
    else{generation++;metric.Items.Clear();metric.Visibility=Visibility.Collapsed;a=b=null;draw();report.Text="暂无历史记录。开始记录后，点“刷新记录”查看采样结果。";}
   }catch(Exception ex){loading=false;report.Text=ex.Message;}
  };
  p.AddAction("刷新记录",refresh);refresh();
  bool running=false;
  Action update=delegate{
   bool on=gameRecorder!=null&&!gameRecorder.Done;
   status.Text=on?"记录中 · "+gameRecorder.Title+"   "+TimeSpan.FromSeconds(gameRecorder.Elapsed).ToString(@"hh\:mm\:ss"):
    gameRecorder==null?"尚未开始记录。":"已结束 · "+gameRecorder.Status;
   if(on&&gameRecorder.Frames!=null)status.Text+="   "+gameRecorder.Frames.Display;
   overlay.IsEnabled=!on;frames.IsEnabled=!on&&process.SelectedIndex>0;
   start.IsEnabled=process.IsEnabled=!on;stop.IsEnabled=on;
   if(running!=on){running=on;refresh();}
  };
  process.SelectionChanged+=delegate{frames.IsEnabled=!GameRecordingActive&&process.SelectedIndex>0;};
  update();var tick=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
  tick.Tick+=delegate{update();};tick.Start();p.OnLeave(tick.Stop);
 }
 void DrawGameChart(Canvas chart,GameLog.Report a,GameLog.Report b,string key,TextBlock legend){
  chart.Children.Clear();legend.Text="";
  if(a==null||key==null){chart.Visibility=Visibility.Collapsed;return;}
  var reports=new[]{a,b}.Where(r=>r!=null).ToArray();
  double duration=reports.Max(r=>r.Seconds),w=chart.ActualWidth,h=chart.Height-8;
  var values=reports.SelectMany(r=>r.Samples).Where(s=>s.Values.ContainsKey(key)&&s.Values[key].HasValue).Select(s=>s.Values[key].Value).ToArray();
  if(values.Length==0||duration<=0){legend.Text="当前指标无读数。";chart.Visibility=Visibility.Collapsed;return;}
  chart.Visibility=Visibility.Visible;
  if(w<2)return;
  double low=values.Min(),high=values.Max(),span=Math.Max(0.1,high-low);
  legend.Text="A 蓝色"+(b==null?"":"   ·   B 橙色")+"    0 – "+duration.ToString("0.#")+" 秒    范围 "+low.ToString("0.#")+" – "+high.ToString("0.#");
  foreach(var r in reports){
   var geometry=new StreamGeometry();
   using(var g=geometry.Open()){
    double previous=-10;
    foreach(var row in r.Samples){
     double? value;
     if(!row.Values.TryGetValue(key,out value)||!value.HasValue){previous=-10;continue;}
     var xy=new Point(row.Seconds/duration*w,4+h*(1-(value.Value-low)/span));
     if(row.Seconds-previous>4){g.BeginFigure(xy,false,false);g.LineTo(new Point(xy.X+1,xy.Y),true,false);}
     else g.LineTo(xy,true,false);
     previous=row.Seconds;
    }
   }
   geometry.Freeze();
   chart.Children.Add(new System.Windows.Shapes.Path{Data=geometry,Stroke=r==a?Brushes.DodgerBlue:Brushes.DarkOrange,StrokeThickness=1.8});
  }
 }
}
}
