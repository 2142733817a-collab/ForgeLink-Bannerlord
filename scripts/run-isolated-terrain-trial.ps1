param([switch]$PrepareOnly,[switch]$IsolatedBinCopy=$true,[switch]$NewBlankScene,
      [string]$GameRoot='F:\steam\steamapps\common\Mount & Blade II Bannerlord',[switch]$LanSurface)
$ErrorActionPreference = 'Stop'
if (-not $PrepareOnly) { throw 'Prepare-only mode is required; use the separate invisible-desktop launcher to run.' }
if (-not $NewBlankScene) { throw 'Only newly created blank scenes may be used for editor tests.' }
$taskGame = [IO.Path]::GetFullPath($GameRoot).TrimEnd('\')
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskBase = if ($LanSurface) { Join-Path $taskWorkspace 'work\s' } else { Join-Path $taskWorkspace 'work\isolated-terrain-trial' }
$taskRoot = Join-Path $taskBase ('trial-' + [Guid]::NewGuid().ToString('N'))
if ($LanSurface -and $taskRoot.Length -gt 88) { throw 'Use a shorter staging directory. Native editor asset paths would exceed MAX_PATH.' }
$taskModule = 'ForgeLinkTerrainTrial'
$taskScene = 'forgelink_trial_scene'
if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord|Bannerlord\.Native|TaleWorlds\.MountAndBlade\.Launcher)$' }) {
    throw 'Bannerlord or its launcher is already running; the isolated trial was not started.'
}
if (Test-Path -LiteralPath $taskRoot) { throw 'Trial path already exists.' }
New-Item -ItemType Directory -Path $taskRoot, (Join-Path $taskRoot 'bin'), (Join-Path $taskRoot 'Modules') | Out-Null
$taskJunctions = @(
    @{ Relative = 'Data'; Target = 'Data' },
    @{ Relative = 'GUI'; Target = 'GUI' },
    @{ Relative = 'Shaders'; Target = 'Shaders' },
    @{ Relative = 'Icons'; Target = 'Icons' },
    @{ Relative = 'modding_resources'; Target = 'modding_resources' },
    @{ Relative = 'XmlSchemas'; Target = 'XmlSchemas' },
    @{ Relative = 'XmlEditor'; Target = 'XmlEditor' }
)
if (-not $IsolatedBinCopy) { $taskJunctions += @{ Relative = 'bin\Win64_Shipping_wEditor'; Target = 'bin\Win64_Shipping_wEditor' } }
foreach ($taskLink in $taskJunctions) {
    $taskTarget = Join-Path $taskGame $taskLink.Target
    if (Test-Path -LiteralPath $taskTarget -PathType Container) {
        New-Item -ItemType Junction -Path (Join-Path $taskRoot $taskLink.Relative) -Target $taskTarget | Out-Null
    }
}
# The Native resources can be shared read-only by the engine, but scene and
# edit-data directories are always fresh local directories. This prevents even
# an accidental save in the trial from reaching any installed scene.
$taskNativeSource = Join-Path $taskGame 'Modules\Native'
$taskNative = Join-Path $taskRoot 'Modules\Native'
New-Item -ItemType Directory -Path $taskNative | Out-Null
foreach ($taskFile in Get-ChildItem -LiteralPath $taskNativeSource -File) {
    Copy-Item -LiteralPath $taskFile.FullName -Destination (Join-Path $taskNative $taskFile.Name)
}
foreach ($taskDir in Get-ChildItem -LiteralPath $taskNativeSource -Directory) {
    $taskDest = Join-Path $taskNative $taskDir.Name
    if ($taskDir.Name -in @('SceneObj','SceneEditData')) { New-Item -ItemType Directory -Path $taskDest | Out-Null }
    elseif ($taskDir.Name -eq 'NavMeshPrefabs') {
        # The engine may export a prefab to the same directory it was indexed
        # from. Keep that entire namespace inside the test runtime.
        New-Item -ItemType Directory -Path $taskDest | Out-Null
        foreach ($prefab in Get-ChildItem -LiteralPath $taskDir.FullName -Filter '*.bin' -File) {
            if ($prefab.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked navigation prefab.' }
            Copy-Item -LiteralPath $prefab.FullName -Destination $taskDest
        }
    }
    else { New-Item -ItemType Junction -Path $taskDest -Target $taskDir.FullName | Out-Null }
}
# Native startup insists on four non-terrain thumbnail/asset-preview resources.
# Copy only their XML into this isolated runtime. They are not editor test maps.
foreach ($taskPreview in @('scn_soldier','scn_item_tableau','inventory_character_scene','ibl_shop')) {
    $taskPreviewDir=Join-Path $taskNative ('SceneObj\'+$taskPreview)
    New-Item -ItemType Directory -Path $taskPreviewDir | Out-Null
    $taskPreviewSource=Join-Path $taskNativeSource ('SceneObj\'+$taskPreview)
    $taskXml=[Xml.XmlDocument]::new(); $taskXml.XmlResolver=$null
    $taskXml.Load((Join-Path $taskPreviewSource 'scene.xscene'))
    if ($taskXml.DocumentElement.GetAttribute('name') -cne $taskPreview -or
        $null -eq $taskXml.DocumentElement.SelectSingleNode('terrain') -or
        $taskXml.DocumentElement.SelectSingleNode('terrain').GetAttribute('enabled') -cne 'false' -or
        (Test-Path -LiteralPath (Join-Path $taskPreviewSource 'terrain.bin'))) { throw 'The startup preview unexpectedly contains terrain.' }
    foreach ($taskFileName in @('scene.xscene','atmosphere.xml')) {
        Copy-Item -LiteralPath (Join-Path $taskPreviewSource $taskFileName) -Destination (Join-Path $taskPreviewDir $taskFileName)
    }
}
if ($IsolatedBinCopy) {
    $taskSourceBin=Join-Path $taskGame 'bin\Win64_Shipping_wEditor'
    $taskTrialBin=Join-Path $taskRoot 'bin\Win64_Shipping_wEditor'
    New-Item -ItemType Directory -Path $taskTrialBin | Out-Null
    Get-ChildItem -LiteralPath $taskSourceBin -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $taskTrialBin }
    foreach ($taskDirectory in Get-ChildItem -LiteralPath $taskSourceBin -Directory) {
        if ($taskDirectory.Name -eq 'Modules') { throw 'Unexpected Modules directory in the source binary directory.' }
        New-Item -ItemType Junction -Path (Join-Path $taskTrialBin $taskDirectory.Name) -Target $taskDirectory.FullName | Out-Null
    }
    New-Item -ItemType Junction -Path (Join-Path $taskTrialBin 'Modules') -Target (Join-Path $taskRoot 'Modules') | Out-Null
    New-Item -ItemType File -Path (Join-Path $taskRoot 'isolated-bin-copy') | Out-Null
}
$taskModuleDir = Join-Path $taskRoot ('Modules\' + $taskModule)
New-Item -ItemType Directory -Path (Join-Path $taskModuleDir 'bin\Win64_Shipping_wEditor'), (Join-Path $taskModuleDir 'bin\Win64_Shipping_Client') -Force | Out-Null
# Generate the only editable test map from scratch; do not copy any map or
# terrain. The editor itself will generate its terrain during the test.
$taskSceneDir=Join-Path $taskModuleDir ('SceneObj\'+$taskScene)
$taskEditDir=Join-Path $taskModuleDir ('SceneEditData\'+$taskScene)
New-Item -ItemType Directory -Path $taskSceneDir,$taskEditDir -Force | Out-Null
$taskFreshXml='<?xml version="1.0" encoding="utf-8"?><scene name="forgelink_trial_scene" version="2"><terrain enabled="false"/><entities /></scene>'
[IO.File]::WriteAllText((Join-Path $taskSceneDir 'scene.xscene'),$taskFreshXml,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $taskNativeSource 'Atmospheres\conv_desert_noon_0.xml') -Destination (Join-Path $taskSceneDir 'atmosphere.xml')
New-Item -ItemType File -Path (Join-Path $taskRoot 'new-blank-scene') | Out-Null
$taskManifest = @'
<Module><Name value="ForgeLink isolated terrain trial"/><Id value="ForgeLinkTerrainTrial"/><Version value="v0.0.1"/>
<SingleplayerModule value="true"/><MultiplayerModule value="false"/>
<DependedModules><DependedModule Id="Native"/></DependedModules>
<SubModules><SubModule><Name value="Terrain trial"/><DLLName value="ForgeLink.TerrainEditorTrial.dll"/>
<SubModuleClassType value="ForgeLink.TerrainEditorTrial.SubModule"/>
<Tags><Tag key="DedicatedServerType" value="none"/><Tag key="IsNoRenderModeElement" value="false"/></Tags>
</SubModule></SubModules></Module>
'@
[IO.File]::WriteAllText((Join-Path $taskModuleDir 'SubModule.xml'), $taskManifest, [Text.UTF8Encoding]::new($false))
$taskDll = Join-Path $taskWorkspace 'src\ForgeLink.TerrainEditorTrial\bin\Release\net472\ForgeLink.TerrainEditorTrial.dll'
$taskHarmony = Join-Path $taskWorkspace 'src\ForgeLink.TerrainEditorTrial\bin\Release\net472\0Harmony.dll'
$taskTrialOutput = Join-Path $taskWorkspace 'src\ForgeLink.TerrainEditorTrial\bin\Release\net472'
foreach ($taskVariant in @('Win64_Shipping_wEditor','Win64_Shipping_Client')) {
    Copy-Item -LiteralPath $taskDll -Destination (Join-Path $taskModuleDir ('bin\' + $taskVariant))
    if (Test-Path -LiteralPath $taskHarmony -PathType Leaf) { Copy-Item -LiteralPath $taskHarmony -Destination (Join-Path $taskModuleDir ('bin\' + $taskVariant)) }
    foreach ($taskDependency in @('K4os.Compression.LZ4.dll','System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll')) {
        $taskDependencyPath=Join-Path $taskTrialOutput $taskDependency
        if (Test-Path -LiteralPath $taskDependencyPath -PathType Leaf) { Copy-Item -LiteralPath $taskDependencyPath -Destination (Join-Path $taskModuleDir ('bin\' + $taskVariant)) }
    }
}
Write-Output $taskRoot
