using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AWall {
public partial class MainWindow {
 readonly SceneRule[] rules=new SceneRule[4];
 readonly bool[] boundKeys=new bool[4];
 readonly DateTime[] lastDates=new DateTime[4];
 readonly DispatcherTimer sceneTimer=new DispatcherTimer();
 TextBlock sceneStatus;
 StackPanel sceneEditor;
 int editingScene=-1;
 Func<bool> sceneDraftChanged;
 readonly WrapPanel sceneActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
 string lastProcess;
 bool watchProcess;
 void RegisterScenes(){
  for(int i=0;i<rules.Length;i++)rules[i]=testMode?SceneRule.Default(i):SceneRule.Load(i);
  commands.Register("scene.list","scene.list","查看场景及触发条件",delegate{
   return CommandResult.Success("快捷场景",rules.Select((r,i)=>new{
    name=SceneRule.Ids[i],title=SceneRule.Names[i],actions=r.Summary(),at=r.At,process=r.Process,hotkey=boundKeys[i]?HotkeyText(i):null}).ToArray());
  });
  commands.Register("scene.apply","scene.apply name=daily|gaming|cinema|focus [preview=on]","执行已保存的场景，或仅预览动作",delegate(CommandArgs a){
   int i=Array.IndexOf(SceneRule.Ids,(a.Get("name")??"").ToLowerInvariant());
   if(i<0)return CommandResult.Fail("未知场景，请先查看 scene.list。");
   if(a.Has("preview")&&!a.IsFlag("preview"))return CommandResult.Fail("preview 需要 on 或 off。");
   bool preview=a.Flag("preview",false);
   if(!preview&&testMode)return CommandResult.Fail("自检时仅可预览场景。");
   var result=rules[i].Apply(commands,current!=null,preview);
   if(!preview){
    if(i==1)RecordGameScene(rules[i].Process);
    string note=DateTime.Now.ToString("HH:mm:ss")+"  "+SceneRule.Names[i]+"  ·  "+result.Message;
    if(sceneStatus!=null)sceneStatus.Text=note;SetStatus(note);
   }
   return result;
  });
 }
 static string HotkeyText(int i){return "Ctrl + Alt + Shift + "+(i+1);}
 void ApplySceneFromUi(string name){Run("scene.apply",new CommandArgs().Set("name",name));}
 void RefreshSceneLabels(){
  for(int i=0;i<rules.Length;i++)if(sceneDescriptions[i]!=null){
   var t=sceneDescriptions[i];t.Text=rules[i].Summary();t.ToolTip=t.Text;
  }
 }
 void StartAutomation(){
  if(testMode)return;
  DateTime today=DateTime.Today;
  for(int i=0;i<rules.Length;i++){
   if(LoadSetting("scene.last."+SceneRule.Ids[i])==SceneStamp(today,rules[i]))lastDates[i]=today;
  }
  sceneTimer.Tick+=SceneTick;
  for(int i=0;i<rules.Length;i++)if(rules[i].Hotkey){
   boundKeys[i]=SceneTriggers.Bind(windowHandle,i);
   if(!boundKeys[i])SetStatus("快捷键已占用，未启用 "+HotkeyText(i));
  }
  ResetSceneTimer();
 }
 void ResetSceneTimer(){
  sceneTimer.Stop();
  if(testMode||boxStopped)return;
  watchProcess=rules.Any(r=>r.Process.Length>0);
  lastProcess=watchProcess?SceneTriggers.Foreground():null;
  if(watchProcess||rules.Any(r=>r.At.Length>0)){
   sceneTimer.Interval=TimeSpan.FromSeconds(watchProcess?2:10);sceneTimer.Start();
  }
 }
 void StopAutomation(){
  sceneTimer.Stop();
  for(int i=0;i<rules.Length;i++)if(boundKeys[i])SceneTriggers.Remove(windowHandle,i);
 }
 static string SceneStamp(DateTime when,SceneRule rule){
  return when.ToString("yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture)+"-"+rule.At;
 }
 void SceneTick(object sender,EventArgs e){
  if(boxStopped)return;
  DateTime now=DateTime.Now;
  string next=watchProcess?SceneTriggers.Foreground():null;
  for(int i=0;i<rules.Length;i++){
   bool due=rules[i].Due(now,lastDates[i]);
   if(due){
    lastDates[i]=now.Date;
    SaveSetting("scene.last."+SceneRule.Ids[i],SceneStamp(now,rules[i]));
   }
   if(due||rules[i].Entered(lastProcess,next))ApplySceneFromUi(SceneRule.Ids[i]);
  }
  if(next!=null)lastProcess=next;
 }
 bool HandleSceneHotkey(IntPtr id){
  int i=SceneTriggers.Index(id);
  if(i<0||i>=rules.Length||!boundKeys[i]||boxStopped)return false;
  ApplySceneFromUi(SceneRule.Ids[i]);return true;
 }
 FrameworkElement BuildAutomation(){
  var page=new DockPanel();
  var tabs=BoxSegments(SceneRule.Names,0,EditScene);tabs.Width=360;
  AutomationProperties.SetName(tabs,"选择场景");
  var footer=new DockPanel{Margin=new Thickness(26,8,18,9)};
  DockPanel.SetDock(footer,Dock.Bottom);page.Children.Add(footer);
  DockPanel.SetDock(sceneActions,Dock.Right);footer.Children.Add(sceneActions);
  sceneStatus=BoxText("",12,"Muted");sceneStatus.Margin=new Thickness(0,0,12,8);
  sceneStatus.TextWrapping=TextWrapping.NoWrap;sceneStatus.TextTrimming=TextTrimming.CharacterEllipsis;
  sceneStatus.SetBinding(ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=sceneStatus});footer.Children.Add(sceneStatus);
  sceneEditor=new StackPanel();page.Children.Add(PageScroll(sceneEditor));
  EditScene(0);return PageLayout("自动化",page,tabs);
 }
 Button SceneSelect(string[] labels,int selected,Action<int> change){
  Button result=null;
  int index=selected;
  result=PopupButton(()=>labels.Select((label,i)=>new MenuChoice(label,i==index,delegate{
   index=i;change(i);SetPopupText(result,label);
  })).ToList());
  SetPopupText(result,labels[index]);result.MinWidth=128;return result;
 }
 TextBox SceneField(string value,string label,double width){
  var text=new TextBox{Text=value??"",Width=width,MaxLength=100,Style=TryFindResource("Field") as Style};
  AutomationProperties.SetName(text,label);
  return text;
 }
 void EditScene(int index){
  editingScene=index;
  sceneStatus.Text="";
  sceneEditor.Children.Clear();
  var r=rules[index];
  var draft=r.Copy();
  var light=new StackPanel{Orientation=Orientation.Horizontal};
  var color=SceneField(r.Color,"灯光颜色",96);color.MaxLength=7;color.Margin=new Thickness(0,0,10,0);
  color.Visibility=r.Light==2?Visibility.Visible:Visibility.Collapsed;
  light.Children.Add(color);
  light.Children.Add(SceneSelect(SceneRule.LightOptions,r.Light,delegate(int v){
   draft.Light=v;color.Visibility=v==2?Visibility.Visible:Visibility.Collapsed;
  }));
  var brightness=new StackPanel{Orientation=Orientation.Horizontal};
  var enable=new CheckBox{Style=TryFindResource("Switch") as Style,IsChecked=r.Brightness.HasValue,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(16,0,0,0)};
  AutomationProperties.SetName(enable,"调整显示器亮度");
  var display=SceneField(r.Display.ToString(),"显示器编号",42);
  var percent=SceneField((r.Brightness??60).ToString(),"亮度百分比",56);
  display.IsEnabled=percent.IsEnabled=enable.IsChecked==true;
  enable.Click+=delegate{display.IsEnabled=percent.IsEnabled=enable.IsChecked==true;};
  brightness.Children.Add(BoxText("屏幕  "));brightness.Children.Add(display);
  brightness.Children.Add(BoxText("    亮度  "));brightness.Children.Add(percent);brightness.Children.Add(BoxText("  %"));brightness.Children.Add(enable);
  sceneEditor.Children.Add(Group("场景动作",null,
   Row("壁纸",null,SceneSelect(SceneRule.WallOptions,r.Wall,v=>draft.Wall=v)),
   Row("桌面图标",null,SceneSelect(SceneRule.IconOptions,r.Icons,v=>draft.Icons=v)),
   Row("灯光","先在“本机”启用灯控。场景将控制全部接口。",light),
   Row("风扇","预览曲线不会接管风扇。",SceneSelect(SceneRule.FanOptions,r.Fan,v=>draft.Fan=v)),
   Row("显示器","屏幕编号可在系统工具中查看。",brightness)));
  var at=SceneField(r.At,"每日执行时间",102);
  var process=SceneField(r.Process,"前台进程名",194);
  var hotkey=new CheckBox{IsChecked=r.Hotkey,Style=TryFindResource("Switch") as Style};
  sceneEditor.Children.Add(Group("触发条件",Footnote("仅在 ABox 运行时自动触发。保存后也可以从首页或命令行运行。"),
   Row("每天定时","使用 24 小时制，如 21:30。留空关闭。",at),
   Row("切入应用","输入进程名，如 notepad.exe。留空关闭。",process),
   Row("全局快捷键",HotkeyText(index)+(r.Hotkey&&!boundKeys[index]?"  ·  快捷键被占用，保存时会重试。":""),hotkey)));
  sceneActions.Children.Clear();
  sceneDraftChanged=()=>draft.Wall!=r.Wall||draft.Icons!=r.Icons||draft.Light!=r.Light||draft.Fan!=r.Fan||
   color.Text!=r.Color||display.Text!=r.Display.ToString()||percent.Text!=(r.Brightness??60).ToString()||
   enable.IsChecked!=r.Brightness.HasValue||at.Text!=r.At||process.Text!=r.Process||hotkey.IsChecked!=r.Hotkey;
  Func<bool> save=delegate{
   int screen,level;
   if(enable.IsChecked==true){
    if(!Int32.TryParse(percent.Text,out level)||!Int32.TryParse(display.Text,out screen)){
     SetStatus("请填写有效的亮度和显示器编号。");return false;
    }
    draft.Brightness=level;draft.Display=screen;
   }else draft.Brightness=null;
   draft.Color=color.Text;draft.Process=process.Text;draft.At=at.Text;draft.Hotkey=hotkey.IsChecked==true;
   var result=SaveSceneRule(index,draft);
   SetStatus(result.Message);return result.Ok;
  };
  sceneActions.Children.Add(BoxButton("放弃更改",delegate{EditScene(index);}));
  sceneActions.Children.Add(BoxButton("保存并运行",delegate{if(save())ApplySceneFromUi(SceneRule.Ids[index]);}));
  sceneActions.Children.Add(BoxButton("保存场景",delegate{save();},true));
 }
 CommandResult SaveSceneRule(int index,SceneRule draft){
  var error=draft.Validate();
  if(error!=null)return CommandResult.Fail(error);
  bool newBinding=draft.Hotkey&&!boundKeys[index];
  if(newBinding&&!SceneTriggers.Bind(windowHandle,index))return CommandResult.Fail("快捷键已被占用，请先关闭快捷键。");
  try{draft.Save(index);}catch{if(newBinding)SceneTriggers.Remove(windowHandle,index);throw;}
  if(boundKeys[index]&&!draft.Hotkey)SceneTriggers.Remove(windowHandle,index);
  boundKeys[index]=draft.Hotkey;
  if(rules[index].At!=draft.At)lastDates[index]=DateTime.MinValue;
  rules[index]=draft;ResetSceneTimer();RefreshSceneLabels();
  if(editingScene==index)EditScene(index);
  return CommandResult.Success("已保存"+SceneRule.Names[index]+"场景。");
 }
}
}
