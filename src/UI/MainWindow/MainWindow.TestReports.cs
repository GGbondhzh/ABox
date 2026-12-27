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
  bool disk=id=="F07",gpu=id=="F18";
  page.Note(disk?"可直接查看下方的测速档案，或导入外部 DiskSpd XML。附加的引擎文件仅用于核对指纹。":
    gpu?"选择 FurMark 的 _scores.csv。按列名识别条件、得分、温度与 FPS。选填组件只用于版本核对，不会启动。":
    "选择 TestMem5 或 Prime95 英文日志，其他工具可用下方模板。可附上程序、核心 DLL 与配置。只记录结果，不运行压力测试，也不做稳定认证。");
  TestReport current=null,previous=null;
  var pickers=new Dictionary<string,DiagnosticPicker>();
  Button import=null,save=null,cancel=null,pin=null;
  TextBox output=null;
  Action changed=delegate{
   current=null;save.IsEnabled=false;
   output.Text="文件选择已改变，请导入结果。";
  };
  Action<string,string> add=(name,filter)=>pickers.Add(name,new DiagnosticPicker(this,page.Body,name,filter,changed));
  add("结果",disk?"DiskSpd XML|*.xml":gpu?"FurMark CSV|*.csv":"稳定性记录|*.txt;*.log;*.ini|所有文件|*.*");
  page.Note("以下文件可选。请选测试时使用的实际版本，缺少关键条件的记录不参与同条件对比。");
  add(disk?"引擎":gpu?"界面":"程序","程序|*.exe");
  if(gpu)add("命令行","程序|*.exe");
  if(!disk)add(gpu?"渲染组件":"核心 DLL","库文件|*.dll");
  if(!disk&&!gpu)add("配置","配置文件|*.cfg;*.ini;*.txt|所有文件|*.*");
  string[] logs=new string[0];ComboBox sensor=null;
  if(!disk){
   page.Note("可选择一场 ABox 游戏记录对照温度。仅有明确起止时间的单轮结果会自动截取对应时段。");
   sensor=DiagnosticChoice(page.Body,"关联游戏记录");
   logs=GameLog.Files();
   sensor.ItemsSource=new[]{"不关联温度记录"}.Concat(logs.Select(Path.GetFileNameWithoutExtension)).ToArray();
   sensor.SelectedIndex=0;sensor.SelectionChanged+=delegate{changed();};
  }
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
   string log=sensor!=null&&sensor.SelectedIndex>0?logs[sensor.SelectedIndex-1]:null;
   token=new CancellationTokenSource();catalogBusy++;
   import.IsEnabled=save.IsEnabled=menu.IsEnabled=pin.IsEnabled=false;cancel.IsEnabled=true;
   foreach(var picker in pickers.Values)picker.Row.IsEnabled=false;
   if(sensor!=null)sensor.IsEnabled=false;
   output.Text="正在读取报告并核对组件…";current=null;
   try{
    var report=await Task.Run(delegate{
     var parsed=TestReport.Import(id,files,token.Token);
     if(log!=null)parsed.Temperatures=ReportSensors.Describe(parsed,log);
     return parsed;
    });
    token.Token.ThrowIfCancellationRequested();
    current=report;output.Text=current.Describe(previous);save.IsEnabled=true;output.BringIntoView();
   }catch(OperationCanceledException){output.Text="已取消导入。";}
   catch(Exception e){output.Text="无法导入。"+e.GetBaseException().Message;}
   finally{
    catalogBusy--;cancel.IsEnabled=false;import.IsEnabled=menu.IsEnabled=true;
    pin.IsEnabled=previous!=null;
    foreach(var picker in pickers.Values)picker.Row.IsEnabled=true;
    if(sensor!=null)sensor.IsEnabled=true;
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
  page.Note("可固定一份历史档案，再选另一份比较。档案保存在本机，包含所选文件路径、版本、指纹、配置与结果。");
  if(!disk&&!gpu){
   page.Body.Children.Add(BoxDivider());page.Body.Children.Add(BoxHeading("其他测试工具的记录模板"));
   page.Note("将下方示例复制为 UTF-8 文本，按实际记录填写。时间用 UTC，缺失的字段请整行删除。");
   page.Output(StabilityResults.Template);
  }
  return selectSaved;
 }
}
}
