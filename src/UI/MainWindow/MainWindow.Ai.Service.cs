using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
 sealed partial class AiPane {
  int generation;
  string[] ModelFiles(){
   if(state==null||!state.ModelAvailable)throw new InvalidOperationException("请先用“选择模型”指定本地文件。");
   var folder=Path.GetDirectoryName(state.ModelPath);
   return Directory.EnumerateFiles(folder,"*.basalt").Where(file=>
    String.Equals(Path.GetExtension(file),".basalt",StringComparison.OrdinalIgnoreCase)&&
    (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0).Take(64).ToArray();
  }
  string SelectedFile(CommandArgs a){
   string name=a.Get("file")??Path.GetFileName(state.ModelPath);
   var model=ModelFiles().FirstOrDefault(f=>String.Equals(Path.GetFileName(f),name,StringComparison.OrdinalIgnoreCase));
   if(model==null)throw new InvalidOperationException("请指定当前模型文件夹中已有的完整文件名。其他位置请用“选择模型”。");
   return model;
  }
  void RegisterModelActions(){
   actions.Add("model_list","查看本地模型","查询当前模型、图片输入和同一文件夹中已有的 Basalt 模型文件名。",false,
    a=>CommandResult.Success("本地模型",new{models=ModelFiles().Select(f=>Path.GetFileName(f)).ToArray(),
     current=Path.GetFileName(state.ModelPath),vision=state.Vision}));
   var select=actions.Add("model_set","更改本地模型","切换到 model_list 中已有的完整文件名，或更改图片输入。单独调用。",true,a=>{
    string model=SelectedFile(a);
    runtime.SelectModel(model,a.Flag("vision",state.Vision));
    return CommandResult.Success("已保存模型配置并停止服务，下次对话时生效。");
   },"file?:模型文件:text","vision?:图片输入:on|off");
   select.EndsSession=true;
   select.Preview=a=>{
    var chosen=SelectedFile(a);
    if(String.Equals(chosen,state.ModelPath,StringComparison.OrdinalIgnoreCase)&&a.Flag("vision",state.Vision)==state.Vision)
     throw new InvalidOperationException("已经在使用此模型和图片设置。");
    return "将停止 Basalt 并更新配置。切换模型文件会清空对话。";
   };
   var serviceAction=actions.Add("model_service","管理本地推理服务","release 卸载模型并释放显存，stop 停止 Basalt 服务。只能单独调用。",true,a=>{
    if(a.Get("action")=="stop"){runtime.Stop();return CommandResult.Success("Basalt 服务已停止。");}
    runtime.Release();return CommandResult.Success("模型已卸载，服务仍在运行。");
   },"action:操作:release|stop");
   serviceAction.Preview=a=>(a.Get("action")=="stop"?"将停止本机 Basalt。":"将卸载当前模型，保留服务。")+
    "其他使用此服务的客户端可能受影响。再次发送消息时会自动加载。";
   serviceAction.EndsSession=true;
  }
  public void SetVisible(bool value){
   if(closed||visible==value)return;
   visible=value;
   if(value){timer.Start();Refresh();}
   else{timer.Stop();Dismiss(false);}
  }
  public void Close(){closed=true;timer.Stop();Cancel();}
  static bool InstalledAt(string path){
   return !String.IsNullOrWhiteSpace(path)&&!path.StartsWith(@"\\")&&Path.IsPathRooted(path)
    &&File.Exists(Path.Combine(path,@"Basalt\bin\basalt.exe"));
  }
  static string FindDirectory(){
   string saved=AppSettings.Get("ai.directory");
   if(!String.IsNullOrWhiteSpace(saved))return saved;
   string beside=Path.GetFullPath(Path.Combine(AppPaths.BaseDir,@"..\..\LocalAI"));
   if(InstalledAt(beside))return beside;
   foreach(var drive in DriveInfo.GetDrives()){
    if(drive.DriveType!=DriveType.Fixed)continue;
    string root=Path.Combine(drive.Name,"LocalAI");
    if(InstalledAt(root))return root;
   }
   return "";
  }
  async void Refresh(){
   if(closed||!visible||checking||Busy||editor!=null)return;
   int id=generation;
   checking=true;
   try{
    if(runtime==null){
     var found=await Task.Run(()=>FindDirectory());
     if(closed||generation!=id)return;
     directory=found;runtime=new LocalAiRuntime(found);
    }
    var manager=runtime;
    var current=await Task.Run(()=>manager.Status());
    if(!closed&&generation==id&&!Busy&&editor==null)RenderStatus(current);
   }catch(Exception e){
    if(!closed&&generation==id){RenderStatus(null);ShowNotice(e.Message);}
   }finally{checking=false;}
  }
  async void Manage(string operation,Action work,string done,bool reset=false){
   if(closed||Busy||window.testMode)return;
   generation++;managing=true;
   EnableActions();ShowNotice(null);dot.Fill=Theme.Warn;stateText.Text=operation;
   bool success=false;
   try{await Task.Run(work);success=true;}
   catch(Exception e){if(!closed)ShowNotice(e.Message);}
   if(closed)return;
   var current=await Task.Run(()=>runtime.Status());
   managing=false;
   if(closed)return;
   if(success&&reset)NewChat();
   RenderStatus(current);
   if(success)ShowNotice(done);
  }
  void ToggleService(){
   if(state.Running)Manage("正在停止服务…",runtime.Stop,"服务已停止。");
   else Manage("正在启动服务并加载模型…",runtime.Start,null);
  }
  void Release(){
   Manage("正在卸载模型…",runtime.Release,"模型已卸载。下次发送消息时会自动重新加载。");
  }
  void LaunchMini(){
   Manage("正在准备 MiniSkydive…",runtime.LaunchMiniSkydive,
    "请在 MiniSkydive 窗口中输入 V 预览或 DRIVE 实操。两种模式都会使用屏幕和麦克风，直接回车退出。");
  }
  void Download(){
   using(Process.Start(new ProcessStartInfo("https://huggingface.co/florian862-art/Qwen4-35B-A3B-STQ-Basalt/tree/main"){UseShellExecute=true})){}
  }
  void More(){
   window.OpenMenu(more,new MenuChoice("刷新服务状态",false,Refresh),
    new MenuChoice("选择运行目录…",false,ChooseDirectory),new MenuChoice("打开模型下载页",false,Download));
  }
  sealed class FolderOwner:Forms.IWin32Window {
   public IntPtr Handle{get;private set;}
   public FolderOwner(IntPtr handle){Handle=handle;}
  }
  void ChooseDirectory(){
   if(Busy||window.testMode)return;
   if(state!=null&&state.Owned){ShowNotice("更换运行目录前请先停止当前服务。");return;}
   using(var dialog=new Forms.FolderBrowserDialog()){
    dialog.Description="选择可信的本地运行目录，其中应有 Basalt 文件夹。";
    dialog.ShowNewFolderButton=false;
    if(!String.IsNullOrEmpty(directory))dialog.SelectedPath=directory;
    if(dialog.ShowDialog(new FolderOwner(window.windowHandle))!=Forms.DialogResult.OK)return;
    string folder=dialog.SelectedPath;
    if(String.Equals(Path.GetFileName(folder),"Basalt",StringComparison.OrdinalIgnoreCase))
     folder=Path.GetDirectoryName(folder);
    if(!InstalledAt(folder)){ShowNotice(@"未找到 Basalt\bin\basalt.exe，请重新选择运行目录。");return;}
    generation++;
    directory=folder;window.SaveSetting("ai.directory",folder);
    runtime=new LocalAiRuntime(folder);state=null;NewChat();Refresh();
   }
  }
  void CloseEditor(){
   if(editor==null)return;
   layers.Children.Remove(editor);editor=null;layers.Children[0].IsEnabled=true;
   EnableActions();change.Focus();
  }
  void EditModel(){
   if(Busy||editor!=null)return;
   if(state==null||!state.Installed){ChooseDirectory();return;}
   string chosen=state.ModelAvailable?state.ModelPath:"";
   var panel=new StackPanel();
   panel.Children.Add(window.BoxHeading("选择本地模型"));
   panel.Children.Add(window.BoxText("选择一个 .basalt 文件。ABox 直接从原位置加载，模型可以存放在任意本地磁盘。",13,"Muted"));
   var row=new DockPanel{Margin=new Thickness(0,16,0,16)};
   var file=Single(window.BoxText(chosen==""?"尚未选择":Path.GetFileName(chosen)));
   file.ToolTip=chosen;
   var browse=ButtonFor("浏览…",delegate{
    var dialog=new Microsoft.Win32.OpenFileDialog{Title="选择本地模型",Filter="Basalt 模型 (*.basalt)|*.basalt",CheckFileExists=true};
    if(chosen!="")dialog.InitialDirectory=Path.GetDirectoryName(chosen);
    if(dialog.ShowDialog(window)!=true)return;
    chosen=dialog.FileName;file.Text=Path.GetFileName(chosen);file.ToolTip=chosen;
   });
   Right(row,browse);row.Children.Add(file);panel.Children.Add(row);
   var vision=new CheckBox{Style=window.TryFindResource("Switch") as Style,Content="开启图片输入",IsChecked=chosen==""||state.Vision};
   panel.Children.Add(vision);
   var hint=window.BoxText("MiniSkydive 需要支持视觉的模型。"+(state.Running?"更改配置将停止当前服务并清空对话。":"更改配置将清空对话。"),12,"Muted");
   hint.Margin=new Thickness(0,6,0,0);panel.Children.Add(hint);
   panel.Children.Add(window.BoxDivider());
   var actions=new DockPanel();
   var save=ButtonFor("保存模型",delegate{
    if(chosen==""){hint.Text="请先浏览并选择模型文件。";return;}
    bool images=vision.IsChecked==true;
    CloseEditor();
    if(String.Equals(chosen,state.ModelPath,StringComparison.OrdinalIgnoreCase)&&state.Vision==images)return;
    Manage("正在检查模型和配置…",()=>runtime.SelectModel(chosen,images),"模型已保存。发送消息时将启动服务。",true);
   },true);
   Right(actions,save);Right(actions,ButtonFor("取消",CloseEditor));
   var download=ButtonFor("打开下载页",Download);download.HorizontalAlignment=HorizontalAlignment.Left;download.Margin=new Thickness(0);
   actions.Children.Add(download);panel.Children.Add(actions);
   var card=window.BoxCard(panel);card.Width=460;card.Padding=new Thickness(22);card.VerticalAlignment=VerticalAlignment.Center;
   var backdrop=new Border{Child=card,Background=new SolidColorBrush(Color.FromArgb(88,0,0,0)),CornerRadius=new CornerRadius(19)};
   backdrop.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;CloseEditor();}};
   KeyboardNavigation.SetTabNavigation(backdrop,KeyboardNavigationMode.Cycle);
   layers.Children[0].IsEnabled=false;editor=backdrop;layers.Children.Add(editor);browse.Focus();
  }
 }
}
}
