using System;
using System.Linq;

namespace AWall {
public partial class MainWindow {
 AiActions BuildAiActions(){
  var ai=new AiActions(action=>Dispatcher.Invoke(new Action(delegate{
   if(boxStopped||exiting||updateState=="updating")throw new InvalidOperationException("程序正在退出或更新。");
   action();
  })));
  RegisterAiPreferences(ai);
  RegisterAiWallpaper(ai);
  RegisterAiHardware(ai);
  RegisterAiOverlay(ai);
  RegisterAiScenes(ai);
  return ai;
 }

 void RegisterAiPreferences(AiActions ai){
  ai.Add("app_settings","查看应用设置","查询 ABox 主题、启动页、首页硬件读数、侧栏、开机自启、主板监控和更新订阅。",false,
   a=>CommandResult.Success("当前应用设置",new{
    theme=themeMode,start_page=LoadSetting("startPage")=="wallpaper"?"wallpaper":"home",home_metrics=showHomeMetrics,
    sidebar=navigationOptions.Keys.ToDictionary(id=>id,id=>PageEnabled(id)),
    autostart=Autostart.Enabled,monitor_installed=SensorInstallation.Installed,monitor_on_start=monitorSwitch.IsChecked==true,
    monitoring=SensorLink.Active,update_notifications=subscribed,update_state=updateState
   }));
  ai.Add("app_preferences","更改应用外观和首页","只更改提供的选项。theme 深色 dark、浅色 light、跟随系统 system。start_page 启动页面为首页 home 或壁纸 wallpaper。",true,a=>{
   if(a.Has("theme"))SetThemeMode(a.Get("theme"));
   if(a.Has("start_page"))SetStartPage(a.Get("start_page"));
   if(a.Has("home_metrics"))SetHomeMetrics(a.Flag("home_metrics",false));
   if((a.Has("theme")&&LoadThemeMode()!=a.Get("theme"))||
      (a.Has("start_page")&&LoadSetting("startPage")!=a.Get("start_page"))||
      (a.Has("home_metrics")&&LoadSetting("home.metrics")!=a.Get("home_metrics")))
    return CommandResult.Fail("有设置未保存，请检查本地配置。");
   return CommandResult.Success("已更新应用设置。",new{theme=themeMode,start_page=LoadSetting("startPage")??"home",home_metrics=showHomeMetrics});
  },"theme?:主题:light|dark|system","start_page?:启动页:home|wallpaper","home_metrics?:首页硬件读数:on|off");
  ai.Add("app_sidebar","调整侧栏入口","显示或隐藏指定侧栏入口。local 是本机分组，tools 是系统工具，automation 是自动化，ai 是 AI 助手。隐藏不停止功能。",true,a=>{
   string page=a.Get("page");bool show=a.Flag("visible",false);
   SetNavigation(page,show);
   return PageEnabled(page)==show?CommandResult.Success((show?"已显示":"已隐藏")+PageLabels[Array.IndexOf(PageIds,page)]+"入口。"):
    CommandResult.Fail("侧栏设置没有保存。");
  },"page:入口:"+String.Join("|",navigationOptions.Keys),"visible:显示:on|off");
  ai.Add("app_autostart","更改开机自启","设置登录 Windows 后是否自动在托盘启动 ABox。",true,
   a=>commands.Execute("autostart.set",a),"on:登录时启动 ABox:on|off");
  ai.Add("sensor_autostart","更改主板自动监控","设置随 ABox 启动的只读主板监控。服务需已安装，调速期间不能修改。",true,a=>{
   bool on=a.Flag("on",false);
   SetMonitorStartup(on,allowInstall:false);
   return monitorSwitch.IsChecked==on?CommandResult.Success(on?"已开启主板自动监控。":"已关闭主板自动监控。"):
    CommandResult.Fail("主板监控设置未生效。");
  },"on:启动时监控主板:on|off").Preview=a=>{
   if(FanInUse||sensorSetupBusy)throw new InvalidOperationException("当前正在调速或配置服务，请稍后再试。");
   if(a.Flag("on",false)&&!SensorInstallation.Installed)throw new InvalidOperationException("请先到设置中手动授权安装只读监控服务。");
   return a.Flag("on",false)?"将连接已安装的只读服务。":"将停止只读监控并保留服务。";
  };
  ai.Add("update_subscribe","更改更新通知","开启或关闭 ABox 更新通知，开启后每 30 分钟检查 GitHub，不自动安装。",true,a=>{
   if(!AppUpdate.CanInstall)return CommandResult.Fail("仅桌面版支持更新通知。");
   SetUpdateSubscription(a.Flag("on",false));
   return LoadSetting("update.subscribe")==a.Get("on")?CommandResult.Success(subscribed?"已订阅更新通知。":"已关闭更新通知。"):
    CommandResult.Fail("更新设置未保存。");
  },"on:定期检查更新:on|off");
  ai.Add("app_update_check","联网检查 ABox 更新","查询 GitHub 上的 ABox 更新，不安装。",true,
   a=>commands.Execute("app.update.check"));
  ai.Add("app_page","打开 ABox 页面","进入指定页面。local 本机，hardware 硬件，fans 风扇，lighting 灯光，diagnostics 诊断，automation 自动化。",true,
   a=>commands.Execute("app.page",a),"name:页面:"+String.Join("|",PageIds.Concat(LocalIds)));
  ai.Add("diagnostics_open","打开设备诊断","打开指定诊断详情，不发起测试。F03 游戏记录和监控浮窗，F04 磁盘健康，F05 空间占用，F09 显示器。",true,
   a=>commands.Execute("diagnostics.open",a),"id:诊断项目:F01|F02|F03|F04|F05|F06|F07|F08|F09|F10|F13|F14|F15");
  ai.Add("tool_open","打开系统工具","仅限任务管理器、资源监视器、启动应用、声音、显示器、电源、存储、系统信息。",true,
   a=>commands.Execute("tool.open",a),"name:工具:"+String.Join("|",SystemTools))
   .Preview=a=>SystemLabels[Array.IndexOf(SystemTools,a.Get("name"))];
 }
}
}
