Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifacts = & (Join-Path $PSScriptRoot 'get-artifacts-path.ps1')
$env:DOTNET_CLI_HOME = Join-Path $artifacts 'tools/cli'
$env:NUGET_PACKAGES = Join-Path $artifacts 'tools/packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $artifacts 'tools/http-cache'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$dotnet = Join-Path $artifacts 'tools/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
$unixRoot = $root.Replace('\','/')
$gitArgs = @('-c', "safe.directory=$unixRoot", '-C', $root)
$solution = Join-Path $root 'SixEdit.slnx'
$desktop = Join-Path $root 'src/SixEdit.Desktop/SixEdit.Desktop.csproj'
$testProject = Join-Path $root 'tests/SixEdit.Tests/SixEdit.Tests.csproj'
$runId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$logDir = (New-Item -ItemType Directory -Force (Join-Path $artifacts "logs/$runId")).FullName
function Invoke-Dotnet([string]$label, [string[]]$arguments) {
    Push-Location -LiteralPath $root
    try {
        & $dotnet @arguments | Tee-Object -FilePath (Join-Path $logDir "$label.log") | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "$label failed with exit $LASTEXITCODE. See $logDir." }
    } finally { Pop-Location }
}
function Assert-Sdk {
    Push-Location -LiteralPath $root
    try {
        $actual = & $dotnet --version
        $expected = (Get-Content -Raw (Join-Path $root global.json) | ConvertFrom-Json).sdk.version
        if ($LASTEXITCODE -or $actual -ne $expected) { throw "Required .NET SDK $expected at $dotnet" }
    } finally { Pop-Location }
}
function Restore-Solution([bool]$update = $false) {
    $mode = if ($update) { '--force-evaluate' } else { '--locked-mode' }
    Invoke-Dotnet restore @('restore', $solution, $mode, '--configfile', (Join-Path $root 'NuGet.Config'), "-p:Configuration=$Configuration")
}
