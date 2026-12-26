using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
// Small editor window. Every change is pushed live through onChange; saving is debounced.
public sealed class PropertiesWindow : Window {
 readonly Item item; readonly List<WebProperty> props; readonly Dictionary<string,object> values; readonly Action<string,object> onChange;
 readonly DispatcherTimer saveTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(400)};
 readonly StackPanel rows=new StackPanel(); bool building;
 public PropertiesWindow(MainWindow owner,Item item,List<WebProperty> props,Action<string,object> onChange,bool dark){
  this.item=item;this.props=props;this.onChange=onChange;values=WebProperties.Values(item,props);
  Owner=owner;Resources.MergedDictionaries.Add(owner.Resources);Title="壁纸参数";Icon=owner.Icon;
  Width=476;MinWidth=380;MinHeight=242;SizeToContent=SizeToContent.Height;MaxHeight=Math.Min(720,SystemParameters.WorkArea.Height);
  ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
  SetResourceReference(BackgroundProperty,"Workspace");SetResourceReference(ForegroundProperty,"Text");FontFamily=owner.FontFamily;FontSize=13;UseLayoutRounding=true;
  SourceInitialized+=delegate{Theme.TitleBar(new WindowInteropHelper(this).Handle,dark);};
  saveTimer.Tick+=delegate{saveTimer.Stop();Persist();};
  Closed+=delegate{if(saveTimer.IsEnabled){saveTimer.Stop();Persist();}};
  var dock=new DockPanel{Margin=new Thickness(20,16,20,18)};Content=dock;
  var header=new StackPanel{Margin=new Thickness(0,0,0,16)};
  header.Children.Add(new TextBlock{Text=item.Title,ToolTip=item.Title,TextTrimming=TextTrimming.CharacterEllipsis,
   FontSize=20,FontWeight=FontWeights.SemiBold});
  var hint=new TextBlock{Text="调整会自动保存，正在播放的壁纸会立即更新。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
  hint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");header.Children.Add(hint);
  DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);

  var footer=new DockPanel{Margin=new Thickness(0,16,0,0)};
  DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
  var reset=new Button{Content="恢复默认",Style=TryFindResource("SoftButton") as Style,Margin=new Thickness(0)};
  reset.Click+=delegate{ResetAll();};footer.Children.Add(reset);
  var close=new Button{Content="完成",Style=TryFindResource("PrimaryButton") as Style,IsDefault=true,IsCancel=true,
   MinWidth=80,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0)};
  close.Click+=delegate{Close();};footer.Children.Add(close);
  var scroll=new ScrollViewer{Style=TryFindResource("SlimScroll") as Style,Focusable=false,Content=rows,
   VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
  KeyboardNavigation.SetTabNavigation(scroll,KeyboardNavigationMode.Local);
  KeyboardNavigation.SetTabIndex(scroll,0);
  var group=new Border{Child=scroll,CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(1),Padding=new Thickness(0,5,0,5)};
  group.SetResourceReference(Border.BackgroundProperty,"Card");
  group.SetResourceReference(Border.BorderBrushProperty,"CardLine");
  dock.Children.Add(group);
  Build();
 }
 void Persist(){try{WebProperties.Save(item,values);}catch{}}
 void Changed(WebProperty p,object value){
  if(building)return;value=p.Normalize(value);if(value==null)return;
  values[p.Name]=value;if(onChange!=null)onChange(p.Name,value);saveTimer.Stop();saveTimer.Start();
 }
 void ResetAll(){
  saveTimer.Stop();WebProperties.Reset(item);
  foreach(var p in props){values[p.Name]=p.Default;if(onChange!=null)onChange(p.Name,p.Default);}
  Build();
 }
 void Build(){
  building=true;rows.Children.Clear();
  foreach(var prop in props){
   if(rows.Children.Count!=0){
    var line=new Border{Height=1,Margin=new Thickness(16,0,0,0)};
    line.SetResourceReference(Border.BackgroundProperty,"Line");rows.Children.Add(line);
   }
   var p=prop;
   var row=new Grid{Margin=new Thickness(16,9,16,9),MinHeight=32};rows.Children.Add(row);
   row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
   row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star),MinWidth=155});
   var label=new TextBlock{Text=p.Label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0),
    TextWrapping=TextWrapping.Wrap,ToolTip=p.Label};row.Children.Add(label);
   FrameworkElement editor;object v=values[p.Name];
   if(p.Type=="slider"){
    var panel=new DockPanel();
    var readout=new TextBlock{MinWidth=44,MaxWidth=80,TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center,
     TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold};
    DockPanel.SetDock(readout,Dock.Right);panel.Children.Add(readout);
    int decimals=Math.Max(0,Math.Min(4,(int)Math.Ceiling(-Math.Log10(p.Step)-1e-9)));
    var slider=new Slider{Minimum=p.Min,Maximum=p.Max,SmallChange=p.Step,LargeChange=p.Step*10,TickFrequency=p.Step,
     Style=TryFindResource("ValueSlider") as Style,IsSnapToTickEnabled=true,Value=(double)v,
     VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
    AutomationProperties.SetName(slider,p.Label);
    readout.Text=((double)v).ToString("F"+decimals,CultureInfo.InvariantCulture);
    slider.ValueChanged+=delegate{readout.Text=slider.Value.ToString("F"+decimals,CultureInfo.InvariantCulture);Changed(p,Math.Round(slider.Value,decimals));};
    panel.Children.Add(slider);editor=panel;
   }else if(p.Type=="bool"){
    var check=new CheckBox{IsChecked=(bool)v,Style=TryFindResource("Switch") as Style,VerticalAlignment=VerticalAlignment.Center,
     HorizontalAlignment=HorizontalAlignment.Right};
    AutomationProperties.SetName(check,p.Label);
    check.Click+=delegate{Changed(p,check.IsChecked==true);};editor=check;
   }else if(p.Type=="color"){
    var panel=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
    var swatch=new Border{Width=26,Height=26,CornerRadius=new CornerRadius(13),BorderThickness=new Thickness(1)};
    swatch.SetResourceReference(Border.BorderBrushProperty,"Line");
    var pick=new Button{Content=swatch,Style=TryFindResource("PlainButton") as Style,Padding=new Thickness(3),
     ToolTip="选择颜色",Margin=new Thickness(0,0,8,0)};
    AutomationProperties.SetName(pick,"选择"+p.Label);
    var text=new TextBox{Width=100,Text=(string)v,TextAlignment=TextAlignment.Center,Style=TryFindResource("Field") as Style};
    AutomationProperties.SetName(text,p.Label+" 十六进制颜色");
    Action<string> paint=delegate(string hex){try{swatch.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));}catch{}};paint((string)v);
    text.TextChanged+=delegate{
     var n=p.Normalize(text.Text.Trim());
     text.SetResourceReference(TextBox.ForegroundProperty,n==null?"DangerFore":"Text");
     text.ToolTip=n==null?"请输入 # 和六位十六进制色值":null;
     if(n!=null){paint((string)n);Changed(p,n);}
    };
    pick.Click+=delegate{
     Color c=Colors.White;
     try{c=(Color)ColorConverter.ConvertFromString((string)values[p.Name]);}catch{}
     using(var dialog=new Forms.ColorDialog(){FullOpen=true,Color=System.Drawing.Color.FromArgb(c.R,c.G,c.B)}){
      if(dialog.ShowDialog()==Forms.DialogResult.OK)text.Text=String.Format("#{0:x2}{1:x2}{2:x2}",dialog.Color.R,dialog.Color.G,dialog.Color.B);
     }
    };
    panel.Children.Add(pick);panel.Children.Add(text);editor=panel;
   }else{
    Button options=null;
    int index=Math.Max(0,p.Options.FindIndex(o=>o.Key==(string)v));
    Action update=delegate{
     string selected=p.Options[index].Value;
     MainWindow.SetPopupText(options,selected);options.ToolTip=selected;
     AutomationProperties.SetName(options,p.Label+" "+selected);
    };
    Action<int> select=delegate(int next){
     if(next<0||next>=p.Options.Count||next==index)return;
     index=next;Changed(p,p.Options[index].Key);update();
    };
    options=((MainWindow)Owner).PopupButton(()=>p.Options.Select((o,i)=>new MainWindow.MenuChoice(o.Value,
     i==index,delegate{select(i);})).ToList());
    options.PreviewKeyDown+=delegate(object sender,KeyEventArgs args){
     if(args.Key!=Key.Down&&args.Key!=Key.Up)return;
     select(index+(args.Key==Key.Down?1:-1));args.Handled=true;
    };
    update();editor=options;
   }
   Grid.SetColumn(editor,1);row.Children.Add(editor);
  }
  building=false;
 }
 public void UpdateTitleBar(bool dark){
  try{var h=new WindowInteropHelper(this).Handle;if(h!=IntPtr.Zero)Theme.TitleBar(h,dark);}catch{}
 }
}
}
