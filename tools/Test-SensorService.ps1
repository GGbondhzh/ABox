# Offline checks only. No service registration, elevated prompt, startup entry, driver or device access.
[CmdletBinding()]
param([string]$OutputDirectory = 'bin')
$ErrorActionPreference = 'Stop'
$dir = Join-Path (Split-Path -Parent $PSScriptRoot) $OutputDirectory
$setup = Join-Path $dir 'ABox.SensorSetup.exe'
$hostPath = Join-Path $dir 'ABox.Sensors.exe'
$probe = Start-Process -FilePath $setup -ArgumentList '--verify-payload' -PassThru -Wait -WindowStyle Hidden
if ($probe.ExitCode -ne 0) { throw 'Sensor payload verification failed.' }
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($setup))
$stream = $assembly.GetManifestResourceStream('ABox.Sensors.exe')
try {
    if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $hostPath).Hash) {
        throw 'Embedded reader differs from the packaged one.'
    }
} finally { $stream.Dispose() }
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$policy = $assembly.GetType('AWall.SensorInstallation',$true)
$auto = $policy.GetMethod('AutoConnect',$flags)
foreach ($installed in $false,$true) {
    foreach ($choice in $null,'off','on') {
        if ($auto.Invoke($null,@($installed,$choice)) -ne ($installed -and $choice -ne 'off')) { throw 'Unexpected startup policy.' }
    }
}
$account = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$image = $policy.GetProperty('Image',$flags).GetValue($null,$null)
if ($image -cne ('"' + [Environment]::GetFolderPath('ProgramFiles') + '\ABox Sensors\ABox.Sensors.exe" --service ' + $account)) {
    throw 'Unexpected service command.'
}
$acl = $assembly.GetType('AWall.SensorSetup',$true).GetMethod('Access',$flags).Invoke($null,@($account))
$rules = [Security.AccessControl.RawSecurityDescriptor]::new($acl,0).DiscretionaryAcl
if ($rules.Count -ne 3) { throw 'Unexpected service access list.' }
$expected = @{'S-1-5-18'=0xF01FF; 'S-1-5-32-544'=0xF01FF}
$expected[$account]=0x14
foreach ($rule in $rules) {
    if ($rule.AceType -ne 'AccessAllowed' -or $rule.AccessMask -ne $expected[$rule.SecurityIdentifier.Value]) { throw 'Unexpected service permissions.' }
    $expected.Remove($rule.SecurityIdentifier.Value)
}
if ($expected.Count) { throw 'Missing service access rule.' }
$hostAssembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($hostPath))
$endpoint = $hostAssembly.GetType('AWall.SensorWindowsService',$true).GetMethod('Endpoint',$flags)
$token=[Guid]::NewGuid().ToString('N')
if ($endpoint.Invoke($null,(,([string[]]@($token)))) -cne "ABox.Sensors.$token") { throw 'Bad endpoint.' }
foreach ($bad in @('', 'invalid', "path\$token", [Guid]::Empty.ToString('N'), 'shutdown')) {
    try { $null=$endpoint.Invoke($null,(,([string[]]@($bad)))) }
    catch { if ($_.Exception.GetBaseException() -is [ArgumentException]) { continue }; throw }
    throw 'Accepted a malformed endpoint.'
}
Write-Output 'PASS sensor startup policy, service permissions, local endpoint and embedded payload.'
