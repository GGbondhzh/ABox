using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading;
using System.Threading.Tasks;

namespace AWall {
public partial class MainWindow {
 AiPane aiPane;

 // Created only on first visit. Neither opening the page nor refreshing status starts an engine.
 sealed partial class AiPane {
  readonly MainWindow window;
  public readonly FrameworkElement View;
  readonly TextBlock modelName,stateText,notice,placeholder,prompt,help;
  readonly System.Windows.Shapes.Ellipse dot=new System.Windows.Shapes.Ellipse{Width=8,Height=8,Margin=new Thickness(0,0,7,0)};
  readonly Button change,service,release,more,mini,clear,send,examples;
  readonly TextBox input;
  readonly CheckBox control;
  readonly StackPanel messages=new StackPanel();
  readonly ScrollViewer transcript;
  readonly Grid middle=new Grid();
  readonly FrameworkElement welcome;
  readonly UniformGrid suggestions=new UniformGrid{Rows=1,Columns=3,MaxWidth=550};
  readonly Border composer;
  readonly DockPanel page=new DockPanel{Margin=new Thickness(26,0,26,18)};
  readonly Grid layers=new Grid();
  readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(6)};
  LocalAiRuntime runtime;
  LocalAiStatus state;
  readonly AiActions actions;
  LocalAiChat chat;
  string directory;
  bool visible,checking,closed,managing;
  CancellationTokenSource request;
  TaskCompletionSource<bool> confirm;
  FrameworkElement decision,editor;
  public bool Busy {get{return managing||request!=null;}}

  static void Top(DockPanel p,UIElement element){DockPanel.SetDock(element,Dock.Top);p.Children.Add(element);}
  static void Bottom(DockPanel p,UIElement element){DockPanel.SetDock(element,Dock.Bottom);p.Children.Add(element);}
  static void Right(DockPanel p,UIElement element){DockPanel.SetDock(element,Dock.Right);p.Children.Add(element);}
  static StackPanel Line(){return new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};}
  Button ButtonFor(string label,Action click,bool primary=false){
   var b=window.BoxButton(label,click,primary);
   b.Margin=new Thickness(7,0,0,0);b.VerticalAlignment=VerticalAlignment.Center;
   AutomationProperties.SetName(b,label);return b;
  }
  static void Label(Button button,string text){
   if(!Object.Equals(button.Content,text)){button.Content=text;AutomationProperties.SetName(button,text);}
  }
  static TextBlock Single(TextBlock t){
   t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;return t;
  }
  static FrameworkElement Spark(double size){
   var shape=new System.Windows.Shapes.Path{Width=size,Height=size,Stretch=Stretch.Uniform,
    Data=Geometry.Parse("M 25,5 Q 28,25 47,28 Q 28,31 25,51 Q 22,31 3,28 Q 22,25 25,5 Z M 45,0 Q 46,9 55,10 Q 46,11 45,20 Q 44,11 35,10 Q 44,9 45,0 Z M 46,37 Q 47,43 53,44 Q 47,45 46,51 Q 45,45 39,44 Q 45,43 46,37 Z")};
   var gradient=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,1)};
   gradient.GradientStops.Add(new GradientStop(Color.FromRgb(28,198,230),0));
   gradient.GradientStops.Add(new GradientStop(Color.FromRgb(21,126,247),0.5));
   gradient.GradientStops.Add(new GradientStop(Color.FromRgb(139,94,241),1));
   shape.Fill=gradient;return shape;
  }
  public AiPane(MainWindow owner){
   window=owner;
   actions=window.BuildAiActions();RegisterModelActions();chat=new LocalAiChat(actions);
   var head=Line();
   examples=window.AddButton(head,"\uE71D","可控功能",ShowExamples,"PlainButton");
   examples.Margin=new Thickness(0,0,8,0);AutomationProperties.SetName(examples,"可控功能");
   clear=window.AddButton(head,"\uE710","新对话",NewChat,"PlainButton");
   clear.Margin=new Thickness(0,0,10,0);AutomationProperties.SetName(clear,"新对话");
   mini=window.AddButton(head,"\uE7F4","启动 MiniSkydive",LaunchMini,"SoftButton");
   mini.Margin=new Thickness(0);AutomationProperties.SetName(mini,"启动 MiniSkydive");
   layers.Children.Add(window.PageLayout("AI 助手",page,null,head));
   View=layers;

   var strip=new DockPanel();
   var buttons=Line();
   change=ButtonFor("选择模型",EditModel);
   service=ButtonFor("启动服务",ToggleService);
   release=ButtonFor("释放显存",Release);
   release.ToolTip="卸载模型并保留服务，下次对话会重新加载";
   buttons.Children.Add(change);buttons.Children.Add(service);buttons.Children.Add(release);
   more=window.IconButton(buttons,"\uE712","更多设置",More);
   more.Margin=new Thickness(5,0,0,0);
   Right(strip,buttons);
   var chip=window.BoxGlyph("\uE950",20,"SceneFore");chip.HorizontalAlignment=HorizontalAlignment.Center;
   var badge=new Border{Width=40,Height=40,CornerRadius=new CornerRadius(11),Child=chip,Margin=new Thickness(0,0,12,0)};
   badge.SetResourceReference(Border.BackgroundProperty,"SceneBack");strip.Children.Add(badge);
   var details=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
   modelName=Single(window.BoxText("Basalt",15,"Text",true));
   details.Children.Add(modelName);
   stateText=Single(window.BoxText("正在检查本机服务…",12,"Muted"));
   var stateLine=new DockPanel{Margin=new Thickness(0,4,0,0)};
   stateLine.Children.Add(dot);stateLine.Children.Add(stateText);details.Children.Add(stateLine);
   strip.Children.Add(details);
   var modelBar=window.BoxCard(strip);modelBar.Padding=new Thickness(16,13,10,13);
   modelBar.Margin=new Thickness(0,0,0,8);Top(page,modelBar);
   notice=window.BoxText("",12,"Muted");notice.Margin=new Thickness(3,0,3,6);
   notice.Visibility=Visibility.Collapsed;notice.TextTrimming=TextTrimming.CharacterEllipsis;
   notice.MaxHeight=48;Top(page,notice);

   var compose=new DockPanel();
   var bottom=new DockPanel{Margin=new Thickness(0,9,0,0)};
   send=ButtonFor("发送",SendOrCancel,true);
   send.Margin=new Thickness(10,0,0,0);send.MinWidth=82;Right(bottom,send);
   control=new CheckBox{Style=window.TryFindResource("Switch") as Style,Content="允许修改",IsChecked=true,VerticalAlignment=VerticalAlignment.Center};
   control.ToolTip="可调整 ABox 设置、壁纸、浮窗、场景和已授权的硬件。每次操作前均需确认。关闭后只允许查询与预览。";
   AutomationProperties.SetName(control,"允许确认后修改 ABox 设置");
   bottom.Children.Add(control);
   var policy=window.BoxText("逐次确认",12,"Faint");policy.Margin=new Thickness(8,0,0,0);
   bottom.Children.Add(policy);
   control.Click+=delegate{policy.Text=control.IsChecked==true?"逐次确认":"仅查询与预览";SetPrompts();};
   var keyHint=window.BoxText("Shift + Enter 换行",12,"Faint");keyHint.HorizontalAlignment=HorizontalAlignment.Right;
   bottom.Children.Add(keyHint);
   Bottom(compose,bottom);
   input=new TextBox{AcceptsReturn=true,MaxLength=LocalAiChat.MaxInput,MinHeight=43,MaxHeight=114,FontSize=15,
    TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,BorderThickness=new Thickness(0),
    Padding=new Thickness(0),Background=Brushes.Transparent,VerticalContentAlignment=VerticalAlignment.Top};
   input.SetResourceReference(Control.ForegroundProperty,"Text");input.SetResourceReference(TextBox.CaretBrushProperty,"Text");
   AutomationProperties.SetName(input,"向本地 AI 提问");
   placeholder=window.BoxText("输入问题，或告诉我想让 ABox 做什么…",15,"Faint");
   placeholder.VerticalAlignment=VerticalAlignment.Top;placeholder.IsHitTestVisible=false;placeholder.Margin=new Thickness(2,0,0,0);
   var typing=new Grid();typing.Children.Add(input);typing.Children.Add(placeholder);compose.Children.Add(typing);
   composer=window.BoxCard(compose);composer.Margin=new Thickness(0,10,0,0);
   composer.Padding=new Thickness(16,13,12,12);
   input.TextChanged+=delegate{
    placeholder.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;EnableActions();
   };
   input.IsKeyboardFocusWithinChanged+=delegate{composer.SetResourceReference(Border.BorderBrushProperty,input.IsKeyboardFocusWithin?"Accent":"CardLine");};
   input.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
    if(e.Key==Key.Return&&(Keyboard.Modifiers&ModifierKeys.Shift)==0){
     e.Handled=true;if(request==null&&send.IsEnabled)SendOrCancel();
    }else if(e.Key==Key.Escape&&request!=null){e.Handled=true;Cancel();}
   };
   Bottom(page,composer);
   transcript=new ScrollViewer{Content=messages,Style=window.TryFindResource("SlimScroll") as Style,Padding=new Thickness(2,8,6,2),
    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
   middle.Children.Add(transcript);
   var intro=new StackPanel{Margin=new Thickness(8,4,8,4),VerticalAlignment=VerticalAlignment.Center};
   intro.Children.Add(Spark(48));
   prompt=window.BoxText("有什么可以帮你？",22,"Text",true);
   prompt.TextAlignment=TextAlignment.Center;prompt.Margin=new Thickness(0,12,0,6);intro.Children.Add(prompt);
   help=window.BoxText("查询电脑状态，或用自然语言调整 ABox 设置。",13,"Muted");
   help.TextAlignment=TextAlignment.Center;intro.Children.Add(help);
   suggestions.Margin=new Thickness(0,20,0,0);intro.Children.Add(suggestions);
   welcome=intro;middle.Children.Add(welcome);page.Children.Add(middle);
   SetPrompts();EnableActions();
   timer.Tick+=delegate{Refresh();};
  }
  void SetPrompts(){
   suggestions.Children.Clear();
   Suggest("\uE9CA","查看硬件温度","CPU 和显卡现在各多少度？","VideoFore");
   if(control.IsChecked==true){
    Suggest("\uE9D9","自定义监控浮窗","把监控浮窗吸附到屏幕顶部，只显示 CPU 温度和显卡温度。","SceneFore");
    Suggest("\uE91B","设置壁纸轮播","打开壁纸轮播，每 30 分钟随机切换一次。","Accent");
   }else{
    Suggest("\uE7FC","预览游戏场景","帮我预览游戏场景，它会做哪些操作？","SceneFore");
    Suggest("\uE91B","查看当前壁纸","现在的壁纸是什么？是否正在播放？","Accent");
   }
  }
  void Suggest(string glyph,string label,string question,string color){
   var row=Line();var icon=window.BoxGlyph(glyph,16,color);icon.Margin=new Thickness(0,0,8,0);
   row.Children.Add(icon);row.Children.Add(window.BoxText(label));
   var b=ButtonFor(label,delegate{input.Text=question;input.Focus();input.CaretIndex=input.Text.Length;});
   b.Content=row;b.Margin=new Thickness(5,0,5,0);b.ToolTip=question;b.MinHeight=42;suggestions.Children.Add(b);
  }
  void NewChat(){
   if(Busy)return;
   messages.Children.Clear();welcome.Visibility=Visibility.Visible;
   chat=new LocalAiChat(actions);input.Clear();input.Focus();ShowNotice(null);EnableActions();
  }
  void ShowNotice(string text){
   notice.Text=text??"";notice.ToolTip=text;notice.Visibility=String.IsNullOrWhiteSpace(text)?Visibility.Collapsed:Visibility.Visible;
  }
  void EnableActions(){
   bool known=state!=null,installed=known&&state.Installed;
   bool idle=!Busy&&editor==null;
   bool canUse=installed&&state.ModelAvailable&&(!state.Running||state.Owned)&&!state.Loading;
   change.IsEnabled=idle&&(!known||!state.Running||state.Owned)&&(!known||!state.Loading);
   Label(change,known&&!installed?"选择运行目录":"选择模型");
   more.IsEnabled=idle;
   bool running=known&&state.Running;
   Label(service,running?"停止服务":"启动服务");
   service.IsEnabled=idle&&(running?state.Owned&&!state.Loading:canUse);
   release.IsEnabled=idle&&running&&state.Owned&&state.Loaded&&!state.Loading;
   mini.IsEnabled=idle&&canUse&&state.MiniInstalled&&state.Vision;
   mini.ToolTip=!known?null:!state.MiniInstalled?"未找到 MiniSkydive 本地启动器":!state.Vision?"请选择支持图片输入的模型并开启视觉":"启动前会提示屏幕、麦克风和桌面操作权限";
   clear.IsEnabled=idle&&(messages.Children.Count!=0||input.Text.Length>0);
   control.IsEnabled=examples.IsEnabled=suggestions.IsEnabled=idle;
   bool asking=request!=null;
   Label(send,asking?(request.IsCancellationRequested?"正在停止":"停止生成"):canUse&&!running?"启动并发送":"发送");
   send.IsEnabled=asking?!request.IsCancellationRequested:idle&&canUse&&!String.IsNullOrWhiteSpace(input.Text);
  }
  internal void RenderStatus(LocalAiStatus current){
   if(state!=null&&current!=null&&!String.Equals(current.ModelPath,state.ModelPath,StringComparison.OrdinalIgnoreCase)
      &&messages.Children.Count!=0&&!Busy){NewChat();ShowNotice("模型已切换。下次发送会加载新模型。");}
   state=current;
   string file=current==null?null:current.ModelPath;
   modelName.Text=String.IsNullOrEmpty(file)?"Basalt":Path.GetFileNameWithoutExtension(file);
   modelName.ToolTip=file??directory;
   bool installed=current!=null&&current.Installed,foreign=current!=null&&current.Running&&!current.Owned;
   bool noModel=current==null||!current.ModelAvailable;
   string text=current==null?"无法读取服务状态":!installed?"未找到 Basalt":foreign||noModel?current.Detail:
    current.Loading?"正在加载模型…":!current.Running?"服务未启动":current.Loaded?"模型已加载":"服务运行中，模型已卸载";
   dot.Fill=foreign?Theme.Warn:current!=null&&current.Running?(current.Loaded?Theme.Ok:Theme.Warn):Theme.Idle;
   stateText.Text=text+(installed&&!foreign&&!noModel?"   ·   Basalt   ·   "+(current.Vision?"文本与视觉":"仅文本"):"");
   stateText.ToolTip=current==null?directory:current.Detail+"\n"+directory;
   if(!installed||foreign||noModel){
    prompt.Text=foreign?"请检查服务端口":!installed?"连接本地推理服务":"选择一个本地模型";
    help.Text=foreign?"当前服务无法验证归属，已暂停对话。":!installed?"选择包含 Basalt 文件夹的本地运行目录。":"选择 .basalt 文件后即可对话，也可以从更多菜单打开下载页。";
    suggestions.Visibility=Visibility.Collapsed;
   }else{
    prompt.Text="有什么可以帮你？";
    help.Text=current.Loaded?"对话在本机处理，聊天记录仅保留在本次会话。":
     current.Running?"发送消息时会自动加载模型。":"发送消息时会启动本机服务并加载模型。";
    suggestions.Visibility=Visibility.Visible;
   }
   EnableActions();
  }
 }
}
}
