# Offline checks only. No service registration, elevated prompt, startup entry, driver or device access.
[CmdletBinding()]
param([string]$OutputDirectory = 'bin')
$ErrorActionPreference = 'Stop'
$dir = Join-Path (Split-Path -Parent $PSScriptRoot) $OutputDirectory
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$account = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
foreach ($kind in 'Sensor','Fan') {
    $group = $kind + 's'
    $setup = Join-Path $dir "ABox.$($kind)Setup.exe"
    $payload = if ($kind -eq 'Sensor') { 'ABox.Sensors.exe' } else { 'ABox.Service.exe' }
    $hostPath = Join-Path $dir $payload
    $probe = Start-Process -FilePath $setup -ArgumentList '--verify-payload' -PassThru -Wait -WindowStyle Hidden
    if ($probe.ExitCode -ne 0) { throw "$kind payload verification failed." }
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($setup))
    $stream = $assembly.GetManifestResourceStream($payload)
    if (!$stream) { throw "Missing embedded $payload." }
    try {
        if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $hostPath).Hash) {
            throw "Embedded $payload differs from the packaged one."
        }
    } finally { $stream.Dispose() }
    $policy = $assembly.GetType("AWall.$($kind)Installation",$true)
    if ($kind -eq 'Sensor') {
        $auto = $policy.GetMethod('AutoConnect',$flags)
        foreach ($installed in $false,$true) {
            foreach ($choice in $null,'off','on') {
                if ($auto.Invoke($null,@($installed,$choice)) -ne ($installed -and $choice -ne 'off')) { throw 'Unexpected startup policy.' }
            }
        }
    } else {
        # Compare metadata only. Never invoke the install/update/remove commands.
        $version = [Version]$policy.GetField('ServiceVersion',$flags).GetValue($null)
        $worker = [Reflection.AssemblyName]::GetAssemblyName($hostPath)
        $compare = $policy.GetMethod('CompareMetadata',$flags)
        if ($worker.Version -ne $version -or $assembly.GetName().Version -ne $version -or
            $policy.GetMethod('CompareVersion',$flags).Invoke($null,@([string]$hostPath)) -ne 0) {
            throw 'Fan setup and worker versions differ.'
        }
        $worker.Version = [Version]'0.0.0.0'
        if ($compare.Invoke($null,@($worker)) -ge 0) { throw 'Original fan worker is not marked for upgrade.' }
        $worker.Version = [Version]::new(($version.Major + 1),0,0,0)
        if ($compare.Invoke($null,@($worker)) -le 0) { throw 'Newer fan worker could be downgraded.' }
        $rejected = $false
        try { $null = $compare.Invoke($null,@($assembly.GetName())) }
        catch { if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) { throw }; $rejected = $true }
        if (!$rejected) { throw 'Accepted setup executable as the worker.' }
    }
    if ($policy.GetField('Name',$flags).GetValue($null) -cne "ABox$group") { throw "Unexpected $kind service name." }
    $image = $policy.GetProperty('Image',$flags).GetValue($null,$null)
    $path = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) "ABox $group\$payload"
    if ($image -cne ('"' + $path + '" --service ' + $account)) { throw "Unexpected $kind service command." }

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
    if ($endpoint.Invoke($null,(,([string[]]@($token)))) -cne "ABox.$group.$token") { throw "Bad $kind endpoint." }
    foreach ($bad in @('', 'invalid', "path\$token", [Guid]::Empty.ToString('N'), 'shutdown', @(), @($token,'extra'))) {
        try { $null=$endpoint.Invoke($null,(,([string[]]@($bad)))) }
        catch { if ($_.Exception.GetBaseException() -is [ArgumentException]) { continue }; throw }
        throw "Accepted a malformed $kind endpoint."
    }
}
Write-Output 'PASS sensor startup policy, fan worker versions, service permissions, local endpoints and embedded payloads.'
