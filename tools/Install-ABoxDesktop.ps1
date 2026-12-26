#requires -Version 5.1
# Install the packaged desktop copy beside the shared library. Later updates run from Settings.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'bin-desktop'
$exe = Join-Path $dest 'ABox.exe'
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
if (!$desktop -or !(Test-Path -LiteralPath $desktop -PathType Container)) { throw '没有找到当前用户的桌面。' }
$link = Join-Path $desktop 'ABox.lnk'
$shell = New-Object -ComObject WScript.Shell
if ((Test-Path -LiteralPath $link) -and ($shell.CreateShortcut($link).TargetPath -ne $exe)) {
    throw "桌面已有其他同名快捷方式，已保留。$link"
}
if (!(Test-Path -LiteralPath $dest)) {
    $archive = Join-Path $root 'test-artifacts\release\ABox-win-x64.zip'
    & (Join-Path $PSScriptRoot 'Package-ABox.ps1') -OutputPath $archive
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('bin/ABox.revision').Open())
        try { $revision = $reader.ReadToEnd().Trim() } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
    if ($revision -notmatch '^[0-9a-f]{40}$') { throw '桌面版需从 Git 仓库构建。' }
    $jobId = [Guid]::NewGuid().ToString('N')
    $installer = Join-Path $PSScriptRoot 'Install-ABoxUpdate.ps1'
    $argsCommon = @('-Root',$root,'-TargetName','bin-desktop','-Expected',$revision,'-JobId',$jobId)
    foreach ($mode in 'Stage','Swap') {
        & "$PSHOME\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $installer -Mode $mode @argsCommon -Archive $archive
        if ($LASTEXITCODE -ne 0) { throw "安装失败。$mode" }
    }
}
if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or ((Get-Item -LiteralPath $dest).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw '桌面版目录异常，未创建快捷方式。'
}
$shortcut = $shell.CreateShortcut($link)
$shortcut.TargetPath = $exe
$shortcut.Arguments = ''
$shortcut.WorkingDirectory = $root
$shortcut.IconLocation = "$exe,0"
$shortcut.Description = 'ABox · Windows 工具箱'
$shortcut.WindowStyle = 1
$shortcut.Save()
if ($shell.CreateShortcut($link).TargetPath -ne $exe) { throw '快捷方式校验失败。' }
Write-Output "桌面快捷方式已就绪。$link"
Write-Output "程序位置 $exe"
