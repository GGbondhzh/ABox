using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AWall {
public partial class MainWindow {
 int catalogBusy;
 string ChooseDiagnosticFile(string title,string filter){
  var dialog=new OpenFileDialog{Title=title,Filter=filter,DereferenceLinks=false,CheckFileExists=true,Multiselect=false};
  return dialog.ShowDialog(this)==true?dialog.FileName:null;
 }
 sealed class DiagnosticPicker {
  public string PathName;
  public readonly DockPanel Row=new DockPanel{Margin=new Thickness(0,3,0,3)};
  readonly TextBlock path;
  public DiagnosticPicker(MainWindow host,StackPanel body,string role,string filter,Action changed){
   var choose=host.BoxButton(role+"…",delegate{
    var file=host.ChooseDiagnosticFile("选择"+role,filter);
    if(file==null)return;
    Set(file);changed();
   });
   var clear=host.BoxButton("清除",delegate{Set(null);changed();});clear.Margin=new Thickness(8,0,0,0);
   choose.Width=136;choose.Margin=new Thickness(0,0,12,0);
   DockPanel.SetDock(clear,Dock.Right);Row.Children.Add(clear);Row.Children.Add(choose);
   path=host.BoxText("",13);path.TextWrapping=TextWrapping.NoWrap;path.TextTrimming=TextTrimming.CharacterEllipsis;
   Row.Children.Add(path);body.Children.Add(Row);Set(null);
  }
  public void Set(string file){PathName=file;path.Text=file??"未选择";path.ToolTip=file;}
 }
 ComboBox DiagnosticChoice(StackPanel body,string label){
  var choice=new ComboBox{Margin=new Thickness(0,3,0,10),MinHeight=30,Padding=new Thickness(8,5,8,5)};
  AutomationProperties.SetName(choice,label);body.Children.Add(choice);return choice;
 }
 void PopulateHistory(ComboBox menu,string[] entries){
  menu.ItemsSource=new[]{"新档案"}.Concat(entries.Select(path=>Path.GetFileNameWithoutExtension(path))).ToArray();
  menu.SelectedIndex=0;
 }
 void BuildToolCatalog(DiagnosticPage page,string id){
  bool boot=id=="F19";
  page.Note(boot?"只读取所选文件。版本清单是组件声明，实际介质版本未知。ABox 不会选盘、写入或格式化。":
   "添加已有的 EXE 或快捷方式，预览后再保存到本机。只登记文件信息与参数，不会运行程序。Windows 自带入口仍在“系统工具”。");
  page.Body.Children.Add(BoxHeading("本机档案"));
  var menu=DiagnosticChoice(page.Body,"历史版本");
  LocalTool baseline=null,pending=null;
  string[] entries=DiagnosticHistory.Entries(id);
  PopulateHistory(menu,entries);
  TextBox output=null;
  Button preview=null,save=null,cancel=null;
  Action changed=delegate{pending=null;save.IsEnabled=false;output.Text="文件选择已变化，请重新核对。";};
  var program=new DiagnosticPicker(this,page.Body,boot?"界面程序":"本地工具",boot?"程序|*.exe":"应用与快捷方式|*.exe;*.lnk",changed);
  var manifest=boot?new DiagnosticPicker(this,page.Body,"版本清单","所有文件|*.*",changed):null;
  var image=boot?new DiagnosticPicker(this,page.Body,"镜像文件","镜像|*.iso;*.img;*.xz;*.wim;*.vhd;*.vhdx|所有文件|*.*",changed):null;
  if(boot)page.Note("缺少清单时发布号未知。可单独替换镜像，再与所选档案核对。官方资料见“版本与来源”。");
  else page.Note("快捷方式参数可能包含私人信息。确认前请检查，下方内容仅保存在当前 Windows 账户中。");
  output=page.Output("尚未核对。可选择历史档案，重新计算 SHA-256。");
  var token=new CancellationTokenSource();
  page.OnLeave(()=>token.Cancel());
  menu.SelectionChanged+=delegate{
   if(menu.SelectedIndex<0)return;
   baseline=pending=null;save.IsEnabled=false;
   try{
    if(menu.SelectedIndex>0)baseline=DiagnosticHistory.Read<LocalTool>(entries[menu.SelectedIndex-1]);
    program.Set(baseline==null?null:baseline.GetPath("快捷方式")??baseline.GetPath("程序"));
    if(boot){
     manifest.Set(baseline==null?null:baseline.GetPath("版本清单"));
     image.Set(baseline==null?null:baseline.GetPath("镜像"));
    }
    output.Text=baseline==null?"请选择文件。":baseline.ToString();
   }catch(Exception e){baseline=null;output.Text="档案无法读取。"+e.Message;}
  };
  preview=page.AddAction("核对文件",async delegate{
   if(!boot&&program.PathName==null){output.Text="请选择程序或快捷方式。";return;}
   pending=null;save.IsEnabled=preview.IsEnabled=false;
   menu.IsEnabled=program.Row.IsEnabled=false;
   if(boot)manifest.Row.IsEnabled=image.Row.IsEnabled=false;
   token=new CancellationTokenSource();cancel.IsEnabled=true;catalogBusy++;
   output.Text="正在读取版本和 SHA-256…";
   try{
    var result=await Task.Run(()=>LocalTool.Read(program.PathName,boot?manifest.PathName:null,boot?image.PathName:null,token.Token));
    token.Token.ThrowIfCancellationRequested();
    pending=result;output.Text=result.Compare(baseline)+"\r\n\r\n"+result;save.IsEnabled=true;
   }catch(OperationCanceledException){output.Text="已取消。";}
   catch(Exception e){output.Text="核对失败。"+e.GetBaseException().Message;}
   finally{
    catalogBusy--;cancel.IsEnabled=false;
    preview.IsEnabled=menu.IsEnabled=program.Row.IsEnabled=true;
    if(boot)manifest.Row.IsEnabled=image.Row.IsEnabled=true;
   }
  });
  save=page.AddAction("保存为新档案",delegate{
   if(pending==null)return;
   string file=DiagnosticHistory.Save(id,Path.GetFileName(pending.Parts[0].PathName),pending);
   entries=DiagnosticHistory.Entries(id);PopulateHistory(menu,entries);menu.SelectedIndex=1+Array.IndexOf(entries,file);
   SetStatus("已保留独立档案。");
  });
  cancel=page.AddAction("取消核对",()=>token.Cancel());
  save.IsEnabled=cancel.IsEnabled=false;
  if(!boot){
   var lookup=SceneField("","样本名称或哈希",280);lookup.HorizontalAlignment=HorizontalAlignment.Left;
   page.Body.Children.Add(BoxDivider());page.Body.Children.Add(BoxHeading("离线样本库"));
   page.Note("按文件名或 SHA-256 筛选原始样本。未标版本的文件仅凭指纹识别。");
   page.Body.Children.Add(lookup);
   var samples=page.Output("");
   Action filter=delegate{
    var hits=DiagnosticCatalog.Current.samples.Where(s=>(s.rel+" "+s.name+" "+s.sha256).IndexOf(lookup.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToArray();
    samples.Text=hits.Length+" 份样本\r\n\r\n"+String.Join("\r\n\r\n",hits.Select(s=>s.ToString()));
   };
   lookup.TextChanged+=delegate{filter();};filter();
  }
 }
}
}
