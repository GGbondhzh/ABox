using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace AWall {
// In-process extensions are registered by the desktop. They are never exported by --mcp or the pipe.
internal sealed class AiActions {
 readonly Action<Action> dispatch;
 readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>();
 internal AiActions(Action<Action> onUi){
  dispatch=onUi;
  foreach(var tool in AiCommandTool.Allowed(true))entries.Add(tool.Name,new Entry(tool));
 }
 internal IEnumerable<Entry> Allowed(bool changes){return entries.Values.Where(t=>changes||!t.Write);}
 internal Entry Add(string name,string label,string description,bool write,Func<CommandArgs,CommandResult> run,params string[] fields){
  var entry=new Entry("abox_"+name,label,description,write,run,fields,dispatch);
  entries.Add(entry.Name,entry);return entry;
 }

 // key[?]:caption:type. Build the schema, validator and user-visible confirmation from one definition.
 sealed class Field {
  internal readonly string Key,Caption;
  internal readonly bool Optional;
  internal readonly Map Schema=new Map();
  readonly string kind;
  readonly string[] choices;
  readonly int min,max;
  internal Field(string definition){
   var parts=definition.Split(new[]{':'},3);
   if(parts.Length!=3||parts.Any(String.IsNullOrWhiteSpace))throw new ArgumentException(definition);
   Key=parts[0].TrimEnd('?');Optional=parts[0].EndsWith("?");
   Caption=parts[1];kind=parts[2];
   Schema["description"]=Caption;
   var range=kind.Split(new[]{".."},StringSplitOptions.None);
   if(range.Length==2){
    min=Int32.Parse(range[0],CultureInfo.InvariantCulture);max=Int32.Parse(range[1],CultureInfo.InvariantCulture);
    Schema["type"]="integer";Schema["minimum"]=min;Schema["maximum"]=max;
   }else{
    Schema["type"]="string";
    if(kind=="color")Schema["pattern"]="^#?[0-9a-fA-F]{6}$";
    else if(kind=="text")Schema["maxLength"]=512;
    else if(kind.Contains("|"))Schema["enum"]=choices=kind.Split('|');
    else throw new ArgumentException(definition);
   }
  }
  internal string Check(object raw){
   string value=raw as string;
   if(raw is int)value=((int)raw).ToString(CultureInfo.InvariantCulture);
   if(kind=="text"&&(raw is bool||raw is decimal||raw is double||raw is long))
    value=Convert.ToString(raw,CultureInfo.InvariantCulture).ToLowerInvariant();
   if(raw is bool&&kind=="on|off")value=(bool)raw?"on":"off";
   if(String.IsNullOrWhiteSpace(value)||value.Length>512||value.Any(c=>Char.IsControl(c)||
      Char.GetUnicodeCategory(c)==UnicodeCategory.Format||c=='\u2028'||c=='\u2029'))
    throw new InvalidOperationException("请检查参数“"+Caption+"”。");
   value=value.Trim();
   if(kind=="text")return value;
   if(kind=="color"&&Regex.IsMatch(value,@"^#?[0-9A-Fa-f]{6}$"))return value.TrimStart('#').ToUpperInvariant();
   if(choices!=null){
    var match=choices.FirstOrDefault(c=>String.Equals(c,value,StringComparison.OrdinalIgnoreCase));
    if(match!=null)return match;
   }
   int number;
   if(Schema.ContainsKey("minimum")&&Int32.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out number)
      &&number>=min&&number<=max)return number.ToString(CultureInfo.InvariantCulture);
   throw new InvalidOperationException("“"+Caption+"”的有效范围为 "+kind+"。");
  }
  static readonly Dictionary<string,string> Labels=new Dictionary<string,string>{
   {"on","开启"},{"off","关闭"},{"light","浅色"},{"dark","深色"},{"system","跟随系统"},
   {"home","首页"},{"wallpaper","壁纸"},{"local","本机"},{"tools","系统工具"},{"automation","自动化"},{"ai","AI 助手"},
   {"hardware","硬件监控"},{"lighting","灯光"},{"fans","风扇"},{"diagnostics","诊断"},{"settings","设置"},
   {"silent","静音"},{"balanced","均衡"},{"performance","性能"},{"custom","自定义"},{"bios","交还主板控制"},
   {"cpu","CPU 风扇"},{"case","机箱风扇"},{"pump","水泵"},{"all","全部"},{"solid","常亮"},{"breath","呼吸"},
   {"free","自由排列"},{"top","顶部吸附"},{"bottom","底部吸附"},{"daily","日常"},{"gaming","游戏"},
   {"cinema","观影"},{"focus","专注"},{"keep","不更改"},{"resume","继续播放"},{"pause","暂停播放"},
   {"next","下一张"},{"release","释放"},{"show","显示"},{"hide","隐藏"},{"color","指定颜色"},
   {"video","视频"},{"scene","场景"},{"web","网页"},{"image","图片"},{"sequential","按顺序"},{"random","随机"},
   {"builtin","原生硬解"},{"webview2","WebView2"},{"high","原画质"},{"medium","均衡"},{"low","省电"},
   {"tasks","任务管理器"},{"resources","资源监视器"},{"startup","启动应用"},{"sound","声音"},
   {"display","显示设置"},{"power","电源与电池"},{"storage","存储空间"},{"stop","停止服务"}
  };
  internal string Describe(string value){
   string translated;
   if(kind=="color")value="#"+value;
   else if(choices!=null&&Labels.TryGetValue(value,out translated)){
    if(value=="system"&&Key!="theme")translated="系统信息";
    if(Key=="fan"&&value=="release")translated="请求释放风扇控制";
    if(Key=="fan"&&value!="keep"&&value!="release")translated+="预览";
    if(value=="keep")translated="取消这类动作";
    value=translated;
   }
   else if((Key=="at"||Key=="process")&&String.Equals(value,"off",StringComparison.OrdinalIgnoreCase))value="关闭";
   return Caption+"  "+value;
  }
 }
 internal sealed class Entry {
  internal readonly string Name,Label;
  internal readonly bool Write;
  internal readonly object ChatSchema;
  internal Func<CommandArgs,string> Preview;
  // Releasing, stopping or switching the very model answering this request must end the turn.
  internal bool EndsSession;
  readonly Action<Action> dispatch;
  readonly Func<CommandArgs,CommandResult> handler;
  readonly Field[] fields;
  readonly AiCommandTool shared;

  internal Entry(AiCommandTool tool){
   shared=tool;Name=tool.Name;Label=tool.Label;Write=tool.Write;ChatSchema=tool.ChatSchema;
  }
  internal Entry(string name,string label,string description,bool write,Func<CommandArgs,CommandResult> run,
                 string[] parameters,Action<Action> onUi){
   Name=name;Label=label;Write=write;handler=run;dispatch=onUi;
   fields=parameters.Select(s=>new Field(s)).ToArray();
   var schema=new {type="object",properties=fields.ToDictionary(f=>f.Key,f=>f.Schema),
    required=fields.Where(f=>!f.Optional).Select(f=>f.Key).ToArray(),additionalProperties=false};
   ChatSchema=new {type="function",function=new {name,description,parameters=schema}};
  }
  internal CommandArgs Prepare(Map values){
   var args=new CommandArgs();
   if(shared!=null){
    string error;
    var validated=shared.Prepare(values,out error);
    if(validated==null)throw new InvalidOperationException(error);
    foreach(var pair in validated)args.Set(pair.Key,pair.Value);
    return args;
   }
   if(values.Keys.Any(key=>!fields.Any(f=>f.Key==key)))throw new InvalidOperationException(Label+"收到不支持的参数。");
   foreach(var field in fields){
    object raw;
    if(values.TryGetValue(field.Key,out raw))args.Set(field.Key,field.Check(raw));
    else if(!field.Optional)throw new InvalidOperationException(Label+"需要指定"+field.Caption+"。");
   }
   if(Write&&fields.Length!=0&&values.Count==0)throw new InvalidOperationException("请指定要修改的选项。");
   return args;
  }
  string Description(CommandArgs args){
   var details=String.Join("   ·   ",fields.Where(f=>args.Has(f.Key)).Select(f=>f.Describe(args.Get(f.Key))));
   var extra=Preview==null?null:Preview(args);
   return Label+(details.Length==0?"":"\n"+details)+(String.IsNullOrWhiteSpace(extra)?"":"\n"+extra);
  }
  internal string Review(CommandArgs args){
   if(shared!=null)return Label;
   string text=null;
   dispatch(()=>text=Description(args));
   return text;
  }
  internal Map Execute(CommandArgs args,string approved,CancellationToken cancel){
   cancel.ThrowIfCancellationRequested();
   if(Write&&String.IsNullOrEmpty(approved))throw new InvalidOperationException("未确认这次操作。");
   if(shared!=null){
    if(Write&&approved!=Label)throw new InvalidOperationException("操作已变化，请重新确认。");
    string error;
    var response=CommandClient.Send(shared.Command,args.ToDictionary(),1500,out error);
    if(response==null||!shared.Clean(response,out error))throw new InvalidOperationException(error);
    return response;
   }
   CommandResult result=null;
   dispatch(delegate{
    cancel.ThrowIfCancellationRequested();
    if(Write&&approved!=Description(args))throw new InvalidOperationException("确认期间设置已变化，请重新发出请求。");
    cancel.ThrowIfCancellationRequested();
    if(!EndsSession)result=handler(args);
   });
   if(EndsSession){cancel.ThrowIfCancellationRequested();result=handler(args);}
   if(result==null||!result.Ok)throw new InvalidOperationException(result==null?"ABox 没有返回操作结果。":result.Message);
   return new Map{{"ok",true},{"message",result.Message},{"data",result.Data}};
  }
 }
}
}
