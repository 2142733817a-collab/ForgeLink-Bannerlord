param(
    [ValidatePattern('^[a-f0-9]{32}$')][string]$ProbeId,
    [switch]$Hold,
    [switch]$Graphics
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Add-Type -Path (Join-Path $PSScriptRoot 'TrialProcess.cs')
if ($ProbeId) {
    # Fail before creating any window unless this child is genuinely isolated.
    $desktop = [ForgeLinkHiddenDesktopTrial]::CurrentDesktop
    if (-not [ForgeLinkHiddenDesktopTrial]::IsTrialDesktop) { exit 71 }
    Add-Type -AssemblyName System.Windows.Forms
    $window = [System.Windows.Forms.Form]::new()
    try {
        if ($window.Handle -eq [IntPtr]::Zero -or $window.Visible) { exit 72 }
        $report = Join-Path $repo "work\input-test-$ProbeId.json"
        $graphicsResult = 'not requested'
        if ($Graphics) {
            try {
                Add-Type -Path (Join-Path $PSScriptRoot 'TrialGraphicsProbe.cs')
                $graphicsResult = [ForgeLinkTrialGraphics]::Verify($window.Handle)
            } catch {
                $_.Exception.ToString() | Set-Content -LiteralPath $report
                exit 73
            }
        }
        [ordered]@{ pid = $PID; desktop = $desktop; interactive = [ForgeLinkHiddenDesktopTrial]::IsInteractive
            windowCreated = $true; graphics = $graphicsResult } | ConvertTo-Json | Set-Content -LiteralPath $report -Encoding utf8NoBOM
        Start-Sleep -Milliseconds $(if ($Hold) { 25000 } else { 350 })
    } finally { $window.Dispose() }
    exit 0
}

$shell = (Get-Process -Id $PID).Path
$original = [ForgeLinkHiddenDesktopTrial]::CurrentDesktop
$range = [ForgeLinkHiddenDesktopTrial]::CursorRange
$screen = [ForgeLinkHiddenDesktopTrial]::VirtualScreen
if (-not $range.Covers($screen)) { throw "Pointer was already restricted before this test ($range vs $screen)." }
Write-Output "Initial pointer range $range across virtual desktop $screen"
New-Item -Path (Join-Path $repo 'work') -ItemType Directory -Force | Out-Null
function Assert-TrialParent {
    if ($original -ne [ForgeLinkHiddenDesktopTrial]::CurrentDesktop) { throw 'Launcher desktop changed.' }
    if (-not [ForgeLinkHiddenDesktopTrial]::CursorRange.Equals($range)) { throw 'Parent pointer bounds changed.' }
}
# Simulate a restriction only in memory. Never call an API to move or constrain the pointer.
foreach ($edge in 'Left','Top','Right','Bottom') {
    $partial = [ForgeLinkHiddenDesktopTrial]::VirtualScreen
    $partial.$edge += $(if ($edge -in 'Left','Top') { 50 } else { -50 })
    if ($partial.Covers($screen)) { throw "Failed to detect restricted edge $edge" }
}
$badLaunch = $null
try {
    $badLaunch = [ForgeLinkHiddenDesktopTrial]::new((Join-Path $repo "work\missing-$([guid]::NewGuid().ToString('N')).exe"),$repo,'',0)
    throw 'Unexpected launch success.'
} catch {
    if ($_.Exception.GetBaseException().NativeErrorCode -ne 2) { throw }
} finally { if ($badLaunch) { $badLaunch.Dispose() } }
Assert-TrialParent
Write-Output 'PASS simulated single-screen restrictions and failed process creation'
foreach ($cancel in $false,$true) {
    $id = [guid]::NewGuid().ToString('N')
    $report = Join-Path $repo "work\input-test-$id.json"
    $arguments = '-NoProfile -NonInteractive -File "' + $PSCommandPath + '" -ProbeId ' + $id
    if ($cancel) { $arguments += ' -Hold' }
    if ($Graphics) { $arguments += ' -Graphics' }
    $child = $null
    $process = $null
    $samples = 0
    try {
        $child = [ForgeLinkHiddenDesktopTrial]::new($shell,$repo,$arguments,0)
        $process = [Diagnostics.Process]::GetProcessById($child.ProcessId)
        $deadline = [DateTime]::UtcNow.AddSeconds(18)
        do {
            $done = $child.Wait(30)
            Assert-TrialParent
            $samples++
            if ($done) { break }
            if ($cancel -and (Test-Path -LiteralPath $report -PathType Leaf)) {
                if ($child.Wait(120)) { throw 'Probe exited too early for the cancellation check.' }
                break
            }
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($done -and ($cancel -or $child.ExitCode() -ne 0)) {
            if ($child.ExitCode() -eq 73) { throw (Get-Content -LiteralPath $report -Raw) }
            throw "Isolated child exited unexpectedly with $($child.ExitCode())."
        }
        if (-not ($done -or $cancel)) { throw 'Isolated child timed out.' }
        $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if ($result.pid -ne $child.ProcessId -or $result.desktop -ne $child.DesktopPath -or
            $result.interactive -ne $false -or $result.windowCreated -ne $true) { throw 'Child did not enter its own non-interactive desktop.' }
        if ($Graphics -and $result.graphics -notlike 'D3D11 hardware window*') { throw 'Graphics smoke test not executed.' }
    } finally {
        if ($child) { $child.Dispose() }
        if ($process) {
            try { if (-not $process.WaitForExit(3500)) { throw 'Child survived job disposal.' } }
            finally { $process.Dispose() }
        }
        if (Test-Path -LiteralPath $report -PathType Leaf) { Remove-Item -LiteralPath $report }
    }
    Assert-TrialParent
    Write-Output "PASS cancel=$cancel, non-interactive window on $($result.desktop), $samples pointer checks, child exited."
    if ($Graphics) { Write-Output "PASS $($result.graphics)" }
}
Write-Output "PASS unchanged pointer range $([ForgeLinkHiddenDesktopTrial]::CursorRange)"
