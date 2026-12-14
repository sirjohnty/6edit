param([Parameter(Mandatory=$true)][string]$Candidate, [string]$ExampleFolder)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$payload = (Resolve-Path -LiteralPath $Candidate).Path
$exe = Join-Path $payload '6edit.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Candidate executable missing' }
# This test owns a new process and an isolated copy, never an existing user store.
if (Test-Path -LiteralPath (Join-Path $payload 'Data')) { throw 'Select a pristine distribution folder.' }
$run = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "../artifacts/native-checks/$([Guid]::NewGuid())")).FullName
$copy = (New-Item -ItemType Directory -Path (Join-Path $run 'payload')).FullName
Get-ChildItem -LiteralPath $payload | Copy-Item -Destination $copy -Recurse
$process = Start-Process -FilePath (Join-Path $copy '6edit.exe') -WorkingDirectory $run -PassThru
$report = Join-Path $run 'observations.txt'
function Find-Element([string]$name) {
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $owners = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$process.Id)))
    foreach ($owner in $owners) {
        if ($owner.Current.Name -eq $name) { return $owner }
        $element = $owner.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element) { return $element }
    }
}
function Wait-Element([string]$name) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "Process exited with $($process.ExitCode) while waiting for $name" }
        $found = Find-Element $name
        if ($found) { return $found }
        Start-Sleep -Milliseconds 150
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    throw "Missing accessible control: $name"
}
function Observe([string]$line) { $line | Tee-Object -FilePath $report -Append | Out-Host }
function Invoke-Control($element) {
    $ready = [Diagnostics.Stopwatch]::StartNew()
    while (!$element.Current.IsEnabled -and $ready.Elapsed.TotalSeconds -lt 3) { Start-Sleep -Milliseconds 100 }
    if (!$element.Current.IsEnabled) { throw "Control remains disabled: $($element.Current.Name)" }
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
try {
    $null = Wait-Element 'Save list'
    $null = Wait-Element 'Reading from: No source selected'
    if ((Wait-Element 'Import saves').Current.IsEnabled) { throw 'Import unexpectedly enabled' }
    if (!(Test-Path -LiteralPath (Join-Path $copy 'Data/store.json')) -or (Test-Path -LiteralPath (Join-Path $run Data))) { throw 'Store root mismatch' }
    Observe 'PASS native Saves shell, empty source, disabled Import, adjacent Data and alternate working directory'
    Invoke-Control (Wait-Element 'Change source')
    foreach ($name in @('Xbox Series X|S','PlayStation 5')) {
        if ((Wait-Element $name).Current.IsEnabled) { throw "Unexpected enabled route: $name" }
    }
    Invoke-Control (Wait-Element 'PC Recomp')
    $null = Wait-Element 'Choose a PC Recomp save folder'
    Invoke-Control (Wait-Element 'Cancel')
    $null = Wait-Element 'Reading from: No source selected'
    Observe 'PASS native PC folder chooser opened, console choices disabled, cancellation preserved no source'
    if ($ExampleFolder) {
        $requested = (Resolve-Path -LiteralPath $ExampleFolder).Path
        Invoke-Control (Wait-Element 'Change source')
        Invoke-Control (Wait-Element 'PC Recomp')
        $dialog = Wait-Element 'Choose a PC Recomp save folder'
        $null = Wait-Element 'Folder:'
        $field = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'1152')))
        $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($requested)
        Invoke-Control (Wait-Element 'Select Folder')
        $row = Wait-Element 'Autosave, Not available, Not available'
        $null = Wait-Element '01, Not available, Not available'
        if ((Wait-Element 'Stats').Current.IsEnabled) { throw 'Stats unexpectedly enabled' }
        Observe 'PASS selected PC example through native folder dialog and observed Autosave and 01 with unknown metadata and disabled Stats'
        $row.SetFocus()
        Add-Type -AssemblyName System.Windows.Forms
        if ([System.Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $process.Id) { throw 'Row does not have focus' }
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        foreach ($name in @('Replace','Edit','Delete')) {
            if ((Wait-Element $name).Current.IsEnabled) { throw "Unexpected enabled row command: $name" }
        }
        Invoke-Control (Wait-Element 'Export')
        $null = Wait-Element 'Export original story data only'
        Invoke-Control (Wait-Element 'Cancel')
        $null = Wait-Element 'Autosave, Not available, Not available'
        Observe 'PASS keyboard row menu, disabled write actions and native Save as cancellation'
        $row.SetFocus()
        if ([System.Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $process.Id) { throw 'Row does not have focus' }
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        Invoke-Control (Wait-Element 'Export')
        $saveDialog = Wait-Element 'Export original story data only'
        $null = Wait-Element 'File name:'
        $edits = $saveDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit)))
        $fileEdit = $edits | Where-Object { $_.Current.Name -eq 'File name:' } | Select-Object -First 1
        if (!$fileEdit) { throw 'File name edit unavailable' }
        $exportPath = Join-Path ([IO.Path]::GetTempPath()) ("SixEdit-native-" + [guid]::NewGuid().ToString('N') + ".dat")
        if (Test-Path -LiteralPath $exportPath) { throw 'Test export collision' }
        $fileEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($exportPath)
        Invoke-Control (Wait-Element 'Save')
        $null = Wait-Element "Exported original story data only to $exportPath"
        $expectedFile = @(Get-ChildItem -LiteralPath $requested -Depth 5 -File -Filter '0' | Where-Object { $_.Directory.Parent.Name -like 'SARC0015~*' })
        if ($expectedFile.Count -ne 1 -or (Get-FileHash -LiteralPath $exportPath).Hash -ne (Get-FileHash -LiteralPath $expectedFile[0].FullName).Hash) {
            throw 'Native exported bytes differ from the independently identified Autosave component'
        }
        Remove-Item -LiteralPath $exportPath
        Observe 'PASS native Save as produced the exact Autosave data component at the chosen disposable path'
        Invoke-Control (Wait-Element 'Change source')
        Invoke-Control (Wait-Element 'PC Recomp')
        $null = Wait-Element 'Choose a PC Recomp save folder'
        Invoke-Control (Wait-Element 'Cancel')
        $null = Wait-Element 'Autosave, Not available, Not available'
        Observe 'PASS cancelled later source change retained the session profile'
    }
} catch {
    Observe "FAIL $($_.Exception.Message)"
    $process.Refresh()
    Observe "Process title: $($process.MainWindowTitle), handle: $($process.MainWindowHandle)"
    if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        $items = $window.FindAll([System.Windows.Automation.TreeScope]::Subtree, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($item in $items) {
            if ($item.Current.ControlType.ProgrammaticName -in @('ControlType.Edit','ControlType.ComboBox','ControlType.Window','ControlType.Button')) {
                Observe "$($item.Current.ControlType.ProgrammaticName) $($item.Current.Name) [$($item.Current.AutomationId)]"
            }
        }
    }
    throw
} finally {
    if (!$process.HasExited) { $null = $process.CloseMainWindow(); $null = $process.WaitForExit(3500) }
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    Write-Host $report
}
