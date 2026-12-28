using System;

namespace AWall {
// ABoxCmd.exe and AWallCmd.exe: console front end for the command pipe. Built separately so
// PowerShell and cmd wait for it and print its output in order, unlike the GUI AWall.exe --cmd.
public static class AWallCmd {
 public static int Main(string[] args){
  if(args.Length>0&&args[0]=="--mcp"){
   if(args.Length==1)return McpServer.Run(false);
   if(args.Length==2&&args[1]=="--allow-wallpaper")return McpServer.Run(true);
   Console.Error.WriteLine("用法：ABoxCmd --mcp [--allow-wallpaper]");
   return CommandLine.ExitUsage;
  }
  return CommandLine.Run(args,Console.Out,Console.Error);
 }
}
}
