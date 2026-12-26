$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'restore-trial-clean-exit.ps1')
$taskParent=[IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'work\config-restore-tests')).TrimEnd('\')
$taskRoot=Join-Path $taskParent ('case-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskRoot -Force | Out-Null
$taskConfig=Join-Path $taskRoot 'engine_config.txt'
$taskBackup=Join-Path $taskRoot 'backups'
$taskEncoding=[Text.Encoding]::ASCII
try {
    $taskBefore=$taskEncoding.GetBytes("safely_exited = 1`r`nexample = old`r`n")
    [IO.File]::WriteAllText($taskConfig,"example = modified and longer`r`nsafely_exited = 0`r`n",$taskEncoding)
    if (-not (Restore-ForgeLinkTrialCleanExit $taskBefore $taskConfig $taskBackup)) { throw 'Changed-length test did not restore the flag.' }
    if ([IO.File]::ReadAllText($taskConfig) -ne "example = modified and longer`r`nsafely_exited = 1`r`n") { throw 'Changed-length test modified other settings.' }
    'PASS: changed-length config keeps unrelated changes and restores the test flag'
    $taskBeforeCrash=$taskEncoding.GetBytes("safely_exited = 0`r`n")
    [IO.File]::WriteAllText($taskConfig,"safely_exited = 0`r`n",$taskEncoding)
    if (Restore-ForgeLinkTrialCleanExit $taskBeforeCrash $taskConfig $taskBackup) { throw 'A preexisting crash was overwritten.' }
    if ([IO.File]::ReadAllText($taskConfig) -ne "safely_exited = 0`r`n") { throw 'A preexisting crash flag changed.' }
    'PASS: a preexisting crash flag remains unchanged'
    [IO.File]::WriteAllText($taskConfig,"safely_exited = 0`r`nsafely_exited = 0`r`n",$taskEncoding)
    if (Restore-ForgeLinkTrialCleanExit $taskBefore $taskConfig $taskBackup) { throw 'An ambiguous config was changed.' }
    'PASS: an ambiguous config remains unchanged'
}
finally {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($taskRoot)) -ne $taskParent -or
        [IO.Path]::GetFileName($taskRoot) -notmatch '^case-[0-9a-f]{32}$') { throw 'Unexpected test cleanup path.' }
    if (Test-Path -LiteralPath $taskConfig) { Remove-Item -LiteralPath $taskConfig }
    if (Test-Path -LiteralPath $taskBackup -PathType Container) {
        Get-ChildItem -LiteralPath $taskBackup -File | Where-Object { $_.Name -match '^engine_config-before-trial-flag-reset-[0-9a-f]{32}\.txt$' } | Remove-Item
        Remove-Item -LiteralPath $taskBackup
    }
    Remove-Item -LiteralPath $taskRoot
}
