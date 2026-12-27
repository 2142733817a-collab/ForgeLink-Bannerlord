param([Parameter(Mandatory=$true)][string]$GameRoot)
$ErrorActionPreference='Stop'
$lab=Split-Path -Parent $PSScriptRoot
$node=Join-Path $PSScriptRoot 'run-lan-surface-node.ps1'
if (!(Test-Path -LiteralPath $node -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $GameRoot 'Modules\ForgeTools\SubModule.xml') -PathType Leaf) -or
    ((Get-Item -LiteralPath $lab).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid Steam terrain trial kit.' }
Write-Host 'ForgeTools - Steam terrain test'
Write-Host 'Keep this window open. Only the isolated test editor will run.'
Write-Host 'No input or manual room code is needed. The test will exit automatically.'
$lock=[IO.File]::Open((Join-Path $lab 'guest.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::Write,[IO.FileShare]::None)
$log=Join-Path $lab 'guest.log'
$failure=$null
try {
    [IO.File]::WriteAllText($log,'Started '+[DateTime]::UtcNow.ToString('o')+[Environment]::NewLine)
    if (!(Get-Process -Name steam -ErrorAction SilentlyContinue | Where-Object SessionId -eq (Get-Process -Id $PID).SessionId)) {
        throw 'Please sign into Steam in this session before running the test.'
    }
    if (Test-Path -LiteralPath "$lab\runtime" -PathType Container) { $env:Path="$lab\runtime;"+$env:Path }
    & $node -GameRoot $GameRoot -Role guest -SteamRoom -HeightProbe -NavigationProbe -TimeoutSeconds 300 6>&1 |
        ForEach-Object { [IO.File]::AppendAllText($log,(([string]$_) -replace 'FL4-\S+','[private]')+[Environment]::NewLine) }
    [IO.File]::AppendAllText($log,'Finished '+[DateTime]::UtcNow.ToString('o')+[Environment]::NewLine)
} catch {
    $failure=$_.Exception.Message -replace 'FL4-\S+','[private]'
    [IO.File]::AppendAllText($log,('FAILED '+$failure+' '+$_.ScriptStackTrace)+[Environment]::NewLine)
} finally {
    $lock.Dispose()
}
if ($null -ne $failure) {
    Write-Host ('Test stopped. '+$failure)
    exit 1
}
