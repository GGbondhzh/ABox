# ABox

ABox 是 Windows 工具箱，包含动态壁纸、硬件监控、灯光、风扇、系统工具和自动化。原 AWall 的素材库、播放布局、设置和命令行入口继续可用。

- [开发与 AI 协作](#开发与-ai-协作)
- [启动与使用](#启动与使用)
- [构建与验证](#构建与验证)
- [项目目录](#项目目录)

## 开发与 AI 协作

**调研和计划默认在对话里交付。需要写文件时，先找现有文档，有同一主题就继续更新。** 开始工作前读本节，查看 `git status --short`，并搜索 `docs/` 和本地 `research/` 中已有的同主题成果。工作区可能包含其他人的未提交改动，修改时要保留这些工作。

| 内容 | 存放位置 | 写法 |
| --- | --- | --- |
| 临时调研、计划、排查过程 | 当前对话 | 直接给出结论、依据、实施步骤或待确认事项。 |
| 临时笔记、下载、实验和参考副本 | `research/` | 需要落盘时放在对应主题目录，例如 `research/notes/<主题>/`。该目录已被 Git 忽略。 |
| 需要进入版本库的调研、计划或跨会话交接 | `docs/tasks/<topic>.md` | 只有明确要求文件交付、需要后续接手或团队需要审阅时才建。每个任务只维护一份，以小写英文短横线命名，例如 `wallpaper-switch.md`。 |
| 长期使用说明、架构与技术约定 | README 或 `docs/` 中现有的相关文档 | 更新原位置。确实需要独立的长期文档时，在 `docs/` 新建并从本 README 链接。 |
| 手动保存的测试日志、截图和复现产物 | `test-artifacts/` | 该目录已被 Git 忽略。任务文档只记必要的复现步骤、验证结果和结论。 |

- 同一任务按需在原文件中记录**目标与状态、调研依据、实施计划、验证和未完成项**。调研、方案、执行记录和验收都可以是同一页里的小节。迭代时直接改这一页，版本历史由 Git 保存。
- 任务文档中把计划、已实现和已验证的内容标清楚。任务结束后，把仍适用的说明合并到 README 或现有专题文档，再更新原任务页的状态和验证结果。
- 根目录用于项目入口和仓库级文件，`src/` 用于实现与运行资源，`tools/` 用于工具脚本。调研和计划按上表归位。检查改动时，确认每份新增文档都有独立用途，且同一结论只有一个维护位置。
- 改代码时以 `build.ps1` 使用的分层源码为准。开发约定和命令表见 [架构文档](docs/ARCHITECTURE.md)；桌面美化尚未实现的设计与路线图见 [桌面美化任务](docs/tasks/desktop.md)。

### 何时移入 `垃圾/`

- 清理时，将已合并或被新版替代的旧稿、重复副本，以及用途已结束的一次性材料移入 `垃圾/`。移动前确认独有信息已有保留位置，并检查是否还有文档、脚本或构建过程依赖原路径。
- 仍在维护但放错位置的文档按上表归位，并更新引用。已完成的正式任务页可留在 `docs/tasks/`，供后续查阅状态和验证记录。第三方许可、运行资源及脚本的固定输出随各自的组件或流程存放。
- 归档只移动文件，保留原来的相对路径，例如 `垃圾/2026-11-18-文档整理/bin/commit-msg.txt`。遇到同名归档时使用新的目录。`垃圾/` 是本地恢复区，已被 Git 忽略。

## Git 提交与推送

- **Agent 核实任务完成后，做一次本地提交。** 先检查暂存区，只提交本次任务的改动，并向用户报告提交哈希和验证结果。
- **提交信息写清做了什么。** 标题概括实际变更，正文说明主要改动、验证方式和结果。
- **每次任务验证通过并提交后，直接推送到远程。** 先核对目标仓库、分支和待推送的提交，正常推送后核对远程提交号并报告结果。遇到分叉时保留双方改动，禁止强制覆盖远端。

## 启动与使用

构建后双击 `ABox.cmd` 或运行 `bin/ABox.exe`。原 `AWall.cmd` 和 `bin/AWall.exe` 共用同一个实例。侧栏和托盘的“本机”集中提供硬件监控、灯光、风扇和诊断。首次打开显示硬件监控，之后在本次运行中会回到上次查看的分区。可点击顶部分段按钮或在按钮上按左右方向键切换。

设置里的“工具箱”可选择启动时显示首页或壁纸页、关闭首页硬件采样、隐藏不常用的导航项。“本机”统一控制这四个分区的侧栏入口。隐藏入口不会停止已在运行的功能。

### 启动与监控

打开 **设置 → 启动与监控**，两个开关可以分别设置。

| 开关 | 开启后的行为 |
| --- | --- |
| 开机自动启动 | 登录当前 Windows 账户后，ABox 在托盘启动并恢复壁纸。默认关闭。 |
| 启动 ABox 时监控主板 | 首次开启时，使用当前本机管理员账户授权 `ABox.SensorSetup.exe` 安装只读服务。之后手动打开 ABox 或让它随登录启动，都会自动连接，无需重复授权。 |

只想点开 ABox 才监控时，关闭第一个开关，开启第二个。关窗口会收进托盘，监控继续。要停止监控，可从托盘退出 ABox，或关闭第二个开关。关闭开关会保留服务，点“卸载服务”并授权才能移除。安装新版本的 ABox 不会自动替换已授权的服务。

### 桌面版与检查更新

首次安装在源码根目录用 Windows PowerShell 运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Install-ABoxDesktop.ps1`。脚本生成 Windows x64 压缩包，将程序安装到 `bin-desktop/`，在当前用户桌面创建 `ABox.lnk`。再次运行可修复指向该安装的快捷方式。桌面版和开发版共用素材库、设置及托盘实例。

在 **设置 → 应用更新** 点“检查更新”。进入设置也会自动检查，十分钟内不重复自动查询。ABox 以正在运行的版本号对比 [GitHub main](https://github.com/GGbondhzh/ABox/tree/main)，显示新提交数量及最近五条摘要。检查时不切换版本。点“更新并重启”才会快进本地源码、重新构建、校验并替换安装目录。升级前请结束文件校验、释放灯控和风扇控制。旧程序副本保存在 `research/abox-deploy/<任务号>/previous/`。

更新使用 Git for Windows 或 `%LOCALAPPDATA%\Programs\ABox\MinGit\cmd\git.exe`，需要保留相邻的 `.git` 和源码，`origin` 须指向 `https://github.com/GGbondhzh/ABox.git`。源码有未提交的跟踪改动、分支发生分叉或目标版本改变时，会停止更新。单独解压的运行包可直接启动，在源码目录外不支持源码更新。

### 工具箱

| 页面 | 使用方法 |
| --- | --- |
| 首页 | 查看 CPU、内存、GPU 使用率和最高磁盘温度，控制当前壁纸，运行已保存的场景。 |
| 本机 → 硬件监控 | 查看 CPU、内存和 GPU 最近 31 次采样的使用率。在“设备”查看系统版本和硬件配置。硬盘型号旁按盘符显示已用空间和使用率，悬停可查看可用空间和总容量。“复制配置单”只复制系统与设备规格。 |
| 本机 → 灯光 | 选择接口、色板或十六进制色值、亮度和常亮或呼吸效果，圆环实时预览。退出其他灯控程序后点“启用”。之后可点“应用灯效”或“关闭所选灯光”。可跟随主屏壁纸取色，或在 Windows 锁屏时关灯。 |
| 本机 → 风扇 | 点击接口查看曲线，选择静音、均衡、性能或拖动滑块自定义。仅预览不会调速。核实接线后点“启用”，每次接管一路。CPU 温度达到 85 °C 时保持全速，降温后继续按曲线调速。 |
| 本机 → 诊断 | 按名称、来源软件或 F01–F19 查找[设备诊断与测试报告](#设备诊断与测试报告)。每个详情页的“版本与来源”可离线查看样本、文件及产品版本、SHA-256、证据和上游资料地址。 |
| 系统工具 | 检测支持 DDC/CI 的显示器，调整亮度后点击应用。拖入文件计算和比对 SHA-256，也可打开任务管理器、资源监视器等 8 个 Windows 工具。 |
| 自动化 | 编辑日常、游戏、观影、专注四个场景。可组合壁纸、桌面图标、灯光、风扇预览或释放、显示器亮度。每天定时、切入应用和全局快捷键默认关闭，启用后仅在程序运行时生效。 |

**首次启用和更新后首次启用**，灯光和风扇会分别请你验证。点“开始测试”后观察实际灯光或转速。确认发生变化后点“已观察到变化，启用”。关闭弹窗、取消或等候 30 秒未确认，程序会释放灯控或交还风扇控制。更换到未验证的风扇接口时也要确认。

**同一版本再次启动**，ABox 自动恢复已启用的灯效和联动设置。普通启动不会弹出调速授权，需要再次点击“启用”。只有上次启用和本次启动时 ABox 本身都已具备管理员权限，才会自动恢复已验证的 CPU 或机箱风扇。水泵和技嘉混合接口每次都要手动验证。点“停用”会关闭对应功能的自动恢复，保留已验证记录和设置。更新后保留参数，等待你再次点“启用”。

**硬件控制仍属实验功能。** ABox 只使用当前主板品牌的灯控和调速方案，分别核对灯光设备和风扇通道。未适配的主板保留只读监测。各品牌单独保存设置，换主板或更新版本后需重新确认。新增适配只做过离线检查。

- 微星灯光使用匹配的 HID 接口。MAG B850M MORTAR MAX WIFI（MS-7E92，主板版本 2.0）显示三个 JARGB 接口和 EZ Conn。正常退出时尝试恢复原灯效。
- 华硕使用 **Aura USB 直控**，无需安装奥创或华硕灯光服务。识别到兼容的控制器后，按实际通道表区分主板 / RGB 和最多三路 ARGB。
- 技嘉使用 **RGB Fusion USB 直控**，无需安装 GCC 或 RGB Fusion。LED 1–8 是控制器的逻辑灯区，实际接线因主板而异。
- 华硕和技嘉直控支持常亮、呼吸、亮度、关灯、壁纸取色和锁屏联动。请先退出其他灯控。只适用于[兼容的 USB 控制器](docs/ARCHITECTURE.md#灯光会话)，不会自动切换到厂商服务或 SMBus。两家直控均无法可靠回读原灯效，**取消测试、停用或退出后可能保留最后一次设置**。
- `lighting.status --json` 列出当前方案和灯区。列出接口不代表接有灯具。启用后，自动化和命令行也可改灯。

### 设备诊断与测试报告

| 编号 | 操作和结果 |
| --- | --- |
| F01、F02 | 从硬件监控点“导出与对比”，复制配置单或导出文本、PNG 长图。将两次采集分别保存为 `.abox-device`，可与当前配置对比。按 PCI 位置区分显卡，逐槽查看内存标称与配置速率。 |
| F03 | 选择整机或游戏进程并开始记录。收起窗口后继续采样，进程退出、手动结束或达到单场限制时保存。选择两场记录后可对比曲线、有效时段、峰值及风扇状态。 |
| F04–F06 | 查看 NVMe 健康页和卷关联。分析指定目录或壁纸库，点击矩形下钻，按需比对重复内容。文件搜索只在当前页面保留索引，优先按文件名匹配。可选读取已有 NTFS 日志，权限不足时使用目录监听。 |
| F07 | 导入标准 DiskSpd XML。附上实际引擎文件可核对指纹。吞吐中位数和最佳轮分开显示，保留该轮的延迟和 IOPS。 |
| F08、F09 | 分别查看显卡声明的解码配置、当前视频壁纸的后端与呈现计数。按屏幕读取 EDID 声明色度，估算色域交集。 |
| F10–F12 | 选定屏幕后全屏验屏，方向键切图，Esc 或右键退出。选定音频输出后可分别试听左右声道。键鼠测试只在开始后于前台采集，切换窗口即停止。 |
| F13 | 逐块显示电池设计容量、满充容量和健康比例，设备未报告的字段保留未知。 |
| F14、F19 | 预览已选程序或快捷方式的目标和参数，核对后另存档案。启动盘工具可另附版本清单和镜像。重新核对会提示修改的文件，保留旧指纹。不会运行所选文件、选择磁盘或写入镜像。 |
| F15、F16 | 查看进程的 CPU 和内存开销，单列 ABox 共享进程。查询应用清单、保存显卡驱动基线、导出和比较版本。移除应用或管理设备需进入 Windows 系统界面。 |
| F17、F18 | 导入 TestMem5、Prime95 英文日志或按页内模板整理的 UTF-8 记录，以及 FurMark `_scores.csv`。可附上实际组件和配置，并选择 F03 记录对照温度。ABox 不启动压力负载。 |

测试结果可先预览，再保存为新档案。选中一份历史档案并点“固定所选档案”，再选另一份对比。缺少关键条件时只展示记录。单轮报告有明确 UTC 起止时间时自动截取对应采样区间，其他情况展示手动选择的整场记录。部分工具的本地化日志需按模板整理。

本机档案保存在 `%LOCALAPPDATA%\AWall\diagnostics`，可能包含路径、快捷方式参数和配置原文。游戏记录单独保存在 `%LOCALAPPDATA%\AWall\game-logs`。分享前请核对内容。版本与来源取自图吧工具箱 2026.08 的静态分析资料，ABox 无需安装该工具箱。

### 主板温度和风扇转速

首次构建后用 Windows PowerShell 执行一次 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Restore-Lhm.ps1`。脚本将固定版本的 LibreHardwareMonitor 和依赖还原到 `bin\lhm`，无需安装 MSI Center。使用其他构建目录时传入相同的 `-OutputDirectory`。加 `-VerifyOnly` 可离线核对库文件。

1. 在“设置 → [启动与监控](#启动与监控)”中启用自动监控，或在自动监控关闭时点“仅本次监控”。手动开启及 `.\bin\ABox.exe --connect-sensors` 优先使用已安装的只读服务。未安装服务时，手动开启会弹出 `ABox.Sensors.exe` 的临时授权提示，普通启动仅查询已有数据源。
2. 在 **本机 → 风扇** 查看温度、显卡风扇和主板接口。MS-7E92 v2.0 显示 CPU、水泵、四路系统风扇和 EZ Conn 的转速与占空比。0 RPM 可能表示停转、未连接或主板未反馈，缺少读数显示“—”。占空比是控制输出，不能据此判定接线或 BIOS 调速模式。`fan.status --json` 的 `portCount` 和 `ports` 按板型给出风扇及水泵接口总数与清单，`sensors` 保留原始通道。
3. 监控状态和“重试监控”在“设置 → 启动与监控”中查看。自动监控可以在这里关闭。若只手动开启了本次监控，从托盘退出 ABox 即可结束。临时 HAWK 驱动随最后一个使用者退出而释放。

**微星风扇**根据主板板号、产品名及必要的 PCB 版本选择[内置接口表](docs/ARCHITECTURE.md#微星风扇接口)，无需安装 MSI Center 或微星服务。已知接口即使未接风扇也会列出。无对应传感器时仅显示接口名。未收录的型号或缺少必要版本信息时只显示原始监测数据，不预设六路。微星 NCT6687DR 保留旧版 ABox 监控服务的接口显示支持，调速前重新核对通道。仅做过代码适配和离线检查。

华硕已为 [14 个主板型号](docs/ARCHITECTURE.md#风扇会话)配置风扇接口，支持匹配的 CPU、机箱和 AIO 水泵通道。华硕的 CPU_OPT、额外水泵和辅助接口只监测。未适配的主板仅显示原始读数。

**技嘉 Smart Fan 6 主板**已按 [39 个产品名](docs/ARCHITECTURE.md#技嘉风扇接口)做代码适配，无需安装 GCC 或技嘉服务。ABox 通过随附的 LHM 和 HAWK 临时控制一路四针 PWM，使用 ABox 的四点曲线，不写入 BIOS。只做过离线检查。

- 点击 `CPU_OPT` 或 `SYS_FAN*_PUMP` 时按实际接线选风扇或水泵。每次接管这类接口都要手动确认。水泵沿用 90%–100% 限制。
- 双控制器主板的 SYS_FAN4–6 共用辅助芯片。控制其中一路时，硬件库可能暂时关闭该芯片的自动调速，请留意其余接口的转速。
- BIOS 自动调速时可能只报告转速，占空比显示“—”。匹配到控制接口并通过温度、转速检查后，助手先请求全速。下一次采样收不到全速反馈就停止并尝试交还控制。

调速前请退出当前主板的调速软件。微星需退出 MSI Center（含托盘），华硕需退出 Fan Xpert（含调速服务），技嘉需退出 GCC、SIV 和 EasyTune 调速服务。三家都需退出 FanControl、独立运行的 LibreHardwareMonitor 并关闭其他自动调速配置。只连接一台已核实的四针 PWM 设备，BIOS 设为 PWM。接线不明、使用分线器或集线器时不要启用。ABox 会暂停自己的只读监控，通过当前管理员账户授权一次性助手 `ABox.Service.exe`，停用后按原设置恢复自动监控。

- CPU 风扇使用 `CPU_FAN1` 或 `CPU_FAN`，机箱风扇使用 `SYS_FAN` 或 `CHA_FAN`。每次接管全速校准约 5 秒。已知的起始占空比超过 85% 或 CPU 达到 75 °C 时不校准。
- `PUMP_SYS1` 和 `AIO_PUMP` 只用于说明书明确允许在 90%–100% PWM 范围内连续运行的水泵。三针、仅测速或要求恒定全速的水泵请保持原控制。CPU 低于 65 °C 时可验证，先全速，再以 90% 运行约 4 秒，回到全速后核对转速。水泵曲线下限为 90%。
- EZ Conn 仅监测。收到交还请求的反馈后仍应核对实际转速。详见[风扇会话](docs/ARCHITECTURE.md#风扇会话)。

### 壁纸

应用壁纸前请从托盘退出 Wallpaper Engine，避免两个程序同时渲染桌面。

1. 点击素材库右上角的 +，选择“导入本地文件”导入 MP4、PKG、HTML 或图片，或选择“从 Wallpaper Engine 导入”挑选工坊里的 MP4 / PKG。工坊导入会按工坊 ID 或文件 SHA-256 标记重复项，并可复制缺少的共享资源。
2. 选中素材，点击“设为动态桌面”。多屏时在“应用到”中选择全部显示器或指定屏幕。顶部的播放胶囊显示当前壁纸，并提供暂停 / 继续、同步锁屏快照和停止。
3. 画面加载后可点击播放胶囊里的锁形按钮（同步锁屏快照），将主显示器当前帧设为静态锁屏图片。Windows 策略可能限制此操作。

关闭窗口后程序驻留托盘。单击托盘图标或再次启动 ABox 可唤出窗口。托盘菜单支持打开工具页面、暂停、继续、下一张、停止、桌面锁屏遮罩（开关与立即进入）、隐藏 / 显示桌面图标和退出。图标只在 ABox 运行期间隐藏，退出、Explorer 重启或异常退出后再次启动时都会恢复。正常退出会保留已应用的布局，下次启动时恢复。“停止壁纸”会清除该布局。

点击主窗口右上角的齿轮打开设置页，可以开启轮播、设置顺序和间隔、开启**桌面锁屏遮罩**（默认关闭，闲置达到设定分钟数后用当前壁纸全屏置顶盖住屏幕，移动鼠标或按键退出）、开启登录时启动、切换 **PKG 画质**（原画质 / 均衡 / 省电 / 关闭特效，默认原画质；档位越低越省内存和显存，辉光等特效越模糊），或切换浅色、深色和跟随系统。在 Windows 11 22H2 及以上且开启了“透明效果”时，主窗口使用亚克力毛玻璃背景，透出桌面壁纸；关闭透明效果、使用高对比度主题或在更早的系统上，自动改用不透明背景。轮播列表为空时使用整个素材库。手动切换会重新计时，暂停、锁屏、全屏应用遮挡或锁屏遮罩显示时会延后轮播。开机启动默认关闭。

### 命令行控制

ABox 运行时，可通过 `bin/ABoxCmd.exe` 或兼容入口 `bin/AWallCmd.exe` 操作。完整命令表见[架构文档](docs/ARCHITECTURE.md#5-命令层)。

```powershell
.\bin\ABoxCmd.exe help
.\bin\ABoxCmd.exe hardware.status --json
.\bin\ABoxCmd.exe app.page name=local
.\bin\ABoxCmd.exe diagnostics.open id=F01
.\bin\ABoxCmd.exe diagnostics.sources id=F04 --json
.\bin\ABoxCmd.exe app.page name=lighting
.\bin\ABoxCmd.exe fan.status
.\bin\ABoxCmd.exe scene.apply name=gaming preview=on
.\bin\ABoxCmd.exe wallpaper.status
.\bin\ABoxCmd.exe wallpaper.apply file=三维点阵海浪 display=1
```

`--json` 输出完整 JSON（中文转义为 `\uXXXX`，适合脚本）。Git Bash 等 UTF-8 终端加 `--utf8`。退出码 0 表示成功，1 表示命令失败，2 表示 ABox 未运行，64 表示用法错误。`ABox.exe --cmd <命令> ...` 效果相同，但它是窗口程序，PowerShell 和 cmd 不会等它结束，只适合输出被重定向的场合。

### 素材与兼容性

本地素材库位于 `library/wallpapers/`，下设 `mp4/`、`pkg/`、`html/` 和 `image/`。可放置同名 `.jpg`、`.gif` 或 `.png` 作为预览图，PKG 可附带同名 `.json` 保存原 `project.json`。旧版 `library/wallpaper-engine/` 结构可用 `tools/Migrate-Library.ps1` 整理，默认预览，加 `-Apply` 才执行。

- **MP4** 默认使用 Windows 原生 Media Foundation 硬件解码（零额外进程、极低内存；缺少系统解码器时自动回退 WebView2），也可在设置中切换为 WebView2。
- **PKG** 使用 WebWallGL 和共享 WebView2 兼容渲染，通过按需流式读取减少整包内存占用，部分特效、模型和 SceneScript 可能与官方引擎有差异。需要 Wallpaper Engine 共享资源时，将其安装目录下的 `assets` 复制到 `library/we-assets/`。
- **HTML** 使用共享 WebView2 渲染，默认限制至 30 FPS，被全屏窗口遮挡或锁屏时自动挂起渲染进程。支持通过 `awall-properties` 声明可调参数。仅允许从 jsDelivr、unpkg 和 cdnjs 加载指定类型的库文件，首次下载后缓存在 `library/web-cache/`。格式、运行约束和示例见 [AI 网页壁纸生成指南](docs/AI-WALLPAPER-PROMPT.md)。
- **图片**（jpg / jpeg / png / bmp）直接设为 Windows 系统壁纸，ABox 不需要持续渲染。导入时复制到 `library/wallpapers/image/`。
- **只需几分钟变一次的网页**（数据图、日历之类）可在 `<head>` 里加 `<meta name="awall-present" content="interval=300">`。ABox 每 300 秒（最少 60 秒）在后台渲染一张图，设为系统壁纸后立即释放渲染器。`content="static"` 表示只渲染一次。
- 每块显示器各自选择呈现方式，可以一块屏播视频、另一块屏用图片。
- 当前仅支持静态锁屏快照。`application` 类壁纸和鼠标点击尚未接入。独占全屏按全局暂停，无边框全屏按被遮挡的显示器分别暂停。

素材、缓存和共享资源留在本机，`library/` 已被 Git 忽略。请使用自己信任的素材。

## 构建与验证

在项目根目录运行以下命令。构建使用 Windows 自带的 .NET Framework 4.x x64 C# 编译器和 WPF，主要依赖在 `vendor/`。运行需要 WebView2 Runtime。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

- 默认生成 `bin/ABox.exe`、`bin/ABoxCmd.exe`、`bin/ABox.Sensors.exe`、`bin/ABox.SensorSetup.exe`、`bin/ABox.Service.exe` 和兼容入口。程序正在运行时可用 `-OutputDirectory bin-next` 生成独立构建。
- `tools/Test-Autostart.ps1` 离线检查登录启动路径与旧入口兼容。`tools/Test-SensorService.ps1` 使用已构建并还原依赖的程序核对安装包、服务权限和启动策略。两者均不注册服务、不改启动项、不操作硬件。
- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Package-ABox.ps1` 使用独立构建和依赖清单生成 `test-artifacts/release/ABox-win-x64.zip`，包含运行文件、硬件库及许可证。不会打包本机壁纸、用户配置或 Git 凭据。
- `tools/Test-SensorPacket.ps1` 离线验证温度来源、零转速和数据往返。`.\bin\ABox.Sensors.exe --verify-library` 使用助手内嵌的依赖清单核对本地库，不申请管理员权限或打开设备。
- `tools/Test-LightingSession.ps1` 默认只读。加 `-Apply -Zone 1` 会真实修改 JARGB 1，让它低亮常亮 1.2 秒后恢复并核对原始报告。`-Zone 0` 作用于全部四个接口。写入前备份到 `test-artifacts/abox/`，遇到其他软件改灯时停止覆盖。控制器回读不代表灯具实际发光。
- 修改图标后运行 `assets/Draw-ABoxIcon.ps1` 重新生成 `assets/ABox.ico`。
- 运行 `Start-Process .\bin\ABox.exe -ArgumentList '--test-abox' -Wait` 离屏检查一级入口、本机分区跳转、浅色和深色界面、19 项诊断及来源关联。结果位于 `test-artifacts/abox/`。将参数改为 `'--test-abox --probe-devices'` 可等待设备诊断结果并只读检测灯控和显示器。
- `tools/Test-DeviceDiagnostics.ps1`、`tools/Test-StorageDiagnostics.ps1`、`tools/Test-MediaDiagnostics.ps1` 与 `tools/Test-DiagnosticReports.ps1` 分别检查硬件、存储与系统、媒体与输入、结果解析与版本对比。前三项可加 `-ReadOnlyProbe`。
- 在 Windows PowerShell 下分别运行 `tools/Test-Hardware.ps1`、`tools/Test-Lighting.ps1`、`tools/Test-Fans.ps1`、`tools/Test-Scenes.ps1` 验证采样、灯效报文、风扇安全限制和场景。前两项可加 `-ReadOnlyProbe` 只读探测本机设备。

退出其他 ABox 或 AWall 实例后，从项目根目录运行所需的壁纸自检。自检会实际播放壁纸，结果写入 `%LOCALAPPDATA%\AWall`。

| 命令 | 验证内容 | 结果文件 |
| --- | --- | --- |
| `.\bin\AWall.exe --self-test` | 基本播放、截图和短时资源采样 | `selftest.txt`、`test-frame.jpg` |
| `.\bin\AWall.exe --test-library` | 逐个检查支持的素材，记录画面、帧率和资源占用 | `compatibility/results.json`、`compatibility/perf-summary.txt`、`compatibility/perf-summary.json` |
| `.\bin\AWall.exe --test-transitions` | 使用素材库中的 MP4 和 PKG 验证切换、失败回滚和布局恢复，各需至少一项 | `transition-test.json` |

`--test-library` 支持 `--perf-seconds=N` 调整每项采样时间。首帧和截图可用于定位播放问题，特效还原程度需要对照原场景检查。

## 项目目录

| 路径 | 内容 |
| --- | --- |
| `src/App/`、`src/Core/` | 进程入口、路径、命令与命令管道、素材库、设置和布局模型 |
| `src/Cli/`、`src/Services/` | 单独编译的命令行前端、只读传感器助手、风扇助手和依赖清单 |
| `src/Platform/`、`src/Render/` | Windows 桌面挂载、图标显隐和系统设置、播放器、切换遮罩、`src/Render/scene/` 页面资源 |
| `src/Features/`、`src/UI/` | 壁纸、硬件采样、灯控、风扇曲线、场景逻辑和工具箱界面 |
| `src/Diagnostics/` | 自检和资源采样 |
| `docs/`、`tools/` | 长期文档、需保留的任务文档、开发工具脚本 |
| `assets/`、`vendor/` | 项目图标及生成脚本、构建依赖 |
| `library/`、`research/`、`test-artifacts/` | 本机素材、研究资料、测试产物，均由 Git 忽略 |

`build.ps1` 编译上述 `src/` 分层目录中的 C# 文件，并复制 `src/Render/scene/` 的页面资源。直接放在 `src/` 顶层的 `.cs` 文件不参与编译，代码请写在对应的分层目录中。

应用设置、布局和运行日志位于 `%LOCALAPPDATA%\AWall`。切换时序见 `transitions.log`，命令执行见 `commands.log`（命令管道自身的错误见 `command-pipe.log`），场景及网页诊断分别见 `scene-*.log` 和 `web-*.log`。
