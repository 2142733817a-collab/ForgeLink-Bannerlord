param([Parameter(Mandatory=$true)][string]$GameRoot)
$ErrorActionPreference='Stop'
$lab=Split-Path -Parent $PSScriptRoot
if (!(Test-Path -LiteralPath "$lab\ForgeLink.SurfaceLabTests.exe" -PathType Leaf) -or
    !(Test-Path -LiteralPath "$lab\dist\ForgeTools\SubModule.xml" -PathType Leaf) -or
    (Get-Item -LiteralPath $lab).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid ForgeTools guest kit.' }
# A selection in the Windows console can block host writes indefinitely.
# Do all console I/O outside the lifetime of the exclusive guest lock.
Write-Host 'ForgeTools - LAN terrain test'
Write-Host 'Keep this window open. The isolated test will close it when done.'
Write-Host ('Progress log: '+(Join-Path $lab 'guest.log'))
$failure=$null
$guard=[IO.File]::Open((Join-Path $lab 'guest.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::Write,[IO.FileShare]::None)
try {
    $log=Join-Path $lab 'guest.log'
    [IO.File]::WriteAllText($log,'Started '+[DateTime]::UtcNow.ToString('o')+[Environment]::NewLine)
    if (!(Get-Process steam -ErrorAction SilentlyContinue | Where-Object SessionId -eq (Get-Process -Id $PID).SessionId)) {
        throw 'Please sign into Steam in this session before running the test.'
    }
    # Optional app-local VC++ runtime supplied with the test kit. Only this
    # launcher and its children inherit the temporary search path.
    if (Test-Path -LiteralPath "$lab\runtime" -PathType Container) { $env:Path="$lab\runtime;"+$env:Path }
    & "$PSScriptRoot\run-lan-surface-node.ps1" -GameRoot $GameRoot -Role guest -FileGuest -HeightProbe -TimeoutSeconds 300 6>&1 |
        ForEach-Object { [IO.File]::AppendAllText($log,([string]$_)+[Environment]::NewLine) }
    [IO.File]::AppendAllText($log,'Finished '+[DateTime]::UtcNow.ToString('o')+[Environment]::NewLine)
} catch {
    $failure=$_.Exception.Message
    [IO.File]::AppendAllText($log,('FAILED '+$_+' '+$_.ScriptStackTrace)+[Environment]::NewLine)
} finally {
    $guard.Dispose()
}
if ($null -ne $failure) {
    Write-Host ('Test stopped. '+$failure)
    exit 1
}
