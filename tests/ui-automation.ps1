function Find-Element([string]$name, [switch]$ById) {
    $property = if ($ById) { [System.Windows.Automation.AutomationElement]::AutomationIdProperty }
                else { [System.Windows.Automation.AutomationElement]::NameProperty }
    $condition = New-Object System.Windows.Automation.PropertyCondition($property, $name)
    $owners = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$process.Id)))
    foreach ($owner in $owners) {
        if ($owner.GetCurrentPropertyValue($property) -eq $name) { return $owner }
        $element = $owner.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element) { return $element }
    }
}
function Wait-Element([string]$name, [switch]$ById) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "Process exited with $($process.ExitCode) while waiting for $name" }
        $found = Find-Element $name -ById:$ById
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
function Select-Page([string]$id) {
    (Wait-Element $id -ById).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
