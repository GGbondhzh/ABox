# ABox 架构

ABox 是 Windows 桌面工具箱。首页连接壁纸、硬件监控、灯光、风扇、系统工具和自动化。原 AWall 的壁纸引擎继续负责 MP4、PKG 场景、HTML、静态图片、多屏轮播与锁屏快照。项目沿用 `AWall` 命名空间、数据目录和进程间通信标识，已有设置、素材库、快捷方式和脚本可继续使用。历史桌面美化方案见 [桌面美化任务](tasks/desktop.md)。

## 1. 能静则静：三档呈现

开销主要来自“画面怎么渲染”，宿主按内容变化频率选择最便宜的呈现方式（`PresentPolicy.Choose`，定义在 `Features/Wallpaper/WebPresent.cs`）：

| 素材 | 呈现方式 `PresentRoute` | 空闲开销 |
|---|---|---|
| 图片（`library/wallpapers/image/`，jpg / jpeg / png / bmp） | `SystemWallpaper` 通过 `IDesktopWallpaper` 设成 Windows 系统壁纸，ABox 不参与渲染 | ≈ 0 |
| HTML，`<head>` 写 `<meta name="awall-present" content="interval=300">` 或 `content="static"` | `SnapshotToSystemWallpaper`：离屏渲染 PNG 设为系统壁纸并释放渲染器（最短间隔 60 秒） | 仅更新时 |
| 其他 HTML、MP4、PKG | `LiveWindow`：WorkerW 下的纯 Win32 桌面窗口 + 暂停 / 遮挡挂起 / 降帧策略 | 持续占用 |

规则：
- **每块屏单独选档**：实时屏走播放器流程，静态 / 快照屏由 Windows 绘制。
- **切换（`WallpaperService.Transition`）**：每屏播放器原地复用，`Player.Load` 只换内容（MP4 在同一个 Media Foundation 引擎上换源，网页 / PKG 在同一个 WebView 里换页或发 `load` 消息）。开始时用 `PrintWindow` 冻结当前画面（约 20 ms，连同桌面图标）作为 `HostWindow` 分层遮罩，随即开始加载；120 ms 内没就绪就把目标封面柔化后淡入（200 ms），全部真实首帧就绪后遮罩淡出（260 ms，按 DWM 帧节拍）。任一屏失败则在遮罩下整体回滚；连续切换只执行最后一次。
- **快照**：离屏播放器按显示器像素大小渲染，截 PNG 存到 `%LOCALAPPDATA%\AWall\snapshots\`（每屏只保留当前一张），暂停、锁屏、全屏遮挡或锁屏遮罩显示时不刷新。
- **零常驻待命浏览器**：不再在后台预启动空闲 PKG Standby 浏览器进程树；空闲、静态图与原生 MP4 场景均保持 0 个 `msedgewebview2` 进程。
- **原生低开销渲染管线**：
  - **主进程瘦身**：启用 Per-Monitor V2 DPI 感知，管理界面 WPF 采用 `RenderMode.SoftwareOnly`，避免在主进程加载 150–350 MB 独立显卡 D3D9 驱动堆；隐藏到托盘后释放预览图与缩略图缓存并修剪工作集。
  - **纯 Win32 宿主**：播放器、切换遮罩与 `IdleOverlay` 共用一个纯 Win32 窗口类 `HostWindow`（物理像素精确布局，无 WPF 全屏 MIL 渲染目标与 DPI 过分配）。
  - **MP4 默认原生硬解**：`MfVideoPlayer` 通过 Windows 原生 Media Foundation (`IMFMediaEngine`) + 共享 `ID3D11Device` / DXGI SwapChain 直接硬解呈递（0 额外进程、0 外部体积；单一渲染线程按 DWM 帧节拍等待新帧，暂停时休眠），遇缺少系统解码器的编码自动回退 WebView2，全部 MP4 停止后延迟回收 D3D11 设备。
  - **WebView2 共享环境 + PKG 按需流式读取**：多屏与切换共享单一精简 `CoreWebView2Environment`（共用 Browser / GPU / Network 进程）。环境按槽位独立计引用（`Player.EnvSlot`）：在已有 WebView 存活的环境里新建控制器会间歇性返回 `0x8007139F`（ERROR_INVALID_STATE，根因未明），此时作废该环境，在另一个 `WebView2\shared-N` 目录新建环境重试一次；作废的环境在最后一个播放器释放后回收。共享环境启用 `MemoryUsageTargetLevel.Low`、`IsMuted = true` 与遮挡后延迟 `TrySuspendAsync()`；PKG 通过 `PkgArchive` 头部索引按需流式读取（通过 `pkg.awall.localhost` 路由；虚拟主机用 `.localhost`：`.local` 会先走 mDNS 解析，每次打开页面卡 2 秒；`.example` 等其他名字会走 DNS / 代理查询，开着代理时 PKG 加载慢好几秒）并关闭整包 `SharedBuffer` / `sceneCache` 常驻，后处理档位由 `settings.ini` 的 `pkgQuality`（`high` 默认 / `medium` / `low` / `off`，对应 WebWallGL `postProcessing` 的 1.0 / 0.7 / 0.4 倍分辨率或关闭）决定，随 `load` 消息传给场景页；2560×1600 下 6 个最大 PKG 平均私有内存 high 约 947MB、medium 约 713MB。

## 2. 桌面锁屏遮罩（`Features/Wallpaper/IdleOverlay.cs`）

- 电脑闲置达到设定时间（默认 5 分钟，可选 1 / 3 / 5 / 10 / 15 / 30 分钟，支持 `overlay.set minutes=1..1440`）后，在每块显示器上创建无边框置顶全屏遮罩窗口，用当前壁纸盖住整个屏幕。
- **默认关闭**，通过主界面开关、托盘菜单或 `overlay.set on=on|off` 控制，持久化在 `settings.ini`（`idleOverlay` / `idleOverlayMinutes`）。
- 静态图片 / 快照屏直接用 WPF `Image` 显示，动态壁纸先在屏外预加载首帧就绪后再置顶显示，避免黑屏闪烁。
- 遮罩显示期间，通过 `WallpaperService.SetOverlayActive(true)` 自动暂停底层桌面播放器并延后轮播，避免双份解码开销。
- 通过 `GetLastInputInfo` 监测键鼠闲置，动态拉长轮询间隔（活跃时最长每 15 秒仅做一次轻量查询），并在接近阈值时检查 XInput 手柄状态；达到阈值后再核对是否处于独占全屏（`SHQueryUserNotificationState`）、无边框全屏（`ForegroundCoversAnyScreen`）或播放视频保持屏幕常亮（`CallNtPowerInformation(SystemExecutionState)` 的 `ES_DISPLAY_REQUIRED`）——因此看视频（含窗口播放）和玩游戏均不弹出，纯音频播放仍可正常弹出。
- 遮罩弹出后，任意按键、鼠标点击、滚轮或 ≥ 8 像素的鼠标移动立即关闭遮罩并恢复底层壁纸；系统锁屏或显示器拓扑变化时自动关闭。

## 3. 桌面图标显隐（`Platform/DesktopIcons.cs`）

- 仅对资源管理器的 `SysListView32` 调用 `ShowWindow`，不接管图标绘制。
- 隐藏时写 `%LOCALAPPDATA%\AWall\icons-hidden.flag`；退出 ABox、Explorer 重启或异常退出后再次启动时都会恢复。
- 启动时还会执行旧版遗留清理：`Taskbar.RecoverAfterCrash()` 和 `ExplorerMenu.Cleanup()`。

## 4. 代码分层

```
App ──► UI ──► Features ──► Render / Platform ──► Core
         └───────────────► Core
```

依赖只能从左往右：上层可以用下层，下层不知道上层存在。

| 层 | 目录 | 负责 | 不允许 |
|---|---|---|---|
| App | `src/App` | 进程入口、单实例、路径、对外命令入口（`Program`、`AppPaths`、`CommandPipe`、`AWall.manifest`）。`src/Cli` 是单独编译的 `ABoxCmd.exe` 入口 | 业务逻辑 |
| Core | `src/Core` | 纯数据与规则：素材模型与扫描（`Item`、`LibraryScanner`、`WeImport`）、设置（`AppSettings`）、布局模型（`SavedLayout`）、命令总线（`CommandBus`）、安全轮转日志（`AppLog`） | 引用 UI、Render、Platform；调用 Windows 窗口 API |
| Platform | `src/Platform` | Windows 相关能力：桌面宿主挂载（`DesktopHost`）、图标显隐（`DesktopIcons`）、Win32 声明（`Native`）、系统壁纸（`SystemWallpaper`）、开机启动（`Autostart`）、锁屏（`LockScreen` + `Set-LockImage.ps1`）、系统静态背景截图（`StartupBackdrop`） | 引用 UI |
| Render | `src/Render` | 产生像素：纯 Win32 宿主 / 切换遮罩 / 锁屏遮罩窗口（`HostWindow`）、原生硬解视频（`MfVideoPlayer`）、PKG 按需流式索引（`PkgArchive`）、每屏播放器（`Player`：原地换内容，内含 WebView2 场景宿主与 `scene/` 页面）、CDN 缓存（`WebCdn`） | 引用 UI |
| Features | `src/Features/Wallpaper` | 壁纸播放控制器（`WallpaperService`：每屏计划、原地切换、冻结画面遮罩、封面预览与回滚、按屏暂停与遮挡挂起规则、电源/会话恢复、按需指针转发、轮播、静态/快照呈现、布局保存）、闲置锁屏遮罩（`IdleOverlay`）、HTML 参数与呈现声明（`WebProperties`、`WebPresent`） | 引用 UI |
| Platform | `src/Platform/Hardware`、`Lighting`、`Fans` | 系统与显卡传感器、HID 灯控端口、主板遥测和风扇助手通信 | 引用 UI |
| Features | `src/Features/Hardware`、`Lighting`、`Fans`、`Automation` | 共享采样、灯光会话、风扇曲线、场景配置及其校验 | 引用 UI |
| Features | `src/Features/LocalAI` | Basalt 配置、服务生命周期、MiniSkydive 启动和本地流式对话。进程归属由 `src/Platform/LocalAiRuntimeJob.cs` 校验 | 引用 UI、运行模型给出的任意命令 |
| Services | `src/Services` | `ABox.Sensors.exe` 只采集传感器。`ABox.Service.exe` 只运行一次风扇控制会话，复用 `FanCurve` | 依赖 WPF 主窗口、开放通用硬件写入命令 |
| UI | `src/UI` | 展示和转发：主窗口（按关注点拆成 partial）、托盘、主题、参数窗口、导入窗口 | 自己实现业务规则；绕过命令表 |
| Diagnostics | `src/Diagnostics` | 自检和性能测量（`PerfProbe`、`MainWindow.SelfTest`） | 被正式功能依赖 |

### 规则

- **命令优先**：新功能先在命令表里注册，按钮和托盘复用命令。`MainWindow.Commands.cs` 通过 `RegisterBoxCommands` 调用各页面的注册方法。灯控与风扇的首次验证只能在界面完成，命令行不能开启控制或跳过验证。
- **界面只订阅状态**：`WallpaperService` 与 `IdleOverlay` 不认识主窗口，通过事件通知界面更新。
- 编译器是 .NET Framework 4.x 自带的 C# 5：不能用字符串插值、`?.`、`nameof`、表达式体成员、`out var`。
- 只编译 `src/<层>/` 下的文件，放在 `src/` 顶层的 `.cs` 不参与编译。`build.ps1` 分别构建窗口程序、命令行工具、传感器助手和风扇助手。

### 首页和后台任务

`MainWindow.Box.cs` 维护侧栏与页面缓存，首页和其他工具页首次打开时创建。启动页使用 `startPage` 设置，关闭首页读数会将 `home.metrics` 设为 `off`。导航显示偏好保存在 `nav.<页面名>`。旧配置未设置 `nav.local` 时，原三个入口只要有一个可见就显示“本机”。

`MainWindow.Local.cs` 为“本机”提供固定的分段工具栏。侧栏和托盘通过 `local` 进入本次运行中上一次查看的分区，默认 `hardware`。也可直接选择 `hardware`、`lighting`、`fans`、`diagnostics`。四个分区各自缓存视图和滚动位置，`activePage` 始终记录实际显示的分区，便于从设置返回和按需采样。主板监控入口集中在“设置 → 启动与监控”。设置可见时订阅 `SensorLink.StateChanged`，在连接、首次读数、失败或停止时更新状态。

窗口隐藏、最小化或切走页面时，`RefreshPageActivity` 停止无关的页面采样并释放首页封面。壁纸播放、已启用的灯光联动和风扇保护各自管理生命周期。正常退出时 `ShutdownBox` 依次请求释放风扇、停止自动化、恢复灯光并取消监控订阅。

### 诊断目录与数据边界

`MainWindow.Diagnostics.cs` 缓存目录，每次进入详情页新建 `DiagnosticPage`。通过 `OnLeave` 释放事件订阅、输入、计时器、目录监听和后台任务，离开详情后回到目录。`GameRecorder` 独立订阅 `HardwareSampler`，每 2 秒请求一次数据。以进程创建时间与 PID 确认身份，按单调时间计算相邻有效点的梯形积分，超过 4 秒的区间不计入均值。日志没有结束行时标记为进行中或意外中断。

`src/Features/Diagnostics/Sources.json` 是静态版本资料，由 `build.ps1` 内嵌为 `ABox.Sources.json`。编号 F01–F10、F13–F15 关联具体文件，每条记录保留相对路径、独立文件版本和产品版本、架构、长度及完整 SHA-256。编号不能代替完整哈希。新增参考版本时保留旧样本和证据归属，先核实指纹、字段和验收条件。资料中的相对路径只供查看。产品不读取开发机调研目录，不分发对应工具。

设备配置由 `DeviceSnapshot` 以允许公开的规格生成文本和 PNG，本地快照另含字段来源与时间、设备标识摘要。文件索引按所选根目录建立，先监听再扫描，积压事件按最终路径重放，日志游标只在会话内有效。进程消耗按 PID 和创建时间去重，WebView2 只统计播放器持有的环境。视频设备声明能力和播放器呈现统计分开处理。

工具和测试历史以单独 JSON 文件保存。测试报告导入限制为 8 MiB，XML 禁用 DTD 和外部实体。DiskSpd 比较要求相同引擎指纹、目标文件和完整配置。工具路径、游戏日志、快捷方式参数和导入结果不经来源查询命令返回。

F04 从硬件监控和诊断目录进入同一页。打开、刷新或设备变化时，在后台按物理盘读取一次。切盘、切换进制只使用本次结果。按卷区段映射盘符，采集后重新核对设备身份，丢弃已更换设备的读数。序列号只在详情页按需显示，不写入硬件采样、配置单或复制文本。

- NVMe 读取 [02h 健康页](https://learn.microsoft.com/en-us/windows/win32/api/nvme/ns-nvme-nvme_health_info_log)和控制器标识，按无符号 128 位保留计数。读写量每单位 512,000 B，零视为未报告。传输模式按直属 PCI 控制器的当前与最大链路显示。
- 参照 [CrystalDiskInfo 9.7.2 的健康判断](https://github.com/hiyohiyo/CrystalDiskInfo/blob/86813a9c111af5563cce50a4f2ef06959ea622c7/AtaSmart.cpp#L12298-L12339)，关键警告非零或备用空间低于阈值时显示异常。备用空间到达有效阈值（1%–99%）或估算剩余寿命不高于 10% 时显示警告。剩余寿命最低显示 0%，已用寿命保留原值。
- 直连 ATA / SATA 使用 Windows 故障预测接口。通过校验的属性按 ID 关联同一设备的 WMI 阈值。厂商私有计数保留原值。无有效健康数据时保留可用的设备信息、温度和失败原因。

F05 的 `SpaceBrowser` 参考 [SpaceSniffer 的矩形图与筛选交互](https://www.uderzo.it/main_products/space_sniffer/)。后台用 `DirectoryWalk` 枚举目录并跳过重解析点，按卷序列号和文件 ID 去除硬链接重复分配的空间。逻辑长度按路径保留。分配空间或文件标识不可得时标记估算。整盘已用空间与文件统计的差额单独列为未归类，可能包含文件系统开销、不可读项和扫描期间的变化。

扫描时只把限定层数和节点数量的预览送回界面。完成后，`SpaceFilter` 在内存中筛选，`SpaceMap` 缓存多层矩形图并从内层向外命中。灰色合并项只用于绘图，明细保留每个文件。可选的目录监听合并变化，距上次扫描结束至少 15 秒才重新扫描。离开页面会取消任务并释放监听。仅主动比对相同内容时读取文件正文。

F07 在 F04 磁盘健康页内以浮窗显示，优先匹配所选物理盘的盘符。关闭浮窗时取消正在执行的测速，保留健康页的选盘状态。F07 的 `DiskBenchmark` 参考 [CrystalDiskMark 的默认与 NVMe 配置](https://github.com/hiyohiyo/CrystalDiskMark/blob/bf00fa6c3b82e75a58e8cfc7cb043f76853aa28c/DiskMarkDlg.cpp#L377-L411)。只允许从界面选择本地卷并确认。`DiskBenchFile` 在创建前核对卷 GUID、盘符、容量和可用空间，保留 256 MiB 余量。新目录与文件使用关闭时删除的句柄。写满文件后，按线程重新打开同一个文件对象，使用 4 KiB 对齐缓冲区、[无缓存 I/O](https://learn.microsoft.com/en-us/windows/win32/fileio/file-buffering)和独立完成端口维持队列深度。取消后先收回在途请求，再释放缓冲区。

每项先预热一次，实测按计时窗口内完成的请求计算吞吐、IOPS 和平均延迟。表格取吞吐最高的整轮，档案保留逐轮结果，按引擎、卷、负载和计时条件对比。外部 DiskSpd 报告单独比较，只读取所选文件。`app.update.status` 的 `benchmarking` 标志在清理完毕后解除。测速期间阻止更新重启，退出时先请求取消。

### 桌面安装和更新

`build.ps1` 将构建时的 Git HEAD 写到 `ABox.revision`，启动后由 `AppUpdate` 缓存。比较基准始终是该程序副本的提交号，即使工作区已经拉到新版本，也能提示更新。设置页按需异步检查，十分钟内自动去重。检查和安装互斥，手动检查允许立即刷新。

1. `Sync-ABoxSource.ps1` 核对仓库根目录和 origin，只拉取官方仓库的 main。检查返回提交数量与最多五个摘要。安装时重新确认用户查看过的目标 SHA、本地 main 及工作区状态，只允许快进。
2. `Package-ABox.ps1` 独立编译 x64 包并逐项核对文件哈希。安装脚本先暂存到 `research/abox-deploy/<任务号>/`，检查提交号、必需文件、传感器助手及其依赖。构建失败保留正在运行的版本。
3. 用户点“更新并重启”后，`Install-ABoxUpdate.ps1` 在安装目录外等待原进程退出。应用与安装脚本核对目标、进程和就绪信号后交接。原版保留在 `previous/`，新版替换到原路径。新版无法启动或在三秒内退出时，尝试恢复并重启旧程序。源码、用户配置及素材不会随程序回滚。

### 硬件采样

首页与硬件页可见时，每 2 秒向 `HardwareSampler` 请求一个快照。风扇页也能请求同一份数据。采样器合并并发请求，后台同一时间只读取一次，最近 1 秒有新结果时复用缓存。连续采样的最近 31 个快照只驻留内存，间隔超过 8 秒后重新积累。离开所有相关页面后，按需的命令查询仍可触发一次采样。

进入硬件监控时，`DeviceInventory` 在后台补充物理核心数、板厂、系统版本、内存条规格、活动显示器和音频及网络设备。一分钟内再次进入复用缓存。显示器按活动接口匹配 EDID 名称及当前分辨率和刷新率。`DeviceConfiguration` 合并快照中的处理器、主板、显卡和物理盘信息，生成界面与复制文本共用的分组配置单。配置单不包含设备标识符、序列号或实时读数。首页、命令查询与定时采样不触发额外枚举。

| 数据 | 来源与解释 |
|---|---|
| CPU、内存 | `GetSystemTimes` 两次计数之差计算整体处理器繁忙比例。`GlobalMemoryStatusEx` 返回 Windows 可用的物理内存总量和剩余量。 |
| 显卡 | DXGI 按 LUID 枚举，按可核实的 PCI 位置关联 WMI 驱动，无法确认时分列。系统目录下可用的 NVIDIA NVML 提供负载、温度、功耗、显存及各风扇通道的驱动报告值。RPM 和百分比分别读取，不能由百分比推算实转，也不能用驱动值排除物理堵转。 |
| 硬盘 | WMI 枚举物理盘。`IOCTL_STORAGE_QUERY_PROPERTY` 查询 `StorageDeviceTemperatureProperty`，每盘取首个有效温度。首页展示可读磁盘中的最高温。硬件监控页加载设备时，`DeviceInventory` 通过 `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` 将固定卷盘符映射到物理盘编号。界面用每次采样的总容量和可用空间更新各盘符的进度条。跨盘卷、映射不明或容量无效时省略进度条。盘符和用量不写入复制文本或导出文件。 |
| 主板、处理器温度、转速 | `BoardTelemetry` 优先使用当前风扇会话，其次是用户启用的只读助手，默认只查询已有 LibreHardwareMonitor（LHM）WMI 数据。 |

缺少传感器、驱动不支持或读数过期时，数值在界面显示为 `—`，JSON 中为 `null`。有效的 0 RPM 会按零显示。首页的 GPU 使用率取首张可读显卡，逐卡数据见 `hardware.status`。

### 内存厂商与主时序

F02 和配置单共用 `MemorySpecs`。保留 Windows 报告的厂商名，遇到缺失或编码时，按插槽、Bank 和料号唯一关联 [SMBIOS Type 17](https://www.dmtf.org/sites/default/files/standards/documents/DSP0134_3.8.0.pdf#page=106) 的模组厂商 ID，解码常见 JEP106 编码。不会把同料号的不同插槽按返回顺序关联。参考时序按 DDR 类型、容量及完整料号匹配，当前收录[光威 24 GiB 6400 和 6800 两款](https://pakt.cc/files/KITS_4.00_2026_RU.pdf#page=110)。厂商冲突时略过，保留独立的固件速率与配置速率。

“读取当前时序”仅在本机已有匹配的 AMD Ryzen Master SDK 3.0.0.3620 和运行中的 V29 驱动时提供。点击后，临时助手 `ABox.Sensors.exe --memory-timings` 经 UAC 授权，校验固定安装路径下 CLI 和两个 DLL 的哈希，调用四项只读查询。读取不完整时不推算。本次会话最近一次成功读取的主时序也显示在硬件监控的内存摘要中，不写入配置快照。主板服务、定时采样和自动刷新均不执行 CLI。

### 只读传感器助手

登录自启沿用当前用户 Run 键中的 `AWall` 兼容项，启动参数为 `--autostart`。桌面版会修复同一源码目录里的旧入口。手动和登录启动共用一次 `MainWindow.Startup`。已安装当前账户的只读服务且 `sensors.auto` 未设为 `off` 时，启动后调用 `SensorLink.StartService()`，自动恢复风扇调速时延后到释放控制之后。从托盘唤回或切换分区不会再次触发自动连接。关闭自动监控开关或退出 ABox 可结束监控。测试、命令查询和普通启动不会发起 UAC。

首次启用时，`ABox.SensorSetup.exe` 经 UAC 授权，将内嵌的 `ABox.Sensors.exe` 和逐一核对过的 16 个依赖复制到 `%ProgramFiles%\ABox Sensors`。安装和卸载需使用同一个本机管理员账户。该目录由管理员和 SYSTEM 管理。安装器使用 [CreateService](https://learn.microsoft.com/windows/win32/api/winsvc/nf-winsvc-createservicew) 注册手动启动的 `ABoxSensors`，以 LocalSystem 单独运行，固定程序路径和所有者 SID。普通权限的该用户只有[启动及查询状态权限](https://learn.microsoft.com/windows/win32/services/service-security-and-access-rights)。升级桌面版保留已安装服务，如需更新服务请在设置中卸载并重新开启监控。

每次连接使用随机 GUID 命名的本地管道，拒绝网络访问。服务通过启动参数接收 GUID，核对 ABox 进程名、交互会话和所有者 SID。主程序用 [QueryServiceStatusEx](https://learn.microsoft.com/windows/win32/api/winsvc/nf-winsvc-queryservicestatusex) 核对正在运行的服务 PID。只有单字节采样信号可触发读取，响应仅包含测量值或错误。没有前台请求时，服务连接约每 4 秒读取一次主板。断开、进程退出或 45 秒未收到请求时，服务关闭 LHM 并停止。连接失败不会自动提升权限或重试。服务不接收调速指令。

手动连接或冷启动传入 `--connect-sensors` 时优先使用已安装服务。没有服务时，保留原有的单次 UAC 临时助手路径，按需要求采样，不在托盘持续轮询。

`tools/Restore-Lhm.ps1` 按 `src/Services/lhm.lock` 中的版本和摘要还原 16 个 .NET Framework 程序集。两个助手都内嵌同一份清单，加载前逐一核对。只读助手选用 [HAWK](https://github.com/Blacktempel/BlackSharp.Driver)，仅打开 CPU 与主板组。普通 WMI 读取不启动驱动。

`SensorPacket` 对 AMD 优先取 `Core (Tctl/Tdie)`，其次为 Tdie、Package 和 Tctl，缺失时使用主板 CPU Core 并标明来源。NCT6687DR 的 System 通道报告主板温度。原始通道名、RPM、占空比和来源可从 `hardware.status` 的 `BoardSensors` 或 `fan.status` 的 `sensors` 查看。温度和转速不能识别实体接线。

### 硬件控制的启用与恢复

`ControlBoard` 从 SMBIOS 注册表信息识别主板厂商、产品和版本，启用前用 WMI 复核。微星、华硕、技嘉各自选择本品牌的 HID 设备和风扇接口表。灯控与风扇独立检查，匹配失败时不尝试其他品牌。未知主板不扫描灯控设备、不读取或保存控制设置。

`settings.ini` 中微星沿用 `control.light` 和 `control.fan`，华硕和技嘉风扇分别使用 `control.fan.asus` 和 `control.fan.gigabyte`。华硕和技嘉灯控分别使用 `control.light.asus.usb` 和 `control.light.gigabyte.usb`。人工确认绑定厂商、产品和主板版本，灯控还绑定控制方式和灯区数量，兼容旧版带提交号的确认记录。首次测试成功后，用户需在 30 秒内确认实体变化。测试期间阻止干扰测试的命令、其他服务配置和更新。手动停用清除自动恢复意愿，正常退出只释放硬件。配置损坏或控制无法启动时不反复重试。

### 灯光会话

`MsiLightPort` 从微星主板产品名提取 `MS-xxxx` 板号，核对 HID 序列号前缀。MS-7E92 仍限 `MAG B850M MORTAR MAX WIFI` 主板版本 `2.0`。`0DB0:0076` 是多个控制器共用的 USB 标识，还需匹配唯一接口、HID 描述符和有效的 `0x50` 报告。控制器的最大特征报告为 761 字节，其中 `0x50` 的有效长度为 290 字节。

`LightingSession` 每次启用时记录原灯效。首次验证让所选灯光先变蓝，再变橙。自动恢复时将各接口最后应用的参数合并到新读取的报告，一次发送。预览和锁屏暂时关灯不会覆盖已保存的灯效。应用前重新读取当前报告，发现其他程序已修改就拒绝覆盖。只修改所选接口的临时设置，关闭持久化标志，保留其他字段。用户可选择主屏壁纸切换时取色一次，或 Windows 锁屏时关灯、解锁时恢复。手动设置会停止跟随壁纸。正常退出时尝试恢复，恢复失败时可选“仅释放”保留当前灯效。控制器接受报告并不能证明灯具已连接或实体颜色正确。

写入时排除其他写入句柄，检查持久化标志。`LightHid` 按主板品牌筛选设备标识和厂商灯控进程。OpenRGB 和 SignalRGB 对三家主板都会触发冲突保护。每次发送后核对完整 290 字节报告，回读未确认时暂停继续写入，恢复时只接受原始状态或本次已知状态。独立验证脚本在整个短时测试期间保留写入句柄，在 `finally` 中尝试恢复并再次核对。

华硕与技嘉直控共用 `UsbLightSession`，不调用厂商服务。页面检测仅按主板、USB 标识和 HID 描述符筛选唯一接口。用户开始测试或恢复已确认的会话后，`UsbLightPort` 排除其他写入者并再次检查描述符，随后查询控制器。握手失败时不发送灯效。控制期间持有句柄，通信中断后停止写入。锁屏时只关闭本次已经控制的灯区。没有可靠的原灯效快照，取消、停用和退出只释放设备，灯光可能保持最后一次设置。

| 主板 | 候选 USB 标识 | 识别与控制 |
| --- | --- | --- |
| 华硕 Aura | `0B05:19AF`、`0B05:1939`、`0B05:18F3` | 65 字节 `0xEC` 输入和输出报告。查询固件、配置与[实际通道表](https://github.com/CalcProgrammer1/OpenRGB/blob/master/Controllers/AsusAuraUSBController/AsusAuraUSBController/AsusAuraMainboardController.cpp)。按通道类型选效果，按固定灯位与 ARGB 偏移写颜色。支持最多三路 ARGB，总颜色槽不超过 16 个。缺表或布局无法识别时拒绝输出。 |
| 技嘉 RGB Fusion | `048D:5702`、`048D:8297` | 筛选 `FF89:CC` 灯控集合和 64 字节 `0xCC` 特征报告。核对控制器型号与技嘉标识后使用[八区效果报文](https://github.com/liquidctl/liquidctl/blob/main/liquidctl/driver/rgb_fusion2.py)，仅提交所选灯区的掩码。 |

以上为代码适配范围，未实机验证。REA 静态分析使用华硕主板 HAL 和旧版技嘉 RGB Fusion SDK。报文字段另参考公开实现。仅设置正常运行时的灯效，不写关机配置、固件或保存开关。已有厂商设置可能阻止灯效生效，不能用传输成功代替观察实际灯光。


### 风扇会话

`FanCurve` 按 35、55、70、85 °C 四个点插值。四种模式共用整组启停。静音、均衡、性能按 CPU、水泵、系统风扇选取固定曲线。只有自定义可以编辑数值、拖动曲线点或选择单个接口。点选只限定编辑范围，切换模式清除选择。接线类型仅在自定义停用时可改。相同设备类型和曲线合并显示。自定义曲线按通道保存，旧版单路预设按原数值读入自定义。微星可从旧版 `fan-curve.ini` 读取初值。

首次手动启用时，`ABox.FanSetup.exe` 经当前本机管理员账户授权，在 `%ProgramFiles%\ABox Fans` 安装内嵌的 `ABox.Service.exe` 和校验过的依赖，注册按需启动的 `ABoxFans`。这与只读的 `ABoxSensors` 分开编译、安装和卸载。服务配置绑定账户，受保护的 `channels.ini` 绑定主板、程序目录和允许的逻辑通道。更换授权范围时只在服务已停止时原子替换此文件。主程序通过 SCM 核对连接进程，服务通过随机本地管道核对交互会话、账户、进程名、目录和请求范围。服务一次只运行一组调速，退出或断开时交还控制。

`FanSettings` 在同一主板上保留旧版记录的启用状态和确认范围。只有 `Enabled` 为真且 `ResumeMask` 每一路都已确认、角色匹配并允许控制时，启动才恢复该组。水泵和混合接口沿用已确认的用途，更换用途清除相应的确认。启动过程不打开验证窗口或请求 UAC。未安装风扇服务时，旧版已启用的记录仅在 ABox 已有管理员权限时可调用同目录的一次性助手。普通权限下需手动完成一次服务授权。暂时失败时恢复监控，保留用户的启用选择。

调速服务按程序集版本检查兼容性。旧版服务不会自动启动或升级。用户在设置中授权更新后，安装器以 `--update` 核对已停止的服务、账户、主板、目录、接线授权、文件权限和依赖，原子替换服务程序，保留 `ABox.Service.exe.previous` 和原 `channels.ini`。仍处于启用状态时，程序随后自动尝试接管。

调速前暂停 ABox 的只读助手并等待退出。确认消息包含每路逻辑通道及校验过的四点曲线。助手重新选表，拒绝未知通道、重复输出、混合接口的双重角色或越界曲线。通过同一个 LHM 和 HAWK 会话控制多路，每秒采样一次所有控制器。先验证整组反馈，再按每路校准状态和独立下限写入。`FanSettings.Plan` 按当前主板和逻辑通道读取 `VerifiedChannels`，在已验证的通道编号前加 `R`。服务仍核对授权范围和反馈，第一帧直接按实测温度和曲线给出目标，水泵以接管前的转速检测异常下降。仅未验证的通道进入校准，全部就绪即发送 `RUN`。每次回传各路目标值、下限和整板读数。首次校准后还需人工确认实际转速变化。

界面仅在校准和必要的人工确认完成后允许更新运行中的曲线。主程序按本次接管的固定顺序发送 `CURVES`，只含各路的四点占空比。每次有效编辑唤醒管道写入线程，等待回执时只保留最新待发值。助手收到修改后提前采样，连续编辑的额外采样间隔至少 100 毫秒。核对数量、各路下限、单调性、全速点和设备反馈后，按当前温度直接应用变更曲线，整组写入成功才回传 `APPLIED`。无需重新校准。未修改的接口仍按正常周期降速。命令行和场景只能预览或停用。

心跳、周期采样与编辑分开计时。仅周期采样累计反馈偏差和读数冻结次数。CPU 温度及整组转速、占空比连续 60 次没有变化（全速温区 20 次）时退出。单路低于 250 RPM、必需读数缺失、写入失败或通信超时等异常仍会结束会话并尝试交还整组控制。

界面按 `SensorPacket.FanIds` 核对通道。仅微星 NCT6687DR 允许用已核实进程身份的旧版 ABox 监控服务按名称显示接口。其他来源和品牌缺少标识时只保留原始读数。助手按 `FanLayout` 复核控制器、CPU 温度、测速和 PWM 通道的标识与名称。

华硕根据[相同版本 LHM 的板型定义](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs)匹配以下 14 个产品名。新增适配尚未实机验证。按板型选择 CPU、机箱和 AIO 水泵接口，其他辅助通道只读。设置编号 1–4 表示机箱风扇 1–4，5、6 为 CPU 和水泵，7–9 表示机箱风扇 5–7。助手独立解析编号，管道不接受传感器索引。

| 控制器 | 华硕主板 |
| --- | --- |
| NCT6798D | ProArt B760-CREATOR D4、ROG MAXIMUS Z790 DARK HERO |
| NCT6799D | PRIME B650-PLUS |
| NCT6701D | PRIME X870-P、ROG STRIX X870E-E GAMING WIFI、ROG STRIX X870E-E GAMING WIFI7 R2、ROG STRIX X870-I GAMING WIFI、ROG CROSSHAIR X870E HERO、TUF GAMING X870-PRO WIFI7 W NEO |
| NCT6701D | ROG STRIX B850-A GAMING WIFI、TUF GAMING B850-BTF WIFI W、ROG STRIX B850-E GAMING WIFI、ROG STRIX B850-I GAMING WIFI、TUF GAMING B850M-PLUS II |

助手按主板厂商检测调速冲突。微星检查 MSI Center（`DCv2`），华硕检查 Fan Xpert 和 AsusFanControlService，技嘉检查 GCC、SIV、EasyTune 和 EasyTuneEngineService。三家都检查 FanControl 和独立 LHM。常驻 MSI 服务本身不能说明正在调速，助手每次采样检查冲突进程及占空比反馈。用户仍需关闭其他自动调速配置。CPU 和机箱风扇首次全速验证约 5 秒，自定义下限为 20%，接管前占空比只参与校准检查。水泵仅允许 90%–100%，校准时先全速，再降至 90% 验证转速响应，随后核对全速恢复。具体接线和温度条件见 [README](../README.md#主板温度和风扇转速)。

运行期间主板 CPU 温度达到 85 °C 时保持 100% 占空比。持续高温时仍检查转速和占空比反馈。降温后每次最多降低 5 个百分点。读数异常、心跳中断、主动停用或退出时，在 `finally` 中按相反顺序逐路交还曾尝试写入的接口。任一路恢复异常不影响其余接口的交还，也不会发送 `RELEASE`。

LHM [v0.9.6 的旧实现](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/v0.9.6/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/Nct677X.cs#L1193-L1279)会在 NCT6687DR 通道重写整条曲线，只保存一个原始值。针对该芯片，助手在打开设备之前检查[直接 PWM 实现](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/master/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/Nct677X.cs)的接口和通道映射字段，遇到旧实现或无法识别的库拒绝校准。结构校验不能代替实机验证。

助手首次调用写入前发送 `ARMED`。未尝试写入时可返回 `NOOP`。调用恢复函数后返回 `RELEASE`，对应 `release_requested`，仅说明已请求交还。缺失或乱序的结束反馈对应 `unconfirmed`。强制结束助手、硬件锁超时或底层驱动故障都可能阻止恢复，需核查实际转速和 BIOS 控制状态。

#### 微星风扇接口

用桌面 REA 对本机 MSI Center 的 `CC_Engine_x64.exe` 做静态分析。引擎按主板选择接口表，个别板号再按 PCB 主版本分支。`Table_7E92` 初始化水泵、系统风扇 1–4 和 EZ Conn，加上 CPU 共 7 项。引擎导出 `FanCounts` 时读取该表写入的计数，转速独立采样。部分表包含流量计。ABox 只统计风扇和水泵接口，不将 `W_FLOW` 计入总数。

[内置接口表](../src/Features/Fans/MsiFanLayout.cs)按 77 个板号和 5 个完整产品名匹配。7E41、7E42、7E57、7E77 按 PCB 主版本判断 EZ Conn，7E82 按版本选择两路或三路系统风扇。主程序和调速助手各自按 SMBIOS 选表，均不读取 MSI Center 文件或调用微星服务。7E92 沿用 MAG B850M MORTAR MAX WIFI 2.0 的型号和版本检查。未知板号及缺少必要版本时无控制表。更新接口表需要同时核对板型、版本和硬件库通道。

- NCT6687DR 按[固定版本 LHM 的映射](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs#L656-L737)读取 CPU、水泵、芯片组和 EZ Conn，索引分别为 0、1、2、3。SYS 1–6 用 10–15，7E48 的 SYS 7 用 9，7E21 的 SYS 7 只列名称。只列出板型实际定义的通道。例如 [X870E CARBON WIFI](https://www.msi.com/Motherboard/MPG-X870E-CARBON-WIFI/Specification) 有 5 路 SYS，[B850 TOMAHAWK MAX WIFI](https://www.msi.com/Motherboard/MAG-B850-TOMAHAWK-MAX-WIFI/Specification) 有 6 路。
- NCT6687D 用[另一套传感器映射](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs#L483-L650)。仅匹配明确的完整产品名。[B650M GAMING PLUS WIFI](https://www.msi.com/Motherboard/B650M-GAMING-PLUS-WIFI/Specification) 依照实物规格和 LHM 列出 3 路 SYS，同板号的其他产品不继承该表。[Z790 GODLIKE MAX](https://www.msi.com/Motherboard/MEG-Z790-GODLIKE-MAX/Specification) 按引擎和官方规格列出 CPU、两个水泵和七路系统风扇，排除硬件库额外列出的 EZ Conn。
- 传感器缺失时保留接口并显示“—”，读到零才显示 0 RPM。控制器不匹配时不绑定任何通道，禁止调速。EZ Conn、芯片组等辅助接口只读。硬件库未提供可靠对应关系的第二水泵、SYS_FANX1、MOS_FAN 只列名称。以上适配均未做实机验证。

#### 技嘉风扇接口

用桌面 REA 静态分析了 [GCC 26.12.14.01](https://download.gigabyte.com/FileList/Utility/GCC_26.12.14.01.zip) 中的 MBEasyTune 26.11.10.01。`Gigabyte.Engine.EnvironmentControl` 的风扇模块提供模式选择、校准与 PWM 换算，`Gigabyte.EnvironmentControl` 按芯片安排接口，并有独立的 `EnableSmartFanControl4Secondary` 入口。`EasyTuneEngineService` 初始化风扇控制与停转模块，技嘉主板上将它列为调速冲突进程。ABox 不调用这些组件，也不接管 [Smart Fan 6](https://download.gigabyte.com/FileList/Manual/mb_manual_intel700-X-bios_e.pdf#page=6) 的停转和直流调速功能。

支持下列 39 个产品名，含同板型的不同版本，仅完成代码适配和离线测试。按固定版本 LHM 的[主控接口表](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs#L1970-L2083)和[辅助接口表](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs#L3003-L3069)匹配。ABox 使用自己的四点曲线，不安装 GCC、技嘉服务或附加驱动包，不向 BIOS 保存配置。

| 主控 | 产品名 | 配置 |
| --- | --- | --- |
| IT8689E | B560M AORUS ELITE、B560M AORUS PRO、B560M AORUS PRO AX、B560I AORUS PRO AX、B650 EAGLE AX、X670 AORUS ELITE AX、X670E AORUS XTREME | CPU、SYS 1–3、CPU_OPT |
| IT8689E | B650I AX | CPU、SYS 1–2 |
| IT8689E | B650 AORUS ELITE、B650 AORUS ELITE AX、B650 AORUS ELITE V2、B650 AORUS ELITE AX V2、B650 AORUS ELITE AX ICE、B650 GAMING X AX、B650E AORUS ELITE AX ICE、B650M AORUS PRO、B650M AORUS PRO AX、B650M AORUS ELITE、B650M AORUS ELITE AX、Z790 GAMING X、Z790 GAMING X AX | CPU、SYS 1–3、SYS4/PUMP、CPU_OPT |
| IT8689E | Z690 GAMING X DDR4 | 同上，CPU_OPT 和 SYS4/PUMP 索引互换 |
| IT8689E | B660 DS3H DDR4、B660 DS3H DDR4-Y1、B660 DS3H AC DDR4、B660 DS3H AC DDR4-Y1、Z790 UD、Z790 UD AC、Z690 AORUS ULTRA | CPU、SYS 1–2、SYS3/PUMP、CPU_OPT |
| IT8689E | B660M DS3H AX DDR4 | CPU 温度索引 0，SYS 1–3 对应 2–4 |
| IT8689E + IT87952E | Z790 AORUS PRO X、Z790 AORUS PRO X WIFI7、Z690 AORUS PRO、Z690 AORUS MASTER | CPU、SYS 1–2、SYS3/PUMP、CPU_OPT，另接辅助芯片 |
| IT8696E + IT87952E | X870 AORUS ELITE WIFI7、X870 AORUS ELITE WIFI7 ICE、X870E AORUS PRO、X870E AORUS PRO ICE、X870E AORUS XTREME AI TOP | CPU、SYS 1–3、CPU_OPT，另接辅助芯片 |

辅助芯片的 SYS4、SYS5/PUMP、SYS6/PUMP 分别对应索引 2、0、1。温度始终取自主控，测速与控制按对应芯片和索引分别核对。设置编号 10、11 表示 SYS5、SYS6 的水泵模式，12、13 为 CPU_OPT 的风扇和水泵模式。混合接口按实际接线选择，相同接口同时选择两种用途时不接管。

如果 LHM [识别到技嘉辅助控制器](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/LpcIO.cs#L737-L753)，[设置 PWM](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/IT87XX.cs#L337-L340) 时可能暂停该芯片的自动调速，最后一个通道[交还时请求恢复](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/IT87XX.cs#L646-L649)。启用前提示同时留意其余接口。

[IT87XX 自动调速](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/c1b6a530f7f29ed8a9028639184ef9ddc02e038f/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/IT87XX.cs#L524-L549)可能返回空占空比。仅当接口与控制对象都存在、温度及转速有效时，允许首轮缺少该读数。下一轮反馈与首次指令的偏差必须在 2 个百分点内，否则尝试交还控制。该路径沿用相同的风扇和水泵下限。不将未知占空比显示为零或伪造采样值。

### 系统工具与自动化

- `MonitorControl` 按 Windows 设备名枚举物理显示器，每次操作重新获取并释放句柄。亮度按硬件范围换算为 0–100%，写入前查询范围，写后回读。显示器编号与壁纸页的屏幕位置编号相互独立，接线变化后应刷新并检查场景。参见 [Windows 显示器亮度接口](https://learn.microsoft.com/en-us/windows/win32/api/highlevelmonitorconfigurationapi/nf-highlevelmonitorconfigurationapi-setmonitorbrightness)。
- `MainWindow.Utilities.cs` 从本地文件选择或拖放开始异步 SHA-256 校验。命令行只能查看进度或取消。Windows 工具入口仅接受固定名称，使用系统目录程序和内置 `ms-settings` 地址。
- `SceneRule` 把场景保存到 `settings.ini` 的 `scene.<名称>` 字段中。每个场景只有枚举动作和经校验的参数，不运行脚本。损坏的单项回退到没有触发条件的默认值。按壁纸、桌面图标、灯光、风扇、亮度的顺序调用命令，失败时继续其他动作并汇总结果，不自动撤销已执行的动作。
- `SceneTriggers` 只在用户启用时绑定 `Ctrl+Alt+Shift+1..4`。仅配置每日时间时每 10 秒检查一次，配置前台应用后改为每 2 秒检测进程切换。未设置这些条件时不启用场景轮询。退出时释放热键。

## 5. 命令层

下列命令接受 `key=value` 参数。处理函数在 UI 线程运行，每次执行都记入 `%LOCALAPPDATA%\AWall\commands.log`。

| 命令 | 参数 | 说明 |
|---|---|---|
| `app.show` / `app.exit` / `app.commands` | | 打开窗口 / 退出 / 列出全部命令 |
| `app.update.check` / `app.update.status` | | 异步检查 GitHub main / 读取运行版本、检查结果和新提交摘要。更新并重启仅由设置页发起。hardwareControl 表示硬件控制是否在用，restartBlocker 返回当前阻止重启的具体原因，无阻塞时为 null。 |
| `app.page` | `name=home\|wallpaper\|local\|tools\|automation\|ai\|settings\|hardware\|lighting\|fans\|diagnostics` | 显示窗口并切换页面。`ai` 打开本地助手，`local` 打开本机，最后四个值直达本机对应分区 |
| `diagnostics.open` | `id=F01..F10 或 F13..F15` | 打开对应详情，不启动验屏、音频或负载测试 |
| `diagnostics.sources` | `[id=F01..F10 或 F13..F15]` | 列出诊断目录，指定编号时返回离线参考版本、样本指纹和上游资料 |
| `hardware.status` | | 读取含时间戳的 CPU、内存、显卡、磁盘和卷快照 |
| `hardware.temperature` | | 查看 CPU、主板、各显卡和物理盘的摄氏温度 |
| `hardware.history` | | 最近 31 次采样的使用率及温度摘要 |
| `lighting.status` | | 当前主板、控制方式、候选灯区、会话授权与联动选项。USB 直控握手后 `usbZoneMask` 从最低位开始对应灯区 1，握手前为 0 |
| `lighting.color` | `color=RRGGBB [zone=N] [mode=solid\|breath] [brightness=1..5]` | 本次启用后可用。0 为全部，微星 1–3 对应 JARGB，4 对应 EZ Conn。华硕 USB 1 为主板 / RGB，2–4 为 ARGB 1–3。技嘉 1–8 对应 LED 1–8。默认全区常亮、亮度 5 |
| `lighting.off` | `[zone=N]` | 本次启用后临时关闭指定灯区，默认全部 |
| `lighting.restore` | | 停用并释放灯控。微星尝试恢复原灯效，华硕与技嘉 USB 可能保留当前灯效 |
| `fan.status` | | 查看板型、版本、预期控制器、接口总数 `portCount` 和清单 `ports`、冲突提示、读数及待用曲线。`scope` 指当前编辑范围，`all` 为总览，`selected` 对应 `channel` 指定的接口。`activeProfile`、`pending` 区分实际方案和待确认的更新，`ports` 含各路预览及生效曲线、参与状态、跳过原因、反馈 `duty`、目标 `target` 和下限 `floor`。`serviceUpdateRequired` 表示已安装的调速服务是否过旧。无接口表时总数为 `null` |
| `fan.profile` | `name=silent\|balanced\|performance\|custom\|bios` | 已适配的主板可选择预览曲线，`quiet` 等同 `silent`。`bios` 请求释放当前控制 |
| `monitor.status` | | 读取物理显示器编号、亮度或不可用原因 |
| `monitor.brightness` | `value=0..100 [display=1]` | 设置指定显示器的亮度并回读 |
| `file.hash.status` / `file.hash.cancel` | | 查看校验进度或取消当前文件校验 |
| `tool.open` | `name=tasks\|resources\|startup\|sound\|display\|power\|storage\|system` | 打开指定的 Windows 工具 |
| `scene.list` | | 查看四个场景的动作与触发条件 |
| `scene.apply` | `name=daily\|gaming\|cinema\|focus [preview=on]` | 默认执行，指定 `preview=on` 只预览，不改变桌面或设备 |
| `wallpaper.status` | | 每块显示器的壁纸、暂停与加载状态（含 `route`：`live` / `system-wallpaper` / `snapshot`） |
| `wallpaper.apply` | `file=<路径或标题> [display=all\|1..n]` | 设为动态壁纸（显示器按“应用到”从左到右编号） |
| `wallpaper.pause` / `resume` / `toggle-pause` | | 暂停 / 继续 |
| `wallpaper.next` | | 轮播到下一张 |
| `wallpaper.stop` | | 停止并清除恢复布局 |
| `wallpaper.lock-snapshot` | | 主显示器当前画面设为锁屏图片 |
| `wallpaper.snapshot` | `file=<图片> [display=1..n]` | 把显示器当前壁纸画面存成图片 |
| `library.scan` / `library.list` | | 重新扫描 / 列出素材 |
| `rotation.set` | `[on=on\|off] [minutes=5\|15\|30\|60\|180] [order=sequential\|random]` | 轮播设置 |
| `pkg.quality` | `[level=high\|medium\|low\|off]` | 查看或设置 PKG 画质（后处理分辨率）；正在播放 PKG 时立即重新加载 |
| `autostart.set` | `on=on\|off` | 开机自动启动 |
| `overlay.status` | | 查看桌面锁屏遮罩的开关、闲置时间和当前状态 |
| `overlay.set` | `[on=on\|off] [minutes=1..1440]` | 开启 / 关闭桌面锁屏遮罩，或设置闲置分钟数 |
| `overlay.show` | `[on=on\|off]` | 立即显示或关闭桌面锁屏遮罩（不带参数时切换） |
| `desktop.icons` | `[visible=on\|off]` | 手动显示 / 隐藏系统桌面图标，无参数时切换；托盘同名项也使用此命令 |
| `system-wallpaper.set` | `file=<图片> [display=all\|1..n]` | 将任意位置的图片设为 Windows 系统壁纸，ABox 不参与渲染，其他屏不变 |

### 对外入口：命令管道与命令行

外部程序通过本地 named pipe 调用同一张命令表（`App/CommandPipe.cs`）：

- **管道**：`\\.\pipe\AWall.Cmd.S<会话号>`，只在拥有单实例互斥量的正式实例里开启（自检模式不开）。访问控制只允许当前用户，拒绝网络登录。
- **协议**：一次连接一个请求。客户端写一行 UTF-8 JSON `{"command":"wallpaper.apply","args":{"file":"...","display":"2"}}`，服务端回一行 `{"ok":true,"message":"...","data":...}`。请求最长 65536 字符；参数值一律转成字符串。
- **执行**：`HardwareSampler.WaitForCommand` 在管道工作线程准备硬件读数。`hardware.*` 命令优先复用 2 秒内的快照，必要时最多等待 2 秒。若无有效缓存且仍在采样，返回 `data.Sampling=true`。`fan.status` 首次读取主板遥测最多等待 1.2 秒。之后 `Dispatcher.Invoke` 切到 UI 线程执行命令并序列化结果，最长等 30 秒，超时回“ABox 正忙”。
- **命令行**：`CommandLine.Run` 供 `ABoxCmd.exe` 和 `ABox.exe --cmd` 共用。构建时保留兼容入口 `AWallCmd.exe` 和 `AWall.exe`，新旧名称共用单实例互斥量 `Local\AWall.Desktop`、唤醒事件 `Local\AWall.Desktop.Show` 和原管道。

### 本机 MCP 服务

`ABoxCmd.exe --mcp` 通过标准输入输出收发逐行 UTF-8 JSON-RPC。兼容入口为 `AWallCmd.exe --mcp`。客户端可通过 `initialize` 握手或携带 2026-07-28 请求元数据使用 `server/discover`，再用 `tools/list` 和 `tools/call`。工具列表可离线查询，执行时才连接现有命名管道。服务本身不启动桌面程序。连接与调用失败通过工具错误返回。

| 工具 | 可用操作 |
| --- | --- |
| `abox_hardware_status`、`abox_hardware_temperature`、`abox_hardware_history` | 读硬件数据，状态响应省略内部传感器表和卷信息 |
| `abox_wallpaper_status` | 读播放状态，省略显示器的壁纸文件路径 |
| `abox_scene_list`、`abox_scene_preview` | 列出场景和预览已保存动作。预览只接收 `name`，服务固定追加 `preview=on` |
| `abox_wallpaper_pause`、`abox_wallpaper_resume`、`abox_wallpaper_next` | 仅当客户端以 `--mcp --allow-wallpaper` 启动时提供 |

`src/Cli/McpServer.cs` 和内置助手共用 `src/Core/Commands/AiCommandTool.cs` 的工具清单、参数检查和返回值过滤逻辑。新增内部命令不会自动对模型开放。MCP 工具结果同时提供 JSON 文本和 `structuredContent`。外部客户端负责选择模型和决定向模型发送哪些数据。若客户端还拥有桌面操作、Shell 等其他工具，这里的限制仅覆盖 ABox MCP 通道。

### 内置 AI 助手

`MainWindow.Ai*.cs` 在首次打开 `ai` 页时创建界面。仅在页面可见且空闲时定期检查状态。选择的运行目录保存在本机 `ai.directory`。模型路径保存在外部 `Basalt/basalt_config.json`，切换时验证文件头、暂存并检查 v2 单模型配置，按需同步 `MiniSkydive/local.toml` 的模型、协议和地址，旧配置备份为 `.prev`。

`LocalAiRuntimeJob` 对照回环监听端口、进程文件位置和当前 Windows 会话的命名作业判断归属。释放显存调用 `/v1/unload` 并复查 `/health`。停止时还会重新检查监听者并结束该作业。MiniSkydive 只由界面启动独立授权窗口，模型无权启动它。

`LocalAiChat` 通过本机 `/v1/chat/completions` 接收流式输出，禁用代理与重定向。每次提问最多三轮、六次工具调用。历史最多八轮，按序列化后 12,000 字符裁剪，包含已完成的问答、工具调用和简短结果。设备原始快照和推理过程不进入历史。对话或服务操作期间阻止更新重启。

`AiActions` 保留与 MCP 共用的 6 项只读工具和 3 项壁纸操作，沿用当前用户的命名管道和过滤逻辑。`MainWindow.Ai.*` 仅在桌面进程内注册额外的设置、壁纸、浮窗、场景、硬件和模型操作。它们复用界面设置函数和命令处理器，不在 MCP 或命名管道新增入口。参数定义同时生成模型工具描述、类型校验与确认卡。关闭“允许修改”时，模型看不到写入工具，调用时也按同一清单校验。

写入前逐项确认。确认卡使用 ABox 校验后的参数及影响说明，执行前在界面线程再次生成并核对，目标或影响变化时拒绝执行。隐藏页面、取消或退出时拒绝待确认操作，已执行的操作保留。场景预览始终只读，保存触发条件和立即执行分别使用独立工具。恢复风扇和灯控只允许已授权验证的设备，不能从对话进入首次校准。切换模型、释放显存和停服在后台单独执行并结束本轮，避免后续请求又把模型加载回来。
