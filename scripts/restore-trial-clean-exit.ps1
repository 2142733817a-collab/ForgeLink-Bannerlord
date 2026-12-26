function Restore-ForgeLinkTrialCleanExit([byte[]]$Before,[string]$Config,[string]$BackupRoot) {
    if (-not $Before -or -not (Test-Path -LiteralPath $Config -PathType Leaf)) { return $false }
    if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord|Bannerlord.Native)$' }) { return $false }
    $taskAfter=[IO.File]::ReadAllBytes($Config)
    $taskBeforeMatches=[regex]::Matches([Text.Encoding]::ASCII.GetString($Before),'(?m)^safely_exited\s*=\s*([01])\s*$')
    $taskAfterMatches=[regex]::Matches([Text.Encoding]::ASCII.GetString($taskAfter),'(?m)^safely_exited\s*=\s*([01])\s*$')
    if ($taskBeforeMatches.Count -ne 1 -or $taskAfterMatches.Count -ne 1 -or
        $taskBeforeMatches[0].Groups[1].Value -ne '1' -or $taskAfterMatches[0].Groups[1].Value -ne '0') { return $false }
    $taskSha=[Security.Cryptography.SHA256]::Create()
    try { $taskSnapshotHash=[BitConverter]::ToString($taskSha.ComputeHash($taskAfter)).Replace('-','') } finally { $taskSha.Dispose() }
    New-Item -ItemType Directory -Path $BackupRoot -Force | Out-Null
    $taskBackup=Join-Path $BackupRoot ('engine_config-before-trial-flag-reset-'+[Guid]::NewGuid().ToString('N')+'.txt')
    Copy-Item -LiteralPath $Config -Destination $taskBackup
    if ((Get-FileHash -LiteralPath $Config -Algorithm SHA256).Hash -ne $taskSnapshotHash -or
        (Get-FileHash -LiteralPath $taskBackup -Algorithm SHA256).Hash -ne $taskSnapshotHash -or
        (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord|Bannerlord.Native)$' })) { return $false }
    $taskAfter[$taskAfterMatches[0].Groups[1].Index]=[byte][char]'1'
    [IO.File]::WriteAllBytes($Config,$taskAfter)
    return $true
}
