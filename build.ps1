# Builds ABox, the console client, and an on-demand fan helper with the C# compiler
# that ships with Windows (.NET Framework 4.x). Runtime: WebView2 Runtime. See docs\ARCHITECTURE.md.
param([string]$OutputDirectory = "bin")
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$out = Join-Path $root $OutputDirectory
$revision = 'unknown'
$git = Join-Path $env:LOCALAPPDATA 'Programs\ABox\MinGit\cmd\git.exe'
if (!(Test-Path -LiteralPath $git)) { $git = (Get-Command git.exe -ErrorAction SilentlyContinue).Source }
if ($git -and (Test-Path -LiteralPath (Join-Path $root '.git'))) {
    $sha = & $git -c "safe.directory=$($root.Replace('\','/'))" --no-optional-locks -C $root rev-parse --verify HEAD
    if ($LASTEXITCODE -eq 0 -and $sha -cmatch '^[0-9a-f]{40}$') { $revision = $sha }
}
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Path "$out\scene" -Force | Out-Null

& "$fx\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /out:"$out\ABox.Frames.exe" "$src\FrameHost\FrameHost.cs"
if ($LASTEXITCODE -ne 0) { throw "Frame host build failed" }
New-Item -ItemType Directory -Force "$out\PresentMon" | Out-Null
Copy-Item "$root\vendor\PresentMon\*" -Destination "$out\PresentMon" -Force

# Every .cs under the layer folders is compiled; src\Cli is the separate console front end.
$sources = 'App', 'Core', 'Platform', 'Render', 'Features', 'UI', 'Diagnostics' | ForEach-Object {
  Get-ChildItem -LiteralPath (Join-Path $src $_) -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object { $_.FullName }
}
& "$fx\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /win32manifest:"$src\App\AWall.manifest" /win32icon:"$root\assets\ABox.ico" /out:"$out\ABox.exe" /reference:System.Management.dll /reference:System.Core.dll /reference:"$fx\WPF\PresentationFramework.dll" /reference:"$fx\WPF\PresentationCore.dll" /reference:"$fx\WPF\WindowsBase.dll" /resource:"$src\Features\Diagnostics\Sources.json,ABox.Sources.json" /reference:System.Numerics.dll /reference:System.Xaml.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll /reference:System.ServiceProcess.dll /reference:"$root\vendor\webview2\Microsoft.Web.WebView2.Core.dll" $sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# The console client waits for a result even when invoked from a shell.
& "$fx\csc.exe" /nologo /optimize+ /target:exe /platform:x64 /win32icon:"$root\assets\ABox.ico" /out:"$out\ABoxCmd.exe" /reference:System.Web.Extensions.dll /reference:System.Core.dll "$src\Cli\AWallCmd.cs" "$src\Cli\McpServer.cs" "$src\App\CommandPipe.cs" "$src\App\AppPaths.cs" "$src\Core\Commands\CommandBus.cs" "$src\Core\Commands\AiCommandTool.cs"
if ($LASTEXITCODE -ne 0) { throw 'ABoxCmd build failed' }
$lhmArgs = @("$src\Services\LhmLibrary.cs", "/resource:$src\Services\lhm.lock,ABox.lhm.lock")
$fanArgs = @('/define:FAN_SERVICE', '/reference:System.Management.dll', '/reference:System.ServiceProcess.dll',
  "$src\Platform\Fans\FanInstallation.cs", "$src\Features\Fans\FanPort.cs", "$src\Features\Fans\MsiFanLayout.cs",
  "$src\Platform\Hardware\ControlBoard.cs", "$src\Platform\Hardware\SensorPacket.cs")
& "$fx\csc.exe" /nologo /optimize+ /target:exe /platform:x64 /reference:System.Web.Extensions.dll /out:"$out\ABox.Service.exe" "$src\Services\FanService.cs" "$src\Services\SensorWindowsService.cs" "$src\Features\Fans\FanCurve.cs" "$src\Platform\Fans\FanConflict.cs" @fanArgs @lhmArgs
if ($LASTEXITCODE -ne 0) { throw 'Fan helper build failed' }
& "$fx\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /win32icon:"$root\assets\ABox.ico" /out:"$out\ABox.FanSetup.exe" "$src\Services\SensorSetup.cs" "/resource:$out\ABox.Service.exe,ABox.Service.exe" "/resource:$src\Services\lhm.lock,ABox.lhm.lock" @fanArgs
if ($LASTEXITCODE -ne 0) { throw 'Fan setup build failed' }
& "$fx\csc.exe" /nologo /optimize+ /target:exe /platform:x64 /win32icon:"$root\assets\ABox.ico" /reference:System.Web.Extensions.dll /reference:System.ServiceProcess.dll /out:"$out\ABox.Sensors.exe" "$src\Services\SensorService.cs" "$src\Services\SensorWindowsService.cs" "$src\Platform\Hardware\SensorPacket.cs" "$src\Platform\Hardware\RyzenTimings.cs" @lhmArgs
if ($LASTEXITCODE -ne 0) { throw 'Sensor helper build failed' }
& "$fx\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /win32icon:"$root\assets\ABox.ico" /reference:System.ServiceProcess.dll /out:"$out\ABox.SensorSetup.exe" "$src\Services\SensorSetup.cs" "$src\Platform\Hardware\SensorInstallation.cs" "/resource:$out\ABox.Sensors.exe,ABox.Sensors.exe" "/resource:$src\Services\lhm.lock,ABox.lhm.lock"
if ($LASTEXITCODE -ne 0) { throw 'Sensor setup build failed' }
# Keep existing desktop shortcuts and scripts working. Both names share the original mutex and pipe.
Copy-Item -LiteralPath "$out\ABox.exe" -Destination "$out\AWall.exe" -Force
Copy-Item -LiteralPath "$out\ABoxCmd.exe" -Destination "$out\AWallCmd.exe" -Force
[IO.File]::WriteAllText((Join-Path $out 'ABox.revision'), $revision, [Text.Encoding]::ASCII)
Copy-Item -LiteralPath "$root\tools\Sync-ABoxSource.ps1", "$root\tools\Install-ABoxUpdate.ps1" -Destination $out -Force

Copy-Item "$root\assets\ABox.ico", "$src\Platform\Set-LockImage.ps1", "$root\THIRD-PARTY-NOTICES.md", "$root\vendor\webview2\Microsoft.Web.WebView2.Core.dll", "$root\vendor\webview2\WebView2Loader.dll" -Destination $out -Force
Copy-Item "$root\vendor\webview2\LICENSE.txt" "$out\WebView2-LICENSE.txt" -Force
Copy-Item "$src\Render\scene\*", "$root\vendor\webwallgl\webwallgl.global.min.js" -Destination "$out\scene" -Force
Copy-Item "$root\vendor\webwallgl\LICENSE" "$out\scene\WebWallGL-LICENSE.txt" -Force
Copy-Item "$root\vendor\mediabunny\LICENSE" "$out\scene\Mediabunny-LICENSE.txt" -Force
# Files earlier versions left in the output folder.
'blocks', 'scene\blocks-overlay.js', 'Microsoft.Web.WebView2.Wpf.dll' | ForEach-Object { $p = Join-Path $out $_; if (Test-Path $p) { Remove-Item -LiteralPath $p -Recurse -Force } }
Write-Host "Built $out\ABox.exe, ABoxCmd.exe, ABox.Sensors.exe, ABox.SensorSetup.exe, ABox.FanSetup.exe and ABox.Service.exe"
if (Test-Path "$out\mpv") { Write-Host "Note: $out\mpv (about 120 MB) is left over from an older build; AWall no longer uses mpv, so it can be deleted." }
