using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace AWall {
internal sealed partial class LocalAiChat {
 // Only the configured local port varies. Do not follow a redirect or use a system proxy.
 static Reply Complete(int port,Map body,Action<string> partial,CancellationToken cancel){
  var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+port+"/v1/chat/completions");
  request.Method="POST";request.ContentType="application/json; charset=utf-8";
  request.AllowAutoRedirect=false;request.Proxy=null;request.KeepAlive=false;
  request.Timeout=request.ReadWriteTimeout=180000;
  var bytes=Encoding.UTF8.GetBytes(Json().Serialize(body));
  request.ContentLength=bytes.Length;
  using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel))
  using(timeout.Token.Register(request.Abort)){
   timeout.CancelAfter(request.Timeout);
   try{
    using(var output=request.GetRequestStream())output.Write(bytes,0,bytes.Length);
    using(var response=(HttpWebResponse)request.GetResponse()){
     if(response.StatusCode!=HttpStatusCode.OK)throw HttpError(response);
     using(var input=new StreamReader(response.GetResponseStream(),new UTF8Encoding(false,true))){
      var reply=new Reply();
      if((response.ContentType??"").StartsWith("application/json",StringComparison.OrdinalIgnoreCase)){
       var text=new StringBuilder();
       int c;
       while((c=input.Read())>=0){
        if(text.Length>=256*1024)throw TooLarge();
        text.Append((char)c);
       }
       reply.Append(Parse(text.ToString()),false);
      }else reply.ReadStream(input,partial,timeout.Token);
      reply.Validate();
      return reply;
     }
    }
   }catch(Exception e){
    var web=e as WebException;
    using(var response=web==null?null:web.Response as HttpWebResponse){
     cancel.ThrowIfCancellationRequested();
     if(timeout.IsCancellationRequested||(web!=null&&web.Status==WebExceptionStatus.Timeout))
      throw new TimeoutException("本机模型响应超时，请检查服务。");
     if(response!=null)throw HttpError(response);
     if(web!=null||e is IOException)throw new InvalidOperationException("与本机模型的连接中断，请检查服务。");
     throw;
    }
   }
  }
 }
 static Exception HttpError(HttpWebResponse response){
  int status=(int)response.StatusCode;
  string message=status==400?"请检查工具支持及上下文长度，或尝试新对话。":
   status==503||status==429?"服务繁忙，请稍后重试。":"请检查模型和服务配置。";
  return new InvalidOperationException("本机模型请求失败（HTTP "+status+"）。"+message);
 }
 static Exception TooLarge(){return new InvalidOperationException("模型回复过长，请缩短问题或分次提问。");}
 static Exception Incomplete(){return new InvalidOperationException("模型回复不完整，未执行本轮操作。");}

 sealed class Reply {
  internal readonly StringBuilder Text=new StringBuilder();
  internal readonly List<ToolCall> Calls=new List<ToolCall>();
  string finish;
  internal void ReadStream(StreamReader input,Action<string> partial,CancellationToken cancel){
   var line=new StringBuilder();
   var timer=Stopwatch.StartNew();
   int size=0,reported=0;
   while(true){
    cancel.ThrowIfCancellationRequested();
    int c=input.Read();
    if(c<0)throw Incomplete();
    if(++size>4*1024*1024||line.Length>65536)throw TooLarge();
    if(c!='\n'){line.Append((char)c);continue;}
    var s=line.ToString().TrimEnd('\r');line.Clear();
    if(!s.StartsWith("data:",StringComparison.Ordinal))continue;
    s=s.Substring(5).Trim();
    if(s=="[DONE]")break;
    if(s.Length==0)continue;
    Append(Parse(s),true);
    // The service streams reasoning separately. Forward only visible answer text, at most 25 updates/s.
    if(partial!=null&&Calls.Count==0&&Text.Length!=reported&&timer.ElapsedMilliseconds>=40){
     partial(Text.ToString());reported=Text.Length;timer.Restart();
    }
   }
  }
  internal void Append(Map chunk,bool streaming){
   if(Get(chunk,"error")!=null)throw new InvalidOperationException("本机模型未能完成推理，请检查服务。");
   var choices=Get(chunk,"choices") as object[];
   if(choices==null)throw Incomplete();
   if(choices.Length==0)return; // Optional final usage chunk.
   if(choices.Length!=1||finish!=null)throw Incomplete();
   var choice=choices[0] as Map;
   finish=Get(choice,"finish_reason") as string;
   var delta=Get(choice,streaming?"delta":"message") as Map;
   Text.Append(Get(delta,"content") as string);
   if(Text.Length>16384)throw TooLarge();
   var calls=Get(delta,"tool_calls") as object[];
   if(calls==null)return;
   foreach(var raw in calls){
    var item=raw as Map;
    var type=Get(item,"type");
    if(item==null||(type!=null&&!Object.Equals(type,"function")))throw Incomplete();
    object index=streaming?Get(item,"index"):Calls.Count;
    if(!(index is int)||(int)index<0||(int)index>Calls.Count||(int)index>=MaxCalls)throw Incomplete();
    if((int)index==Calls.Count)Calls.Add(new ToolCall());
    var call=Calls[(int)index];
    var function=Get(item,"function") as Map;
    call.Id+=Get(item,"id") as string;
    call.Name+=Get(function,"name") as string;
    call.Arguments+=Get(function,"arguments") as string;
    if(call.Id.Length>256||call.Name.Length>100||call.Arguments.Length>2048)throw TooLarge();
   }
  }
  internal void Validate(){
   if(finish=="length")throw TooLarge();
   if(Calls.Count==0){
    if(finish!="stop")throw Incomplete();
   }else if(finish!="tool_calls"||Calls.Select(c=>c.Id).Distinct().Count()!=Calls.Count)throw Incomplete();
  }
 }
}
}
