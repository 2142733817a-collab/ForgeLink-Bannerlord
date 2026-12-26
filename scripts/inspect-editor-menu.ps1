param([int]$ProcessId = 0)

# Read-only diagnostic: it never clicks, modifies, or sends messages to the editor.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class ForgeLinkWindowInspector {
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetMenu(IntPtr hwnd);
    public static IntPtr[] VisibleWindows() {
        var result = new List<IntPtr>();
        EnumWindows((h, unused) => { if (IsWindowVisible(h)) result.Add(h); return true; }, IntPtr.Zero);
        return result.ToArray();
    }
}
'@

$windows = @()
foreach ($handle in [ForgeLinkWindowInspector]::VisibleWindows()) {
    [uint32]$windowPid = 0
    [void][ForgeLinkWindowInspector]::GetWindowThreadProcessId($handle, [ref]$windowPid)
    if ($ProcessId -ne 0 -and $windowPid -ne $ProcessId) { continue }
    $process = Get-Process -Id $windowPid -ErrorAction SilentlyContinue
    if (-not $process) { continue }
    $title = New-Object System.Text.StringBuilder 1024
    $class = New-Object System.Text.StringBuilder 256
    [void][ForgeLinkWindowInspector]::GetWindowText($handle, $title, $title.Capacity)
    [void][ForgeLinkWindowInspector]::GetClassName($handle, $class, $class.Capacity)
    if ($ProcessId -eq 0 -and $process.ProcessName -notmatch 'Bannerlord|TaleWorlds|Wots' -and $title.ToString() -notmatch '编辑模式|Edit Mode') { continue }
    $windows += [pscustomobject]@{ ProcessId = $windowPid; Process = $process.ProcessName; Handle = $handle; Class = $class.ToString(); Title = $title.ToString() }
}

if ($windows.Count -eq 0) {
    Write-Output 'No matching editor window is open. Open the scene editor and run this diagnostic again.'
    exit 2
}

foreach ($window in $windows) {
    Write-Output ("Window PID={0} process={1} handle=0x{2:X} class={3} title={4} Win32Menu={5}" -f $window.ProcessId, $window.Process, $window.Handle.ToInt64(), $window.Class, $window.Title, ([ForgeLinkWindowInspector]::GetMenu($window.Handle) -ne [IntPtr]::Zero))
    try {
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($window.Handle)
        if ($null -eq $root) { Write-Output '  UI Automation unavailable'; continue }
        $property = [System.Windows.Automation.AutomationElement]::ControlTypeProperty
        $type = [System.Windows.Automation.ControlType]::MenuBar
        $condition = New-Object System.Windows.Automation.PropertyCondition($property, $type)
        $bars = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
        Write-Output ("  Accessible menu bars: {0}" -f $bars.Count)
        foreach ($bar in $bars) {
            $rect = $bar.Current.BoundingRectangle
            Write-Output ("  MenuBar name={0} bounds={1}" -f $bar.Current.Name, $rect)
            $children = $bar.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
            foreach ($child in $children) {
                Write-Output ("    {0} name={1} bounds={2}" -f $child.Current.ControlType.ProgrammaticName, $child.Current.Name, $child.Current.BoundingRectangle)
            }
        }
    } catch { Write-Output ("  UI Automation inspection failed: {0}" -f $_.Exception.Message) }
}
