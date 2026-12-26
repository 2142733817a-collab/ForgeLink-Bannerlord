param([Parameter(Mandatory=$true)][string]$TestExe,[Parameter(Mandatory=$true)][string]$ResultPath,
    [switch]$DialogPolicyTest,[switch]$RecordTest,[string]$LanguageModule,[string]$GameBin)
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'TrialProcess.cs')
if (-not [ForgeLinkHiddenDesktopTrial]::IsTrialDesktop) {
    throw 'Refusing to open test windows outside an isolated window station.'
}
$taskGameBin=if ($GameBin) { $GameBin } else { 'F:\steam\steamapps\common\Mount & Blade II Bannerlord\bin\Win64_Shipping_wEditor' }
$env:QT_QPA_PLATFORM='windows'
$env:QT_QPA_PLATFORM_PLUGIN_PATH=Join-Path $taskGameBin 'platforms'
$env:QT_PLUGIN_PATH=''
$env:QT_DEBUG_PLUGINS='1'
$env:FORGELINK_QT_ISOLATED='1'
$env:FORGELINK_QT_DESKTOP=[ForgeLinkHiddenDesktopTrial]::CurrentDesktop
$env:PATH=$taskGameBin+[IO.Path]::PathSeparator+$env:PATH
if ($LanguageModule) {
    $screens = $ResultPath + '.screens'
    & $TestExe $taskGameBin $screens $LanguageModule *> $ResultPath
    $code = $LASTEXITCODE
    Add-Content -LiteralPath $ResultPath -Value "Screens: $screens"
    exit $code
}
if ($RecordTest) {
    $env:FORGELINK_QT_TEST_RESULT=$ResultPath+'.record.txt'
    & $TestExe --offscreen-record $taskGameBin *> $ResultPath
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $env:FORGELINK_QT_TEST_RESULT -PathType Leaf)) { exit 1 }
    exit 0
}
if (-not $DialogPolicyTest) {
    & $TestExe $taskGameBin *> $ResultPath
    exit $LASTEXITCODE
}
# Inspect only our own synthetic dialogs, from the private station itself.
if ([IO.Path]::GetFileName($TestExe) -ne 'ForgeLink.TrialDialogTests.exe') { throw 'Expected synthetic dialog test.' }
$info=[Diagnostics.ProcessStartInfo]::new($TestExe)
$info.UseShellExecute=$false
$info.CreateNoWindow=$true
$info.RedirectStandardOutput=$true
$info.RedirectStandardError=$true
$test=[Diagnostics.Process]::Start($info)
try {
    $out=$test.StandardOutput.ReadToEndAsync()
    $err=$test.StandardError.ReadToEndAsync()
    while (-not $test.WaitForExit(150)) {
        & (Join-Path $PSScriptRoot 'inspect-hidden-trial.ps1') -TargetProcess $test.Id -DismissSafeMode -DismissProblemReport -ConfirmIgnore |
            Where-Object { $_ -match '^(Dismissed|Confirmed) the isolated' } | Add-Content -LiteralPath $ResultPath
    }
    $out.Result+$err.Result | Add-Content -LiteralPath $ResultPath
    $exitCode=$test.ExitCode
} catch {
    $_ | Out-String | Add-Content -LiteralPath $ResultPath
    throw
} finally { $test.Dispose() }
exit $exitCode
