param([ValidateSet('Release')][string]$Configuration = 'Release')
. (Join-Path $PSScriptRoot 'common.ps1')
Assert-Sdk
Restore-Solution
$revision = & git @gitArgs rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot identify source revision.' }
$buildDir = Join-Path $artifacts "portable/$runId"
$staging = Join-Path $buildDir 'unpublished'
$payload = Join-Path $buildDir 'win-x64'
$application = Join-Path $staging '6edit-data'
New-Item -ItemType Directory $application -Force | Out-Null
function Get-Inputs {
    $inputs = @('global.json','Directory.Build.props','SixEdit.slnx','NuGet.Config')
    $inputs += (Get-ChildItem (Join-Path $root 'src'),(Join-Path $root 'tests'),(Join-Path $root 'scripts') -File -Recurse | ForEach-Object { $_.FullName.Substring($root.Length+1) })
    foreach ($item in ($inputs | Sort-Object)) {
        [ordered]@{path=$item; sha256=(Get-FileHash -LiteralPath (Join-Path $root $item)).Hash}
    }
}
$before = @(Get-Inputs)
Invoke-Dotnet publish @('publish', $desktop, '-c', $Configuration, '--no-restore', '--self-contained', 'false', '-r', 'win-x64', '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $application, "-bl:$logDir/publish.binlog")
$launcher = Join-Path $root 'src/SixEdit.Launcher/SixEdit.Launcher.csproj'
Invoke-Dotnet launcher @('publish', $launcher, '-c', $Configuration, '--no-restore', '--self-contained', 'false', '-r', 'win-x64', '-o', $application, "-bl:$logDir/launcher.binlog")
foreach ($required in @('6edit.exe','SixEdit.Desktop.dll','SixEdit.Desktop.deps.json','e_sqlite3.dll','Assets/background.png','Assets/icon.ico','Assets/icon.png','Xbox/Launch.ps1','Xbox/Broker.ps1','MainWindow.xbf','App.xbf','resources.pri','SixEdit.Launcher.dll','Microsoft.WindowsAppRuntime.Bootstrap.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $application $required) -PathType Leaf)) { throw "Missing application component $required" }
}
if (!(Test-Path -LiteralPath (Join-Path $staging '6edit.exe'))) { throw 'Release launcher missing' }
foreach ($excluded in @('coreclr.dll','System.Private.CoreLib.dll','Microsoft.UI.Xaml.dll','onnxruntime.dll','DirectML.dll')) {
    if (Test-Path -LiteralPath (Join-Path $application $excluded)) { throw "Unexpected bundled runtime component $excluded" }
}
Copy-Item -LiteralPath (Join-Path $root 'src/SixEdit.Desktop/6edit.ini') -Destination $staging
Copy-Item -LiteralPath (Join-Path $root 'src/SixEdit.Desktop/Runtime-requirements.txt') -Destination $application
Copy-Item -LiteralPath (Join-Path $root 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $application 'Notices/THIRD_PARTY_NOTICES.md')
if (($before | ConvertTo-Json) -cne (@(Get-Inputs) | ConvertTo-Json)) { throw 'Build inputs changed during publication' }
$files = @(Get-ChildItem -File -Recurse -LiteralPath $staging | Sort-Object FullName | ForEach-Object {
    [ordered]@{path=$_.FullName.Substring($staging.Length+1); bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
})
[ordered]@{build=$runId; baseRevision=$revision; sdk='10.0.405'; configuration=$Configuration; deployment='framework-dependent'; inputs=$before; payload=$files} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $buildDir 'manifest.json')
[IO.Directory]::Move($staging,$payload)
Write-Output (Join-Path $payload '6edit.exe')
