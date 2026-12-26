using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace AWall {
// File access starts only from an explicit selection/drop. IPC never takes a path
// or exposes local filenames, digests or the text supplied for comparison.
public partial class MainWindow {
 CancellationTokenSource hashWork;
 TextBlock hashName,hashHint,hashComparison;
 ProgressBar hashProgress;
 TextBox hashResult,hashExpected;
 Button hashCancel,hashCopy;
 Border hashDrop;
 string hashState="idle";

 void RegisterUtilityCommands() {
  commands.Register("file.hash.status","file.hash.status","查看当前文件校验进度",delegate {
   return CommandResult.Success(hashHint==null?"未开始校验。":hashWork!=null?"正在校验文件。":hashState=="done"?"已完成校验。":"当前没有校验任务。",
    new Dictionary<string,object>{{"state",hashState},{"percent",hashProgress==null?0:(int)hashProgress.Value}});
  });
  commands.Register("file.hash.cancel","file.hash.cancel","取消正在进行的文件校验",delegate {
   if(hashWork==null)return CommandResult.Fail("当前没有校验任务。");
   CancelHash();return CommandResult.Success("已请求取消校验。");
  });
 }

 FrameworkElement BuildUtilitiesCard() {
  var content=new StackPanel();
  var heading=new DockPanel{Margin=new Thickness(0,0,0,10)};
  var local=BoxText("仅在本机计算",12,"Muted");DockPanel.SetDock(local,Dock.Right);heading.Children.Add(local);
  heading.Children.Add(BoxText("文件校验  ·  SHA-256",16,"Text",true));content.Children.Add(heading);

  var picker=new DockPanel();
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
  var select=BoxButton("选择文件",SelectHashFile);
  hashCancel=BoxButton("取消",CancelHash);
  hashCancel.Margin=new Thickness(0,0,8,0);hashCancel.Visibility=Visibility.Collapsed;
  select.Margin=new Thickness(0);
  buttons.Children.Add(hashCancel);buttons.Children.Add(select);DockPanel.SetDock(buttons,Dock.Right);picker.Children.Add(buttons);
  var fileLabel=new StackPanel{Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};
  hashName=BoxText("拖入一个文件，或点击右侧按钮",13,"Text",true);
  hashName.TextTrimming=TextTrimming.CharacterEllipsis;hashName.TextWrapping=TextWrapping.NoWrap;
  hashHint=BoxText("可与发布者提供的校验值比较。",12,"Muted");hashHint.Margin=new Thickness(0,4,0,0);
  fileLabel.Children.Add(hashName);fileLabel.Children.Add(hashHint);picker.Children.Add(fileLabel);
  hashDrop=new Border{CornerRadius=new CornerRadius(9),Padding=new Thickness(13),BorderThickness=new Thickness(1),Child=picker,AllowDrop=true};
  hashDrop.SetResourceReference(Border.BorderBrushProperty,"Line");hashDrop.SetResourceReference(Border.BackgroundProperty,"Group");
  hashDrop.PreviewDragOver+=delegate(object sender,DragEventArgs e) {
   e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
   hashDrop.SetResourceReference(Border.BorderBrushProperty,e.Effects==DragDropEffects.Copy?"Accent":"Line");e.Handled=true;
  };
  hashDrop.DragLeave+=delegate{hashDrop.SetResourceReference(Border.BorderBrushProperty,"Line");};
  hashDrop.PreviewDrop+=delegate(object sender,DragEventArgs e) {
   hashDrop.SetResourceReference(Border.BorderBrushProperty,"Line");e.Handled=true;
   try{
    var files=e.Data.GetData(DataFormats.FileDrop) as string[];
    if(files==null || files.Length!=1 || !File.Exists(files[0])){SetStatus("请只拖入一个普通文件。");return;}
    HashFile(files[0]);
   } catch(Exception err){SetStatus("无法读取拖放的文件。"+err.Message);}
  };
  content.Children.Add(hashDrop);
  hashProgress=new ProgressBar{Minimum=0,Maximum=100,Height=4,Margin=new Thickness(0,7,0,0),Visibility=Visibility.Collapsed};
  hashProgress.SetResourceReference(ProgressBar.ForegroundProperty,"Accent");
  AutomationProperties.SetName(hashProgress,"文件校验进度");content.Children.Add(hashProgress);
  hashResult=HashField(true);
  hashCopy=BoxButton("复制",CopyHash);
  hashCopy.IsEnabled=false;hashCopy.Margin=new Thickness(9,0,0,0);
  content.Children.Add(HashRow("计算结果",hashResult,hashCopy));
  hashExpected=HashField(false);
  hashExpected.TextChanged+=delegate{CompareHash();};
  var clear=BoxButton("清空",delegate{hashExpected.Clear();});
  clear.Margin=new Thickness(9,0,0,0);
  content.Children.Add(HashRow("参考值",hashExpected,clear));
  hashComparison=BoxText("",12,"Muted");hashComparison.Margin=new Thickness(75,6,0,0);
  content.Children.Add(hashComparison);CompareHash();
  Closed+=delegate{CancelHash();};
  var panel=new StackPanel();panel.Children.Add(BoxCard(content));return panel;
 }
 TextBox HashField(bool readOnly) {
  var input=new TextBox{FontFamily=new FontFamily("Consolas"),FontSize=13,IsReadOnly=readOnly,MaxLength=256,
   VerticalContentAlignment=VerticalAlignment.Center,Background=Brushes.Transparent,BorderThickness=new Thickness(0),
   HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,IsUndoEnabled=!readOnly,AllowDrop=false};
  input.SetResourceReference(TextBox.ForegroundProperty,"Text");input.SetResourceReference(TextBox.CaretBrushProperty,"Text");
  return input;
 }
 FrameworkElement HashRow(string name,TextBox field,Button button) {
  var row=new DockPanel{Margin=new Thickness(0,10,0,0)};
  var title=BoxText(name,13,"Muted");title.Width=75;row.Children.Add(title);
  DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
  AutomationProperties.SetName(field,name);
  var frame=new Border{Child=field,Padding=new Thickness(8,3,8,3),MinHeight=32,CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1)};
  frame.SetResourceReference(Border.BorderBrushProperty,"Line");frame.SetResourceReference(Border.BackgroundProperty,"InputBack");
  row.Children.Add(frame);return row;
 }
 void SelectHashFile() {
  var dialog=new OpenFileDialog{Title="选择要校验的文件",Filter="所有文件|*.*",Multiselect=false,CheckFileExists=true};
  if(dialog.ShowDialog(this)==true)HashFile(dialog.FileName);
 }
 void CancelHash() {
  if(hashWork==null)return;
  hashWork.Cancel();hashState="cancelling";hashCancel.IsEnabled=false;hashHint.Text="正在取消…";
 }
 void CopyHash() {
  if(hashResult.Text.Length!=64)return;
  try {Clipboard.SetText(hashResult.Text);SetStatus("已复制 SHA-256 校验值。");}
  catch(System.Runtime.InteropServices.ExternalException){SetStatus("剪贴板正忙，请稍后再复制。");}
 }
 void CompareHash() {
  string expected=hashExpected.Text.Trim();
  string hint="可粘贴 64 位十六进制 SHA-256 校验值，不区分大小写。",color="Muted";
  if(expected.Length>0) {
   if(expected.Length!=64 || !System.Linq.Enumerable.All(expected,Uri.IsHexDigit)){hint="参考值必须为 64 位十六进制字符。";color="DangerFore";}
   else if(hashResult.Text.Length==0)hint="参考值已就绪，等待计算结果。";
   else if(String.Equals(expected,hashResult.Text,StringComparison.OrdinalIgnoreCase)){hint="校验通过，两个值完全一致。";color="Accent";}
   else {hint="校验不通过，请核对文件和参考值。";color="DangerFore";}
  }
  hashComparison.Text=hint;Fg(hashComparison,color);
 }

 async void HashFile(string path) {
  if(hashWork!=null)hashWork.Cancel();
  var owner=hashWork=new CancellationTokenSource();
  try {
   hashState="running";hashResult.Clear();hashCopy.IsEnabled=false;
   hashProgress.Value=0;hashProgress.Visibility=hashCancel.Visibility=Visibility.Visible;
   hashCancel.IsEnabled=true;hashName.Text=Path.GetFileName(path);hashHint.Text="正在读取文件…";CompareHash();
   var progress=new Progress<int>(percent=>{
    if(owner!=hashWork || owner.IsCancellationRequested)return;
    hashProgress.Value=percent;hashHint.Text="正在计算  ·  "+percent+"%";
   });
   var timer=Stopwatch.StartNew();
   string digest=await Task.Run(()=>ComputeFileSha256(path,owner.Token,progress),owner.Token);
   if(owner!=hashWork)return;
   owner.Token.ThrowIfCancellationRequested();
   hashState="done";hashProgress.Value=100;hashResult.Text=digest;hashCopy.IsEnabled=true;
   hashHint.Text="校验值已生成  ·  "+timer.Elapsed.TotalSeconds.ToString("0.00")+" 秒";CompareHash();
  } catch(OperationCanceledException) {
   if(owner==hashWork){hashState="cancelled";hashHint.Text="已取消，未生成校验值。";}
  } catch(Exception err) {
   if(owner==hashWork){hashState="failed";hashHint.Text="校验失败。"+err.Message;}
  } finally {
   if(owner==hashWork){hashWork=null;hashProgress.Visibility=hashCancel.Visibility=Visibility.Collapsed;}
   owner.Dispose();
  }
 }
 internal static string ComputeFileSha256(string path,CancellationToken cancellation,IProgress<int> progress) {
  cancellation.ThrowIfCancellationRequested();
  using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
  using(var sha=SHA256.Create()) {
   byte[] block=new byte[1024*1024];int count,reported=-1;
   long length=file.Length;
   while((count=file.Read(block,0,block.Length))>0) {
    cancellation.ThrowIfCancellationRequested();
    sha.TransformBlock(block,0,count,null,0);
    int percent=length==0?0:(int)(file.Position*100.0/length);
    if(percent!=reported){progress.Report(percent);reported=percent;}
   }
   cancellation.ThrowIfCancellationRequested();
   sha.TransformFinalBlock(block,0,0);
   return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
  }
 }
}
}
