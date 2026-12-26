using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AWall {
public partial class MainWindow {
 StackPanel monitorRows;
 Button monitorRefresh;
 bool monitorWorking;
 static readonly string[] SystemTools={"tasks","resources","startup","sound","display","power","storage","system"};
 static readonly string[] SystemLabels={"任务管理器","资源监视器","启动应用","声音设置","显示设置","电源与电池","存储空间","系统信息"};
 static readonly string[] SystemTargets={"Taskmgr.exe","resmon.exe","ms-settings:startupapps","ms-settings:sound","ms-settings:display","ms-settings:powersleep","ms-settings:storagesense","msinfo32.exe"};
 void RegisterTools(){
  RegisterUtilityCommands();
  commands.Register("tool.open","tool.open name="+String.Join("|",SystemTools),"启动指定的 Windows 工具",delegate(CommandArgs a){
   int i=Array.IndexOf(SystemTools,a.Get("name"));
   if(i<0)return CommandResult.Fail("未知系统工具。");
   string target=SystemTargets[i];
   if(!target.StartsWith("ms-settings:",StringComparison.Ordinal))target=Path.Combine(Environment.SystemDirectory,target);
   using(Process.Start(new ProcessStartInfo(target){UseShellExecute=true})){}
   return CommandResult.Success("已打开"+SystemLabels[i]+"。");
  });
  commands.Register("monitor.status","monitor.status","查询显示器亮度和 DDC/CI 可用性",delegate(CommandArgs a){
   return CommandResult.Success("显示器亮度",MonitorControl.Read());
  });
  commands.Register("monitor.brightness","monitor.brightness value=0..100 [display=1]","调整支持 DDC/CI 的物理显示器亮度",delegate(CommandArgs a){
   int display,level;
   if(!Int32.TryParse(a.Get("display")??"1",out display)||display<1||!Int32.TryParse(a.Get("value"),out level)||level<0||level>100)
    return CommandResult.Fail("亮度应为 0 到 100 之间的整数，显示器编号从 1 开始。");
   if(testMode)return CommandResult.Fail("自检模式禁止修改显示器。");
   var reading=MonitorControl.Set(display,level,a.Get("device"));
   if(monitorRows!=null)RefreshMonitors();
   return CommandResult.Success("显示器 "+display+" 当前亮度为 "+reading.Brightness+"%。",reading);
  });
 }
 FrameworkElement BuildTools(){
  var page=new StackPanel();
  var monitor=new StackPanel();
  var head=new DockPanel();
  monitorRefresh=BoxButton("检测显示器",RefreshMonitors);
  monitorRefresh.Margin=new Thickness(12,0,0,0);monitorRefresh.VerticalAlignment=VerticalAlignment.Center;
  DockPanel.SetDock(monitorRefresh,Dock.Right);head.Children.Add(monitorRefresh);
  var sun=BoxGlyph("\uE706",23);sun.Margin=new Thickness(2,0,14,0);head.Children.Add(sun);
  var intro=new StackPanel();
  var title=BoxHeading("显示器亮度");title.Margin=new Thickness(0,0,0,3);intro.Children.Add(title);
  intro.Children.Add(BoxText("显示器需支持并开启 DDC/CI。调整亮度后，点“应用”生效。",12,"Muted"));
  head.Children.Add(intro);monitor.Children.Add(head);
  monitorRows=new StackPanel();monitor.Children.Add(monitorRows);
  page.Children.Add(BoxCard(monitor));page.Children.Add(BuildUtilitiesCard());
  var launch=new StackPanel();launch.Children.Add(BoxHeading("Windows 工具"));
  var links=new UniformGrid{Columns=4,Margin=new Thickness(-4,-4,-4,-4)};
  string[] icons={"\uE9D2","\uE9D9","\uE768","\uE767","\uE7F4","\uE945","\uEDA2","\uE946"};
  for(int i=0;i<SystemTools.Length;i++){
   string id=SystemTools[i];
   var link=BoxButton("",delegate{Run("tool.open",new CommandArgs().Set("name",id));});
   var line=new DockPanel();
   var icon=BoxGlyph(icons[i],17);icon.Margin=new Thickness(0,0,10,0);line.Children.Add(icon);
   line.Children.Add(BoxText(SystemLabels[i]));
   link.Content=line;link.Margin=new Thickness(4);link.MinHeight=42;
   link.HorizontalContentAlignment=HorizontalAlignment.Left;
   link.Style=TryFindResource("PlainButton") as Style;link.Padding=new Thickness(13,6,8,6);
   link.SetResourceReference(BackgroundProperty,"FieldBack");
   AutomationProperties.SetName(link,SystemLabels[i]);links.Children.Add(link);
  }
  launch.Children.Add(links);page.Children.Add(BoxCard(launch));
  if(!testMode)RefreshMonitors();
  return PageLayout("系统工具",PageScroll(page),null,BoxButton("本地工具与版本",()=>OpenDiagnostic("F14")));
 }
 FrameworkElement BrightnessRow(MonitorControl.Reading item){
  var row=new DockPanel();
  var info=new StackPanel{Width=220,Margin=new Thickness(0,0,16,0),VerticalAlignment=VerticalAlignment.Center};
  string label="显示器 "+item.Display;
  info.Children.Add(BoxText(label,13,"Text",true));
  var model=BoxText(item.Name,12,"Muted");model.Margin=new Thickness(0,2,0,0);info.Children.Add(model);
  row.Children.Add(info);
  if(!item.Brightness.HasValue){row.Children.Add(BoxText(item.Error,12,"Muted"));return row;}
  var slider=new Slider{Minimum=0,Maximum=100,Value=item.Brightness.Value,SmallChange=1,TickFrequency=1,
   IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Style=TryFindResource("ValueSlider") as Style};
  AutomationProperties.SetName(slider,label+" 亮度");
  var value=BoxText(item.Brightness+"%",13,"Text",true);value.Width=52;value.Margin=new Thickness(15,0,0,0);
  slider.ValueChanged+=delegate{value.Text=(int)slider.Value+"%";};
  var apply=BoxButton("应用",delegate{
   var result=commands.Execute("monitor.brightness",new CommandArgs().Set("display",item.Display.ToString()).Set("device",item.Device).Set("value",((int)slider.Value).ToString()));
   SetStatus(result.Message);
  });
  AutomationProperties.SetName(apply,"应用"+label+"的亮度");
  apply.Margin=new Thickness(0);apply.VerticalAlignment=VerticalAlignment.Center;
  DockPanel.SetDock(apply,Dock.Right);row.Children.Add(apply);
  DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);row.Children.Add(slider);
  return row;
 }
 async void RefreshMonitors(){
  if(monitorWorking||monitorRows==null)return;
  monitorWorking=true;monitorRefresh.IsEnabled=false;
  monitorRows.Margin=new Thickness(0,12,0,0);
  monitorRows.Children.Clear();monitorRows.Children.Add(BoxText("正在读取亮度…",13,"Muted"));
  try{
   var list=await Task.Run(()=>MonitorControl.Read());
   if(boxStopped)return;
   monitorRows.Children.Clear();
   if(list.Count==0)monitorRows.Children.Add(BoxText("没有发现物理显示器。"));
   foreach(var item in list){
    var row=new Border{Child=BrightnessRow(item),BorderThickness=new Thickness(0,1,0,0),
     Padding=new Thickness(0,12,0,0),Margin=new Thickness(0,monitorRows.Children.Count==0?0:12,0,0)};
    row.SetResourceReference(Border.BorderBrushProperty,"Line");monitorRows.Children.Add(row);
   }
  }catch(Exception e){monitorRows.Children.Clear();monitorRows.Children.Add(BoxText(e.Message,13,"Muted"));}
  finally{monitorRefresh.IsEnabled=true;monitorRefresh.Content="重新检测";monitorWorking=false;}
 }
}
}
