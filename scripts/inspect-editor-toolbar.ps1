param([int]$ProcessId = 0)

# Read-only UI Automation inspection of the editor's existing toolbars.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$processes = if ($ProcessId) { @(Get-Process -Id $ProcessId -ErrorAction Stop) } else {
    @(Get-Process | Where-Object { $_.ProcessName -match 'Bannerlord|TaleWorlds|Wots' -and $_.MainWindowHandle -ne 0 })
}
if ($processes.Count -eq 0) { Write-Output 'No editor window is open.'; exit 2 }
foreach ($process in $processes) {
    $process.Refresh()
    $handle = $process.MainWindowHandle
    if ($handle -eq [IntPtr]::Zero) { continue }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    if ($null -eq $root) { continue }
    Write-Output ("PID={0} title={1}" -f $process.Id, $process.MainWindowTitle)
    $property = [System.Windows.Automation.AutomationElement]::ControlTypeProperty
    $condition = New-Object System.Windows.Automation.PropertyCondition($property, [System.Windows.Automation.ControlType]::ToolBar)
    $bars = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    Write-Output ("Toolbars={0}" -f $bars.Count)
    foreach ($bar in $bars) {
        Write-Output ("Toolbar name={0} id={1} bounds={2}" -f $bar.Current.Name, $bar.Current.AutomationId, $bar.Current.BoundingRectangle)
        $controls = $bar.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($control in $controls) {
            $c = $control.Current
            if ($c.ControlType -notin @([System.Windows.Automation.ControlType]::Button, [System.Windows.Automation.ControlType]::MenuItem)) { continue }
            Write-Output ("  {0} class={1} name={2} id={3} help={4} enabled={5} bounds={6}" -f $c.ControlType.ProgrammaticName, $c.ClassName, $c.Name, $c.AutomationId, $c.HelpText, $c.IsEnabled, $c.BoundingRectangle)
        }
    }
}
