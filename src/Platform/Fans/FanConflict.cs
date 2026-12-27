using System;
using System.Diagnostics;

namespace AWall {
internal static class FanConflict {
 // DCv2 is the MSI Center app (including minimized windows). Its installed
 // services stay alive even after the user exits. Also verify PWM readback
 // throughout the session in case a background profile takes over.
 internal static string Reason(ControlBoard board,string name,bool includeReader){
  switch(name.ToLowerInvariant()){
   case "dcv2":case "msi center":case "msicenter":
    return board.Msi?"请先完全退出 MSI Center（包括托盘），不要同时运行酷冷指南。":null;
   case "abox.sensors":return includeReader?"请等待主板监控退出。":null;
   case "fanxpert":case "fanxpert4":case "asusfancontrolservice":case "asusfancontrol":
    return board.Asus?"请先退出华硕 Fan Xpert 调速，避免两套曲线同时生效。":null;
   case "gcc":case "siv":case "easytune":case "easytuneengineservice":
    if(!board.Gigabyte||name=="gcc")return null; // Lowercase gcc.exe is also a compiler.
    return "请先退出技嘉 GCC、SIV 和 EasyTune 调速服务，避免两套曲线同时生效。";
   case "librehardwaremonitor":case "fancontrol":
    return "请先退出可能占用控制器的 "+name+"。";
   default:return null;
  }
 }
 public static string Current(bool includeReader){
  Process[] processes=null;
  try{
   processes=Process.GetProcesses();
   foreach(var p in processes){
    string name;
    try{name=p.ProcessName;}catch(InvalidOperationException){continue;}
    string reason=Reason(ControlBoard.Current,name,includeReader);
    if(reason!=null)return reason;
   }
   return null;
  }catch(System.ComponentModel.Win32Exception){return "无法检查其他调速软件，请稍后重试。";}
  finally{if(processes!=null)foreach(var p in processes)p.Dispose();}
 }
 public static void Check(bool includeReader){
  string reason=Current(includeReader);
  if(reason!=null)throw new InvalidOperationException(reason);
 }
}
}
