#requires -Version 5.1
# Check updates against the installed revision. Only -Apply may move the checkout.
param(
    [string]$Root,
    [string]$Revision,
    [switch]$Apply,
    [string]$Expected
)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
$repository = 'https://github.com/GGbondhzh/ABox.git'
$shaPattern = '\A[0-9a-fA-F]{40}\z'

# Arguments are constants or full hex object IDs. Do not invoke a shell or
# mix Git's progress stream with the UTF-8 JSON consumed by ABox.
function Invoke-ABoxGit([string]$Arguments, [string]$Failure) {
    $process = [Diagnostics.Process]::new()
    $start = $process.StartInfo
    $start.FileName = $git
    $start.WorkingDirectory = $directory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $utf8
    $start.StandardErrorEncoding = $utf8
    $start.Arguments = '-c "safe.directory=' + $safeDirectory + '" -c http.sslBackend=openssl ' +
        '-c credential.helper= -c credential.interactive=false -c core.askPass= ' +
        '-c core.hooksPath=NUL -c core.fsmonitor=false -c i18n.logOutputEncoding=utf-8 ' +
        '-c http.lowSpeedLimit=1 -c http.lowSpeedTime=25 --no-optional-locks --no-replace-objects ' + $Arguments
    foreach ($key in @('GIT_DIR','GIT_WORK_TREE','GIT_INDEX_FILE','GIT_COMMON_DIR','GIT_OBJECT_DIRECTORY',
        'GIT_ALTERNATE_OBJECT_DIRECTORIES','GIT_NAMESPACE','GIT_ASKPASS','SSH_ASKPASS','GIT_CONFIG_PARAMETERS','GIT_CONFIG_COUNT')) {
        $start.EnvironmentVariables.Remove($key)
    }
    $start.EnvironmentVariables['GIT_TERMINAL_PROMPT'] = '0'
    $start.EnvironmentVariables['GCM_INTERACTIVE'] = 'Never'
    try {
        [void]$process.Start()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $null = $errors.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw $Failure }
        return $output.GetAwaiter().GetResult().TrimEnd([char[]](13,10))
    } finally {
        $process.Dispose()
    }
}

function Get-ABoxCommit([string]$Ref, [string]$Failure) {
    $id = Invoke-ABoxGit "rev-parse --verify $Ref^{commit}" $Failure
    if ($id -notmatch $shaPattern) { throw $Failure }
    return $id
}

function Confirm-ABoxCheckout {
    $wrongBranch = '源码不在 main 分支，请先手动切回 main。'
    if ((Invoke-ABoxGit 'symbolic-ref --quiet HEAD' $wrongBranch) -cne 'refs/heads/main') { throw $wrongBranch }
    $gitDir = Invoke-ABoxGit 'rev-parse --absolute-git-dir' '无法检查 Git 操作状态。'
    foreach ($marker in @('MERGE_HEAD','CHERRY_PICK_HEAD','REVERT_HEAD','rebase-merge','rebase-apply','sequencer','BISECT_START','index.lock')) {
        if (Test-Path -LiteralPath (Join-Path $gitDir $marker)) { throw '源码目录中还有未完成的 Git 操作。' }
    }
    $changes = Invoke-ABoxGit 'status --porcelain=v1 --untracked-files=no --ignore-submodules=none' '无法检查源码改动。'
    if ($changes) { throw '源码中有未提交或已暂存的改动，请先处理再更新。' }
    # build.ps1 picks up source files recursively. Include ignored files here.
    $extra = Invoke-ABoxGit 'ls-files --others -- ":(icase,glob)src/**/*.cs"' '无法检查额外的 C# 源码。'
    if ($extra) { throw 'src 下有未跟踪的 C# 源码，请移出后再更新。' }
}

try {
    if ($Revision -notmatch $shaPattern) { throw '安装版缺少有效的提交编号。' }
    if ($Apply -and $Expected -notmatch $shaPattern) { throw '请先检查更新并确认目标版本。' }
    if (!$Root -or !(Test-Path -LiteralPath $Root -PathType Container)) { throw '找不到源码目录。' }
    $directory = (Get-Item -LiteralPath $Root -Force).FullName
    $safeDirectory = $directory.Replace('\','/').TrimEnd('/')
    $git = Join-Path $env:LOCALAPPDATA 'Programs\ABox\MinGit\cmd\git.exe'
    if (!(Test-Path -LiteralPath $git -PathType Leaf)) {
        $git = (Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
        if (!$git) { throw '未找到 Git。请安装 Git for Windows 后重试。' }
    }
    $badRoot = '请选择 ABox 源码仓库的根目录。'
    $top = Invoke-ABoxGit 'rev-parse --show-toplevel' $badRoot
    if ($top.Replace('\','/').TrimEnd('/') -ne $safeDirectory) { throw $badRoot }
    $badOrigin = '源码的 origin 与 ABox 官方仓库不匹配。'
    # Check both the configured value and the effective URL after insteadOf.
    if ((Invoke-ABoxGit 'config --get-all remote.origin.url' $badOrigin) -cne $repository -or
        (Invoke-ABoxGit 'remote get-url --all origin' $badOrigin) -cne $repository) { throw $badOrigin }
    $null = Invoke-ABoxGit ('fetch --no-tags --no-prune --no-write-fetch-head --no-recurse-submodules ' +
        '--no-auto-maintenance --refmap= origin refs/heads/main:refs/remotes/origin/main') '无法从 GitHub 获取 ABox 更新，请检查网络后重试。'

    $current = $Revision.ToLowerInvariant()
    $latest = Get-ABoxCommit 'refs/remotes/origin/main' '找不到远端 main 分支。'
    if ($Apply -and $Expected -ne $latest) { throw '远端版本已变化，请重新检查并确认更新。' }
    $missing = '无法核对安装版的提交记录，请检查源码目录与版本。'
    if ((Get-ABoxCommit $current $missing) -cne $current) { throw $missing }
    $head = Get-ABoxCommit 'HEAD' '无法获取当前源码版本。'
    $null = Invoke-ABoxGit "merge-base --is-ancestor $current $latest" '安装版领先于远端或与远端分叉，已阻止降级。'
    $null = Invoke-ABoxGit "merge-base --is-ancestor $head $latest" '本地源码领先于远端或与远端分叉，无法快进。'
    $count = [int](Invoke-ABoxGit "rev-list --count $current..$latest" '无法统计更新。')
    $summary = @()
    if ($count -gt 0) {
        $lines = Invoke-ABoxGit "log --no-show-signature --no-decorate -5 --format=%s $current..$latest" '无法读取更新摘要。'
        if ($lines) { $summary = @($lines -split '\r?\n') }
    }

    if ($Apply) {
        Confirm-ABoxCheckout
        if ($head -ne $latest) {
            # --no-optional-locks leaves clean files with a changed timestamp
            # stale in the index. Refresh stat data only, without staging files.
            $null = Invoke-ABoxGit 'update-index --refresh' '源码状态已变化，请重新检查本地改动。'
            # Dry run first. Protect ignored as well as untracked files at merge time.
            $null = Invoke-ABoxGit "read-tree --dry-run -u -m $head $latest" '更新与本地文件冲突，已停止更新。'
            if ((Get-ABoxCommit 'HEAD' $badRoot) -ne $head) { throw '本地源码版本已变化，请重新检查。' }
            $null = Invoke-ABoxGit ("-c branch.main.mergeOptions=--ff-only merge --ff-only --no-autostash " +
                "--no-overwrite-ignore --no-edit --no-stat $latest") '无法安全快进，请检查本地文件冲突。'
        }
        Confirm-ABoxCheckout
        if ((Get-ABoxCommit 'HEAD' $badRoot) -ne $latest) { throw '源码更新后版本不匹配，请重新检查。' }
        $message = '源码已就绪。'
    } elseif ($count -eq 0) { $message = '当前已是最新版本。' }
    else { $message = "发现 $count 个新提交。" }
    $result = [ordered]@{ok=$true;current=$current;latest=$latest;count=$count;summary=$summary;message=$message}
} catch {
    $result = [ordered]@{ok=$false;message=$_.Exception.Message}
}
[Console]::WriteLine((ConvertTo-Json -InputObject $result -Depth 4 -Compress))
if (!$result.ok) { exit 1 }
exit 0
