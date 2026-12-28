#requires -Version 5.1
# Exercise the compiled CLI over its actual stdio transport. -Live adds read-only queries.
[CmdletBinding()]
param([string]$Path, [switch]$Live)
$ErrorActionPreference = 'Stop'
if (!$Path) { $Path = Join-Path $PSScriptRoot '..\bin\ABoxCmd.exe' }
$exe = (Resolve-Path -LiteralPath $Path).ProviderPath
$utf8 = [Text.UTF8Encoding]::new($false)

function Assert-Mcp($Condition, [string]$Label) {
    if (!$Condition) { throw "MCP check failed: $Label" }
}

function Invoke-McpSession([string[]]$Lines, [string]$Flags = '--mcp') {
    $info = [Diagnostics.ProcessStartInfo]::new($exe, $Flags)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $info.RedirectStandardOutput = $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $info.StandardErrorEncoding = $utf8
    $process = [Diagnostics.Process]::Start($info)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $writer = [IO.StreamWriter]::new($process.StandardInput.BaseStream, $utf8)
        foreach ($line in $Lines) { $writer.WriteLine($line) }
        $writer.Dispose()
        if (!$process.WaitForExit(45000)) {
            $process.Kill()
            throw 'MCP process did not exit after stdin closed.'
        }
        Assert-Mcp ($process.ExitCode -eq 0 -and !$errors.Result) "exit $($process.ExitCode) $($errors.Result)"
        foreach ($line in ($output.Result.Trim() -split '\r?\n')) {
            $reply = $line | ConvertFrom-Json
            Assert-Mcp ($reply.jsonrpc -ceq '2.0') 'JSON-RPC envelope'
            $reply
        }
    } finally { $process.Dispose() }
}

$hello = '{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"abox-test","version":"1.0"}}}'
$ready = '{"jsonrpc":"2.0","method":"notifications/initialized"}'
$list = '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
$readOnly = @('abox_hardware_status','abox_hardware_temperature','abox_hardware_history','abox_wallpaper_status','abox_scene_list','abox_scene_preview')
$writes = @('abox_wallpaper_pause','abox_wallpaper_resume','abox_wallpaper_next')
$requests = @(
    $hello, $ready, $list
    '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"abox_wallpaper_pause"}}'
    '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"abox_scene_preview","arguments":{"name":"gaming","preview":"off"}}}'
    '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"abox_scene_preview","arguments":{"name":"other"}}}'
    '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"abox_hardware_status","arguments":{"command":"app.exit"}}}'
    '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"abox_scene_preview","arguments":[]}}'
    '{"jsonrpc":"2.0","id":7,"method":"bad/method"}'
    '{'
    '{"jsonrpc":"2.0","id":"still-alive","method":"ping"}'
)
$r = @(Invoke-McpSession $requests)
Assert-Mcp ($r.Count -eq 10 -and $r[0].result.protocolVersion -ceq '2025-11-25') 'handshake and silent notification'
$tools = $r[1].result.tools
Assert-Mcp (($tools.name -join ',') -ceq ($readOnly -join ',')) 'read-only tool allowlist'
Assert-Mcp (!($tools | Where-Object { !$_.annotations.readOnlyHint -or $_.inputSchema.additionalProperties })) 'annotations and schemas'
Assert-Mcp (($tools[-1].inputSchema.properties.name.enum -join ',') -ceq 'daily,gaming,cinema,focus') 'scene allowlist'
Assert-Mcp ($r[2].error.code -eq -32602) 'write tool disabled'
foreach ($i in 3..5) { Assert-Mcp ($r[$i].result.isError -and $r[$i].id -eq $i) "argument rejection $i" }
Assert-Mcp ($r[6].error.code -eq -32602 -and $r[7].error.code -eq -32601) 'request and method errors'
Assert-Mcp ($r[8].error.code -eq -32700 -and $r[9].id -ceq 'still-alive') 'parse error recovery'
$r = @(Invoke-McpSession @($hello,'',(('x' * 65537) + $list),$list))
Assert-Mcp ($r.Count -eq 4 -and $r[1].error.code -eq -32700 -and $r[2].error.code -eq -32700 -and $r[3].id -eq 1) 'empty and oversized lines do not end the session'

$r = @(Invoke-McpSession @($hello,$ready,$list,'{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"fan.profile"}}') '--mcp --allow-wallpaper')
Assert-Mcp (($r[1].result.tools.name -join ',') -ceq (($readOnly + $writes) -join ',')) 'opt-in wallpaper controls only'
Assert-Mcp ($r[2].error.code -eq -32602) 'no unrestricted command passthrough'
$r = @(Invoke-McpSession @(
    '{"jsonrpc":"2.0","id":"probe","method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}'
    '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}'
    '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2099-01-01","io.modelcontextprotocol/clientCapabilities":{}}}}'
    '{"jsonrpc":"2.0","id":3,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}'
))
Assert-Mcp ($r[0].result.supportedVersions -contains '2026-07-28' -and $r[0].result._meta.'io.modelcontextprotocol/serverInfo'.name -ceq 'abox') 'discovery'
Assert-Mcp ($r[1].result.resultType -ceq 'complete' -and $r[1].result.tools.Count -eq $readOnly.Count) 'stateless tools/list'
Assert-Mcp ($r[2].error.code -eq -32022 -and $r[3].error.code -eq -32602) 'version and required metadata'
Write-Output 'MCP protocol and access checks passed.'

if ($Live) {
    $requests = @($hello,$ready)
    foreach ($name in $readOnly) {
        $arguments = @{}
        if ($name -eq 'abox_scene_preview') { $arguments.name = 'gaming' }
        $requests += (@{jsonrpc='2.0'; id=$name; method='tools/call'; params=@{name=$name; arguments=$arguments}} | ConvertTo-Json -Depth 5 -Compress)
    }
    $r = @(Invoke-McpSession $requests)
    Assert-Mcp ($r.Count -eq ($readOnly.Count + 1)) 'one response per request'
    foreach ($reply in $r[1..$readOnly.Count]) {
        $result = $reply.result
        Assert-Mcp (!$result.isError -and $result.structuredContent.ok) "$($reply.id) $($result.content[0].text)"
        Assert-Mcp (($result.content[0].text | ConvertFrom-Json).ok) "$($reply.id) JSON text"
        if ($reply.id -eq 'abox_wallpaper_status') {
            foreach ($display in $result.structuredContent.data.displays) {
                Assert-Mcp (!$display.PSObject.Properties['file']) 'wallpaper file path omitted'
            }
        }
        if ($reply.id -eq 'abox_scene_preview') {
            Assert-Mcp ($result.structuredContent.data.Count -gt 0 -and !($result.structuredContent.data -notmatch '^[a-z]+\.[a-z]+$')) 'scene action names only'
        }
    }
    Write-Output "Live read-only MCP tools passed ($($readOnly.Count))."
}
