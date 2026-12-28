using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AWall {
public partial class MainWindow {
 bool memoryTimingBusy;
 void BuildDeviceDiagnostics(DiagnosticPage p,string id,string diskIdentity=null){
  if(id=="F09")BuildDisplayTests(p,false);
  var statusLine=p.Note("正在读取设备…");
  var result=new StackPanel();p.Body.Children.Add(result);
  var disks=id=="F04"?new DiskHealthView(this,diskIdentity):null;
  if(disks!=null)p.LeadActions(disks.Selector);
  var diff=p.Output("");diff.Visibility=Visibility.Collapsed;
  var details=p.Output("");details.Visibility=Visibility.Collapsed;
  DiagnosticReadings data=null;
  Button timingButton=null;
  var actions=new List<Button>();
  bool pending=false,busy=false;
  Action<bool> acquire=null;
  Action refresh=()=>acquire(false);
  acquire=async requestTimings=>{
   if(!p.Active)return;
   if(busy){pending=true;return;}
   busy=true;
   if(requestTimings)memoryTimingBusy=true;
   foreach(var action in actions)action.IsEnabled=false;
   result.Children.Clear();details.Visibility=diff.Visibility=Visibility.Collapsed;
   if(disks!=null)disks.Selector.Children.Clear();
   statusLine.Text=requestTimings?"正在等待授权并读取内存控制器时序…":"正在读取设备…";statusLine.Visibility=Visibility.Visible;
   try{
    data=await Task.Run(()=>DiagnosticReadings.Read(id,requestTimings));
    if(data.CurrentTimings!=null)currentTimings=data.CurrentTimings;
    if(!p.Active)return;
    if(timingButton!=null)timingButton.Visibility=data.CanReadTimings?Visibility.Visible:Visibility.Collapsed;
    statusLine.Text=data.Time.ToString("yyyy-MM-dd HH:mm:ss")+"   ·   "+data.Hint;
    if(data.Snapshot!=null){
     result.Children.Add(DiagnosticText(data.Snapshot.Sheet));
     details.Text=data.Snapshot.Details();
    }
    if(disks!=null&&data.Disks.Length>0){
     disks.Show(data.Disks,data.Time);
     statusLine.Visibility=Visibility.Collapsed;
     result.Children.Add(disks);
    }else{
     var slots=id=="F02"&&data.Sections.Count>2?new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(-12,0,-12,0)}:null;
     foreach(var section in data.Sections){
      var table=new HardwareTable(this,BoxHeading(section.Title));
      foreach(var row in section.Rows)table.Row(row.Key,row.Value);
      table.Finish();
      if(slots!=null&&section!=data.Sections[0]){
       table.Margin=new Thickness(12,0,12,8);
       slots.Children.Add(table);
      }else{
       if(result.Children.Count>0)result.Children.Add(BoxDivider());
       result.Children.Add(table);
      }
     }
     if(slots!=null){result.Children.Add(BoxDivider());result.Children.Add(slots);}
    }
    foreach(var action in actions)action.IsEnabled=true;
   }catch(Exception e){
    if(p.Active){statusLine.Text="读取设备失败。"+e.GetBaseException().Message;actions[0].IsEnabled=true;
     if(disks!=null)actions[2].IsEnabled=true;
    }
   }finally{
    if(requestTimings)memoryTimingBusy=false;
    busy=false;
    if(pending){pending=false;refresh();}
   }
  };
  actions.Add(p.AddAction("刷新",refresh));
  if(id=="F02"){
   timingButton=p.AddAction("读取当前时序",delegate{
    if(testMode||busy||boxStopped||exiting||!p.Active)return;
    if(memoryTimingBusy){SetStatus("正在读取内存时序，请稍候。");return;}
    if(updateState=="updating"||sensorSetupBusy||FanInUse){SetStatus("请先结束更新、服务配置或风扇调速。");return;}
    acquire(true);
   });
   timingButton.Visibility=Visibility.Collapsed;
   timingButton.ToolTip="管理员授权后通过本机 AMD Ryzen Master SDK 只读查询主时序，不调整内存参数";
   actions.Add(timingButton);
  }
  actions.Add(p.AddAction(id=="F01"?"复制配置单":disks!=null?"复制全部":"复制结果",delegate{
   Clipboard.SetText(data.ToString());SetStatus("已复制到剪贴板。");
  }));
  if(disks!=null){
   actions.Add(p.AddAction("磁盘测速",()=>OpenBenchmark(disks.TargetLetters)));
   actions[0].ToolTip="刷新磁盘信息 (F5)";
   actions[1].ToolTip="复制所有磁盘的健康信息和 SMART 属性，不含序列号";
   KeyEventHandler reload=delegate(object sender,KeyEventArgs e){
    if(e.Key!=Key.F5||Keyboard.Modifiers!=ModifierKeys.None||!p.Body.IsVisible||benchmarkPage!=null)return;
    e.Handled=true;if(!busy)refresh();
   };
   PreviewKeyDown+=reload;p.OnLeave(()=>PreviewKeyDown-=reload);
  }
  if(id=="F01"){
   actions.Add(p.AddAction("导出文本",()=>ExportDevices(data.Snapshot,"txt")));
   actions.Add(p.AddAction("导出长图",()=>ExportDevices(data.Snapshot,"png")));
   actions.Add(p.AddAction("另存快照",()=>ExportDevices(data.Snapshot,"abox-device")));
   actions.Add(p.AddAction("对比快照",async delegate{
    var dialog=new OpenFileDialog{Title="选择之前保存的配置快照",Filter="ABox 配置快照|*.abox-device",CheckFileExists=true};
    if(dialog.ShowDialog(this)!=true)return;
    var current=data.Snapshot;
    try{
     string path=dialog.FileName;
     var text=await Task.Run(()=>current.Compare(DeviceSnapshot.Load(path)));
     if(!p.Active||current!=data.Snapshot)return;
     diff.Text=text;diff.Visibility=Visibility.Visible;diff.BringIntoView();
    }catch(Exception e){if(p.Active)SetStatus("读取快照失败。"+e.GetBaseException().Message);}
   }));
   actions.Add(p.AddAction("字段与来源",delegate{
    details.Visibility=details.IsVisible?Visibility.Collapsed:Visibility.Visible;
    if(details.Visibility==Visibility.Visible)details.BringIntoView();
   }));
  }
  DevicesChanged+=refresh;p.OnLeave(()=>DevicesChanged-=refresh);
  refresh();
 }
 void ExportDevices(DeviceSnapshot snapshot,string kind){
  string label=kind=="txt"?"文本":kind=="png"?"PNG 长图":"ABox 配置快照";
  var dialog=new SaveFileDialog{Title="导出"+label,Filter=label+"|*."+kind,DefaultExt="."+kind,AddExtension=true,OverwritePrompt=kind!="abox-device",
   FileName="ABox-配置-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+kind};
  if(dialog.ShowDialog(this)!=true)return;
  if(!String.Equals(System.IO.Path.GetExtension(dialog.FileName),"."+kind,StringComparison.OrdinalIgnoreCase)){
   SetStatus("请保留文件扩展名 ."+kind+"。");return;
  }
  if(kind=="abox-device"){
   if(File.Exists(dialog.FileName)){SetStatus("快照只允许新建，请选择其他文件名。");return;}
   snapshot.Save(dialog.FileName);
  }else if(kind=="txt")File.WriteAllText(dialog.FileName,snapshot.Sheet,new UTF8Encoding(true));
  else SaveConfigurationPng(dialog.FileName,snapshot.Sheet);
  SetStatus("已保存"+label+"。");
 }
 internal static void SaveConfigurationPng(string file,string text){
  var face=new Typeface("Microsoft YaHei UI");
  var culture=CultureInfo.GetCultureInfo("zh-CN");
  var heading=new FormattedText("ABox    /    本机配置",culture,FlowDirection.LeftToRight,face,30,Brushes.White,1);
  var body=new FormattedText(text,culture,FlowDirection.LeftToRight,face,21,Brushes.Black,1){MaxTextWidth=1120,LineHeight=36};
  int height=150+(int)Math.Ceiling(body.Height);
  if(height>16384)throw new InvalidDataException("配置单过长，请使用文本导出。");
  var visual=new DrawingVisual();
  using(var context=visual.RenderOpen()){
   context.DrawRectangle(Brushes.White,null,new Rect(0,0,1200,height));
   context.DrawRectangle(new SolidColorBrush(Color.FromRgb(36,62,101)),null,new Rect(0,0,1200,90));
   context.DrawText(heading,new Point(40,24));context.DrawText(body,new Point(40,114));
  }
  var bitmap=new RenderTargetBitmap(1200,height,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using(var stream=File.Create(file))encoder.Save(stream);
 }
}
}
