using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AWall {
internal static class SceneTriggers {
 const int First=0x4b10;
 [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr window,int id,uint mods,uint vk);
 [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr window,int id);
 [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
 internal static bool Bind(IntPtr window,int i){
  // Ctrl + Alt + Shift + top-row number, ignore key repeat.
  return window!=IntPtr.Zero&&RegisterHotKey(window,First+i,0x4007,0x31u+(uint)i);
 }
 internal static void Remove(IntPtr window,int i){if(window!=IntPtr.Zero)UnregisterHotKey(window,First+i);}
 internal static int Index(IntPtr id){return (int)id.ToInt64()-First;}
 internal static int ForegroundId(){
  uint id;
  return GetWindowThreadProcessId(GetForegroundWindow(),out id)==0?0:(int)id;
 }
 internal static string Foreground(){
  uint id;
  if(GetWindowThreadProcessId(GetForegroundWindow(),out id)==0||id==0)return null;
  try{using(var p=Process.GetProcessById((int)id))return p.ProcessName;}
  catch(ArgumentException){}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
  return null;
 }
}
}
