param([Parameter(Mandatory=$true)][ValidatePattern('^6edit-Xbox-[a-f0-9]{32}$')][string]$PipeName)
$ErrorActionPreference = 'Stop'
$helper = Join-Path $PSScriptRoot 'Broker.ps1'
if ($helper -match '["\r\n]') { throw 'Unsupported helper path' }
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $helper + '" -PipeName ' + $PipeName
# Windows supplies package identity to this current-user helper. No elevation,
# password prompt, token export or installation is performed by 6edit.
try {
    Invoke-CommandInDesktopPackage -PackageFamilyName 'Microsoft.GamingApp_8wekyb3d8bbwe' -AppId 'Microsoft.Xbox.App' `
        -Command $powershell -Args $arguments -PreventBreakaway -ErrorAction Stop
} catch {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, [IO.Pipes.PipeDirection]::Out)
    try {
        $pipe.Connect(10000)
        $writer = [IO.StreamWriter]::new($pipe, [Text.UTF8Encoding]::new($false))
        $writer.WriteLine('{"error":"Xbox app helper could not start"}')
        $writer.Flush()
    } finally { $pipe.Dispose() }
}
