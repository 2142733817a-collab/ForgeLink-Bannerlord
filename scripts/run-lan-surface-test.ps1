#Requires -Version 7.0
# The room only binds loopback. A remote test command exchanges typed
# terrain events using its own standard streams. No port forwarding.
param(
    [Parameter(Mandatory=$true)][string]$GameRoot,
    [Parameter(Mandatory=$true)][string]$LabRoot,
    [Parameter(Mandatory=$true)][string]$GuestKit,
    [Parameter(Mandatory=$true)][string]$SshAlias,
    [Parameter(Mandatory=$true)][string]$RemoteKit,
    [string]$PackageDirectory,
    [switch]$NativeGuest,
    [switch]$ReceiveHeightsOnly,
    [switch]$NativeJoiningEditor,
    [ValidateRange(90,270)][int]$TimeoutSeconds=160,
    [switch]$DataOnly
)
$ErrorActionPreference='Stop'
if ($NativeGuest -and $DataOnly) { throw 'NativeGuest requires an editor on each PC.' }
$mode = if ($NativeGuest) { 'native-pair' } else { 'pair' }
if ($NativeJoiningEditor -and ($NativeGuest -or $ReceiveHeightsOnly -or $DataOnly)) { throw 'Select a single editor role.' }
$editorRole = if ($NativeJoiningEditor) { 'guest' } else { 'owner' }
$project=Split-Path -Parent $PSScriptRoot
$LabRoot=[IO.Path]::GetFullPath($LabRoot).TrimEnd('\')
if (!(Test-Path -LiteralPath "$LabRoot\scripts\run-lan-surface-node.ps1") -or
    (Test-Path -LiteralPath "$LabRoot\cancel-test") -or
    ((Get-Item -LiteralPath $LabRoot).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Missing or cancelled LAN lab.' }
$roomFile=Join-Path $project 'src\ForgeLink.Room\bin\Release\net8.0\ForgeLink.Room.dll'
$extra=@()
if ($PackageDirectory) {
    $PackageDirectory=[IO.Path]::GetFullPath($PackageDirectory).TrimEnd('\')
    $roomFile=Join-Path $PackageDirectory 'Server\ForgeTools.Room.exe'
    $manifest=[xml][IO.File]::ReadAllText((Join-Path $PackageDirectory 'SubModule.xml'))
    if ($manifest.Module.Id.value -ne 'ForgeTools' -or !(Test-Path -LiteralPath $roomFile -PathType Leaf)) { throw 'Invalid ForgeTools package.' }
    $extra=@('-PackageDirectory',$PackageDirectory)
    Write-Host ('Testing packaged editor and room '+$manifest.Module.Version.value)
}
$peer=Join-Path $GuestKit 'ForgeLink.SurfaceLabTests.exe'
$withHeights=$NativeGuest -or (Test-Path -LiteralPath (Join-Path $GuestKit 'stroke-0.txt'))
if ($ReceiveHeightsOnly -and (!$withHeights -or $NativeGuest -or $DataOnly)) { throw 'Passive test requires a native host and the recorded test stroke fixture.' }
$key=[guid]::NewGuid().ToString('N')
$owner=[guid]::NewGuid().ToString('N')
$probe=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
try { $probe.Start(); $port=$probe.LocalEndpoint.Port } finally { $probe.Stop() }
function Start-SurfaceProcess([string]$Exe,[string[]]$Arguments,[bool]$IsOwner) {
    $info=[Diagnostics.ProcessStartInfo]::new($Exe)
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    $info.CreateNoWindow=$true
    $info.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $info.UseShellExecute=$false
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.Environment['FORGELINK_TRIAL_ROOM_PORT']=[string]$port
    $info.Environment['FORGELINK_ROOM_KEY']=$key
    $info.Environment['FORGELINK_PARENT_PID']=[string]$PID
    $info.Environment['FORGELINK_TRIAL_PASSIVE_HEIGHTS']=if ($ReceiveHeightsOnly) { '1' } else { '0' }
    $info.Environment['FORGELINK_TRIAL_REMOTE_OWNER']=if ($NativeJoiningEditor) { '1' } else { '0' }
    foreach ($name in 'FORGELINK_MAP_MODULE_DIR','FORGELINK_MANAGED_SCRIPT_CATALOG','FORGELINK_OWNER_TOKEN') { [void]$info.Environment.Remove($name) }
    if ($IsOwner) { $info.Environment['FORGELINK_OWNER_TOKEN']=$owner }
    $process=[Diagnostics.Process]::Start($info)
    return @{Process=$process;Out=$process.StandardOutput.ReadToEndAsync();Err=$process.StandardError.ReadToEndAsync()}
}
function Read-SurfaceProcess($Child) {
    $stdout=$Child.Out.GetAwaiter().GetResult()
    $stderr=$Child.Err.GetAwaiter().GetResult()
    if ($stderr) { Write-Host $stderr }
    if ($stdout) { Write-Host $stdout }
    if ($Child.Process.ExitCode) { throw ('Trial component failed, code '+$Child.Process.ExitCode) }
    return $stdout
}
$existing=@(Get-ChildItem -LiteralPath "$LabRoot\work\s" -Directory -ErrorAction SilentlyContinue | ForEach-Object FullName)
$room=$node=$client=$runtime=$null
try {
    $roomArgs=@('127.0.0.1',[string]$port,'forgelink_trial_scene')
    if ($PackageDirectory) { $room=Start-SurfaceProcess $roomFile $roomArgs $true }
    else { $room=Start-SurfaceProcess (Get-Command dotnet.exe).Source (@($roomFile)+$roomArgs) $true }
    if ($DataOnly) {
        Start-Sleep -Milliseconds 700
        if ($room.Process.HasExited) { throw 'Room exited before the data test.' }
        $node=Start-SurfaceProcess $peer @('owner') $true
        $client=Start-SurfaceProcess $peer @('pair',$SshAlias,$RemoteKit) $false
        if (!$node.Process.WaitForExit(61000) -or !$client.Process.WaitForExit(4000)) { throw 'Terrain data exchange timeout.' }
        $guestOutput=Read-SurfaceProcess $client
        $ownerOutput=Read-SurfaceProcess $node
        if ($guestOutput -notmatch 'GUEST hash=([a-f0-9]{64}) ' -or !$ownerOutput.Contains('OWNER hash='+$Matches[1])) {
            throw 'Endpoint data mismatch.'
        }
        if ($withHeights -and ($guestOutput -notmatch 'GUEST heights=([a-f0-9]{64}) ' -or !$ownerOutput.Contains('OWNER heights='+$Matches[1]))) {
            throw 'Endpoint heights mismatch.'
        }
        Write-Output 'PASS: two computers, saved native brush files, data adapters'
        return
    }
    if ($withHeights) { $extra+=@('-HeightProbe') }
    if ($ReceiveHeightsOnly) { $extra+=@('-ReceiveHeightsOnly') }
    $node=Start-SurfaceProcess (Get-Process -Id $PID).Path (@('-NoProfile','-NonInteractive','-File',"$LabRoot\scripts\run-lan-surface-node.ps1",
        '-GameRoot',$GameRoot,'-Role',$editorRole,'-Port',[string]$port,'-TimeoutSeconds',[string]$TimeoutSeconds) + $extra) (!$NativeJoiningEditor)
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $guestOutput=$null
    while (!$node.Process.WaitForExit(350)) {
        if ($clock.Elapsed.TotalSeconds -gt ($TimeoutSeconds+65)) { throw 'Isolated test exceeded the time limit.' }
        if ($room.Process.HasExited) { throw 'Room exited.' }
        if (!$runtime) {
            $runtime=Get-ChildItem -LiteralPath "$LabRoot\work\s" -Directory -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '^trial-[a-f0-9]{32}$' -and $_.FullName -notin $existing } | Select-Object -First 1 -ExpandProperty FullName
            if ($runtime) { Write-Host ('Isolated '+$editorRole+' '+$runtime) }
        }
        if (!$client -and $runtime -and (Test-Path -LiteralPath "$runtime\trial.log") -and
            (Select-String -LiteralPath "$runtime\trial.log" -SimpleMatch 'ready=True paint=True' -Quiet)) {
            $client=Start-SurfaceProcess $peer @($mode,$SshAlias,$RemoteKit) $NativeJoiningEditor.IsPresent
            Write-Host 'Editor ready, starting second-machine terrain runtime.'
        }
        if ($client -and $client.Process.HasExited -and !$guestOutput) { $guestOutput=Read-SurfaceProcess $client }
    }
    [void](Read-SurfaceProcess $node)
    if (!$client -or !$client.Process.WaitForExit(12000)) { throw 'Missing guest outcome.' }
    if (!$guestOutput) { $guestOutput=Read-SurfaceProcess $client }
    if ($guestOutput -notmatch 'GUEST hash=([a-f0-9]{64}) ') { throw 'No remote fingerprint.' }
    $hash=$Matches[1]
    foreach ($expected in "LAN live=$hash","LAN saved=$hash file=$hash","LAN reopened=$hash file=$hash","PASS: LAN surface save and reopen") {
        if (!(Select-String -LiteralPath "$runtime\trial.log" -SimpleMatch $expected -Quiet)) { throw ('Missing evidence '+$expected) }
    }
    if ($withHeights) {
        if ($ReceiveHeightsOnly -and (Select-String -LiteralPath "$runtime\trial.log" -SimpleMatch 'HEIGHT stroke=' -Quiet)) {
            throw 'Unexpected local height edit during passive test.'
        }
        if ($guestOutput -notmatch 'GUEST heights=([a-f0-9]{64}) ') { throw 'No remote height fingerprint.' }
        $heightHash=$Matches[1]
        foreach ($expected in "HEIGHT live hash=$heightHash","HEIGHT saved hash=$heightHash","HEIGHT reopened hash=$heightHash") {
            if (!(Select-String -LiteralPath "$runtime\trial.log" -SimpleMatch $expected -Quiet)) { throw ('Missing evidence '+$expected) }
        }
        Write-Output "PASS: two computers, native height edits, $editorRole save and reopen, remote $heightHash"
    }
    Write-Output "PASS: two computers, native $editorRole, saved terrain, native reopen, remote $hash"
} finally {
    if (!$DataOnly -and $node -and !$node.Process.HasExited) {
        $flag=Join-Path $LabRoot 'cancel-test'
        if (!(Test-Path -LiteralPath $flag)) {
            [IO.File]::WriteAllText($flag,'trial '+$PID)
            [void]$node.Process.WaitForExit(5000)
            if ([IO.File]::ReadAllText($flag) -eq ('trial '+$PID)) { Remove-Item -LiteralPath $flag }
        }
    }
    foreach ($child in @($node,$client,$room)) {
        if ($child) {
            try {
                if (!$child.Process.HasExited) { $child.Process.Kill($true); [void]$child.Process.WaitForExit(5000) }
            } finally { $child.Process.Dispose() }
        }
    }
}
