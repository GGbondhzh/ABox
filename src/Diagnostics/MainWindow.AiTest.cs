using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace AWall {
public partial class MainWindow {
 sealed partial class AiPane {
  static void ExpectRejected(Action attempt){
   try{attempt();}catch(InvalidOperationException){return;}
   throw new InvalidOperationException("Unsafe local AI operation accepted");
  }
  // Exercise the real desktop catalog without contacting a model or applying any action.
  internal void TestControls(FrameworkElement panel,string dir,int width,int height,bool compact,StringBuilder log){
   if(!window.testMode)throw new InvalidOperationException();
   var all=actions.Allowed(true).ToDictionary(t=>t.Name);
   var read=actions.Allowed(false).Select(t=>t.Name).OrderBy(n=>n).ToArray();
   var expected=AiCommandTool.Allowed(false).Select(t=>t.Name).Concat(new[]{
    "abox_app_settings","abox_wallpaper_search","abox_wallpaper_settings","abox_wallpaper_properties",
    "abox_fan_status","abox_lighting_status","abox_monitor_status","abox_overlay_status","abox_scene_get","abox_model_list"
   }).OrderBy(n=>n);
   if(!expected.SequenceEqual(read)||all.Count!=56||AiCommandTool.Allowed(true).Count()!=9||
      AiCommandTool.Allowed(false).Count()!=6||!all["abox_model_set"].EndsSession||!all["abox_model_service"].EndsSession)
    throw new InvalidOperationException("Unexpected AI tool exposure, total "+all.Count+" read "+read.Length);
   var prefs=all["abox_app_preferences"];
   ExpectRejected(()=>prefs.Prepare(new Map()));
   ExpectRejected(()=>prefs.Prepare(new Map{{"autostart","on"}}));
   ExpectRejected(()=>prefs.Prepare(new Map{{"theme",new[]{"dark"}}}));
   ExpectRejected(()=>all["abox_app_autostart"].Prepare(new Map{{"on","run"}}));
   ExpectRejected(()=>all["abox_monitor_brightness"].Prepare(new Map{{"value",101}}));
   ExpectRejected(()=>all["abox_fan_curve"].Prepare(new Map{{"p85",80}}));
   ExpectRejected(()=>all["abox_lighting_set"].Prepare(new Map{{"color","#1234"}}));
   ExpectRejected(()=>all["abox_wallpaper_apply"].Prepare(new Map{{"title","x\u202Ey"}}));
   ExpectRejected(()=>all["abox_scene_edit"].Prepare(new Map{{"name","daily"},{"command","run"}}));
   var theme=prefs.Prepare(new Map{{"theme","DARK"},{"home_metrics",false}});
   var review=prefs.Review(theme);
   var metrics=all["abox_overlay_metrics"];
   var rotation=all["abox_wallpaper_rotation"];
   var scene=all["abox_scene_edit"];
   ExpectRejected(()=>scene.Review(scene.Prepare(new Map{{"name","focus"},{"at","26:00"}})));
   ExpectRejected(()=>metrics.Review(metrics.Prepare(new Map{{"show","cpu_temp,cpu_temp"}})));
   if(!review.Contains("深色")||!review.Contains("关闭")||
      !rotation.Review(rotation.Prepare(new Map{{"minutes",30},{"order","random"}})).Contains("随机")||
      !scene.Review(scene.Prepare(new Map{{"name","focus"},{"at","09:00"},{"wallpaper","pause"}})).Contains("每天 09:00")||
      !metrics.Review(metrics.Prepare(new Map{{"show","cpu_temp,gpu_temp"}})).Contains("显示顺序")||
      all["abox_scene_preview"].Prepare(new Map{{"name","daily"}}).Get("preview")!="on")
    throw new InvalidOperationException("Missing AI preview");
   var mock=new AiActions(action=>action());
   int calls=0;string target="first";
   var change=mock.Add("test","test","test",true,a=>{calls++;return CommandResult.Success("ok");},"n:值:1..5");
   change.Preview=a=>target;
   var args=change.Prepare(new Map{{"n",3}});
   var before=change.Review(args);
   ExpectRejected(()=>change.Execute(args,null,CancellationToken.None));
   target="second";
   ExpectRejected(()=>change.Execute(args,before,CancellationToken.None));
   var after=change.Review(args);
   try{
    change.Execute(args,after,new CancellationToken(true));
    throw new InvalidOperationException("Ignored AI cancellation");
   }catch(OperationCanceledException){}
   change.Execute(args,after,CancellationToken.None);
   if(calls!=1)throw new InvalidOperationException("Invalid AI confirmation count");
   control.IsChecked=!compact;
   ShowExamples();
   if(editor==null)throw new InvalidOperationException("Missing AI examples");
   panel.Measure(new Size(width,height));panel.Arrange(new Rect(0,0,width,height));panel.UpdateLayout();
   SaveToolboxFrame(panel,width,height,Path.Combine(dir,compact?"ai-controls-compact.png":"ai-controls.png"));
   CloseEditor();control.IsChecked=true;
   log.AppendLine("OK AI tools "+all.Count+" ("+read.Length+" read-only), MCP separation, previews, confirmation and cancellation");
  }
 }
}
}
