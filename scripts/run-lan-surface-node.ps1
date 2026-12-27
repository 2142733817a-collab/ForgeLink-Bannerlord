# This file runs on each PC with its own copy of the test bundle. Never copy
# a game, a profile, an editor log, or a real scene between the two machines.
param(
    [Parameter(Mandatory=$true)][string]$GameRoot,
    [Parameter(Mandatory=$true)][ValidateSet('owner','guest','probe')][string]$Role,
    [string]$PackageDirectory,
    [switch]$FileGuest,
    [switch]$HeightProbe,
    [switch]$NavigationProbe,
    [switch]$ReceiveHeightsOnly,
    [switch]$SteamRoom,
    [switch]$SteamHostCheck,
    [ValidateRange(1024,65535)][int]$Port=31471,
    [ValidateRange(30,300)][int]$TimeoutSeconds=165
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$GameRoot=[IO.Path]::GetFullPath($GameRoot).TrimEnd('\')
$kit=Join-Path (Split-Path -Parent (Split-Path -Parent $GameRoot)) 'appmanifest_1393600.acf'
if ([IO.File]::ReadAllText($kit) -notmatch '"buildid"\s+"26566104"') { throw 'Unsupported Modding Kit.' }
if ($FileGuest -and $Role -ne 'guest') { throw 'Only the test guest may use a mailbox.' }
if ($SteamHostCheck -and (!$SteamRoom -or $Role -ne 'owner')) { throw 'The Steam host check requires a native owner.' }
if ($SteamRoom) {
    if ($Role -eq 'probe' -or $FileGuest -or $ReceiveHeightsOnly -or !$HeightProbe -or ($PackageDirectory -and !$SteamHostCheck)) {
        throw 'Steam trials require two native editors using the installed module.'
    }
    if (!(Get-Process steam -ErrorAction SilentlyContinue | Where-Object SessionId -eq (Get-Process -Id $PID).SessionId)) {
        throw 'The test must be launched in the logged-in Steam session.'
    }
    # The one-machine smoke check can use an extracted release before installing.
    # Paired Steam runs always take the installed files from each PC.
    $origin='Installed module '
    if (!$PackageDirectory) { $PackageDirectory=Join-Path $GameRoot 'Modules\ForgeTools' }
    else { $origin='Staged host-only module ' }
    $gameManifest=Join-Path (Split-Path -Parent (Split-Path -Parent $GameRoot)) 'appmanifest_261550.acf'
    if ([IO.File]::ReadAllText($gameManifest) -notmatch '"appid"\s+"261550"') { throw 'Expected the installed Bannerlord Steam application.' }
    $manifest=[xml][IO.File]::ReadAllText((Join-Path $PackageDirectory 'SubModule.xml'))
    if ($manifest.Module.Id.value -ne 'ForgeTools' -or $manifest.Module.Version.value -ne 'v0.5.72') { throw 'Unexpected installed ForgeTools version.' }
}
if ($Role -ne 'probe' -and !$FileGuest -and !$SteamRoom) {
    if (!$env:FORGELINK_ROOM_KEY) { $env:FORGELINK_ROOM_KEY=[Console]::ReadLine() }
    if ($env:FORGELINK_ROOM_KEY -notmatch '^[0-9a-f]{32}$' -or
        ($Role -eq 'owner' -and $env:FORGELINK_OWNER_TOKEN -notmatch '^[0-9a-f]{32}$')) { throw 'Expected ephemeral room credentials.' }
}
$trial=& (Join-Path $PSScriptRoot 'run-isolated-terrain-trial.ps1') -PrepareOnly -NewBlankScene -GameRoot $GameRoot -LanSurface
if ($trial -isnot [string] -or $trial -notmatch '\\trial-[a-f0-9]{32}$') { throw 'Unexpected prepared runtime.' }
Write-Output ('Lab: '+$trial)
$product=Join-Path $trial 'Modules\ForgeTools'
$dist=if ($PackageDirectory) { [IO.Path]::GetFullPath($PackageDirectory) } else { Join-Path $project 'dist\ForgeTools' }
$editorBin='bin\Win64_Shipping_wEditor'
New-Item -ItemType Directory -Path (Join-Path $product $editorBin) -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $dist 'SubModule.xml') -Destination $product
if ($SteamRoom) {
    # Do not copy any user maps, downloaded map records, personal settings or saved room keys.
    foreach ($subdir in 'Server','ModuleData') { New-Item -ItemType Directory -Path (Join-Path $product $subdir) | Out-Null }
    $required=@('Server\ForgeTools.Room.exe')
    foreach ($name in 'ForgeTools','zh-CN','ru','fr','ko','es','ja','de') { $required+=('ModuleData\'+$name+'.tsv') }
    foreach ($name in '0Harmony','ForgeTools.Editor','EditorChinese.Native','Newtonsoft.Json','K4os.Compression.LZ4',
                        'System.Buffers','System.Memory','System.Numerics.Vectors','System.Runtime.CompilerServices.Unsafe') {
        $required+=($editorBin+'\'+$name+'.dll')
    }
    foreach($file in $required) {
        $source=Join-Path $dist $file
        $dest=Join-Path $product $file
        if ((Get-Item -LiteralPath $source -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked program file.' }
        Copy-Item -LiteralPath $source -Destination $dest
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $dest).Hash) { throw "Trial copy differs: $file" }
    }
    New-Item -ItemType File -Path (Join-Path $trial 'steam-terrain-trial') | Out-Null
    if ($SteamHostCheck) { New-Item -ItemType File -Path (Join-Path $trial 'steam-host-check') | Out-Null }
    if ($Role -eq 'guest') { New-Item -ItemType File -Path (Join-Path $trial 'steam-terrain-guest') | Out-Null }
    Write-Output ($origin+$manifest.Module.Version.value+' '+(Get-FileHash -LiteralPath (Join-Path $dist "$editorBin\ForgeTools.Editor.dll")).Hash)
} else {
    Copy-Item -LiteralPath (Join-Path $dist 'ModuleData') -Destination $product -Recurse
    Get-ChildItem -LiteralPath (Join-Path $dist $editorBin) -Filter '*.dll' -File | Copy-Item -Destination (Join-Path $product $editorBin)
}
foreach ($marker in @('ai-fresh-terrain-probe','lan-surface-trial','paint-product-paired-trial','new-blank-save-probe')) {
    New-Item -ItemType File -Path (Join-Path $trial $marker) | Out-Null
}
$profileDir=Join-Path $trial 'profile'
if ($FileGuest) { New-Item -ItemType File -Path (Join-Path $trial 'surface-file-guest') | Out-Null }
if ($HeightProbe) { New-Item -ItemType File -Path (Join-Path $trial 'height-sync-probe') | Out-Null }
if ($NavigationProbe) {
    $nativeNav=Join-Path $trial 'Modules\Native\NavMeshPrefabs'
    if (!(Test-Path -LiteralPath $nativeNav -PathType Container) -or
        ((Get-Item -LiteralPath $nativeNav).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Navigation probe needs isolated prefabs.' }
    $trialNav=Join-Path $trial 'Modules\ForgeLinkTerrainTrial\NavMeshPrefabs'
    New-Item -ItemType Directory -Path $trialNav | Out-Null
    Copy-Item -LiteralPath "$nativeNav\mangonel_a.bin" -Destination "$trialNav\ft_nav_trial.bin"
    New-Item -ItemType File -Path (Join-Path $trial 'nav-sync-probe') | Out-Null
}
if ($ReceiveHeightsOnly) { New-Item -ItemType File -Path (Join-Path $trial 'height-receive-only') | Out-Null }
foreach ($folder in @('Documents\Mount and Blade II Bannerlord\Configs','AppData\Local','AppData\Roaming','Temp')) {
    New-Item -ItemType Directory -Path (Join-Path $profileDir $folder) -Force | Out-Null
}
$cfg=Join-Path $profileDir 'Documents\Mount and Blade II Bannerlord\Configs\engine_config.txt'
[IO.File]::WriteAllLines($cfg,[string[]]@(
    'safely_exited = 1','keep_shader_cache_on_module_change = 1','disable_sound = 1','master_volume = 0.0000',
    'music_volume = 0.0000','sound_volume = 0.0000','voice_chat_volume = 0.0000','voice_over_volume = 0.0000',
    'keep_sounds_when_focused_out = 0','display_width = 800','display_height = 600','display_mode = 1',
    'max_framerate = 24','resolution_scale = 50.0000','shadowmap_resolution = 2','texture_quality = 2',
    'shader_quality = 2','brightness_calibrated = 4','terrain_quality = 2','first_time = 0',
    'brightness = 0.0000','physics_tick_rate = 90.0000','tesselation = 1','foliage_quality = 4',
    'texture_filtering = 5','texture_budget = 3','water_quality = 2','occlusion_technique = 1'
),[Text.Encoding]::ASCII)
$info=New-Object Diagnostics.ProcessStartInfo
$info.FileName=(Get-Process -Id $PID).Path
$info.UseShellExecute=$false
$info.CreateNoWindow=$true
$info.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
$info.RedirectStandardOutput=$true
$info.RedirectStandardError=$true
$info.Arguments='-NoLogo -NoProfile -NonInteractive -File "'+(Join-Path $PSScriptRoot 'run-background-trial.ps1')+'" -RuntimeRoot "'+$trial+'" -ProfileRoot "'+$profileDir+'" -GameRoot "'+$GameRoot+'" -WithProductModule -LanSurface -TimeoutSeconds '+$TimeoutSeconds
$info.EnvironmentVariables['FORGELINK_TRIAL_PROFILE']=$profileDir
$info.EnvironmentVariables['FORGELINK_TRIAL_PAIR_ROLE']=$Role
$info.EnvironmentVariables['FORGELINK_TRIAL_ROOM_PORT']=[string]$Port
if ($SteamRoom) {
    # This direct test launch does not inherit Steam's game-launch environment.
    # Use the installed game ID only for this process tree, without editing the game.
    $info.EnvironmentVariables['SteamAppId']='261550'
    $info.EnvironmentVariables['SteamGameId']='261550'
    foreach ($name in 'FORGELINK_TRIAL_ROOM_PORT','FORGELINK_ROOM_KEY','FORGELINK_OWNER_TOKEN','FORGELINK_TRIAL_PAIR_DIR',
        'FORGELINK_MAP_MODULE_DIR','FORGELINK_MANAGED_SCRIPT_CATALOG') { $info.EnvironmentVariables.Remove($name) }
}
$info.EnvironmentVariables['USERPROFILE']=$profileDir
$info.EnvironmentVariables['APPDATA']=Join-Path $profileDir 'AppData\Roaming'
$info.EnvironmentVariables['LOCALAPPDATA']=Join-Path $profileDir 'AppData\Local'
$info.EnvironmentVariables['TEMP']=Join-Path $profileDir 'Temp'
$info.EnvironmentVariables['TMP']=Join-Path $profileDir 'Temp'
$child=[Diagnostics.Process]::Start($info)
try {
    $outputTask=$child.StandardOutput.ReadToEndAsync()
    $errorTask=$child.StandardError.ReadToEndAsync()
    $child.WaitForExit()
    foreach ($task in $outputTask,$errorTask) {
        $message=$task.GetAwaiter().GetResult()
        if ($message) { Write-Output $message }
    }
    if ($child.ExitCode -ne 0) { throw ('Isolated surface trial failed, code '+$child.ExitCode) }
} finally {
    $child.Dispose()
    if ($SteamRoom) {
        foreach ($leaf in 'steam.invite','steam.invite.part') {
            $path=Join-Path $trial $leaf
            if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Resolve-Path -LiteralPath $path).ProviderPath -eq $path) {
                Remove-Item -LiteralPath $path
            }
        }
    }
}
