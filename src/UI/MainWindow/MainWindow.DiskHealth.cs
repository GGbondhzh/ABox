using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using State=AWall.DiskReport.State;

namespace AWall {
public partial class MainWindow {
 sealed class DiskHealthView : StackPanel {
  readonly MainWindow window;
  public readonly WrapPanel Selector=new WrapPanel();
  readonly StackPanel attributes=new StackPanel();
  DiskReport selected;
  DateTime captured;
  bool hex=true;
  readonly string initialIdentity;
  public string[] TargetLetters{get{return selected==null?new string[0]:selected.Drive.Letters.ToArray();}}
  public DiskHealthView(MainWindow owner,string identity=null){window=owner;initialIdentity=identity;}
  static string Ink(State status){
   return status==State.Good?"Accent":status==State.Caution?"ImageFore":status==State.Bad?"DangerFore":"Muted";
  }
  static string Tint(State status){
   return status==State.Good?"Selected":status==State.Caution?"ImageBack":status==State.Bad?"DangerBack":"FieldBack";
  }
  Border Dot(State status){
   var mark=new Border{Width=9,Height=9,CornerRadius=new CornerRadius(5),Margin=new Thickness(0,0,8,0)};
   mark.SetResourceReference(BackgroundProperty,Ink(status));
   return mark;
  }
  public void Show(DiskReport[] reports,DateTime time){
   captured=time;
   Selector.Children.Clear();
   foreach(var report in reports){
    var button=window.BoxButton("",()=>Select(report));
    button.Tag=report;button.ToolTip=report.Title+Environment.NewLine+report.Volumes;
    button.Margin=new Thickness(0,0,8,8);button.Padding=new Thickness(12,6,12,7);
    var label=new StackPanel{Orientation=Orientation.Horizontal};
    label.Children.Add(Dot(report.Status));
    var letters=window.BoxText(report.Letters,14,"Text",true);
    letters.MaxWidth=120;letters.TextWrapping=TextWrapping.NoWrap;letters.TextTrimming=TextTrimming.CharacterEllipsis;
    label.Children.Add(letters);
    label.Children.Add(window.BoxText("   "+report.Health+"   "+report.Temperature,13));
    button.Content=label;
    AutomationProperties.SetName(button,report.Letters+" "+report.Title+" "+report.Health+" "+report.Temperature);
    button.PreviewKeyDown+=SwitchDisk;
    Selector.Children.Add(button);
   }
   string identity=selected==null?initialIdentity:selected.Drive.Disk.Identity;
   Select(reports.FirstOrDefault(r=>identity!=null&&r.Drive.Disk.Identity==identity)??reports[0]);
  }
  void SwitchDisk(object sender,KeyEventArgs args){
   if(args.Key!=Key.Left&&args.Key!=Key.Right)return;
   int next=Selector.Children.IndexOf((Button)sender)+(args.Key==Key.Right?1:-1);
   if(next<0||next>=Selector.Children.Count)return;
   var button=(Button)Selector.Children[next];
   Select((DiskReport)button.Tag);button.Focus();args.Handled=true;
  }
  void Select(DiskReport report){
   selected=report;
   foreach(Button button in Selector.Children){
    bool active=button.Tag==report;
    button.SetResourceReference(BackgroundProperty,active?"Selected":"FieldBack");
    button.SetResourceReference(BorderBrushProperty,active?"Accent":"ButtonLine");
    AutomationProperties.SetItemStatus(button,active?"当前磁盘":"");
   }
   Children.Clear();
   var title=window.BoxText(report.Title,20,"Text",true);
   title.TextAlignment=TextAlignment.Center;title.Margin=new Thickness(0,3,0,12);
   Children.Add(title);
   var summary=new Grid();
   summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(126)});
   summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
   summary.ColumnDefinitions.Add(new ColumnDefinition());
   var badges=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
   badges.Children.Add(Badge("健康状态",report.Health,report.Status,report.Reason??
    (report.Remaining.HasValue?"剩余寿命按 100% 减去已用寿命估算，最低显示 0%。":"驱动报告的故障预测状态")));
   badges.Children.Add(Badge("温度",report.Temperature,report.Heat,report.TemperatureTip));
   summary.Children.Add(badges);
   var info=new StackPanel();var counters=new StackPanel();
   foreach(var field in report.Info){
    info.Children.Add(Fact(field.Name,field.Value,field.Tip,false));
    if(info.Children.Count==1)info.Children.Add(Serial(report.Drive.Serial));
   }
   foreach(var field in report.Counters)counters.Children.Add(Fact(field.Name,field.Value,field.Tip,true));
   Grid.SetColumn(info,1);Grid.SetColumn(counters,2);
   summary.Children.Add(info);summary.Children.Add(counters);Children.Add(summary);
   if(report.Reason!=null){
    var note=window.BoxText(report.Reason,13,Ink(report.Status),true);
    note.Margin=new Thickness(0,8,0,0);Children.Add(note);
   }
   var line=window.BoxDivider();line.Margin=new Thickness(0,12,0,9);Children.Add(line);
   var bar=new DockPanel{Margin=new Thickness(0,0,0,8)};
   if(report.Attributes.Count>0){
    var mode=window.BoxSegments(new[]{"十六进制","十进制"},hex?0:1,i=>{hex=i==0;Rows();});
    AutomationProperties.SetName(mode,"原始值进制");
    DockPanel.SetDock(mode,Dock.Right);bar.Children.Add(mode);
    var label=window.BoxText("S.M.A.R.T.",15,"Text",true);
    label.Margin=new Thickness(0,0,14,0);bar.Children.Add(label);
   }
   var time=window.BoxText("磁盘 "+report.Drive.Disk.Index+"   ·   "+captured.ToString("HH:mm:ss")+" 更新",12,"Muted");
   time.ToolTip=captured.ToString("yyyy-MM-dd HH:mm:ss");bar.Children.Add(time);
   Children.Add(bar);
   Children.Add(attributes);Rows();
   var volumes=window.BoxText("关联卷     "+report.Volumes,12,"Muted");
   string id=report.Drive.Disk.Identity;
   if(id!=null&&id.Length>=12)volumes.ToolTip="设备摘要   "+id.Substring(0,12)+"   ·   PnP 标识 SHA-256 前 12 位";
   volumes.Margin=new Thickness(0,10,0,0);Children.Add(volumes);
   if(report.Attributes.Count>0){
    var hint=window.BoxText(report.Drive.Ata==null?"读写量按每单位 512,000 字节换算，设备按单位向上取整。":"ATA 属性含义与原始值单位因厂商而异，未报告的阈值显示为 —。",12,"Muted");
    hint.Margin=new Thickness(0,4,0,0);Children.Add(hint);
   }
  }
  Border Badge(string label,string value,State state,string tip){
   var stack=new StackPanel();
   var title=window.BoxText(label,12,"Muted");title.TextAlignment=TextAlignment.Center;
   var reading=window.BoxText(value,21,Ink(state),true);reading.TextAlignment=TextAlignment.Center;
   stack.Children.Add(title);stack.Children.Add(reading);
   var panel=new Border{Child=stack,CornerRadius=new CornerRadius(12),ToolTip=tip,
    Margin=new Thickness(0,4,0,4),Padding=new Thickness(1,9,1,10)};
   panel.SetResourceReference(BackgroundProperty,Tint(state));return panel;
  }
  DockPanel Fact(string label,string text,string tip,bool counter){
   var row=new DockPanel{MinHeight=26,Margin=new Thickness(18,0,0,0)};
   var name=window.BoxText(label,12,"Muted");name.Width=counter?84:64;row.Children.Add(name);
   var value=window.BoxText(text,13,"Text",counter);
   if(counter)value.TextAlignment=TextAlignment.Right;
   row.ToolTip=tip;row.Children.Add(value);return row;
  }
  DockPanel Serial(string serial){
   var row=Fact("序列号","—",null,false);
   if(String.IsNullOrEmpty(serial))return row;
   row.Children.RemoveAt(1);
   var button=new Button{Content="点击显示",Style=window.TryFindResource("PlainButton") as Style};
   button.SetResourceReference(ForegroundProperty,"Accent");
   button.Margin=button.Padding=new Thickness(0);button.MinHeight=22;
   button.HorizontalAlignment=HorizontalAlignment.Left;
   button.ToolTip="仅在这里显示，复制时省略。再次点击可隐藏。";
   bool visible=false;
   button.Click+=delegate{visible=!visible;button.Content=visible?serial:"点击显示";};
   row.Children.Add(button);return row;
  }
  void Rows(){
   attributes.Children.Clear();
   if(selected.Attributes.Count==0)return;
   attributes.Children.Add(AttributeRow(null));
   foreach(var item in selected.Attributes)attributes.Children.Add(AttributeRow(item));
  }
  Grid AttributeRow(DiskReport.Attribute item){
   bool header=item==null,ata=selected.Drive.Ata!=null;
   var grid=new Grid{MinHeight=28};
   if(header||attributes.Children.Count%2==0)grid.SetResourceReference(BackgroundProperty,header?"FieldBack":"Group");
   Action<string,double,bool> cell=delegate(string text,double width,bool mono){
    int col=grid.ColumnDefinitions.Count;
    grid.ColumnDefinitions.Add(new ColumnDefinition{Width=width>0?new GridLength(width):new GridLength(-width,GridUnitType.Star)});
    var value=window.BoxText(text,header?12:13,header?"Muted":"Text",header);
    value.Margin=new Thickness(6,4,6,4);
    if(!header&&mono)value.FontFamily=new FontFamily("Consolas");
    if(col>1)value.TextAlignment=TextAlignment.Right;
    Grid.SetColumn(value,col);grid.Children.Add(value);
   };
   cell(header?"ID":item.Id.ToString("X2"),62,true);
   ((TextBlock)grid.Children[0]).Margin=new Thickness(29,4,4,4);
   if(!header){
    var dot=Dot(item.Status);dot.HorizontalAlignment=HorizontalAlignment.Left;dot.Margin=new Thickness(10,0,0,0);
    grid.Children.Add(dot);
   }
   cell(header?"属性名称":item.Name,-1.2,false);
   if(ata){
    cell(header?"当前":item.Ata.Current.ToString(),55,true);
    cell(header?"最差":item.Ata.Worst.ToString(),55,true);
    cell(header?"阈值":item.Ata.Threshold.HasValue?item.Ata.Threshold.ToString():"—",55,true);
   }else cell(header?"读数":item.Value,-1,false);
   cell(header?"原始值 "+(hex?"(HEX)":"(DEC)"):item.RawText(hex),-1,true);
   return grid;
  }
 }
}
}
