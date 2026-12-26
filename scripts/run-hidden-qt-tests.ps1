param([switch]$DialogPolicyTest,[switch]$ChatBubbleTest,[switch]$RecordTest,[string]$LanguageModule,
    [string]$BannerlordDir='F:\steam\steamapps\common\Mount & Blade II Bannerlord')
$ErrorActionPreference='Stop'
if ([int]$DialogPolicyTest.IsPresent + [int]$ChatBubbleTest.IsPresent + [int]$RecordTest.IsPresent + [int][bool]$LanguageModule -gt 1) {
    throw 'Choose a single UI test.'
}
$taskWorkspace=Split-Path -Parent $PSScriptRoot
$taskExe=if ($LanguageModule) { Join-Path $taskWorkspace 'tests\ForgeLink.SoloSaveTests\bin\Release\net472\ForgeLink.SoloSaveTests.exe' }
    elseif ($ChatBubbleTest) { Join-Path $taskWorkspace 'tests\ForgeLink.NativeAiDockTests\bin\Release\net8.0\ForgeLink.NativeAiDockTests.exe' }
    elseif ($DialogPolicyTest) { Join-Path $taskWorkspace 'tests\ForgeLink.TrialDialogTests\bin\Release\net8.0\ForgeLink.TrialDialogTests.exe' }
    else { Join-Path $taskWorkspace 'tests\ForgeLink.NativeMenuTests\bin\Release\net8.0\ForgeLink.NativeMenuTests.exe' }
$taskChild=Join-Path $PSScriptRoot 'native-qt-test-child.ps1'
$taskLog=Join-Path $taskWorkspace ('work\native-qt-test-'+[Guid]::NewGuid().ToString('N')+'.log')
$taskPowerShell=(Get-Command pwsh -CommandType Application | Select-Object -First 1).Source
if (-not (Test-Path -LiteralPath $taskExe -PathType Leaf)) { throw 'Build the native Qt test first.' }
Add-Type -Path (Join-Path $PSScriptRoot 'TrialProcess.cs')
$arguments = '-NoProfile -NonInteractive -File "' + $taskChild + '" -TestExe "' + $taskExe + '" -ResultPath "' + $taskLog + '"'
if (!$DialogPolicyTest) {
    $gameBin=(Resolve-Path -LiteralPath (Join-Path $BannerlordDir 'bin\Win64_Shipping_wEditor')).Path
    if (!(Test-Path -LiteralPath (Join-Path $gameBin 'platforms\qwindows.dll') -PathType Leaf)) { throw 'Missing editor Qt Windows plugin.' }
    $arguments += ' -GameBin "' + $gameBin + '"'
}
if ($LanguageModule) { $arguments += ' -LanguageModule "' + (Resolve-Path -LiteralPath $LanguageModule).Path + '"' }
if ($DialogPolicyTest) { $arguments += ' -DialogPolicyTest' }
if ($RecordTest) { $arguments += ' -RecordTest' }
$taskTrial=$null
try {
    # The station is non-interactive. Qt still needs a logically visible
    # top-level window there for the same main-window lookup as the editor.
    $taskTrial=[ForgeLinkHiddenDesktopTrial]::new($taskPowerShell,$taskWorkspace,$arguments,1)
    Write-Output "Isolated UI trial on $($taskTrial.DesktopPath)"
    if (-not $taskTrial.Wait(90000)) { throw 'Isolated Qt test timed out; its job will be stopped.' }
    $taskCodeResult=$taskTrial.ExitCode()
    if (Test-Path -LiteralPath $taskLog) { Get-Content -LiteralPath $taskLog -Tail 25 }
    if ($taskCodeResult -ne 0) { throw ('Isolated Qt test failed with exit code ' + $taskCodeResult) }
    if (-not (Test-Path -LiteralPath $taskLog -PathType Leaf) -or
        -not (Select-String -LiteralPath $taskLog -Pattern '^PASS[: ]' -Quiet)) {
        throw 'Missing isolated test results.'
    }
}
finally { if ($taskTrial) { $taskTrial.Dispose() } }
