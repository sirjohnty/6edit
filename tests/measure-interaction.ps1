param([Parameter(Mandatory=$true)][string]$Candidate)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
. (Join-Path $PSScriptRoot 'ui-automation.ps1')
$payload = (Resolve-Path -LiteralPath $Candidate).Path
if ((Test-Path -LiteralPath (Join-Path $payload 'data/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload 'data/Store/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload '6edit-data/Store/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload '6edit-data/store.json'))) {throw 'Use a pristine payload.'}
$artifacts = & (Join-Path $PSScriptRoot '../scripts/get-artifacts-path.ps1')
$run = (New-Item -ItemType Directory -Path (Join-Path $artifacts "performance/$([Guid]::NewGuid())")).FullName
$copy = (New-Item -ItemType Directory -Path (Join-Path $run 'payload')).FullName
Get-ChildItem -LiteralPath $payload | Copy-Item -Destination $copy -Recurse
$testExecutable = Join-Path $copy 'data/6edit.exe'
$testStore = Join-Path $copy 'data/Store'
if (!(Test-Path -LiteralPath $testExecutable)) {
    $testExecutable = Join-Path $copy '6edit-data/6edit.exe'
    $testStore = Join-Path $copy '6edit-data/Store'
}
if (!(Test-Path -LiteralPath $testExecutable)) {
    $testExecutable = Join-Path $copy 'Data/Application/6edit.exe'
    $testStore = Join-Path $copy 'Data'
}
if (!(Test-Path -LiteralPath $testExecutable)) { $testExecutable = Join-Path $copy '6edit.exe' }
$process = Start-Process -FilePath $testExecutable -WorkingDirectory $run -PassThru
$timings = @()
function Observe-EnabledControl([string]$name, [Diagnostics.Stopwatch]$watch) {
    do {
        $item=Find-Element $name
        if ($item -and $item.Current.IsEnabled -and !$item.Current.IsOffscreen) { return $watch.Elapsed.TotalMilliseconds }
        Start-Sleep -Milliseconds 5
    } while ($watch.Elapsed.TotalSeconds -lt 5)
    throw "Visible enabled control missing: $name"
}
try {
    Select-Page 'SavesNav'
    $null = Wait-Element 'Select source'
    foreach ($sample in 1..10) {
        $change = Wait-Element 'Select source'
        $invoke = $change.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $invoke.Invoke()
        $feedback = Observe-EnabledControl 'PC' $watch
        Invoke-Control (Wait-Element 'PC')
        $null = Wait-Element 'Choose a PC save folder'
        $cancel = (Wait-Element 'Cancel').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $watch.Restart()
        $cancel.Invoke()
        $cancelMs = Observe-EnabledControl 'Select source' $watch
        $null = Wait-Element 'Select source'
        $timings += [ordered]@{trial=$sample; menuFeedbackMs=$feedback; pickerCancelMs=$cancelMs}
    }
    ConvertTo-Json -InputObject $timings | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $run 'interaction.json')
    Write-Host (Join-Path $run 'interaction.json')
} finally {
    if (!$process.HasExited) { $null=$process.CloseMainWindow(); $null=$process.WaitForExit(3500) }
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
}
