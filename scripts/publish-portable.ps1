param([ValidateSet('Release')][string]$Configuration = 'Release')
. (Join-Path $PSScriptRoot 'common.ps1')
Assert-Sdk
Restore-Solution
$revision = & git @gitArgs rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot identify source revision.' }
$buildDir = Join-Path $artifacts "portable/$runId"
$staging = Join-Path $buildDir 'unpublished'
$payload = Join-Path $buildDir 'win-x64'
New-Item -ItemType Directory $staging | Out-Null
function Get-Inputs {
    $inputs = @('global.json','Directory.Build.props','SixEdit.slnx','NuGet.Config')
    $inputs += (Get-ChildItem (Join-Path $root 'src'),(Join-Path $root 'tests'),(Join-Path $root 'scripts') -File -Recurse | ForEach-Object { $_.FullName.Substring($root.Length+1) })
    foreach ($item in ($inputs | Sort-Object)) {
        [ordered]@{path=$item; sha256=(Get-FileHash -LiteralPath (Join-Path $root $item)).Hash}
    }
}
$before = @(Get-Inputs)
Invoke-Dotnet publish @('publish', $desktop, '-c', $Configuration, '--no-restore', '--self-contained', 'true', '-r', 'win-x64', '-o', $staging, "-bl:$logDir/publish.binlog")
foreach ($required in @('6edit.exe','SixEdit.Desktop.deps.json','coreclr.dll','Microsoft.UI.Xaml.dll','e_sqlite3.dll','Assets/background.png','Assets/icon.ico','MainWindow.xbf','App.xbf','resources.pri')) {
    if (!(Test-Path -LiteralPath (Join-Path $staging $required) -PathType Leaf)) { throw "Missing portable component $required" }
}
if (Test-Path -LiteralPath (Join-Path $staging 'Data')) { throw 'Unexpected user store in payload' }
if (($before | ConvertTo-Json) -cne (@(Get-Inputs) | ConvertTo-Json)) { throw 'Build inputs changed during publication' }
$files = @(Get-ChildItem -File -Recurse -LiteralPath $staging | Sort-Object FullName | ForEach-Object {
    [ordered]@{path=$_.FullName.Substring($staging.Length+1); bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
})
[ordered]@{build=$runId; baseRevision=$revision; sdk='10.0.405'; configuration=$Configuration; inputs=$before; payload=$files} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $buildDir 'manifest.json')
[IO.Directory]::Move($staging,$payload)
Write-Output (Join-Path $payload '6edit.exe')
