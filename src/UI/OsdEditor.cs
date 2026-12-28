using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using Forms=System.Windows.Forms;

namespace AWall {
internal sealed class OsdEditor : Window {
 readonly GameOverlay preview=new GameOverlay();
 readonly StackPanel content=new StackPanel();
 readonly ScrollViewer scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
 readonly StackPanel metrics=new StackPanel();
 readonly Action<OsdStyle> apply;
 OsdStyle draft;
 Slider x,y,columns;
 ComboBox layout;
 public OsdEditor(OsdStyle initial,Action<OsdStyle> save){
  apply=save;draft=OsdStyle.Decode(initial.Encode());
  Title="自定义监控浮窗";Width=675;Height=Math.Min(690,SystemParameters.WorkArea.Height);
  MinWidth=520;WindowStartupLocation=WindowStartupLocation.CenterOwner;
  Background=Brushes.WhiteSmoke;Foreground=Brushes.Black;FontSize=14;
  var root=new DockPanel{Margin=new Thickness(20,15,20,15)};Content=root;
  var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
  footer.Children.Add(Btn("恢复默认",()=>{draft=new OsdStyle();Build();}));
  footer.Children.Add(Btn("取消",Close));
  var saveButton=Btn("保存设置",delegate{
   if(draft.Enabled.Count==0){MessageBox.Show(this,"请至少选择一项指标。");return;}
   try{apply(draft);Close();}catch(Exception ex){MessageBox.Show(this,ex.Message);}
  });
  saveButton.IsDefault=true;footer.Children.Add(saveButton);
  DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
  scroll.Content=content;root.Children.Add(scroll);
  PreviewKeyDown+=(sender,e)=>{if(e.Key==Key.Escape&&dragRow!=null){CancelDrag();e.Handled=true;}};
  Deactivated+=delegate{CancelDrag();};
  preview.Moved=delegate{x.Value=draft.X;y.Value=draft.Y;layout.SelectedIndex=draft.DockEdge;UpdatePreview();};
  Loaded+=delegate{preview.Owner=this;Build();};
  Closed+=delegate{preview.Close();};
 }
 static Button Btn(string label,Action action){
  var b=new Button{Content=label,Padding=new Thickness(10,4,10,4),Margin=new Thickness(3)};
  b.Click+=delegate{action();};return b;
 }
 void UpdatePreview(){
  preview.StyleData=draft;
  preview.Refresh(null,true,null);
 }
 void Header(string text){
  content.Children.Add(new TextBlock{Text=text,FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,8)});
 }
 void Row(string label,FrameworkElement element){
  var row=new DockPanel{Margin=new Thickness(0,3,14,3)};
  row.Children.Add(new TextBlock{Text=label,Width=124,VerticalAlignment=VerticalAlignment.Center});
  row.Children.Add(element);content.Children.Add(row);
 }
 Slider Range(string label,int min,int max,int value,Action<int> set){
  var slider=new Slider{Minimum=min,Maximum=max,Value=value,IsSnapToTickEnabled=true,TickFrequency=1};
  var number=new TextBlock{Width=45,Text=value.ToString(),TextAlignment=TextAlignment.Right};
  var panel=new DockPanel();DockPanel.SetDock(number,Dock.Right);panel.Children.Add(number);panel.Children.Add(slider);
  slider.ValueChanged+=delegate{number.Text=slider.Value.ToString("0");set((int)slider.Value);UpdatePreview();};
  Row(label,panel);return slider;
 }
 void Choice(string label,string[] values,int index,Action<int> set){
  var choice=new ComboBox{ItemsSource=values,SelectedIndex=Math.Max(0,index),Padding=new Thickness(5)};
  choice.SelectionChanged+=delegate{if(choice.SelectedIndex>=0){set(choice.SelectedIndex);UpdatePreview();}};
  Row(label,choice);
 }
 void Pick(string label,string value,Action<string> set){
  Button b=null;
  Action<string> paint=hex=>{
   var c=(Color)ColorConverter.ConvertFromString(hex);
   b.Content=hex;b.Background=new SolidColorBrush(c);b.Foreground=c.R*3+c.G*6+c.B>1350?Brushes.Black:Brushes.White;
  };
  b=Btn(value,delegate{
   using(var dialog=new Forms.ColorDialog{FullOpen=true,Color=System.Drawing.ColorTranslator.FromHtml(value)}){
    if(dialog.ShowDialog()!=Forms.DialogResult.OK)return;
    value="#"+(dialog.Color.ToArgb()&0xffffff).ToString("X6");set(value);paint(value);UpdatePreview();
   }
  });
  paint(value);Row(label,b);
 }
 Border dragRow;
 Point press;
 int insertAt=-1;
 void CancelDrag(){
  var old=dragRow;dragRow=null;insertAt=-1;
  if(old==null)return;
  old.ReleaseMouseCapture();
  old.Background=Brushes.Transparent;
  foreach(Border item in metrics.Children)item.BorderBrush=Brushes.Transparent;
 }
 void MoveMetric(int from,int to){
  if(from==to)return;
  int id=draft.Order[from];
  draft.Order.RemoveAt(from);draft.Order.Insert(to,id);
  Metrics();UpdatePreview();
 }
 void MarkInsertion(double mouseY){
  insertAt=metrics.Children.Count;
  for(int i=0;i<metrics.Children.Count;i++){
   var item=(Border)metrics.Children[i];
   item.BorderBrush=Brushes.Transparent;
   if(insertAt==metrics.Children.Count&&mouseY<item.TranslatePoint(new Point(0,item.ActualHeight/2),metrics).Y)
    insertAt=i;
  }
  bool end=insertAt==metrics.Children.Count;
  var target=(Border)metrics.Children[end?insertAt-1:insertAt];
  target.BorderThickness=end?new Thickness(0,0,0,2):new Thickness(0,2,0,0);
  target.BorderBrush=Brushes.DodgerBlue;
 }
 void EnableSorting(Border row,CheckBox check,int index){
  row.PreviewMouseLeftButtonDown+=(sender,e)=>{
   if(e.ClickCount!=1)return;
   var panel=(DockPanel)row.Child;
   if(panel.Children[0].IsMouseOver||panel.Children[1].IsMouseOver)return;
   press=e.GetPosition(scroll);
   if(row.CaptureMouse()){dragRow=row;e.Handled=true;}
  };
  row.PreviewMouseMove+=(sender,e)=>{
   if(dragRow!=row||e.LeftButton!=MouseButtonState.Pressed)return;
   var cursor=e.GetPosition(scroll);
   if(insertAt<0){
    if(Math.Abs(cursor.Y-press.Y)<SystemParameters.MinimumVerticalDragDistance)return;
    row.Background=Brushes.LightBlue;
   }
   if(cursor.Y<28)scroll.ScrollToVerticalOffset(scroll.VerticalOffset-14);
   if(cursor.Y>scroll.ActualHeight-28)scroll.ScrollToVerticalOffset(scroll.VerticalOffset+14);
   MarkInsertion(e.GetPosition(metrics).Y);e.Handled=true;
  };
  row.PreviewMouseLeftButtonUp+=(sender,e)=>{
   if(dragRow!=row)return;
   int slot=insertAt;var pos=e.GetPosition(metrics);
   CancelDrag();
   e.Handled=true;
   if(slot<0){
    var at=e.GetPosition(check);
    if(at.X>=0&&at.X<=check.ActualWidth&&at.Y>=0&&at.Y<=check.ActualHeight){
     check.Focus();check.IsChecked=check.IsChecked!=true;
    }
    return;
   }
   if(pos.X>=0&&pos.X<=metrics.ActualWidth&&pos.Y>=-10&&pos.Y<=metrics.ActualHeight+10)
    MoveMetric(index,slot>index?slot-1:slot);
  };
  row.LostMouseCapture+=(sender,e)=>{if(e.OriginalSource==row&&dragRow==row)CancelDrag();};
 }
 void Metrics(){
  metrics.Children.Clear();
  foreach(int id in draft.Order){
   int index=draft.Order.IndexOf(id);
   var row=new DockPanel{Margin=new Thickness(0,0,12,0)};
   foreach(int step in new[]{1,-1}){
    int dest=index+step;
    var b=Btn(step>0?"下移":"上移",delegate{
     MoveMetric(index,dest);
    });
    b.IsEnabled=dest>=0&&dest<draft.Order.Count;DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);
   }
   var check=new CheckBox{Content=OsdStyle.Names[id],IsChecked=draft.Enabled.Contains(id),VerticalAlignment=VerticalAlignment.Center};
   check.Checked+=delegate{if(!draft.Enabled.Contains(id))draft.Enabled.Add(id);UpdatePreview();};
   check.Unchecked+=delegate{draft.Enabled.Remove(id);UpdatePreview();};
   var grip=new TextBlock{Text="⠿",Foreground=Brushes.SlateGray,FontSize=20,Width=28,VerticalAlignment=VerticalAlignment.Center,Cursor=Cursors.SizeNS};
   row.Children.Add(grip);row.Children.Add(check);
   var shell=new Border{Child=row,Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,BorderThickness=new Thickness(0,2,0,0)};
   EnableSorting(shell,check,index);metrics.Children.Add(shell);
  }
 }
 void Build(){
  content.Children.Clear();
  Header("位置与布局");
  content.Children.Add(new TextBlock{Text="可直接拖动桌面预览。游戏浮窗按窗口比例定位。帧率和时长使用示例值。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
  var screens=Forms.Screen.AllScreens;
  Choice("常驻显示器",new[]{"主显示器"}.Concat(screens.Select(m=>m.DeviceName+"   "+m.Bounds.Width+" × "+m.Bounds.Height)).ToArray(),
   1+Array.FindIndex(screens,m=>m.DeviceName==draft.Screen),i=>draft.Screen=i==0?"":screens[i-1].DeviceName);
  layout=new ComboBox{ItemsSource=new[]{"自由排列","单行吸附 · 顶部","单行吸附 · 底部"},SelectedIndex=draft.DockEdge,Padding=new Thickness(5)};
  Row("排列方式",layout);
  x=Range("水平位置 %",0,100,draft.X,n=>draft.X=n);
  y=Range("垂直位置 %",0,100,draft.Y,n=>draft.Y=n);
  Range("屏幕边距 px",0,100,draft.Margin,n=>draft.Margin=n);
  columns=Range("每行列数",1,6,draft.Columns,n=>draft.Columns=n);
  y.IsEnabled=columns.IsEnabled=draft.DockEdge==0;
  layout.SelectionChanged+=delegate{
   draft.DockEdge=layout.SelectedIndex;y.IsEnabled=columns.IsEnabled=draft.DockEdge==0;UpdatePreview();
  };
  Header("字体与配色");
  var fonts=Fonts.SystemFontFamilies.Select(f=>f.Source).Concat(new[]{draft.Font}).Distinct().OrderBy(f=>f).ToArray();
  Choice("字体",fonts,Array.IndexOf(fonts,draft.Font),i=>draft.Font=fonts[i]);
  Range("字号",10,36,draft.Size,n=>draft.Size=n);
  var bold=new CheckBox{Content="加粗",IsChecked=draft.Bold};bold.Click+=delegate{draft.Bold=bold.IsChecked==true;UpdatePreview();};Row("字重",bold);
  Pick("指标名称",draft.Accent,c=>draft.Accent=c);Pick("数值",draft.Text,c=>draft.Text=c);Pick("背景",draft.Background,c=>draft.Background=c);
  Range("背景不透明度 %",0,100,draft.Opacity,n=>draft.Opacity=n);
  Range("内边距",0,32,draft.Padding,n=>draft.Padding=n);
  Range("圆角",0,32,draft.Radius,n=>draft.Radius=n);
  Header("显示指标与顺序");
  content.Children.Add(new TextBlock{Text="拖动指标名称或左侧手柄排序，按 Esc 取消拖动。",Margin=new Thickness(0,0,0,6)});
  content.Children.Add(metrics);Metrics();UpdatePreview();
 }
}
}
