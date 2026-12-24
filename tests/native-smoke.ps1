param([Parameter(Mandatory=$true)][string]$Candidate, [string]$ExampleFolder, [string]$ExampleDetails)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$payload = (Resolve-Path -LiteralPath $Candidate).Path
$exe = Join-Path $payload '6edit.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Candidate executable missing' }
# This test owns a new process and an isolated copy, never an existing user store.
if ((Test-Path -LiteralPath (Join-Path $payload 'data/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload 'data/Store/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload '6edit-data/Store/store.json')) -or (Test-Path -LiteralPath (Join-Path $payload '6edit-data/store.json'))) { throw 'Select a pristine distribution folder.' }
$artifacts = & (Join-Path $PSScriptRoot '../scripts/get-artifacts-path.ps1')
$run = (New-Item -ItemType Directory -Path (Join-Path $artifacts "native-checks/$([Guid]::NewGuid())")).FullName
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
$report = Join-Path $run 'observations.txt'
. (Join-Path $PSScriptRoot 'ui-automation.ps1')
function Assert-FooterPlacement {
    $saves = (Wait-Element 'SavesNav' -ById).Current.BoundingRectangle
    $settings = (Wait-Element 'SettingsNav' -ById).Current.BoundingRectangle
    $bounds = $window.Current.BoundingRectangle
    if ($settings.IsEmpty -or $settings.Top -le $saves.Bottom -or $bounds.Bottom - $settings.Bottom -gt $settings.Height) {
        throw 'Expected Settings at the bottom of the navigation pane'
    }
}
function Assert-ExampleHeader($row, $file, [string]$slotLabel) {
    $header = [IO.File]::ReadAllBytes((Join-Path $file.DirectoryName '1'))
    $title = [Text.Encoding]::Unicode.GetString($header,36,256).Split([char]0)[0]
    $saved = [DateTimeOffset]::FromUnixTimeSeconds([BitConverter]::ToInt64($header,16)).ToLocalTime()
    $stream = $file.OpenRead()
    try {
        $stream.Position = 344
        $raw = New-Object byte[] 4
        if ($stream.Read($raw,0,4) -ne 4) { throw 'Incomplete example story header' }
        $percent = [Math]::Round([BitConverter]::ToSingle($raw,0), [MidpointRounding]::AwayFromZero)
    } finally { $stream.Dispose() }
    $prefix = "$slotLabel, $title ($percent%), "
    $name = $row.Current.Name
    if (!$title -or !$name.StartsWith($prefix)) { throw 'Unexpected story title in native row' }
    $date = [DateTime]::Parse($name.Substring($prefix.Length), [Globalization.CultureInfo]::CurrentCulture)
    if ($date.ToString('yyyy-MM-dd HH:mm') -ne $saved.ToString('yyyy-MM-dd HH:mm')) { throw 'Unexpected saved date in native row' }
    Observe "PASS $slotLabel displays $percent% and the recorded save minute"
}
try {
    Select-Page 'SavesNav'
    $null = Wait-Element 'Select source'
    $window = Wait-Element '6edit'
    $toggle = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'TogglePaneButton')))
    if (!$toggle) { throw 'Missing navigation pane button' }
    $initialName = $toggle.Current.Name
    Assert-FooterPlacement
    Invoke-Control $toggle
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($toggle.Current.Name -eq $initialName -and $timer.Elapsed.TotalSeconds -lt 3) { Start-Sleep -Milliseconds 50 }
    if ($toggle.Current.Name -eq $initialName) { throw 'Pane toggle did not report its new state' }
    Assert-FooterPlacement
    Invoke-Control $toggle
    $null = Wait-Element $initialName
    Observe 'PASS Saves page opens from the sidebar, Settings at bottom in both pane states'
    if (!(Test-Path -LiteralPath (Join-Path $testStore 'store.json')) -or (Test-Path -LiteralPath (Join-Path $run Data))) { throw 'Store root mismatch' }
    Observe 'PASS empty source, adjacent data folder and alternate working directory'
    Invoke-Control (Wait-Element 'Select source')
    if (!(Wait-Element 'Xbox Series X|S').Current.IsEnabled) { throw 'Xbox source is unavailable' }
    if ((Wait-Element 'PlayStation 5').Current.IsEnabled) { throw 'Unexpected enabled route: PlayStation 5' }
    Invoke-Control (Wait-Element 'PC')
    $null = Wait-Element 'Choose a PC save folder'
    Invoke-Control (Wait-Element 'Cancel')
    $null = Wait-Element 'Select source'
    Observe 'PASS native PC folder chooser opened, PlayStation 5 disabled, cancellation preserved no source'
    if ($ExampleFolder) {
        $requested = (Resolve-Path -LiteralPath $ExampleFolder).Path
        Invoke-Control (Wait-Element 'Select source')
        Invoke-Control (Wait-Element 'PC')
        $dialog = Wait-Element 'Choose a PC save folder'
        $null = Wait-Element 'Folder:'
        $field = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'1152')))
        $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($requested)
        Invoke-Control (Wait-Element 'Select Folder')
        $row = Wait-Element 'SaveSlot0' -ById
        $expectedFile = @(Get-ChildItem -LiteralPath $requested -Depth 5 -File -Filter '0' | Where-Object { $_.Directory.Parent.Name -like 'SARC0015~*' })
        if ($expectedFile.Count -ne 1) { throw 'Expected one Autosave component in the example profile' }
        $profile = $expectedFile[0].Directory.Parent.Parent.FullName
        $null = Wait-Element "Source: PC $([char]0xB7) $profile"
        Assert-ExampleHeader $row $expectedFile[0] 'Autosave'
        $manualFile = @(Get-ChildItem -LiteralPath $profile -Depth 2 -File -Filter '0' | Where-Object { $_.Directory.Parent.Name -like 'SARC0000~*' })
        if ($manualFile.Count -ne 1) { throw 'Expected one manual 01 component in the example profile' }
        Assert-ExampleHeader (Wait-Element 'SaveSlot1' -ById) $manualFile[0] '01'
        if ($ExampleDetails) {
            $evidence = Get-Content -Raw -LiteralPath $ExampleDetails | ConvertFrom-Json
            foreach ($label in @('Autosave','01')) {
                $expected = $evidence.$label
                $file = if ($label -eq 'Autosave') { $expectedFile[0] } else { $manualFile[0] }
                if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne $expected.sha256) { throw 'Details evidence belongs to another save' }
                if ($label -eq '01') {
                    (Wait-Element 'SaveSlot1' -ById).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                }
                $null = Wait-Element $expected.playtime
                $null = Wait-Element ('$' + ('{0:N0}' -f $expected.balance))
                $null = Wait-Element ("Jason Duval: " + $expected.jason)
                $null = Wait-Element ("Lucia Caminos: " + $expected.lucia)
                $null = Wait-Element $expected.relationship
            }
            (Wait-Element 'SaveSlot2' -ById).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            if (Find-Element ("Lucia Caminos: " + $evidence.'01'.lucia)) { throw 'Empty slot retained the previous details' }
            $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            $null = Wait-Element $evidence.Autosave.playtime
            Observe 'PASS per-slot playtime, checking balance, two named profiles, relationship tier and empty selection'
        }
        Observe 'PASS Autosave and 01 display the titles and local save times from the example headers'
        $row.SetFocus()
        Add-Type -AssemblyName System.Windows.Forms
        if ([System.Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $process.Id) { throw 'Row does not have focus' }
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        if (!(Wait-Element 'Replace').Current.IsEnabled) { throw 'Replace preview unavailable for an occupied row' }
        foreach ($name in @('Edit','Delete')) {
            if (!(Wait-Element $name).Current.IsEnabled) { throw "Unavailable row command: $name" }
        }
        Invoke-Control (Wait-Element 'Export')
        $saveDialog = Wait-Element 'Export original story data only'
        $null = Wait-Element 'File name:'
        $typeBox = $saveDialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'FileTypeControlHost')))
        $fileType = $typeBox.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()[0].Current.Name
        if ($fileType -ne '*.dat') { throw "Expected '*.dat' in Save as type, observed '$fileType'" }
        Observe "PASS native Source label includes the selected profile and Save as type shows '$fileType'"
        Invoke-Control (Wait-Element 'Cancel')
        $ready = [Diagnostics.Stopwatch]::StartNew()
        while (!(Wait-Element 'Change source').Current.IsEnabled -and $ready.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 100 }
        $row = Wait-Element 'SaveSlot0' -ById
        Observe 'PASS keyboard row menu and native Save as cancellation'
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
        if ((Get-FileHash -LiteralPath $exportPath).Hash -ne (Get-FileHash -LiteralPath $expectedFile[0].FullName).Hash) {
            throw 'Native exported bytes differ from the independently identified Autosave component'
        }
        Remove-Item -LiteralPath $exportPath
        Observe 'PASS native Save as produced the exact Autosave data component at the chosen disposable path'
        Invoke-Control (Wait-Element 'Change source')
        Invoke-Control (Wait-Element 'PC')
        $null = Wait-Element 'Choose a PC save folder'
        Invoke-Control (Wait-Element 'Cancel')
        $null = Wait-Element 'SaveSlot0' -ById
        Observe 'PASS cancelled later source change retained the session profile'
    }
    Select-Page 'SettingsNav'
    $presence = Wait-Element 'DiscordPresenceToggle' -ById
    if ($presence.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') { throw 'Discord Rich Presence must start off' }
    Select-Page 'AboutNav'
    $version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../Directory.Build.props'))).Project.PropertyGroup.Version
    $about = (Wait-Element 'AboutVersion' -ById).Current.Name
    if (!$about.EndsWith(" $version")) { throw "About shows '$about', expected version $version" }
    Observe "PASS Discord Rich Presence starts off and About shows $version"
    $null=$process.CloseMainWindow()
    if (!$process.WaitForExit(5000)) { throw 'Test window did not close normally' }
    $process = Start-Process -FilePath $testExecutable -WorkingDirectory $run -PassThru
    Select-Page 'SavesNav'
    $null=Wait-Element 'Select source'
    Observe 'PASS relaunch cleared the active source'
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
