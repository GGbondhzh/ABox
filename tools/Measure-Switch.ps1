# Measures wallpaper switch latency against the running ABox through its command pipe.
# Usage: powershell -File tools\Measure-Switch.ps1 [-Rounds 2]
# For each switch it reports first-new-pixel (cover/preview visible), live-ready and complete times
# read back from %LOCALAPPDATA%\AWall\transitions.log, plus ABox CPU / memory while idle-playing.
param([int]$Rounds=2,[string[]]$Files=@('horizon-sky-wanderer-moewalls-com','流萤4K动态壁纸','极光流动','三维点阵海浪','Waves','Glass Eye'))
$ErrorActionPreference='Stop'
$cmd=Join-Path $PSScriptRoot '..\bin\ABoxCmd.exe'
$log=Join-Path $env:LOCALAPPDATA 'AWall\transitions.log'
function Phase($lines,$name){foreach($l in $lines){if($l -match "phase=(?:$name)\b.* elapsedMs=(?<ms>\d+)"){return [int]$matches.ms}};return $null}
$rows=@()
for($r=0;$r -lt $Rounds;$r++){
 foreach($f in $Files){
  $before=@(Get-Content -LiteralPath $log -Encoding UTF8).Count
  & $cmd wallpaper.apply "file=$f" | Out-Null
  $sw=[Diagnostics.Stopwatch]::StartNew()
  do{Start-Sleep -Milliseconds 100;$new=@(Get-Content -LiteralPath $log -Encoding UTF8 | Select-Object -Skip $before)}
  until(($new -match 'phase=(complete|swap-complete|rollback|swap-failed)') -or $sw.ElapsedMilliseconds -gt 20000)
  $rows+=[pscustomobject]@{file=$f;firstPixel=(Phase $new '(preview-shown|covers-ready)');ready=(Phase $new '(all-content-ready|swap-ready)');complete=(Phase $new '(complete|swap-complete)')}
  Start-Sleep -Milliseconds 2500
 }
}
$rows | Format-Table -AutoSize
$p=Get-Process ABox,AWall -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$p) { throw 'ABox is not running.' }
$c=$p.TotalProcessorTime;Start-Sleep 10;$p.Refresh()
'ABox CPU {0:N2}% (10 s), working set {1:N0} MB, private {2:N0} MB' -f (($p.TotalProcessorTime-$c).TotalMilliseconds/100/[Environment]::ProcessorCount),($p.WorkingSet64/1MB),($p.PrivateMemorySize64/1MB)
