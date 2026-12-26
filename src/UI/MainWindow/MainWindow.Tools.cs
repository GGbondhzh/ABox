using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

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
  var page=BoxPage("系统工具","调整显示器、校验文件，或直接打开 Windows 设置。");
  var panel=new StackPanel();var head=new DockPanel();
  monitorRefresh=BoxButton("检测显示器",RefreshMonitors);
  monitorRefresh.Margin=new Thickness(0);DockPanel.SetDock(monitorRefresh,Dock.Right);
  head.Children.Add(monitorRefresh);head.Children.Add(BoxText("显示器亮度",16,"Text",true));panel.Children.Add(head);
  monitorRows=new StackPanel{Margin=new Thickness(0,8,0,0)};panel.Children.Add(monitorRows);
  panel.Children.Add(BoxText("外接显示器需开启 DDC/CI。拖动滑块后点应用，部分转接器不支持亮度控制。",12,"Muted"));
  page.Children.Add(BoxCard(panel));page.Children.Add(BuildUtilitiesCard());
  var launch=new StackPanel();launch.Children.Add(BoxText("Windows 工具",16,"Text",true));
  var links=new System.Windows.Controls.Primitives.UniformGrid{Columns=4,Margin=new Thickness(0,14,-8,-8)};
  for(int i=0;i<SystemTools.Length;i++){
   string id=SystemTools[i];links.Children.Add(BoxButton(SystemLabels[i],delegate{Run("tool.open",new CommandArgs().Set("name",id));}));
  }
  launch.Children.Add(links);page.Children.Add(BoxCard(launch));
  if(!testMode)RefreshMonitors();
  return page;
 }
 async void RefreshMonitors(){
  if(monitorWorking||monitorRows==null)return;
  monitorWorking=true;monitorRefresh.IsEnabled=false;
  monitorRows.Children.Clear();monitorRows.Children.Add(BoxText("正在读取亮度…",13,"Muted"));
  try{
   var list=await Task.Run(()=>MonitorControl.Read());
   if(boxStopped)return;
   monitorRows.Children.Clear();
   if(list.Count==0)monitorRows.Children.Add(BoxText("没有发现物理显示器。"));
   foreach(var item in list){
    var row=new DockPanel{Margin=new Thickness(0,4,0,13)};
    string label="显示器 "+item.Display+"   "+item.Name;
    var title=BoxText(label,13,"Text",true);title.Width=230;title.Margin=new Thickness(0,0,15,0);row.Children.Add(title);
    if(!item.Brightness.HasValue)row.Children.Add(BoxText(item.Error,12,"Muted"));
    else{
     var slider=new Slider{Minimum=0,Maximum=100,Value=item.Brightness.Value,SmallChange=1,TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
     AutomationProperties.SetName(slider,label+"亮度");
     var value=BoxText(item.Brightness+"%",13,"Text",true);value.Width=52;value.Margin=new Thickness(15,0,0,0);
     slider.ValueChanged+=delegate{value.Text=(int)slider.Value+"%";};
     var apply=BoxButton("应用",delegate{
      var result=commands.Execute("monitor.brightness",new CommandArgs().Set("display",item.Display.ToString()).Set("device",item.Device).Set("value",((int)slider.Value).ToString()));
      SetStatus(result.Message);
     });
     apply.Margin=new Thickness(0);DockPanel.SetDock(apply,Dock.Right);row.Children.Add(apply);
     DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);row.Children.Add(slider);
    }
    monitorRows.Children.Add(row);
   }
  }catch(Exception e){monitorRows.Children.Clear();monitorRows.Children.Add(BoxText(e.Message,13,"Muted"));}
  finally{monitorRefresh.IsEnabled=true;monitorRefresh.Content="刷新";monitorWorking=false;}
 }
}
}
