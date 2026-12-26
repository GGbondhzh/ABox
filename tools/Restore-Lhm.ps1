#requires -Version 5.1
# Restore the Windows x64 .NET Framework 4.7.2 LHM library only.
# This script never constructs Computer, calls a device API, installs a driver or requests elevation.
# Source: https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.7-pre809
# Upstream commit c1b6a530f7f29ed8a9028639184ef9ddc02e038f. System.Management is built into .NET Framework.
[CmdletBinding()]
param(
    [string]$OutputDirectory = 'bin',
    [switch]$VerifyOnly,
    [switch]$CachePackages
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![Environment]::Is64BitProcess) {
    throw '请使用 64 位 Windows PowerShell 5.1 运行此脚本。'
}
$root = Split-Path -Parent $PSScriptRoot
if (![IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory = Join-Path $root $OutputDirectory }
$target = [IO.Path]::GetFullPath((Join-Path $OutputDirectory 'lhm'))
$cache = Join-Path $root 'research\abox-lhm-lib'

# Package ID, version, runtime folder, SHA-512 (NuGet V3 catalog), SHA-256 (extracted DLL).
# Only exact runtime assets are accepted. No package installation or install scripts.
$lock = [IO.File]::ReadAllText((Join-Path $root 'src\Services\lhm.lock')).Trim()
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.Net.Http

function Get-LhmDigest([byte[]]$Bytes, [switch]$Package) {
    if ($Package) { $algorithm = [Security.Cryptography.SHA512]::Create() }
    else { $algorithm = [Security.Cryptography.SHA256]::Create() }
    try {
        $digest = $algorithm.ComputeHash($Bytes)
        if ($Package) { return [Convert]::ToBase64String($digest) }
        return [BitConverter]::ToString($digest).Replace('-', '')
    } finally { $algorithm.Dispose() }
}

function Read-LhmAsset($Item, [byte[]]$Package) {
    if ((Get-LhmDigest $Package -Package) -cne $Item.PackageHash) {
        throw "NuGet 包 SHA-512 不匹配，停止恢复。请核对 $($Item.Package)"
    }
    $stream = [IO.MemoryStream]::new($Package, $false)
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    $output = [IO.MemoryStream]::new()
    try {
        $entry = $archive.GetEntry($Item.Asset)
        if ($null -eq $entry) { throw "包内缺少 $($Item.Asset)" }
        $inputStream = $entry.Open()
        try { $inputStream.CopyTo($output) } finally { $inputStream.Dispose() }
        return ,$output.ToArray()
    } finally { $output.Dispose(); $archive.Dispose(); $stream.Dispose() }
}

$items = foreach ($line in ($lock -split '\r?\n')) {
    $id, $version, $prefix, $packageHash, $dllHash = $line.Split(' ')
    if ($id -notmatch '^[a-z][a-z0-9.]+$' -or $version -notmatch '^[a-z0-9.-]+$') { throw '无效的依赖名称或版本。' }
    $package = "$id.$version.nupkg".ToLowerInvariant()
    [pscustomobject]@{
        File = Join-Path $target "$id.dll"
        Asset = "$prefix$id.dll"
        Package = $package
        Cache = Join-Path $cache $package
        Uri = "https://api.nuget.org/v3-flatcontainer/$($id.ToLowerInvariant())/$version/$package"
        PackageHash = $packageHash
        DllHash = $dllHash
        Download = $null
        Exists = $false
        Bytes = $null
    }
}
if (Test-Path -LiteralPath $target) {
    $dir = Get-Item -LiteralPath $target -Force
    if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "目标不是常规文件夹，已停止。$target"
    }
    foreach ($existing in Get-ChildItem -LiteralPath $target -Force) {
        if ($existing.FullName -notin $items.File -or $existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "发现清单外的文件或链接，已保留原目录。$($existing.FullName)"
        }
    }
}

# Preflight all existing files before fetching missing ones. Cache reads also require the pinned hash.
foreach ($item in $items) {
    if (Test-Path -LiteralPath $item.File) {
        $item.Bytes = [IO.File]::ReadAllBytes($item.File)
        if ((Get-LhmDigest $item.Bytes) -cne $item.DllHash) { throw "已有文件校验失败，未覆盖。$($item.File)" }
        $item.Exists = $true
    } elseif ($VerifyOnly) { throw "缺少文件。$($item.File)" }
}

$http = [Net.Http.HttpClient]::new()
$http.Timeout = [TimeSpan]::FromMinutes(2)
try {
    foreach ($item in $items) {
        if ($item.Exists) { continue }
        if (Test-Path -LiteralPath $item.Cache -PathType Leaf) {
            $item.Bytes = Read-LhmAsset $item ([IO.File]::ReadAllBytes($item.Cache))
        } else {
            $item.Download = $http.GetByteArrayAsync($item.Uri)
        }
    }
    foreach ($item in $items) {
        if ($item.Download) {
            $item.Bytes = Read-LhmAsset $item ($item.Download.GetAwaiter().GetResult())
        }
        if ((Get-LhmDigest $item.Bytes) -cne $item.DllHash) { throw "程序集 SHA-256 不匹配。$($item.File)" }
        # Packaging also needs the original notices. Publish only verified packages, without replacing any cache entry.
        if ($CachePackages -and $item.Download) {
            foreach ($dir in (Join-Path $root 'research'), $cache) {
                if ([IO.Directory]::CreateDirectory($dir).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                    throw "缓存目录不能是目录链接。$dir"
                }
            }
            $pending = Join-Path $cache ([IO.Path]::GetRandomFileName())
            $writer = [IO.File]::Open($pending, [IO.FileMode]::CreateNew)
            try {
                try { $writer.Write($item.Download.Result, 0, $item.Download.Result.Length) }
                finally { $writer.Dispose() }
                try { [IO.File]::Move($pending, $item.Cache) }
                catch [IO.IOException] {
                    # A concurrent packager can win the race. Accept its copy only after verification.
                    if (![IO.File]::Exists($item.Cache) -or
                        (Get-LhmDigest ([IO.File]::ReadAllBytes($item.Cache)) -Package) -cne $item.PackageHash) { throw }
                }
            } finally { if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) } }
        }
    }
} finally { $http.Dispose() }

# Reflection-only loading cannot execute module code. Check the transitive references using
# .NET Framework's assembly unification policy, without instantiating HardwareDriver.
$assemblies = @{}
foreach ($item in $items) {
    $assembly = [Reflection.Assembly]::ReflectionOnlyLoad([byte[]]$item.Bytes)
    $assemblies[$assembly.GetName().Name] = $assembly
}
foreach ($assembly in $assemblies.Values) {
    foreach ($reference in $assembly.GetReferencedAssemblies()) {
        if ($assemblies.ContainsKey($reference.Name)) {
            if ($assemblies[$reference.Name].FullName -ne $reference.FullName) { throw "依赖版本不匹配。$reference" }
        } else {
            $binding = [AppDomain]::CurrentDomain.ApplyPolicy($reference.FullName)
            $null = [Reflection.Assembly]::ReflectionOnlyLoad($binding)
        }
    }
}
$lhm = $assemblies['LibreHardwareMonitorLib']
$type = $lhm.GetType('LibreHardwareMonitor.Hardware.Motherboard.Lpc.Nct677X', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public,DeclaredOnly'
$bits = $type.GetField('FAN_CONTROL_MODE_BIT', $flags)
$methods = @($type.GetMethods($flags) | Where-Object { $_.Name -in 'IsNct6687DrFanControlValid', 'TryApplyNct6687DrFanControl' } | ForEach-Object { $_.ToString() })
if ($bits.FieldType -ne [int[]] -or
    'Boolean IsNct6687DrFanControlValid(Int32)' -notin $methods -or
    'Boolean TryApplyNct6687DrFanControl(Int32, Byte, Byte)' -notin $methods -or
    'Set6687DRControl' -in $type.GetMethods(($flags -bor [Reflection.BindingFlags]::Static)).Name) {
    throw 'NCT6687DR 直接 PWM 控制接口不兼容。'
}

if (!$VerifyOnly) {
    $null = [IO.Directory]::CreateDirectory($target)
    # Publish the entry DLL last. A concurrent restore cannot replace an existing file.
    foreach ($item in ($items | Sort-Object { $_.Asset -like '*/LibreHardwareMonitorLib.dll' })) {
        if ($item.Exists) { continue }
        $file = [IO.File]::Open($item.File, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $file.Write($item.Bytes, 0, $item.Bytes.Length) } finally { $file.Dispose() }
    }
}
Write-Output "已核对 LHM 0.9.7-pre809（net472，win-x64）及依赖，共 $($items.Count) 个程序集。$target"
