using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace AWall {
internal sealed class OsdEditor : Window {
 readonly GameOverlay preview=new GameOverlay();
 readonly StackPanel content=new StackPanel();
 readonly StackPanel metrics=new StackPanel();
 readonly Action<OsdStyle> apply;
 OsdStyle draft;
 Slider x,y;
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
  root.Children.Add(new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
  preview.Moved=delegate{x.Value=draft.X;y.Value=draft.Y;UpdatePreview();};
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
 void Metrics(){
  metrics.Children.Clear();
  foreach(int id in draft.Order){
   int index=draft.Order.IndexOf(id);
   var row=new DockPanel{Margin=new Thickness(0,0,12,0)};
   foreach(int step in new[]{1,-1}){
    int dest=index+step;
    var b=Btn(step>0?"下移":"上移",delegate{
     draft.Order.RemoveAt(index);draft.Order.Insert(dest,id);Metrics();UpdatePreview();
    });
    b.IsEnabled=dest>=0&&dest<draft.Order.Count;DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);
   }
   var check=new CheckBox{Content=OsdStyle.Names[id],IsChecked=draft.Enabled.Contains(id),VerticalAlignment=VerticalAlignment.Center};
   check.Click+=delegate{draft.Enabled.Remove(id);if(check.IsChecked==true)draft.Enabled.Add(id);UpdatePreview();};
   row.Children.Add(check);metrics.Children.Add(row);
  }
 }
 void Build(){
  content.Children.Clear();
  Header("位置与布局");
  content.Children.Add(new TextBlock{Text="可直接拖动桌面预览。游戏浮窗按窗口比例定位。帧率和时长使用示例值。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
  var screens=Forms.Screen.AllScreens;
  Choice("常驻显示器",new[]{"主显示器"}.Concat(screens.Select(m=>m.DeviceName+"   "+m.Bounds.Width+" × "+m.Bounds.Height)).ToArray(),
   1+Array.FindIndex(screens,m=>m.DeviceName==draft.Screen),i=>draft.Screen=i==0?"":screens[i-1].DeviceName);
  x=Range("水平位置 %",0,100,draft.X,n=>draft.X=n);
  y=Range("垂直位置 %",0,100,draft.Y,n=>draft.Y=n);
  Range("屏幕边距 px",0,100,draft.Margin,n=>draft.Margin=n);
  Range("每行列数",1,6,draft.Columns,n=>draft.Columns=n);
  Header("字体与配色");
  var fonts=Fonts.SystemFontFamilies.Select(f=>f.Source).Concat(new[]{draft.Font}).Distinct().OrderBy(f=>f).ToArray();
  Choice("字体",fonts,Array.IndexOf(fonts,draft.Font),i=>draft.Font=fonts[i]);
  Range("字号",10,36,draft.Size,n=>draft.Size=n);
  var bold=new CheckBox{Content="加粗",IsChecked=draft.Bold};bold.Click+=delegate{draft.Bold=bold.IsChecked==true;UpdatePreview();};Row("字重",bold);
  Pick("指标名称",draft.Accent,c=>draft.Accent=c);Pick("数值",draft.Text,c=>draft.Text=c);Pick("背景",draft.Background,c=>draft.Background=c);
  Range("背景不透明度 %",0,100,draft.Opacity,n=>draft.Opacity=n);
  Range("内边距",0,32,draft.Padding,n=>draft.Padding=n);
  Range("圆角",0,32,draft.Radius,n=>draft.Radius=n);
  Header("显示指标与顺序");content.Children.Add(metrics);Metrics();UpdatePreview();
 }
}
}
