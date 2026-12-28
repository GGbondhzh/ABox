#requires -Version 5.1
# Stage a clean package beside the source tree. Swap only after the old process closes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Stage','Swap')][string]$Mode,
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][ValidateSet('bin','bin-desktop')][string]$TargetName,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Expected,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$JobId,
    [string]$Archive,
    [int]$WaitForPid = 0
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$Root = (Resolve-Path -LiteralPath $Root).ProviderPath.TrimEnd('\')
if (!(Test-Path -LiteralPath "$Root\.git") -or !(Test-Path -LiteralPath "$Root\build.ps1" -PathType Leaf)) {
    throw '未找到 ABox 源码目录。请在源码目录下使用桌面版。'
}
$target = Join-Path $Root $TargetName
$job = Join-Path $Root "research\abox-deploy\$JobId"
$incoming = Join-Path $job 'package\bin'
$backup = Join-Path $job 'previous'
$log = Join-Path $job 'install.log'

function Assert-LocalDirectory([string]$Directory) {
    $full = [IO.Path]::GetFullPath($Directory).TrimEnd('\')
    if (!$full.StartsWith("$Root\",[StringComparison]::OrdinalIgnoreCase)) { throw "超出源码目录 $full" }
    while ($full -ne $Root) {
        if (Test-Path -LiteralPath $full) {
            $item = Get-Item -LiteralPath $full -Force
            if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "不允许路径重定向 $full"
            }
        }
        $full = [IO.Path]::GetDirectoryName($full)
    }
}
function Move-ABoxDirectory([string]$From,[string]$To) {
    Assert-LocalDirectory $From
    Assert-LocalDirectory $To
    if (Test-Path -LiteralPath $To) { throw "已存在目标目录 $To" }
    [IO.Directory]::Move($From,$To)
}
function Test-StagedVersion {
    Assert-LocalDirectory $incoming
    if ([IO.File]::ReadAllText("$incoming\ABox.revision").Trim() -cne $Expected) {
        throw '构建版本与确认的云端提交不同，已取消更新。'
    }
    foreach ($name in 'ABox.exe','ABox.Sensors.exe','ABox.SensorSetup.exe','ABox.Service.exe','ABox.FanSetup.exe','ABoxCmd.exe','Sync-ABoxSource.ps1','Install-ABoxUpdate.ps1','ABox.ico','WebView2Loader.dll','scene\WebWallGL-LICENSE.txt') {
        if (!(Test-Path -LiteralPath "$incoming\$name" -PathType Leaf)) { throw "更新包缺少 $name" }
    }
}
Assert-LocalDirectory $job
Assert-LocalDirectory $target
if ($Mode -eq 'Stage') {
    if (Test-Path -LiteralPath $job) { throw '该更新已暂存。' }
    $null = [IO.Directory]::CreateDirectory($job)
    if (!$Archive) {
        $Archive = Join-Path $job 'ABox-win-x64.zip'
        & "$PSHOME\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$Root\tools\Package-ABox.ps1" -OutputPath $Archive
        if ($LASTEXITCODE -ne 0) { throw '构建更新包失败，原程序继续运行。' }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Archive).ProviderPath, "$job\package")
    Test-StagedVersion
    # The fan service treats any ABox.Sensors process as a concurrent chip reader.
    # Use the identical binary under a distinct name only for the offline assembly check.
    $verifier = Join-Path $incoming 'ABox.VerifyLibrary.exe'
    [IO.File]::Copy("$incoming\ABox.Sensors.exe", $verifier)
    try {
        & $verifier --verify-library
        if ($LASTEXITCODE -ne 0) { throw '更新包依赖校验未通过。' }
    } finally {
        Remove-Item -LiteralPath $verifier
    }
    foreach ($setup in 'ABox.SensorSetup.exe','ABox.FanSetup.exe') {
        $check = Start-Process -FilePath "$incoming\$setup" -ArgumentList '--verify-payload' -WindowStyle Hidden -PassThru -Wait
        if ($check.ExitCode -ne 0) { throw "服务安装包校验失败。$setup" }
    }
    Copy-Item -LiteralPath $PSCommandPath -Destination "$job\install.ps1"
    [IO.File]::WriteAllText("$job\staged",$Expected)
    Write-Output "已验证 $Expected"
    exit 0
}

# A normal application update must be handed off by the exact running installation.
# Without a PID, this is a first installation and may never replace an existing folder.
$previous = $false
$swapped = $false
try {
    Test-StagedVersion
    if ([IO.File]::ReadAllText("$job\staged") -cne $Expected) { throw '没有匹配的更新准备记录。' }
    if ($WaitForPid -gt 0) {
        $old = Get-Process -Id $WaitForPid
        if ($old.Path -notin @("$target\ABox.exe","$target\AWall.exe")) { throw '正在运行的程序位置不匹配。' }
        [IO.File]::WriteAllText("$job\ready",$Expected)
        if (!$old.WaitForExit(45000)) { throw '等待旧程序退出超时，保留当前版本。' }
        if (!(Test-Path -LiteralPath "$job\proceed" -PathType Leaf)) { throw '本次安装已取消。' }
        for ($i=0; $i -lt 16; $i++) {
            try { Move-ABoxDirectory $target $backup; $previous=$true; break }
            catch [IO.IOException] { if ($i -eq 15) { throw }; Start-Sleep -Milliseconds 300 }
        }
    } elseif (Test-Path -LiteralPath $target) { throw '首次安装不会覆盖现有程序。' }
    Move-ABoxDirectory $incoming $target
    $swapped = $true
    if ($previous) {
        # The user explicitly chose Update and Restart. Preserve the normal main window.
        $new = Start-Process -FilePath "$target\ABox.exe" -WorkingDirectory $Root -PassThru
        if ($new.WaitForExit(3000)) { throw '新版提前退出，正在恢复旧版。' }
    }
    try { [IO.File]::WriteAllText($log,"Installed $Expected") } catch { Write-Warning '无法写入安装日志。' }
} catch {
    $reason = $_.Exception.Message
    if ($swapped -and $previous) { Move-ABoxDirectory $target "$job\failed" }
    if ($previous) { Move-ABoxDirectory $backup $target }
    if ($WaitForPid -gt 0 -and $old -and $old.HasExited -and (Test-Path -LiteralPath "$target\ABox.exe")) {
        Start-Process -FilePath "$target\ABox.exe" -WorkingDirectory $Root
    }
    try { [IO.File]::WriteAllText($log,$reason) } catch { Write-Warning '无法写入安装日志。' }
    throw
}
