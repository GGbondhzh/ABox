#requires -Version 5.1
# Run from any directory using 64-bit Windows PowerShell. No ABox program is launched.
[CmdletBinding()]
param([string]$OutputPath = 'test-artifacts\release\ABox-win-x64.zip')

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![Environment]::Is64BitProcess) {
    throw '请使用 64 位 Windows PowerShell 5.1 打包。'
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
if (![IO.Path]::IsPathRooted($OutputPath)) { $OutputPath = Join-Path $root $OutputPath }
$zipPath = [IO.Path]::GetFullPath($OutputPath)
if ([IO.Path]::GetExtension($zipPath) -ne '.zip') { throw '输出路径必须指向 .zip 文件。' }
$run = [Guid]::NewGuid().ToString('N')
$relative = "research\abox-release-$run"
$stage = Join-Path $root $relative
$bin = Join-Path $stage 'bin'
$licenses = Join-Path $bin 'licenses'
$pending = "$zipPath.$run.partial"

# Include the original license and notice texts from pinned NuGet packages.
# Only named entries of pinned archives are extracted, never executable package scripts.
function Export-ABoxNotices($Id, $Version, $Hash, $Entries) {
    $package = "$Id.$Version.nupkg".ToLowerInvariant()
    $cache = Join-Path $root "research\abox-lhm-lib\$package"
    $bytes = [IO.File]::ReadAllBytes($cache)
    $sha = [Security.Cryptography.SHA512]::Create()
    try {
        if ([Convert]::ToBase64String($sha.ComputeHash($bytes)) -cne $Hash) { throw "许可来源校验失败。$package" }
    } finally { $sha.Dispose() }
    $stream = [IO.MemoryStream]::new($bytes, $false)
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    try {
        foreach ($name in $Entries) {
            $entry = $zip.GetEntry($name)
            if (!$entry -or !$entry.Length) { throw "包内许可文件缺失。$package / $name" }
            $dest = "$Id-$name"
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $licenses $dest))
            "bin/licenses/$dest"
        }
    } finally { $zip.Dispose(); $stream.Dispose() }
}

# The desktop updater may inherit a module path without Get-FileHash.
function Get-ABoxStreamDigest([IO.Stream]$Stream) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Stream)).Replace('-', '') }
    finally { $sha.Dispose() }
}
function Get-ABoxFileDigest([string]$Path) {
    $sourceStream = [IO.File]::OpenRead($Path)
    try { return Get-ABoxStreamDigest $sourceStream }
    finally { $sourceStream.Dispose() }
}
function Test-ABoxArchive($File, $Hashes) {
    $archive = [IO.Compression.ZipFile]::OpenRead($File)
    try {
        if ($archive.Entries.Count -ne $Hashes.Count) { throw '压缩包内文件数量异常。' }
        $seen = @{}
        foreach ($entry in $archive.Entries) {
            $key = $entry.FullName
            if ($seen.ContainsKey($key) -or !$Hashes.ContainsKey($key)) { throw "压缩包路径异常。$key" }
            $seen[$key] = $true
            $stream = $entry.Open()
            try {
                if ((Get-ABoxStreamDigest $stream) -ne $Hashes[$key]) {
                    throw "归档校验失败。$key"
                }
            } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
}

# No scan of the development bin, wallpaper library, user profile or git metadata.
# A fixed allowlist also excludes untracked material accidentally copied by a build step.
$files = @(
    'ABox.cmd','AWall.cmd',
    'bin/ABox.exe','bin/ABoxCmd.exe','bin/ABox.Sensors.exe','bin/ABox.SensorSetup.exe','bin/ABox.Service.exe','bin/ABox.FanSetup.exe',
    'bin/ABox.Frames.exe','bin/PresentMon/PresentMon.exe','bin/PresentMon/LICENSE.txt','bin/PresentMon/THIRD_PARTY.txt',
    'bin/AWall.exe','bin/AWallCmd.exe','bin/ABox.ico',
    'bin/Set-LockImage.ps1','bin/THIRD-PARTY-NOTICES.md','bin/WebView2-LICENSE.txt',
    'bin/Microsoft.Web.WebView2.Core.dll','bin/WebView2Loader.dll',
    'bin/scene/index.html','bin/scene/video.html','bin/scene/web-shim.js',
    'bin/scene/webwallgl.global.min.js','bin/scene/WebWallGL-LICENSE.txt','bin/scene/Mediabunny-LICENSE.txt',
    'bin/licenses/LHM.txt','bin/licenses/MPL-2.0.txt'
)
$notices = @{
    'HidSharp' = @('LICENSE.txt')
    'System.Security.AccessControl' = @('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')
    'System.Security.Principal.Windows' = @('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')
    'System.Threading.AccessControl' = @('THIRD-PARTY-NOTICES.TXT')
}
$credits = @'
Hardware monitoring libraries, Windows x64
MPL-2.0 (see MPL-2.0.txt). Unmodified source:
LibreHardwareMonitorLib, copyright LibreHardwareMonitor
https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/c1b6a530f7f29ed8a9028639184ef9ddc02e038f
BlackSharp.Core, BlackSharp.Driver (including HAWK), BlackSharp.Hardware.*, copyright Florian K.
https://github.com/Blacktempel/BlackSharp/tree/db4e5217dbf58e6d1974c9e3f691bff4340d07f4
https://github.com/Blacktempel/BlackSharp.Driver/tree/fbb793f43df4c0de85edb630344b8739ded811a4
https://github.com/Blacktempel/BlackSharp.Hardware/tree/6f655bda77b4691cdedd3427dd8a9a5524b40f6f

HidSharp, Apache-2.0. See HidSharp-LICENSE.txt.
System.* libraries, copyright Microsoft Corporation. All rights reserved.
MIT license text in System.Security.AccessControl-LICENSE.TXT. See also the accompanying notices.

Exact packages:
'@
$research = [IO.Directory]::CreateDirectory((Join-Path $root 'research'))
if ($research.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '临时构建目录不能是目录链接。' }
$null = New-Item -ItemType Directory -Path $stage
try {
    & (Join-Path $root 'build.ps1') -OutputDirectory "$relative\bin"
    & (Join-Path $PSScriptRoot 'Restore-Lhm.ps1') -OutputDirectory $bin -CachePackages
    foreach ($cmd in 'ABox.cmd','AWall.cmd') {
        [IO.File]::Copy((Join-Path $root $cmd), (Join-Path $stage $cmd))
    }
    $revision = 'unknown'
    foreach ($name in 'Sync-ABoxSource.ps1','Install-ABoxUpdate.ps1','ABox.revision') {
        if (Test-Path -LiteralPath (Join-Path $bin $name) -PathType Leaf) { $files += "bin/$name" }
    }
    if ($files -contains 'bin/ABox.revision') {
        $revision = [IO.File]::ReadAllText((Join-Path $bin 'ABox.revision')).Trim()
        if ($revision -notmatch '^(?:[0-9a-f]{40}|unknown)$') { throw '无效的 ABox.revision。' }
    }

    $null = [IO.Directory]::CreateDirectory($licenses)
    [IO.File]::Copy((Join-Path $root 'vendor\mediabunny\LICENSE'), (Join-Path $licenses 'MPL-2.0.txt'))
    $lock = [IO.File]::ReadAllLines((Join-Path $root 'src\Services\lhm.lock'))
    if ($lock.Count -ne 16) { throw '主板监控依赖清单已更改，请核对发行许可。' }
    foreach ($line in $lock) {
        $id, $version, $prefix, $packageHash, $dllHash = $line.Split(' ')
        if ($id -notmatch '^[a-z][a-z0-9.]+$' -or $version -notmatch '^[a-z0-9.-]+$') { throw '无效的主板监控依赖。' }
        $files += "bin/lhm/$id.dll"
        $credits += [Environment]::NewLine + "https://www.nuget.org/packages/$id/$version"
        if ($notices.ContainsKey($id)) {
            $files += @(Export-ABoxNotices $id $version $packageHash $notices[$id])
        }
    }
    [IO.File]::WriteAllText((Join-Path $licenses 'LHM.txt'), $credits, [Text.Encoding]::UTF8)
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($zipPath))
    $hashes = @{}
    $archive = [IO.Compression.ZipFile]::Open($pending, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $files) {
            $file = Join-Path $stage $name
            $hashes[$name] = Get-ABoxFileDigest $file
            if ($name -eq 'bin/PresentMon/PresentMon.exe' -and $hashes[$name] -ne '809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A') {
                throw 'PresentMon x64 校验失败。'
            }
            if ($name -ne 'bin/PresentMon/PresentMon.exe' -and $name -like '*.exe' -and [Reflection.AssemblyName]::GetAssemblyName($file).ProcessorArchitecture -ne 'Amd64') {
                throw "发行程序不是 x64。$name"
            }
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, $name)
        }
    } finally { $archive.Dispose() }
    Test-ABoxArchive $pending $hashes
    if ([IO.File]::Exists($zipPath)) {
        [IO.File]::Replace($pending, $zipPath, [System.Management.Automation.Language.NullString]::Value)
    } else { [IO.File]::Move($pending, $zipPath) }
    Write-Host "已校验 $($files.Count) 个发行文件。版本 $revision"
    [pscustomobject]@{ Algorithm = 'SHA256'; Hash = (Get-ABoxFileDigest $zipPath); Path = $zipPath }
} finally {
    if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) }
    $resolved = (Resolve-Path -LiteralPath $stage).ProviderPath
    if ($resolved -eq (Join-Path $research.FullName "abox-release-$run") -and
        !((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
