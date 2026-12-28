# Third-party components

## Frame monitoring

[Intel PresentMon Console 2.6.1 x64](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) is distributed unmodified as `PresentMon/PresentMon.exe` (MIT, Intel Corporation). Its license and third-party notices are included in that directory. The helper verifies the release SHA-256 before running it. No GamePP binary is included.

## Optional hardware monitoring libraries

The repository includes a package manifest and a restore script. The binaries are downloaded into the local build directory on request. Exact package versions, NuGet hashes and DLL hashes are recorded in `src/Services/lhm.lock`. Keep the upstream licenses with any redistribution.

- [LibreHardwareMonitorLib 0.9.7-pre809](https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.7-pre809) uses MPL-2.0. [Corresponding source](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/c1b6a530f7f29ed8a9028639184ef9ddc02e038f).
- [BlackSharp.Core](https://github.com/Blacktempel/BlackSharp), [BlackSharp.Driver with HAWK](https://github.com/Blacktempel/BlackSharp.Driver) and [BlackSharp.Hardware](https://github.com/Blacktempel/BlackSharp.Hardware) use MPL-2.0.
- [HidSharp 2.6.4](https://www.nuget.org/packages/HidSharp/2.6.4) includes its license in the package's `LICENSE.txt`.
- The optional Microsoft System libraries in the manifest use the MIT license. See each NuGet package for the applicable copyright and license text.

## WebWallGL 3.0.2

- Source: https://github.com/oneincase/webwallgl
- Package: https://registry.npmjs.org/webwallgl/-/webwallgl-3.0.2.tgz
- MIT, copyright (c) 2026 oneincase. Full license: `vendor/webwallgl/LICENSE` and `bin/scene/WebWallGL-LICENSE.txt`.
- Original integrity: `sha512-mYb/zwq9vDVF8KLOBswZEf+DZ3bvVLnrcTjqzEf2oKV4hfrobCBnDTXJ9goEiK/eNGdL4xyEJX+bxJmvh1jfHA==`.
- Local compatibility fix: `vendor/webwallgl/AWall-patch.mjs`, explicitly passes the texture map to captureEmptyComposeAtZOrder instead of referencing an unbound textures variable. Applied to the UMD bundle that AWall ships (the unused ESM bundle and type declarations are not kept in this repository).
- The UMD includes Mediabunny 1.56.0 (MPL-2.0), see below.

## Mediabunny 1.56.0 (included in the WebWallGL UMD)

- Source package: https://registry.npmjs.org/mediabunny/-/mediabunny-1.56.0.tgz
- MPL-2.0, full license in `vendor/mediabunny/LICENSE` and `bin/scene/Mediabunny-LICENSE.txt`.
- The bundled media dependency is unmodified. Its complete corresponding source code is the `src/` folder of the source package linked above (npm integrity is recorded in that registry entry). Its file-level license remains MPL-2.0.

## Microsoft Edge WebView2 SDK 1.0.4314.35

- Package: https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4314.35/microsoft.web.webview2.1.0.4314.35.nupkg
- Full license: `vendor/webview2/LICENSE.txt`.
- Uses the Core net462 assembly plus x64 WebView2Loader.dll. Runtime uses the installed Microsoft Edge WebView2, not a bundled browser.

## Materials

No Steam Workshop artwork, PKG, MP4, or Wallpaper Engine assets are redistributed with AWall. It only reads local materials. Their copyright remains with their respective authors.

## mpv 视频后端（已移除）

2026-12-14 起 AWall 不再包含 mpv 后端，也不再提供 `-WithMpv` 构建选项；仓库不再收录任何 mpv 文件。MP4 由 Media Foundation 原生硬解播放，可在设置中改用 WebView2。

## Lively Wallpaper 机制研究（2026-11-16）

- 上游：[rocksdanister/lively](https://github.com/rocksdanister/lively)。本地研究检出提交为 `25a0a5f4ed1988ff42117d3a17feb321062237fe`，其 LICENSE 为 GNU GPL version 3。
- REA 静态分析目标为本机安装的 Lively.dll 2.2.1.0，SHA-256 `ca73583755c8fc381cdda674bfbc3c60fea0bf924dcb06f846083c0b30f354ad`，MVID `132f72e5-047c-4397-9fed-876a4eb08716`。研究源码和安装二进制的 raised desktop 分支存在差异，不能视为同一精确构建。
- AWall 按观察到的桌面发现、播放器启动后挂载、退出与恢复机制独立重写宿主流程，并按本项目需求保留真实首帧、快照遮罩和回滚。Lively 程序集未被复制为 AWall 的运行依赖；这项实现方式说明不构成许可豁免声明。

