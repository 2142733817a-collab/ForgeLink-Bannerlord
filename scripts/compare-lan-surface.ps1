#Requires -Version 7.0
# Read-only check for the generated 2x2 fixture. The container can carry
# different per-save header bytes, so compare every decoded block instead.
param(
    [Parameter(Mandatory=$true)][string]$Reference,
    [Parameter(Mandatory=$true)][string[]]$Trials,
    [switch]$RequireBrushReference,
    [string]$SteamGuestLog,
    [switch]$RequireNavigation,
    [switch]$RecordedReference
)
$ErrorActionPreference = 'Stop'
if ($RequireNavigation -and !$SteamGuestLog) { throw 'The navigation check requires the Steam guest record.' }
$root = Split-Path -Parent $PSScriptRoot
$codec = Join-Path $root 'tests\ForgeLink.SurfaceLabTests\bin\Release\net472\K4os.Compression.LZ4.dll'
if (!(Test-Path -LiteralPath $codec -PathType Leaf)) { throw 'Build ForgeLink.SurfaceLabTests (Release) first.' }
[void][Reflection.Assembly]::LoadFrom($codec)
function Read-LabFile([string]$File) {
    $item = Get-Item -LiteralPath $File
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $item.Length -lt 52 -or $item.Length -gt 16MB) { throw "Unexpected trial data at $File" }
    return ,([IO.File]::ReadAllBytes($item.FullName))
}
function Get-BlockHash([byte[]]$Data,[long]$Start,[long]$Packed,[long]$Size) {
    if ($Start -lt 0 -or $Packed -lt 1 -or $Start+$Packed -gt $Data.Length -or $Size -lt 1 -or $Size -gt 16MB) {
        throw 'Invalid compressed terrain block.'
    }
    $buffer = [byte[]]::new($Size)
    if ([K4os.Compression.LZ4.LZ4Codec]::Decode($Data, [int]$Start, [int]$Packed, $buffer, 0, [int]$Size) -ne $Size) {
        throw 'Could not decompress trial terrain.'
    }
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($buffer))
}
function Test-NavigationExchange([string]$Folder,[string]$OwnerLog,[string]$GuestLog) {
    if (!(Test-Path -LiteralPath (Join-Path $Folder 'nav-sync-probe') -PathType Leaf)) { throw 'Missing navigation fixture.' }
    $last=$null
    $previous=-1
    $previousGuest=-1
    $hashes=[Collections.Generic.HashSet[string]]::new()
    foreach($step in 1..5) {
        $writer,$reader=if($step%2 -eq 1){$GuestLog,$OwnerLog}else{$OwnerLog,$GuestLog}
        $count=if($step -eq 3){0}else{2}
        if ($writer -cnotmatch "NAV edit step=$step faces=$count hash=([a-f0-9]{64})" -or
            $reader.Contains("NAV edit step=$step ") -or $writer.Contains("NAV received step=$step ")) {
            throw "Wrong navigation writer or face count at step $step"
        }
        $last=$Matches[1]
        if (!$hashes.Add($last) -or !$reader.Contains("NAV locked step=$step toolbar=disabled panel=disabled") -or
            !$reader.Contains("NAV received step=$step faces=$count hash=$last") -or !$writer.Contains("NAV release step=$step")) {
            throw "Navigation change, exclusion or delivery missing at step $step"
        }
        $marker="NAV handoff step=$step faces=$count hash=$last"
        $previous=$OwnerLog.IndexOf($marker,$previous+1,[StringComparison]::Ordinal)
        $previousGuest=$GuestLog.IndexOf($marker,$previousGuest+1,[StringComparison]::Ordinal)
        if ($previous -lt 0 -or $previousGuest -lt 0) { throw "Navigation handoff mismatch at step $step" }
    }
    if (!$GuestLog.Contains("NAV disconnected faces=2 hash=$last") -or !$OwnerLog.Contains("NAV checkpoint faces=2 hash=$last") -or
        $OwnerLog -cnotmatch "NAV reopened bytes=\d+ hash=$last") { throw 'Navigation did not survive disconnect and reopen.' }
    $file=Read-LabFile (Join-Path $Folder 'Modules\ForgeLinkTerrainTrial\SceneObj\forgelink_trial_scene\navmesh.bin')
    if ([Text.Encoding]::ASCII.GetString($file,0,4) -ne 'RNM1' -or [BitConverter]::ToInt32($file,4) -ne $file.Length-8 -or
        (Get-BlockHash $file 48 ($file.Length-48) ([BitConverter]::ToInt32($file,16))) -ne $last) {
        throw 'Saved navmesh.bin does not contain the final submitted navigation mesh.'
    }
    # Reconstruct the expected final fixture independently of both editor
    # logs. This catches a matching but incomplete export on both machines.
    $raw=[byte[]]::new(586)
    if ([BitConverter]::ToInt32($file,16) -ne $raw.Length -or
        [K4os.Compression.LZ4.LZ4Codec]::Decode($file,48,($file.Length-48),$raw,0,$raw.Length) -ne $raw.Length) {
        throw 'Unexpected size of the generated joined quad and triangle.'
    }
    $memory=[IO.MemoryStream]::new()
    $writer=[IO.BinaryWriter]::new($memory)
    try {
        $writer.Write([Text.Encoding]::ASCII.GetBytes('NMG9'))
        $writer.Write([int]5)
        foreach ($value in 63,40,29, 71,40,29, 71,48,29, 63,48,29, 75,44,30.5) { $writer.Write([single]$value) }
        $writer.Write([int]6)
        foreach ($edge in @(@(0,1),@(1,2),@(2,3),@(3,0),@(1,4),@(4,2))) {
            foreach ($value in -1,$edge[0],$edge[1],-1,-1,0) { $writer.Write([int]$value) }
        }
        foreach ($value in 2, 4,0,1,2,3,0,1,2,3, 2,0,12,0,-1) { $writer.Write([int]$value) }
        $writer.Write([byte]0)
        foreach ($value in 3,1,4,2,4,5,1, 2,0,3,0,-1) { $writer.Write([int]$value) }
        $writer.Write([byte]0)
        $writer.Write([int]32)
        $writer.Write([byte[]]::new(256))
        $writer.Flush()
        if (![Linq.Enumerable]::SequenceEqual([byte[]]$memory.ToArray(),$raw)) {
            throw 'Final mesh differs from the expected vertices, shared edges, face IDs or attributes.'
        }
    } finally { $writer.Dispose(); $memory.Dispose() }
    Write-Output "PASS: five navigation handoffs, disabled toolbar and room controls, native saved file and reopen $last"
    Write-Output 'PASS: all 586 decoded bytes equal the generated mesh, including face IDs 12 and 3 and final vertex height 30.5'
}
function Get-TrialHashes([string]$Folder, [switch]$BeforeReplay) {
    $item = Get-Item -LiteralPath $Folder
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $item.Name -notmatch '^trial-[0-9a-f]{32}$' -or
        !(Test-Path -LiteralPath (Join-Path $Folder 'height-sync-probe') -PathType Leaf) -or
        !(Test-Path -LiteralPath (Join-Path $Folder 'lan-surface-trial') -PathType Leaf)) {
        throw 'Expected a generated height synchronization trial.'
    }
    $log = [IO.File]::ReadAllText((Join-Path $Folder 'trial.log'))
    $pass = if ($log.Contains('STEAM ExecuteHost accepted')) { 'PASS: Steam host departure save and reopen' } else { 'PASS: LAN surface save and reopen' }
    if (!$log.Contains($pass) -or !$log.Contains('HEIGHT reopened hash=')) {
        throw "No completed editor verification at $Folder"
    }
    $module = Join-Path $Folder 'Modules\ForgeLinkTerrainTrial'
    $editable = if ($BeforeReplay) { Read-LabFile (Join-Path $Folder 'reference-terrain_ed.bin') }
        else { Read-LabFile (Join-Path $module 'SceneEditData\forgelink_trial_scene\terrain_ed.bin') }
    if ([BitConverter]::ToInt32($editable,0) -ne 0x31304b4f -or [BitConverter]::ToInt64($editable,12) -ne 2) {
        throw 'Unexpected editable terrain format.'
    }
    $hashes = [ordered]@{ Editor = Get-BlockHash $editable 52 ($editable.Length-52) ([BitConverter]::ToInt64($editable,20)) }
    $runtime = if ($BeforeReplay) { Read-LabFile (Join-Path $Folder 'reference-terrain.bin') }
        else { Read-LabFile (Join-Path $module 'SceneObj\forgelink_trial_scene\terrain.bin') }
    if ($runtime.Length -lt 112 -or [Text.Encoding]::ASCII.GetString($runtime,0,8) -ne 'ZGR6RTRN' -or
        [BitConverter]::ToInt32($runtime,8) -ne 2) { throw 'Unexpected runtime terrain format.' }
    $end = 112
    $position = 12
    foreach ($name in 'MIDX','HGHT','NRML','WGHT','PHYM') {
        $start = [BitConverter]::ToInt32($runtime,$position+8)
        $length = [BitConverter]::ToInt32($runtime,$position+12)
        $size = [BitConverter]::ToInt32($runtime,$position+16)
        if ([Text.Encoding]::ASCII.GetString($runtime,$position,4) -ne $name -or
            [BitConverter]::ToInt32($runtime,$position+4) -ne 1 -or $start -ne $end -or $length -le 40) {
            throw "Invalid terrain table at $name"
        }
        # MIDX is global. The other sections have one 32-bit offset per node.
        $header = if ($name -eq 'MIDX') { 40 } else { 56 }
        $hashes[$name] = Get-BlockHash $runtime ($start+$header) ($length-40) $size
        $end = $start+$header+$length-40
        $position += 20
    }
    if ($end -ne $runtime.Length) { throw 'Unexpected trailing terrain data.' }
    $flora = Read-LabFile (Join-Path $module 'SceneObj\forgelink_trial_scene\flora.bin')
    $hashes['Flora'] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($flora))
    $hashes
}
function Get-HeightRecord([string]$Log, [string]$Label) {
    $records = [regex]::Matches($Log, "HEIGHT $Label hash=([a-f0-9]{64}) physical=(\S+)")
    if ($records.Count -ne 1) { throw "Missing or duplicate record for $Label" }
    return $records[0].Groups[1].Value + ' ' + $records[0].Groups[2].Value
}
if ($SteamGuestLog -and (!$RequireBrushReference -or $Trials.Count -ne 1)) {
    throw 'Steam comparison needs a brush reference and exactly one owner trial.'
}
if ($RecordedReference) {
    # Allow an earlier verified fixture to be removed. Retain its signed-off
    # uncompressed hashes and the original native brush log as a pair.
    $expected = [ordered]@{}
    $evidence = [IO.File]::ReadAllLines((Join-Path $Reference 'terrain-validated.log'))
    if (!$RequireBrushReference -or $evidence -notcontains 'PASS: direct native brush, restore, replay and reload') {
        throw 'The recorded fixture has no successful direct brush check.'
    }
    foreach ($name in 'Editor','MIDX','HGHT','NRML','WGHT','PHYM','Flora') {
        $line = @($evidence | Where-Object { $_ -cmatch "^$name [A-F0-9]{64}$" })
        if ($line.Count -ne 1) { throw "Missing or duplicate reference block $name" }
        $expected[$name] = $line[0].Split(' ')[1]
    }
    $referenceLog = [IO.File]::ReadAllText((Join-Path $Reference 'reference-final.log'))
} else {
    $expected = Get-TrialHashes $Reference
}
if ($RequireBrushReference -and !$RecordedReference) {
    # Check the direct native brush save, before reverting the grid and exercising
    # the network write adapter. Otherwise both sides could share a write bug.
    $direct = Get-TrialHashes $Reference -BeforeReplay
    foreach ($name in $expected.Keys) {
        if ($direct[$name] -ne $expected[$name]) { throw "Replay differs from native brush in $name" }
    }
    $referenceLog = [IO.File]::ReadAllText((Join-Path $Reference 'trial.log'))
}
if ($RequireBrushReference) {
    $initial = Get-HeightRecord $referenceLog 'initial'
    $result = Get-HeightRecord $referenceLog 'original brush'
    if ($initial -eq $result -or (Get-HeightRecord $referenceLog 'restored') -ne $initial) {
        throw 'Failed to restore original editable and physical heights.'
    }
    foreach ($phase in 'replicated','saved','reopened') {
        if ((Get-HeightRecord $referenceLog $phase) -ne $result) { throw "Reference mismatch during $phase" }
    }
    $strokes = [ordered]@{}
    foreach ($label in 'raised','lowered','smoothed','seam') {
        $index = $strokes.Count
        $nodes = if ($index -eq 3) { 4 } else { 1 }
        $pattern = "HEIGHT stroke=$index changed=[1-9]\d* nodes=$nodes hash=([a-f0-9]{64})"
        if ($referenceLog -cnotmatch $pattern) { throw "Missing direct brush stroke $index" }
        $strokes[$label] = $Matches[1]
    }
    if (!$result.StartsWith($strokes.seam + ' ') -or @($strokes.Values | Select-Object -Unique).Count -ne 4) {
        throw 'Incomplete brush sequence.'
    }
    if ($RecordedReference) { Write-Output 'PASS: recorded brush control, four distinct stages and restored physical heights' }
    else { Write-Output 'PASS: direct native brush, restore, replay and reload' }
}
foreach ($trial in $Trials) {
    if ([IO.Path]::GetFullPath($Reference) -eq [IO.Path]::GetFullPath($trial)) { throw 'Cannot compare a trial to itself.' }
    $actual = Get-TrialHashes $trial
    foreach ($name in $expected.Keys) {
        if ($actual[$name] -ne $expected[$name]) { throw "Decoded $name differs at $trial" }
    }
    if ($RequireBrushReference) {
        $log = [IO.File]::ReadAllText((Join-Path $trial 'trial.log'))
        if ((Get-HeightRecord $log 'initial') -ne $initial) { throw "Wrong initial terrain at $trial" }
        $pos = -1
        foreach ($label in $strokes.Keys) {
            $pos = $log.IndexOf("HEIGHT $label=" + $strokes[$label], $pos + 1, [StringComparison]::Ordinal)
            if ($pos -lt 0) { throw "Missing, mismatched or out of order $label at $trial" }
        }
        foreach ($phase in 'live','saved','reopened') {
            if ((Get-HeightRecord $log $phase) -ne $result) { throw "Height or physical mismatch during $phase at $trial" }
        }
        Write-Output 'PASS: all four strokes and three physical height checks, live, saved and reopened'
        if ($SteamGuestLog) {
            $guest = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $SteamGuestLog).ProviderPath)
            foreach ($flag in 'STEAM ExecuteHost accepted','STEAM listener active','STEAM owner joined real room',
                'STEAM guest left, host checkpoint pending','STEAM host departure save verified before closing',
                'PASS: Steam host departure save and reopen') {
                if (!$log.Contains($flag)) { throw "Missing host marker $flag" }
            }
            foreach ($flag in 'STEAM ExecuteJoin accepted','STEAM download verified','STEAM guest joined real room',
                'STEAM guest clean disconnect confirmed','PASS: Steam guest verified live terrain and disconnected') {
                if (!$guest.Contains($flag)) { throw "Missing guest marker $flag" }
            }
            if ($referenceLog -cnotmatch 'LAN reopened=([a-f0-9]{64}) file=\1') { throw 'No paint reference.' }
            $paintHash=$Matches[1]
            foreach ($record in $guest,$log) {
                if ($record.Contains('FAILED:') -or $record -cnotmatch 'STEAM rounds height=[1-9]\d* paint=[1-9]\d*' -or
                    !$record.Contains("LAN live=$paintHash")) { throw 'Invalid session or material result.' }
            }
            foreach ($step in 'saved','reopened') {
                if (!$log.Contains("LAN $step=$paintHash file=$paintHash")) { throw "Saved material mismatch during $step" }
            }
            if ((Get-HeightRecord $guest 'downloaded') -ne $initial -or (Get-HeightRecord $guest 'live') -ne $result -or
                (Get-HeightRecord $guest 'after disconnect') -ne $result) { throw 'Guest live or physical heights differ.' }
            $i=0
            $position=-1
            foreach ($label in $strokes.Keys) {
                $hash = $strokes[$label]
                $position = $guest.IndexOf("HEIGHT $label=$hash", $position + 1, [StringComparison]::Ordinal)
                $origin, $recipient = if ($i % 2 -eq 0) { $guest,$log } else { $log,$guest }
                if ($position -lt 0 -or $origin -cnotmatch "HEIGHT stroke=$i changed=\d+ nodes=\d+ hash=$hash" -or
                    $recipient.Contains("HEIGHT stroke=$i ")) { throw "Unverified Steam stroke origin or result at $label" }
                $i++
            }
            Write-Output 'PASS: native Steam host and guest, verified download, four alternating strokes, disconnect and checkpoint'
            if ($RequireNavigation -or $log.Contains('NAV complete') -or $guest.Contains('NAV complete')) {
                Test-NavigationExchange $trial $log $guest
            }
        }
    }
    Write-Output ("PASS: {0} editor grid, all five game blocks and flora" -f (Split-Path -Leaf $trial))
}
$expected.GetEnumerator() | ForEach-Object { Write-Output ('{0} {1}' -f $_.Key, $_.Value) }
