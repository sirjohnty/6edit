param([Parameter(Mandatory=$true)][string]$Candidate, [Parameter(Mandatory=$true)][string]$ExampleFolder)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Numerics
Add-Type -AssemblyName System.Windows.Forms
. (Join-Path $PSScriptRoot 'ui-automation.ps1')
$selected = (Resolve-Path -LiteralPath $ExampleFolder).Path
$payload = (Resolve-Path -LiteralPath $Candidate).Path
if ((Test-Path -LiteralPath (Join-Path $payload 'data/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload 'data/Store/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload '6edit-data/Store/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload '6edit-data/store.json'))) { throw 'Performance tests require a pristine candidate' }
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
$fixture = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("SixEdit-full-" + [Guid]::NewGuid().ToString('N')))).FullName
$results = @()
try {
    # Newly invented, non-playable structural data for all sixteen positions.
    foreach ($slot in 0..15) {
        $label = 'SARC{0:D4}' -f $slot
        $hash = [bigint]::Parse('14695981039346656037')
        foreach ($b in [Text.Encoding]::ASCII.GetBytes($label)) { $hash = (($hash -bxor [bigint]$b) * 1099511628211) % [bigint]::Pow(2,64) }
        $suffix = ([uint64]$hash).ToString('x16')
        $revision = (New-Item -ItemType Directory -Force (Join-Path $fixture "$label~$suffix/v1")).FullName
        [IO.File]::WriteAllBytes((Join-Path $revision '0'),[byte[]](65,83,65,86,2,0,0,0,$slot))
        $header = New-Object byte[] 296
        $header[0]=6
        $header[4]=9
        [IO.File]::WriteAllBytes((Join-Path $revision '1'),$header)
        [IO.File]::WriteAllBytes((Join-Path $revision blobs),[byte[]](2,0,0,0))
        $writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $revision manifest)))
        try {
            foreach ($s in @($label,$label,'Save Game Data','Save Game Header')) { $bytes=[Text.Encoding]::ASCII.GetBytes($s); $writer.Write([int]$bytes.Length); $writer.Write($bytes) }
        } finally { $writer.Dispose() }
    }
    foreach ($workload in @('observed-two','synthetic-full')) {
        $folder = if ($workload -eq 'observed-two') { $selected } else { $fixture }
        foreach ($sample in 1..10) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $process = Start-Process -FilePath $testExecutable -WorkingDirectory $run -PassThru
            try {
                Select-Page 'SavesNav'
                $null = Wait-Element 'Select source'
                $startupMs = $watch.ElapsedMilliseconds
                Invoke-Control (Wait-Element 'Select source')
                Invoke-Control (Wait-Element 'PC')
                $dialog = Wait-Element 'Choose a PC save folder'
                $null = Wait-Element 'Folder:'
                $field = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'1152')))
                $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($folder)
                $button = Wait-Element 'Select Folder'
                $watch.Restart()
                Invoke-Control $button
                $null = Wait-Element 'SaveSlot0' -ById
                $discoveryMs = $watch.ElapsedMilliseconds
                $process.Refresh()
                $results += [ordered]@{ workload=$workload; trial=$sample; startupMs=$startupMs; discoveryMs=$discoveryMs; peakBytes=$process.PeakWorkingSet64 }
                ConvertTo-Json -InputObject $results | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $run 'samples.json')
            } finally {
                if (!$process.HasExited) { $null=$process.CloseMainWindow(); $null=$process.WaitForExit(3500) }
                if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            }
        }
    }
    Write-Host (Join-Path $run 'samples.json')
} finally {
    $check = [IO.DirectoryInfo]::new([IO.Path]::GetFullPath($fixture))
    if ($check.Name.StartsWith('SixEdit-full-') -and $check.Parent.FullName.TrimEnd('\') -eq ([IO.Path]::GetTempPath()).TrimEnd('\')) {
        Remove-Item -LiteralPath $check.FullName -Recurse -Force
    }
}
