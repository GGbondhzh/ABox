using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AWall {
public partial class MainWindow {
 sealed partial class AiPane {
  void Cancel(){
   if(request!=null)request.Cancel();
   Dismiss(false);EnableActions();
  }
  void Dismiss(bool approved){
   if(confirm==null)return;
   var pending=confirm;confirm=null;
   page.Children.Remove(decision);decision=null;
   pending.TrySetResult(approved);
  }
  // The action name, validated arguments and preview come from the app, not the model's prose.
  bool ConfirmAction(string label,TextBlock answer,CancellationToken token){
   var pending=new TaskCompletionSource<bool>();
   window.Dispatcher.Invoke(new Action(delegate{
    if(closed||!visible||token.IsCancellationRequested){pending.TrySetResult(false);return;}
    answer.Text="等待你的确认…";
    confirm=pending;
    var row=new DockPanel();
    Right(row,ButtonFor("确认执行",()=>Dismiss(true),true));
    Right(row,ButtonFor("取消",()=>Dismiss(false)));
    int split=label.IndexOf('\n');
    var details=new StackPanel{Margin=new Thickness(0,0,8,0)};
    details.Children.Add(window.BoxText("允许 ABox "+(split<0?label:label.Substring(0,split))+"？",14,"Text",true));
    if(split>=0){
     var summary=window.BoxText(label.Substring(split+1),13,"Muted");
     summary.Margin=new Thickness(0,4,0,0);
     details.Children.Add(new ScrollViewer{Content=summary,MaxHeight=112,
      VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
    }
    row.Children.Add(details);
    var card=window.BoxCard(row);
    card.Margin=new Thickness(0,8,0,0);card.Padding=new Thickness(14,10,10,10);
    decision=card;DockPanel.SetDock(decision,Dock.Bottom);
    page.Children.Insert(page.Children.IndexOf(middle),decision);
   }));
   pending.Task.Wait(token);
   return pending.Task.Result;
  }
  static void RenderAnswer(TextBlock answer,string text){
   // Keep model output inert. Only paired bold markers receive formatting.
   string[] spans=text.Split(new[]{"**"},StringSplitOptions.None);
   if(spans.Length==1||spans.Length>201||spans.Length%2==0){answer.Text=text;return;}
   answer.Inlines.Clear();
   for(int i=0;i<spans.Length;i++){
    var run=new System.Windows.Documents.Run(spans[i]);
    if(i%2==1)run.FontWeight=FontWeights.SemiBold;
    answer.Inlines.Add(run);
   }
  }
  TextBlock AddExchange(string question,out StackPanel steps,out Button copy){
   welcome.Visibility=Visibility.Collapsed;
   var turn=new StackPanel{Margin=new Thickness(2,6,4,18)};
   var bubble=new Border{HorizontalAlignment=HorizontalAlignment.Right,CornerRadius=new CornerRadius(14),
    Padding=new Thickness(15,10,15,10),Margin=new Thickness(64,0,0,18),Child=window.BoxText(question,15)};
   bubble.SetResourceReference(Border.BackgroundProperty,"Selected");turn.Children.Add(bubble);
   var title=new DockPanel();
   var answer=window.BoxText(state.Loaded?"正在思考…":"正在加载模型…",15);
   answer.LineHeight=24;
   copy=ButtonFor("复制",delegate{
    Clipboard.SetText(answer.Text);
    ShowNotice("回答已复制。");
   });
   copy.Style=window.TryFindResource("PlainButton") as Style;copy.FontSize=12;copy.Height=27;
   copy.Visibility=Visibility.Hidden;
   Right(title,copy);
   title.Children.Add(Spark(21));
   var name=window.BoxText("ABox",14,"Text",true);name.Margin=new Thickness(8,0,0,0);
   title.Children.Add(name);turn.Children.Add(title);
   var body=new StackPanel{Margin=new Thickness(29,3,4,0)};
   steps=new StackPanel();body.Children.Add(steps);body.Children.Add(answer);
   turn.Children.Add(body);messages.Children.Add(turn);
   while(messages.Children.Count>32)messages.Children.RemoveAt(0);
   transcript.ScrollToEnd();
   return answer;
  }
  void Post(CancellationTokenSource active,Action render){
   window.Dispatcher.BeginInvoke(new Action(delegate{
    if(closed||request!=active||active.IsCancellationRequested)return;
    bool atEnd=transcript.ScrollableHeight-transcript.VerticalOffset<42;
    render();if(atEnd)transcript.ScrollToEnd();
   }));
  }
  async void SendOrCancel(){
   if(request!=null){Cancel();return;}
   string question=input.Text.Trim();
   if(closed||window.testMode||Busy||!send.IsEnabled||question=="")return;
   var manager=runtime;
   var selected=state.ModelPath;
   bool allow=control.IsChecked==true;
   var active=new CancellationTokenSource();
   request=active;generation++;
   var token=active.Token;
   input.Clear();input.Focus();ShowNotice(null);EnableActions();
   StackPanel steps;Button copy;
   var answer=AddExchange(question,out steps,out copy);
   try{
    string result=await Task.Run(delegate{
     token.ThrowIfCancellationRequested();
     var current=manager.Status();
     if(!String.Equals(current.ModelPath,selected,StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException("模型已更换，请重新发送。");
     if(!current.Running||!current.Loaded){
      manager.Start(token);
      token.ThrowIfCancellationRequested();
      current=manager.Status();
     }
     if(!current.Owned||!current.Loaded)throw new InvalidOperationException(current.Detail);
     if(!String.Equals(current.ModelPath,selected,StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException("模型已更换，请重新发送。");
     Post(active,()=>answer.Text="正在思考…");
     return chat.Ask(current.Port,current.Alias,question,allow,
      partial=>Post(active,()=>answer.Text=partial),
      trace=>Post(active,delegate{
       var step=window.BoxText(trace,12,"Muted");step.Margin=new Thickness(0,3,0,6);steps.Children.Add(step);
       answer.Text="正在整理回答…";
      }),label=>ConfirmAction(label,answer,token),token);
    });
    if(!closed){
     int last=steps.Children.Count-1;
     if(last>=0&&((TextBlock)steps.Children[last]).Text==result)steps.Children.RemoveAt(last);
     RenderAnswer(answer,result);copy.Visibility=Visibility.Visible;
    }
   }catch(Exception e){
    if(!closed)answer.Text=token.IsCancellationRequested?"已停止生成。":e.GetBaseException().Message;
   }finally{
    Dismiss(false);request=null;active.Dispose();
    if(!closed){EnableActions();Refresh();}
   }
  }
 }
}
}
