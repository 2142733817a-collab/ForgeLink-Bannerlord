param([Parameter(Mandatory=$true)][string]$RuntimeRoot,[ValidateRange(30,300)][int]$TimeoutSeconds=150)
$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord|Bannerlord\.Native|TaleWorlds\.MountAndBlade\.Launcher)$' }) {
    throw 'Bannerlord or its launcher is already running; the isolated trial was not started.'
}
$taskParent = [IO.Path]::GetFullPath((Join-Path $taskWorkspace 'work\isolated-terrain-trial')).TrimEnd('\')
$taskRoot = [IO.Path]::GetFullPath($RuntimeRoot).TrimEnd('\')
if ([IO.Path]::GetDirectoryName($taskRoot) -ne $taskParent -or [IO.Path]::GetFileName($taskRoot) -notmatch '^trial-[0-9a-f]{32}$' -or
    ((Get-Item -LiteralPath $taskRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    -not (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-scene') -PathType Leaf)) { throw 'The trial must use a new isolated scene.' }
$taskProfile = Join-Path $taskRoot 'profile'
if (Test-Path -LiteralPath $taskProfile) { throw 'The trial profile already exists.' }
foreach ($taskPart in @('Documents\Mount and Blade II Bannerlord\Configs','AppData\Local','AppData\Roaming','Temp')) {
    New-Item -ItemType Directory -Path (Join-Path $taskProfile $taskPart) -Force | Out-Null
}
# Seed only the isolated profile. Never write or restore the user's config.
$taskSourceConfig = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::MyDocuments)) 'Mount and Blade II Bannerlord\Configs\engine_config.txt'
$taskOriginal = [IO.File]::ReadAllBytes($taskSourceConfig)
if ($taskOriginal | Where-Object { $_ -gt 127 }) { throw 'The source config is not ASCII.' }
$taskText = [Text.Encoding]::ASCII.GetString($taskOriginal)
$taskClean = [regex]::Matches($taskText,'(?m)^safely_exited\s*=\s*([01])\s*$')
$taskCache = [regex]::Matches($taskText,'(?m)^keep_shader_cache_on_module_change\s*=\s*([01])\s*$')
if ($taskClean.Count -ne 1 -or $taskCache.Count -ne 1) { throw 'The isolated config flags are ambiguous.' }
$taskSeed = [byte[]]$taskOriginal.Clone()
foreach ($taskFlag in @($taskClean[0],$taskCache[0])) { $taskSeed[$taskFlag.Groups[1].Index] = [byte][char]'1' }
$taskIsolatedConfig = Join-Path $taskProfile 'Documents\Mount and Blade II Bannerlord\Configs\engine_config.txt'
[IO.File]::WriteAllBytes($taskIsolatedConfig,$taskSeed)
$taskInfo = [Diagnostics.ProcessStartInfo]::new()
$taskInfo.FileName = (Get-Process -Id $PID).Path
$taskInfo.UseShellExecute = $false
$taskInfo.CreateNoWindow = $true
$taskInfo.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
$taskInfo.RedirectStandardOutput = $true
$taskInfo.RedirectStandardError = $true
foreach ($taskArg in @('-NoProfile','-NonInteractive','-File',(Join-Path $PSScriptRoot 'run-background-trial.ps1'),'-RuntimeRoot',$taskRoot,'-ProfileRoot',$taskProfile,'-WithProductModule','-NoDialogAutomation','-TimeoutSeconds',[string]$TimeoutSeconds)) { [void]$taskInfo.ArgumentList.Add($taskArg) }
$taskInfo.Environment['USERPROFILE'] = $taskProfile
$taskInfo.Environment['FORGELINK_TRIAL_PROFILE'] = $taskProfile
$taskInfo.Environment['LOCALAPPDATA'] = Join-Path $taskProfile 'AppData\Local'
$taskInfo.Environment['APPDATA'] = Join-Path $taskProfile 'AppData\Roaming'
$taskInfo.Environment['TEMP'] = Join-Path $taskProfile 'Temp'
$taskInfo.Environment['TMP'] = Join-Path $taskProfile 'Temp'
if (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-mock-codex') -PathType Leaf) {
    $taskMock = Join-Path $taskWorkspace 'tests\ForgeLink.AiMockCodex\bin\Release\net8.0\ForgeLink.AiMockCodex.exe'
    if (-not (Test-Path -LiteralPath $taskMock -PathType Leaf)) { throw 'Build the isolated mock Codex process first.' }
    $taskInfo.Environment['CODEX_APP_RUNTIME_CLI_PATH'] = $taskMock
}
$taskProcess = [Diagnostics.Process]::Start($taskInfo)
try {
    $taskStdout = $taskProcess.StandardOutput.ReadToEndAsync()
    $taskStderr = $taskProcess.StandardError.ReadToEndAsync()
    $taskProcess.WaitForExit()
    $taskOut = $taskStdout.GetAwaiter().GetResult(); $taskErr = $taskStderr.GetAwaiter().GetResult()
    if ($taskOut) { Write-Output $taskOut }
    if ($taskErr) { Write-Output $taskErr }
    if ($taskProcess.ExitCode -ne 0) { throw ('The isolated-profile test failed with exit code ' + $taskProcess.ExitCode) }
}
finally { $taskProcess.Dispose() }
