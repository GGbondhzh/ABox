using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AWall {
public partial class MainWindow {
 sealed partial class AiPane {
  void ShowExamples(){
   if(Busy||editor!=null)return;
   var layout=new DockPanel();
   var head=new DockPanel();
   var done=ButtonFor("关闭",CloseEditor);Right(head,done);
   head.Children.Add(window.BoxText("可控功能",19,"Text",true));Top(layout,head);
   bool write=control.IsChecked==true;
   var tip=window.BoxText(write?"选择示例填入输入框。发送后，每次修改都需要你确认。":"当前只允许查询。打开“允许修改”后，可调整这些模块。",13,"Muted");
   tip.Margin=new Thickness(0,5,0,12);Top(layout,tip);
   var grid=new UniformGrid{Columns=2,Margin=new Thickness(-4,0,-4,0)};
   AddExample(grid,"\uE9D9","监控浮窗",write?"把常驻监控浮窗吸附到底部，字号改为 16。":"浮窗现在显示哪些指标？");
   AddExample(grid,"\uE91B","壁纸和桌面",write?"开启轮播，按顺序每 15 分钟换壁纸。":"查看当前壁纸和轮播设置。");
   AddExample(grid,"\uE945","自动化",write?"把专注场景设为每天 9:00 暂停壁纸。":"预览游戏场景，列出它的触发条件。");
   AddExample(grid,"\uE713","外观和启动",write?"把 ABox 改成深色，启动时打开壁纸页。":"查看 ABox 的外观、启动和侧栏设置。");
   AddExample(grid,"\uE9CA","风扇与温度","查看 CPU 风扇当前转速和调速曲线。");
   AddExample(grid,"\uE793","主板灯光",write?"把 1 号灯区改为冰蓝色呼吸灯。":"列出可用灯区和灯效设置。");
   AddExample(grid,"\uE706","显示器",write?"把 1 号显示器的亮度调到 60%。":"哪些显示器支持亮度调整？");
   AddExample(grid,"\uE90F","工具和诊断",write?"打开设备诊断中的磁盘健康页。":"查看显卡负载和显存使用情况。");
   AddExample(grid,"\uE7FC","游戏记录",write?"开启游戏退出时的报告。":"自动识别游戏和采集帧率开启了吗？");
   AddExample(grid,"\uE950","本地模型","查看当前模型和可切换的本地模型。");
   layout.Children.Add(new ScrollViewer{Content=grid,Style=window.TryFindResource("SlimScroll") as Style,
    VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
   var card=window.BoxCard(layout);card.Width=620;card.Padding=new Thickness(20);
   card.Margin=new Thickness(12);card.VerticalAlignment=VerticalAlignment.Center;
   var backdrop=new Border{Child=card,Background=new SolidColorBrush(Color.FromArgb(88,0,0,0)),CornerRadius=new CornerRadius(19)};
   backdrop.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;CloseEditor();}};
   KeyboardNavigation.SetTabNavigation(backdrop,KeyboardNavigationMode.Cycle);
   layers.Children[0].IsEnabled=false;editor=backdrop;layers.Children.Add(editor);done.Focus();
  }
  void AddExample(Panel grid,string icon,string module,string example){
   var block=new StackPanel{Width=252};
   var title=Line();
   var glyph=window.BoxGlyph(icon,15);glyph.Margin=new Thickness(0,0,8,0);
   title.Children.Add(glyph);title.Children.Add(window.BoxText(module,14,"Text",true));block.Children.Add(title);
   var text=window.BoxText(example,12,"Muted");text.Margin=new Thickness(0,5,0,0);block.Children.Add(text);
   var b=ButtonFor(module,delegate{CloseEditor();input.Text=example;input.Focus();input.CaretIndex=input.Text.Length;});
   b.Content=block;b.Height=62;b.Margin=new Thickness(4);b.Padding=new Thickness(8,4,8,4);
   b.HorizontalAlignment=HorizontalAlignment.Stretch;
   AutomationProperties.SetHelpText(b,example);grid.Children.Add(b);
  }
 }
}
}
