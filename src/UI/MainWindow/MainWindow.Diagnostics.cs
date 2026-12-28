using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AWall {
public partial class MainWindow {
 ContentControl diagnosticHost;
 StackPanel diagnosticList;
 DiagnosticPage selectedDiagnostic;
 double diagnosticOffset;
 partial void StopGameRecording();

 // Every visit owns its subscriptions and cancellable foreground work. Game recording
 // deliberately has an independent lifetime so hiding the window doesn't lose a run.
 sealed class DiagnosticPage {
  readonly MainWindow owner;
  readonly WrapPanel actions=new WrapPanel();
  readonly List<Action> cleanup=new List<Action>();
  public readonly StackPanel Body=new StackPanel();
  public bool Active {get;private set;}
  public DiagnosticPage(MainWindow window){
   owner=window;Active=true;
   Body.Children.Add(actions);
  }
  public Button AddAction(string label,Action callback){
   var b=owner.BoxButton(label,callback,actions.Children.Count==0);
   b.Margin=new Thickness(0,0,8,8);
   actions.Children.Add(b);return b;
  }
  public void LeadActions(UIElement selector){
   Body.Children.Remove(actions);
   var bar=new DockPanel();
   DockPanel.SetDock(actions,Dock.Right);
   bar.Children.Add(actions);bar.Children.Add(selector);
   Body.Children.Insert(0,bar);
  }
  public TextBlock Note(string text){
   var note=owner.BoxText(text,13,"Muted");
   note.Margin=new Thickness(0,4,0,8);Body.Children.Add(note);return note;
  }
  public TextBox Output(string text){
   var field=owner.DiagnosticText(text);
   Body.Children.Add(field);return field;
  }
  public void OnLeave(Action action){cleanup.Add(action);}
  public void Leave(){
   Active=false;
   foreach(var action in cleanup)try{action();}catch(Exception e){owner.SetStatus(e.Message);}
   cleanup.Clear();
  }
 }
 TextBox DiagnosticText(string text){
  var field=new TextBox{IsReadOnly=true,IsUndoEnabled=false,TextWrapping=TextWrapping.Wrap,
   Text=text,Padding=new Thickness(12,10,12,10),FontSize=13,BorderThickness=new Thickness(0),
   VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=40,MaxHeight=480,Margin=new Thickness(0,6,0,6)};
  field.SetResourceReference(BackgroundProperty,"FieldBack");
  field.SetResourceReference(ForegroundProperty,"Text");
  return field;
 }
 void RegisterDiagnostics(){
  commands.Register("diagnostics.open","diagnostics.open id=F01..F10|F13..F15","打开诊断详情页",a=>{
   string id=(a.Get("id")??"").ToUpperInvariant();
   var feature=DiagnosticCatalog.Current.features.FirstOrDefault(f=>f.id==id);
   if(feature==null)return CommandResult.Fail("未知诊断编号。");
   OpenDiagnostic(id);if(!testMode)ShowMain();
   return CommandResult.Success(feature.title);
  });
  commands.Register("diagnostics.sources","diagnostics.sources [id=F01..F10|F13..F15]","查询离线来源、文件版本与 SHA-256",a=>{
   var catalog=DiagnosticCatalog.Current;
   var id=a.Get("id");
   if(String.IsNullOrEmpty(id))return CommandResult.Success(catalog.bundle,catalog.features.Select(f=>new{f.id,f.title,f.group}).ToArray());
   var feature=catalog.features.FirstOrDefault(f=>f.id.Equals(id,StringComparison.OrdinalIgnoreCase));
   if(feature==null)return CommandResult.Fail("未知诊断编号。");
   return CommandResult.Success(feature.title,new{catalog.bundle,catalog.date,feature,files=catalog.Sources(feature).ToArray()});
  });
 }
 FrameworkElement BuildDiagnosticHub(){
  diagnosticHost=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
  diagnosticHost.Resources[typeof(ComboBox)]=FindResource("DiagnosticChoice");
  diagnosticList=new StackPanel();
  var bar=new DockPanel{Margin=new Thickness(0,0,0,12)};
  var filter=new TextBox{Width=242,Style=TryFindResource("SearchBox") as Style,
   ToolTip="按功能、编号或来源软件筛选"};
  AutomationProperties.SetName(filter,"筛选诊断功能或来源软件");
  DockPanel.SetDock(filter,Dock.Right);bar.Children.Add(filter);
  bar.Children.Add(BoxText("诊断与测试",19,"Text",true));diagnosticList.Children.Add(bar);
  var groups=new StackPanel();diagnosticList.Children.Add(groups);
  var catalog=DiagnosticCatalog.Current;
  Action refresh=delegate{
   groups.Children.Clear();
   string query=filter.Text.Trim();
   Func<DiagnosticCatalog.Feature,bool> matches=f=>query.Length==0||
    (f.group+f.title+f.id).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||
    catalog.Sources(f).Any(s=>(s.rel+s.name).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
   bool speedMatch=matches(catalog.features.Single(f=>f.id=="F07"));
   foreach(var group in catalog.features.GroupBy(f=>f.group)){
    var links=new UniformGrid{Columns=2,Margin=new Thickness(-4,0,-4,-4)};
    foreach(var f in group){
     if(f.id=="F07"||(!matches(f)&&!(f.id=="F04"&&speedMatch)))continue;
     var entry=BoxButton("",()=>OpenDiagnostic(f.id));
     entry.Style=TryFindResource("PlainButton") as Style;entry.Margin=new Thickness(4);
     entry.Padding=new Thickness(12,10,12,10);entry.HorizontalContentAlignment=HorizontalAlignment.Stretch;
     entry.SetResourceReference(BackgroundProperty,"FieldBack");
     var line=new DockPanel();
     var icon=BoxGlyph("\uE76C",12,"Faint");DockPanel.SetDock(icon,Dock.Right);line.Children.Add(icon);
     var number=BoxText(f.id,12,"Accent",true);number.Width=39;line.Children.Add(number);
     line.Children.Add(BoxText(f.title,13,"Text",true));entry.Content=line;
     AutomationProperties.SetName(entry,f.title);links.Children.Add(entry);
    }
    if(links.Children.Count==0)continue;
    var content=new StackPanel();content.Children.Add(BoxHeading(group.Key));content.Children.Add(links);
    groups.Children.Add(BoxCard(content));
   }
   if(groups.Children.Count==0)groups.Children.Add(BoxText("没有匹配的功能。试试编号、软件名或设备名称。",13,"Muted"));
  };
  filter.TextChanged+=delegate{refresh();};refresh();
  diagnosticHost.Content=diagnosticList;
  return diagnosticHost;
 }
 void CloseDiagnostic(){
  CloseBenchmark();
  if(selectedDiagnostic==null)return;
  var previous=selectedDiagnostic;selectedDiagnostic=null;previous.Leave();
  diagnosticHost.Content=diagnosticList;
  ((ScrollViewer)views["diagnostics"]).ScrollToVerticalOffset(diagnosticOffset);
 }
 void OpenDiagnostic(string id,string volume=null,string diskIdentity=null){
  bool benchmark=id=="F07";
  if(benchmark)id="F04";
  var catalog=DiagnosticCatalog.Current;
  var feature=catalog.features.Single(f=>f.id==id);
  GoToPage("diagnostics");
  var scroll=(ScrollViewer)views["diagnostics"];
  if(selectedDiagnostic==null)diagnosticOffset=scroll.VerticalOffset;
  else CloseDiagnostic();
  var content=new StackPanel();
  var header=new DockPanel{Margin=new Thickness(0,0,0,14)};
  var back=BoxButton("返回目录",CloseDiagnostic);back.Margin=new Thickness(0,0,14,0);header.Children.Add(back);
  var source=BoxButton("版本与来源",delegate{});source.Margin=new Thickness(10,0,0,0);
  DockPanel.SetDock(source,Dock.Right);header.Children.Add(source);
  header.Children.Add(BoxText(feature.title,18,"Text",true));content.Children.Add(header);
  var detail=new StackPanel();detail.Children.Add(BoxHeading(id+"   ·   "+catalog.bundle));
  detail.Children.Add(DiagnosticText(catalog.Describe(feature)));
  var card=BoxCard(detail);card.Visibility=Visibility.Collapsed;content.Children.Add(card);
  source.Click+=delegate{
   bool show=card.Visibility!=Visibility.Visible;
   card.Visibility=show?Visibility.Visible:Visibility.Collapsed;source.Content=show?"收起来源":"版本与来源";
  };
  var page=selectedDiagnostic=new DiagnosticPage(this);
  content.Children.Add(BoxCard(page.Body));
  diagnosticHost.Content=content;scroll.ScrollToTop();
  try{
   switch(id){
    case "F01":case "F02":case "F04":case "F09":case "F13":BuildDeviceDiagnostics(page,id,diskIdentity);break;
    case "F03":case "F08":case "F10":BuildMediaDiagnostics(page,id);break;
    case "F05":new SpaceBrowser(this,page,volume);break;
    case "F06":case "F15":BuildStorageDiagnostics(page,id);break;
    case "F14":BuildToolCatalog(page,id);break;
    default:throw new ArgumentException(id);
   }
   if(benchmark)OpenBenchmark(null);
  }catch(Exception e){if(testMode)throw;page.Note("无法打开此项。"+e.GetBaseException().Message);}
 }
}
}
