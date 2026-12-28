using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AWall {
public partial class MainWindow {
 Action<string> BuildTestReports(DiagnosticPage page,string id){
  page.Note("可直接查看下方的测速档案，或导入外部 DiskSpd XML。附加的引擎文件仅用于核对指纹。");
  TestReport current=null,previous=null;
  var pickers=new Dictionary<string,DiagnosticPicker>();
  Button import=null,save=null,cancel=null,pin=null;
  TextBox output=null;
  Action changed=delegate{
   current=null;save.IsEnabled=false;
   output.Text="文件选择已改变，请导入结果。";
  };
  Action<string,string> add=(name,filter)=>pickers.Add(name,new DiagnosticPicker(this,page.Body,name,filter,changed));
  add("结果","DiskSpd XML|*.xml");
  page.Note("以下文件可选。请选测试时使用的实际版本，缺少关键条件的记录不参与同条件对比。");
  add("引擎","程序|*.exe");
  page.Body.Children.Add(BoxDivider());page.Body.Children.Add(BoxHeading("预览与历史对照"));
  var menu=DiagnosticChoice(page.Body,"历史档案");
  string[] entries=DiagnosticHistory.Entries(id);
  PopulateHistory(menu,entries);
  output=page.Output("选择结果后点“导入预览”。可从上方菜单查看之前保存的档案。");
  menu.SelectionChanged+=async delegate{
   if(menu.SelectedIndex<0)return;
   var selected=menu.SelectedIndex;
   var path=selected==0?null:entries[selected-1];
   previous=null;pin.IsEnabled=false;
   try{
    var baseline=path==null?null:await Task.Run(()=>DiagnosticHistory.Read<TestReport>(path));
    if(!page.Active||selected!=menu.SelectedIndex)return;
    previous=baseline;
    pin.IsEnabled=previous!=null&&import.IsEnabled;
    output.Text=current!=null?current.Describe(previous):previous==null?"尚无预览。":previous.Describe(null);
   }catch(Exception ex){if(selected==menu.SelectedIndex)output.Text="档案无法读取。"+ex.GetBaseException().Message;}
  };
  var token=new CancellationTokenSource();
  page.OnLeave(()=>token.Cancel());
  import=page.AddAction("导入预览",async delegate{
   var files=pickers.ToDictionary(pair=>pair.Key,pair=>pair.Value.PathName);
   if(files["结果"]==null){output.Text="请先选择结果文件。";return;}
   token=new CancellationTokenSource();catalogBusy++;
   import.IsEnabled=save.IsEnabled=menu.IsEnabled=pin.IsEnabled=false;cancel.IsEnabled=true;
   foreach(var picker in pickers.Values)picker.Row.IsEnabled=false;
   output.Text="正在读取报告并核对组件…";current=null;
   try{
    var report=await Task.Run(()=>TestReport.Import(files,token.Token));
    token.Token.ThrowIfCancellationRequested();
    current=report;output.Text=current.Describe(previous);save.IsEnabled=true;output.BringIntoView();
   }catch(OperationCanceledException){output.Text="已取消导入。";}
   catch(Exception e){output.Text="无法导入。"+e.GetBaseException().Message;}
   finally{
    catalogBusy--;cancel.IsEnabled=false;import.IsEnabled=menu.IsEnabled=true;
    pin.IsEnabled=previous!=null;
    foreach(var picker in pickers.Values)picker.Row.IsEnabled=true;
   }
  });
  pin=page.AddAction("固定所选档案",delegate{
   if(previous==null)return;
   current=previous;save.IsEnabled=false;menu.SelectedIndex=0;
   SetStatus("已固定记录。再选一份历史档案进行对比。");
  });
  pin.IsEnabled=false;
  Action<string> selectSaved=delegate(string file){
   entries=DiagnosticHistory.Entries(id);PopulateHistory(menu,entries);menu.SelectedIndex=1+Array.IndexOf(entries,file);
  };
  save=page.AddAction("保存为新档案",delegate{
   if(current==null)return;
   string file=DiagnosticHistory.Save(id,Path.GetFileName(current.Files[0].PathName),current);
   current=null;save.IsEnabled=false;
   selectSaved(file);
   SetStatus("已保存测试结果与所附文件的指纹。");
  });
  cancel=page.AddAction("取消导入",()=>token.Cancel());cancel.IsEnabled=save.IsEnabled=false;
  page.Note("可固定一份历史档案，再选另一份比较。档案保存在本机，包含所选文件路径、版本、指纹与结果。");
  return selectSaved;
 }
}
}
