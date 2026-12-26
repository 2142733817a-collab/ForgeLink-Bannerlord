param([Parameter(Mandatory=$true)][int]$TargetProcess,[switch]$DismissSafeMode,[switch]$DismissProblemReport,[switch]$ConfirmIgnore,
    [switch]$DismissKnownAssetWarning,[switch]$DismissModCacheNotice,[switch]$CloseTrialWindow)
$ErrorActionPreference = 'Stop'
$taskCode = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class ForgeLinkHiddenInspect {
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet=CharSet.Unicode)] public delegate bool DesktopCallback(string name, IntPtr state);
    public delegate bool WindowCallback(IntPtr window, IntPtr state);
    [DllImport("user32.dll", SetLastError=true)] public static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool EnumDesktops(IntPtr station, DesktopCallback callback, IntPtr state);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr state);
    [DllImport("user32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr state);
    [DllImport("user32.dll", SetLastError=true)] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll", SetLastError=true)] public static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    public static string Describe(IntPtr window) { var t=new StringBuilder(1024); var c=new StringBuilder(256); GetWindowText(window,t,t.Capacity); GetClassName(window,c,c.Capacity); return "class="+c+" text="+t; }
}
'@
if (-not ('ForgeLinkHiddenInspect' -as [type])) { Add-Type -TypeDefinition $taskCode }
$taskDesktopNames=[Collections.Generic.List[string]]::new()
$taskLines=[Collections.Generic.List[string]]::new()
$taskSafeModeButtons=[Collections.Generic.List[IntPtr]]::new()
$taskProblemNoButtons=[Collections.Generic.List[IntPtr]]::new()
$taskIgnoreYesButtons=[Collections.Generic.List[IntPtr]]::new()
$taskAssetWarningButtons=[Collections.Generic.List[IntPtr]]::new()
$taskModCacheButtons=[Collections.Generic.List[IntPtr]]::new()
$taskMainWindows=[Collections.Generic.List[IntPtr]]::new()
$taskDesktopCb=[ForgeLinkHiddenInspect+DesktopCallback]{ param($name,$state) if($name -match '^ForgeLink(?:Trial|QtTest)_[0-9a-f]{32}$') { $taskDesktopNames.Add($name) }; return $true }
[ForgeLinkHiddenInspect]::EnumDesktops([ForgeLinkHiddenInspect]::GetProcessWindowStation(),$taskDesktopCb,[IntPtr]::Zero) | Out-Null
Write-Output ('Isolated trial desktops: ' + $taskDesktopNames.Count)
foreach($taskName in $taskDesktopNames) {
    $taskSafeModeButtons.Clear(); $taskProblemNoButtons.Clear(); $taskIgnoreYesButtons.Clear(); $taskAssetWarningButtons.Clear(); $taskModCacheButtons.Clear(); $taskMainWindows.Clear()
    $taskDesktop=[ForgeLinkHiddenInspect]::OpenDesktop($taskName,0,$false,0x000000c1)
    if($taskDesktop -eq [IntPtr]::Zero) { continue }
    try {
        $taskWindowCb=[ForgeLinkHiddenInspect+WindowCallback]{
            param($window,$state)
            [uint32]$taskPid=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($window,[ref]$taskPid) | Out-Null
            if($taskPid -eq $TargetProcess) {
                $taskWindowDescription=[ForgeLinkHiddenInspect]::Describe($window)
                $taskLines.Add('Window ' + $taskWindowDescription)
                if ($taskWindowDescription.StartsWith('class=Qt5QWindowIcon text=Mount and Blade II Bannerlord PID: ' + $TargetProcess + ' ')) { $taskMainWindows.Add($window) }
                $taskChildNames=[Collections.Generic.List[string]]::new()
                $taskChildHandles=[Collections.Generic.List[IntPtr]]::new()
                $taskChildCb=[ForgeLinkHiddenInspect+WindowCallback]{
                    param($child,$ignored)
                    $taskChildDescription=[ForgeLinkHiddenInspect]::Describe($child)
                    $taskChildNames.Add($taskChildDescription)
                    $taskChildHandles.Add($child)
                    $taskLines.Add('  Child ' + $taskChildDescription)
                    return $true
                }
                [ForgeLinkHiddenInspect]::EnumChildWindows($window,$taskChildCb,[IntPtr]::Zero) | Out-Null
                $taskStaticTexts=@($taskChildNames | Where-Object { $_.StartsWith('class=Static text=') } | ForEach-Object {
                    [regex]::Replace($_.Substring('class=Static text='.Length),'\s+',' ').Trim()
                })
                if ($taskWindowDescription -eq 'class=#32770 text=Safe Mode' -and
                    $taskStaticTexts -contains 'Game shut down unexpectedly on previous session. Would you like to enable safe mode?') {
                    $taskButton=[ForgeLinkHiddenInspect]::GetDlgItem($window,7) # IDNO
                    if ($taskButton -ne [IntPtr]::Zero) { $taskSafeModeButtons.Add($taskButton) }
                }
                if ($taskWindowDescription.StartsWith('class=#32770 text=') -and
                    $taskStaticTexts -contains 'The application faced a problem. We need to collect necessary files to fix this problem. Would you like to upload these files now ?') {
                    $taskButton=[ForgeLinkHiddenInspect]::GetDlgItem($window,7) # IDNO
                    if ($taskButton -ne [IntPtr]::Zero) { $taskProblemNoButtons.Add($taskButton) }
                }
                if ($taskWindowDescription -eq 'class=#32770 text=Always Ignore?' -and
                    $taskStaticTexts -contains 'Would you like to always ignore this failure?') {
                    $taskButton=[ForgeLinkHiddenInspect]::GetDlgItem($window,6) # IDYES
                    if ($taskButton -eq [IntPtr]::Zero -and [ForgeLinkHiddenInspect]::GetDlgItem($window,2) -ne [IntPtr]::Zero) {
                        $taskButton=[ForgeLinkHiddenInspect]::GetDlgItem($window,1) # IDOK in an OK/Cancel prompt
                    }
                    if ($taskButton -ne [IntPtr]::Zero) { $taskIgnoreYesButtons.Add($taskButton) }
                }
                if (($taskWindowDescription -eq 'class=#32770 text=RGL WARNING' -or $taskWindowDescription -eq 'class=#32770 text=RGL CONTENT WARNING') -and
                    ($taskChildNames | Where-Object { $_ -eq 'class=Static text=Unable to open file Modules/Native/EmAssetPackages/vlandia_tavern_interior/vlandia_city_house_interior_b_tavern/vlandia_city_house_interior_b_tavern.tpac' -or $_ -eq 'class=Static text=Unable to find material for mesh vlandia_city_house_interior_b_tavern.7' })) {
                    for ($i=0; $i -lt $taskChildNames.Count; $i++) { if ($taskChildNames[$i] -eq 'class=Button text=确定') { $taskAssetWarningButtons.Add($taskChildHandles[$i]) } }
                }
                if ($taskWindowDescription -eq 'class=#32770 text=Mod change detected' -and
                    ($taskChildNames | Where-Object { $_ -eq 'class=Static text=A change in your active mods was detected. Deleting the runtime shader cache to avoid rendering issues. ' })) {
                    for ($i=0; $i -lt $taskChildNames.Count; $i++) { if ($taskChildNames[$i] -eq 'class=Button text=确定') { $taskModCacheButtons.Add($taskChildHandles[$i]) } }
                }
            }
            return $true
        }
        [ForgeLinkHiddenInspect]::EnumDesktopWindows($taskDesktop,$taskWindowCb,[IntPtr]::Zero) | Out-Null
        if ($DismissSafeMode -and $taskSafeModeButtons.Count -gt 0) {
            if ($taskSafeModeButtons.Count -ne 1) { throw 'Expected exactly one Safe Mode No button on the isolated process.' }
            [uint32]$taskButtonProcess=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($taskSafeModeButtons[0],[ref]$taskButtonProcess) | Out-Null
            if ($taskButtonProcess -ne $TargetProcess) { throw ('Safe Mode button process mismatch: ' + $taskButtonProcess + ' expected ' + $TargetProcess) }
            if (-not [ForgeLinkHiddenInspect]::PostMessage($taskSafeModeButtons[0],0x00f5,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not dismiss isolated Safe Mode prompt.' }
            $taskLines.Add('Dismissed the isolated Safe Mode prompt without switching desktops.')
        }
        if ($DismissProblemReport -and $taskProblemNoButtons.Count -gt 0) {
            if ($taskProblemNoButtons.Count -ne 1) { throw 'Expected exactly one isolated problem-report No button.' }
            [uint32]$taskButtonProcess=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($taskProblemNoButtons[0],[ref]$taskButtonProcess) | Out-Null
            if ($taskButtonProcess -ne $TargetProcess) { throw 'Problem-report button belongs to another process.' }
            if (-not [ForgeLinkHiddenInspect]::PostMessage($taskProblemNoButtons[0],0x00f5,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not dismiss isolated problem-report prompt.' }
            $taskLines.Add('Dismissed the isolated problem-report prompt with No.')
        }
        if ($ConfirmIgnore -and $taskIgnoreYesButtons.Count -gt 0) {
            if ($taskIgnoreYesButtons.Count -ne 1) { throw 'Expected exactly one isolated Always Ignore confirmation button.' }
            [uint32]$taskButtonProcess=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($taskIgnoreYesButtons[0],[ref]$taskButtonProcess) | Out-Null
            if ($taskButtonProcess -ne $TargetProcess) { throw 'Always Ignore button belongs to another process.' }
            if (-not [ForgeLinkHiddenInspect]::PostMessage($taskIgnoreYesButtons[0],0x00f5,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not confirm isolated Always Ignore prompt.' }
            $taskLines.Add('Confirmed the isolated Always Ignore prompt with Yes or OK.')
        }
        if ($DismissKnownAssetWarning -and $taskAssetWarningButtons.Count -gt 0) {
            if ($taskAssetWarningButtons.Count -ne 1) { throw 'Expected exactly one known asset-warning button.' }
            [uint32]$taskButtonProcess=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($taskAssetWarningButtons[0],[ref]$taskButtonProcess) | Out-Null
            if ($taskButtonProcess -ne $TargetProcess) { throw 'Asset-warning button belongs to another process.' }
            if (-not [ForgeLinkHiddenInspect]::PostMessage($taskAssetWarningButtons[0],0x00f5,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not dismiss isolated asset warning.' }
            $taskLines.Add('Dismissed the known isolated asset warning without switching desktops.')
        }
        if ($DismissModCacheNotice -and $taskModCacheButtons.Count -gt 0) {
            if ($taskModCacheButtons.Count -ne 1) { throw 'Expected exactly one isolated shader-cache notice.' }
            [uint32]$taskButtonProcess=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($taskModCacheButtons[0],[ref]$taskButtonProcess) | Out-Null
            if ($taskButtonProcess -ne $TargetProcess) { throw 'Shader-cache notice belongs to another process.' }
            if (-not [ForgeLinkHiddenInspect]::PostMessage($taskModCacheButtons[0],0x00f5,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not dismiss isolated shader-cache notice.' }
            $taskLines.Add('Dismissed the isolated shader-cache notice without switching desktops.')
        }
        if ($CloseTrialWindow -and $taskMainWindows.Count -gt 0) {
            if ($taskMainWindows.Count -ne 1) { throw 'Expected exactly one isolated trial main window.' }
            [uint32]$taskWindowProcess=0
            [ForgeLinkHiddenInspect]::GetWindowThreadProcessId($taskMainWindows[0],[ref]$taskWindowProcess) | Out-Null
            if ($taskWindowProcess -ne $TargetProcess) { throw 'Trial main window belongs to another process.' }
            if (-not [ForgeLinkHiddenInspect]::PostMessage($taskMainWindows[0],0x0010,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not request trial-window shutdown.' }
            $taskLines.Add('Requested closure of the isolated trial window.')
        }
    } finally { [ForgeLinkHiddenInspect]::CloseDesktop($taskDesktop) | Out-Null }
}
$taskLines
