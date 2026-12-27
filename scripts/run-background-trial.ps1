param([Parameter(Mandatory=$true)][string]$RuntimeRoot,[ValidateRange(30,300)][int]$TimeoutSeconds=150,[switch]$WithTerrainRoom,[string]$SecondRuntimeRoot,[switch]$WithProductModule,[switch]$Visible,[switch]$NoDialogAutomation=$true,[Parameter(Mandatory=$true)][ValidateNotNullOrEmpty()][string]$ProfileRoot,
      [string]$GameRoot='F:\steam\steamapps\common\Mount & Blade II Bannerlord',[switch]$LanSurface)
$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$GameRoot = [IO.Path]::GetFullPath($GameRoot).TrimEnd('\')
$taskFolder = if ($LanSurface) { 'work\s' } else { 'work\isolated-terrain-trial' }
$taskParent = [IO.Path]::GetFullPath((Join-Path $taskWorkspace $taskFolder)).TrimEnd('\')
$taskRoot = [IO.Path]::GetFullPath($RuntimeRoot).TrimEnd('\')
if ([IO.Path]::GetDirectoryName($taskRoot) -ne $taskParent -or [IO.Path]::GetFileName($taskRoot) -notmatch '^trial-[0-9a-f]{32}$') { throw 'Unexpected trial directory.' }
if ((Get-Item -LiteralPath $taskRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Trial root cannot be a link.' }
if ($ProfileRoot) {
    $taskProfile = [IO.Path]::GetFullPath($ProfileRoot).TrimEnd('\')
    if ($taskProfile -ne [IO.Path]::GetFullPath((Join-Path $taskRoot 'profile')).TrimEnd('\') -or
        [Environment]::GetEnvironmentVariable('FORGELINK_TRIAL_PROFILE','Process') -ne $taskProfile -or
        [Environment]::GetEnvironmentVariable('USERPROFILE','Process') -ne $taskProfile) { throw 'The trial profile is not isolated.' }
    foreach ($taskProfilePart in @('','Documents','Documents\Mount and Blade II Bannerlord','Documents\Mount and Blade II Bannerlord\Configs','AppData','AppData\Local','AppData\Roaming','Temp')) {
        $taskProfilePath = if ($taskProfilePart) { Join-Path $taskProfile $taskProfilePart } else { $taskProfile }
        $taskProfileItem = Get-Item -LiteralPath $taskProfilePath -Force
        if (-not $taskProfileItem.PSIsContainer -or ($taskProfileItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'The trial profile must contain only isolated directories.' }
    }
    $taskDocuments = [IO.Path]::GetFullPath((Join-Path $taskProfile 'Documents')).TrimEnd('\')
    if ([IO.Path]::GetFullPath([Environment]::GetFolderPath([Environment+SpecialFolder]::MyDocuments)).TrimEnd('\') -ne $taskDocuments -or
        [IO.Path]::GetFullPath([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)).TrimEnd('\') -ne [IO.Path]::GetFullPath((Join-Path $taskProfile 'AppData\Local')).TrimEnd('\') -or
        [IO.Path]::GetFullPath([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)).TrimEnd('\') -ne [IO.Path]::GetFullPath((Join-Path $taskProfile 'AppData\Roaming')).TrimEnd('\')) { throw 'Windows did not resolve the isolated profile folders.' }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ForgeLinkTrialFolders {
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)] static extern int SHGetFolderPath(IntPtr owner, int folder, IntPtr token, uint flags, StringBuilder path);
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);
    public static string LegacyDocuments() {
        var path = new StringBuilder(32768);
        if (SHGetFolderPath(IntPtr.Zero, 5, IntPtr.Zero, 0, path) != 0) throw new InvalidOperationException("Legacy folder lookup failed.");
        return path.ToString();
    }
    public static string KnownDocuments() {
        var id = new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"); IntPtr path;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out path) != 0 || path == IntPtr.Zero) throw new InvalidOperationException("Known folder lookup failed.");
        try { return Marshal.PtrToStringUni(path); } finally { Marshal.FreeCoTaskMem(path); }
    }
}
'@
    foreach ($taskResolved in @([ForgeLinkTrialFolders]::LegacyDocuments(),[ForgeLinkTrialFolders]::KnownDocuments())) {
        if ([IO.Path]::GetFullPath($taskResolved).TrimEnd('\') -ne $taskDocuments) { throw 'A native Windows folder API did not resolve the isolated Documents path.' }
    }
    Write-Output 'Verified isolated Documents and cache paths before starting the hidden editor.'
}
if (-not (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-scene') -PathType Leaf)) { throw 'Only newly created blank scenes may be used for editor tests.' }
if ($SecondRuntimeRoot -or $Visible -or -not $NoDialogAutomation) { throw 'This trial must use one hidden editor without desktop automation.' }
$taskNewSceneDir=Join-Path $taskRoot 'Modules\ForgeLinkTerrainTrial\SceneObj\forgelink_trial_scene'
$taskNewEditDir=Join-Path $taskRoot 'Modules\ForgeLinkTerrainTrial\SceneEditData\forgelink_trial_scene'
foreach ($taskDir in @($taskNewSceneDir,$taskNewEditDir)) {
    $taskInfo=Get-Item -LiteralPath $taskDir -Force
    if (-not $taskInfo.PSIsContainer -or ($taskInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'The new test map must be in an isolated directory.' }
}
$taskFreshXml='<?xml version="1.0" encoding="utf-8"?><scene name="forgelink_trial_scene" version="2"><terrain enabled="false"/><entities /></scene>'
if (@(Get-ChildItem -LiteralPath $taskNewSceneDir -Force).Count -ne 2 -or
    @(Get-ChildItem -LiteralPath $taskNewEditDir -Force).Count -ne 0 -or
    [IO.File]::ReadAllText((Join-Path $taskNewSceneDir 'scene.xscene')) -cne $taskFreshXml) { throw 'The test map must be a newly generated empty scene.' }
if ((Get-FileHash -LiteralPath (Join-Path $taskNewSceneDir 'atmosphere.xml') -Algorithm SHA256).Hash -ne
    (Get-FileHash -LiteralPath (Join-Path $GameRoot 'Modules\Native\Atmospheres\conv_desert_noon_0.xml') -Algorithm SHA256).Hash) { throw 'Unexpected test atmosphere resource.' }
foreach ($taskFreshDirectory in @('Modules\Native','Modules\Native\SceneObj','Modules\Native\SceneEditData')) {
    $taskItem=Get-Item -LiteralPath (Join-Path $taskRoot $taskFreshDirectory) -Force
    if (-not $taskItem.PSIsContainer -or ($taskItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'The trial Native scene directories must be local and isolated.' }
}
if (@(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'Modules\Native\SceneEditData') -Force).Count -ne 0) { throw 'The trial Native edit-data directory must start empty.' }
$taskPreviewNames=@('scn_soldier','scn_item_tableau','inventory_character_scene','ibl_shop')
$taskPreviews=@(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'Modules\Native\SceneObj') -Force)
if ($taskPreviews.Count -ne $taskPreviewNames.Count) { throw 'Only generated empty startup previews may be present.' }
foreach ($taskPreview in $taskPreviews) {
    if (-not $taskPreview.PSIsContainer -or $taskPreview.Name -notin $taskPreviewNames -or ($taskPreview.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected startup preview.' }
    $taskFiles=@(Get-ChildItem -LiteralPath $taskPreview.FullName -Force)
    if ($taskFiles.Count -ne 2 -or @($taskFiles | Where-Object { $_.Name -notin @('scene.xscene','atmosphere.xml') -or $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }).Count -ne 0) { throw 'Unexpected startup preview data.' }
    $taskSource=Join-Path (Join-Path $GameRoot 'Modules\Native\SceneObj') $taskPreview.Name
    foreach ($taskFileName in @('scene.xscene','atmosphere.xml')) {
        if ((Get-FileHash -LiteralPath (Join-Path $taskPreview.FullName $taskFileName) -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $taskSource $taskFileName) -Algorithm SHA256).Hash) { throw 'Unexpected startup preview content.' }
    }
    $taskXml=[Xml.XmlDocument]::new(); $taskXml.XmlResolver=$null; $taskXml.Load((Join-Path $taskPreview.FullName 'scene.xscene'))
    if ($taskXml.DocumentElement.GetAttribute('name') -cne $taskPreview.Name -or
        $null -eq $taskXml.DocumentElement.SelectSingleNode('terrain') -or
        $taskXml.DocumentElement.SelectSingleNode('terrain').GetAttribute('enabled') -cne 'false') { throw 'A startup preview unexpectedly contains terrain.' }
}
if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord|Bannerlord\.Native|TaleWorlds\.MountAndBlade\.Launcher)$' }) { throw 'Bannerlord or its launcher is running; background trial not started.' }
$taskBin = Join-Path $taskRoot 'bin\Win64_Shipping_wEditor'
$taskExpectedBin = Join-Path $GameRoot 'bin\Win64_Shipping_wEditor'
function Assert-TaskTrialBin([string]$Root,[string]$Bin) {
    $taskLink=Get-Item -LiteralPath $Bin -Force
    if ($taskLink.LinkType -eq 'Junction' -and [IO.Path]::GetFullPath([string]($taskLink.Target | Select-Object -First 1)) -eq $taskExpectedBin) { return }
    if (($taskLink.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not (Test-Path -LiteralPath (Join-Path $Root 'isolated-bin-copy') -PathType Leaf)) { throw 'Unexpected editor binary directory.' }
    $taskModulesLink=Get-Item -LiteralPath (Join-Path $Bin 'Modules') -Force
    if ($taskModulesLink.LinkType -ne 'Junction' -or
        [IO.Path]::GetFullPath([string]($taskModulesLink.Target | Select-Object -First 1)) -ne [IO.Path]::GetFullPath((Join-Path $Root 'Modules'))) { throw 'Unexpected copied-bin module junction.' }
    $taskOriginalFiles=@(Get-ChildItem -LiteralPath $taskExpectedBin -File)
    $taskCopiedFiles=@(Get-ChildItem -LiteralPath $Bin -File)
    if ($taskOriginalFiles.Count -ne $taskCopiedFiles.Count) { throw 'Copied editor binary file count differs.' }
    foreach ($taskOriginal in $taskOriginalFiles) {
        $taskCopy=Join-Path $Bin $taskOriginal.Name
        if (-not (Test-Path -LiteralPath $taskCopy -PathType Leaf) -or
            ((Get-Item -LiteralPath $taskCopy).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $taskCopy -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $taskOriginal.FullName -Algorithm SHA256).Hash) {
            throw ('Copied editor binary differs: '+$taskOriginal.Name)
        }
    }
    foreach ($taskDirectory in Get-ChildItem -LiteralPath $taskExpectedBin -Directory) {
        $taskCopyLink=Get-Item -LiteralPath (Join-Path $Bin $taskDirectory.Name) -Force
        if ($taskCopyLink.LinkType -ne 'Junction' -or
            [IO.Path]::GetFullPath([string]($taskCopyLink.Target | Select-Object -First 1)) -ne [IO.Path]::GetFullPath($taskDirectory.FullName)) {
            throw ('Unexpected copied-bin dependency: '+$taskDirectory.Name)
        }
    }
}
Assert-TaskTrialBin $taskRoot $taskBin
$taskModule = Join-Path $taskRoot 'Modules\ForgeLinkTerrainTrial'
if ((Get-Item -LiteralPath $taskModule).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Trial module cannot be a link.' }
$taskExecutable = Join-Path $taskBin 'Bannerlord.exe'
$taskSecondRoot=$null; $taskSecondBin=$null; $taskSecondExecutable=$null
if ($SecondRuntimeRoot) {
    if (-not $WithTerrainRoom) { throw 'A paired trial requires the isolated loopback room.' }
    $taskSecondRoot=[IO.Path]::GetFullPath($SecondRuntimeRoot).TrimEnd('\')
    if ($taskSecondRoot -eq $taskRoot -or [IO.Path]::GetDirectoryName($taskSecondRoot) -ne $taskParent -or
        [IO.Path]::GetFileName($taskSecondRoot) -notmatch '^trial-[0-9a-f]{32}$') { throw 'Unexpected second trial directory.' }
    if ((Get-Item -LiteralPath $taskSecondRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Second trial root cannot be a link.' }
    $taskSecondBin=Join-Path $taskSecondRoot 'bin\Win64_Shipping_wEditor'
    Assert-TaskTrialBin $taskSecondRoot $taskSecondBin
    $taskSecondModule=Join-Path $taskSecondRoot 'Modules\ForgeLinkTerrainTrial'
    if ((Get-Item -LiteralPath $taskSecondModule).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Second trial module cannot be a link.' }
    $taskSecondExecutable=Join-Path $taskSecondBin 'Bannerlord.exe'
}
$taskLauncher = Join-Path $PSScriptRoot 'TrialProcess.cs'
if ($PSVersionTable.PSVersion.Major -lt 7) {
    Add-Type -TypeDefinition ([IO.File]::ReadAllText($taskLauncher).Replace('#nullable disable',''))
} else { Add-Type -Path $taskLauncher }
$taskLanSurface = Test-Path -LiteralPath (Join-Path $taskRoot 'lan-surface-trial') -PathType Leaf
if ($taskLanSurface -ne [bool]$LanSurface) { throw 'Unexpected LAN marker.' }
if ($taskLanSurface -and (-not $WithProductModule -or $WithTerrainRoom -or $SecondRuntimeRoot)) { throw 'Invalid LAN trial options.' }
. (Join-Path $PSScriptRoot 'restore-trial-clean-exit.ps1')
function Get-TaskCompletionMarker([string]$Root) {
    if ($taskLanSurface -and (Test-Path -LiteralPath (Join-Path $Root 'steam-host-check'))) { return 'PASS: Steam host ready and closed' }
    if ($taskLanSurface -and (Test-Path -LiteralPath (Join-Path $Root 'steam-terrain-guest'))) { return 'PASS: Steam guest verified live terrain and disconnected' }
    if ($taskLanSurface -and (Test-Path -LiteralPath (Join-Path $Root 'steam-terrain-trial'))) { return 'PASS: Steam host departure save and reopen' }
    if ($taskLanSurface) { return 'PASS: LAN surface save and reopen' }
    foreach ($taskCase in @(
        @('new-blank-mock-observe-box','PASS: two mock Codex chats independently received Box data and four images through the real tool protocol'),
        @('new-blank-box-observation-product','PASS: product returned four Box views per chat, restored visibility and preserved a concurrent edit'),
        @('new-blank-visibility-memory','PASS: isolated visibility flag memory was inspected'),
        @('new-blank-independent-view','PASS: isolated independent-view diagnostics produced two visibility images'),
        @('new-blank-record-ui-probe','PASS: top-level recording timer, selected folder, local events and stop worked without AI chat or automatic summary'),
        @('new-blank-prefab-save','PASS: isolated new scene saved and reopened with bounded terrain and placed objects'),
        @('new-blank-prefab-core','PASS: new-map product placed rock and barrel, transformed and copied the rock, and preserved the outside-Box object and terrain'),
        @('new-blank-scratch-baseline-save','PASS: isolated outside flora save and reopen baseline was measured'),
        @('new-blank-scratch-append-save','PASS: bounded scratch append retained its target and outside flora after save and reopen'),
        @('new-blank-existing-flora-scratch','PASS: isolated scratch generation produced target candidates while preserving all real flora records'),
        @('new-blank-existing-flora-generate','PASS: existing-layer generator effects were recorded on the isolated test map'),
        @('new-blank-existing-flora-brush','PASS: native existing-layer brush generated bounded flora without changing outside records'),
        @('new-blank-scatter-preset-quick','PASS: isolated preset inheritance was inspected'),
        @('new-blank-observe-placed-flora','PASS: product observed only each Box''s placed flora and rejected a revision from the other Box'),
        @('new-blank-flora-ui-save','PASS: custom flora kinds, density, repeated brush and unrelated layer survived save and reopen'),
        @('new-blank-flora-ui-guard','PASS: isolated native flora insertion and product scatter refresh preserved the outside-Box guard'),
        @('new-blank-flora-ui-add','PASS: isolated native inspector added two flora kinds to all seasons without changing the old layer settings'),
        @('new-blank-init-flora-seasons','PASS: all four isolated seasonal flora inspectors initialized without opening the layer panel'),
        @('new-blank-init-flora-ui','PASS: isolated flora inspectors initialized without opening the layer panel'),
        @('new-blank-inspect-flora-ui','PASS: isolated target layer inspector ownership was inspected without opening its panel'),
        @('new-blank-record-layer-flora','PASS: layer flora tool and local recording captured the test layer''s before and after settings'),
        @('new-blank-live-flora-parameters','PASS: live flora observation matched two configured kinds and their parameters in all four seasons'),
        @('new-blank-layer-settings-probe','PASS: live layer observation matched new-layer blend and flora flags while preserving the existing layer'),
        @('new-blank-no-watchdog-probe','PASS: isolated editor received no-watchdog and enabled no-error-dialog mode'),
        @('new-blank-interleaved-brush','PASS: isolated interleaved brush experiment preserved both local edits and brush settings'),
        @('new-blank-paint-undo-probe','PASS: trial-only paint undo preserved later work and rejected conflicts after save and reopen'),
        @('new-blank-paint-undo-seam','PASS: trial-only seam paint undo and later edit survived save and reopen'),
        @('new-blank-flora-block-probe','PASS: unsafe flora placement was rejected without changing outside scatter'),
        @('new-blank-flora-observation-probe','PASS: isolated live flora observation diagnostics were collected'),
        @('new-blank-multi-chat','PASS: two independent chats edited separate boxes on the new terrain, respected overlap and pause-all, and serialized writes'),
        @('new-blank-box-restore-only','PASS: saved rotated Box loaded automatically after an independent editor restart'),
        @('new-blank-box-reopen','PASS: rotated and scaled Box reloaded after reopening the same new test map'),
        @('new-blank-box-chat','PASS: generated Box was visible to the mock Codex after the first message'),
        @('new-blank-mock-codex','PASS: two mock Codex processes concurrently drove independent chats and edited their own boxes'),
        @('new-blank-flora-diagnose','PASS: flora configuration side-effect diagnosis recorded on the new test scene'),
        @('new-blank-height-undo-conflict','PASS: conflicting height undo left both later edits intact after save and reopen'),
        @('new-blank-height-undo-control','PASS: height undo control retained both strokes after save and reopen'),
        @('new-blank-height-undo','PASS: trial-only sparse height restore retained the unrelated edit after save and reopen'),
        @('new-blank-terrain-product','PASS: newly created test scene saved and reopened with bounded terrain paint and erase'),
        @('new-blank-save-probe','PASS: newly created test scene saved and reopened with terrain and placed flora'),
        @('ai-fresh-terrain-probe','PASS: newly created blank scene generated and sampled its own terrain'),
        @('resource-probe','PASS: real editor resource checks and downloaded-copy filtering'),
        @('ai-product-probe','PASS: real editor AI object edits persisted after reopen'),
        @('ai-live-codex-probe','PASS: live Codex edited the isolated editor scene through the AI panel'),
        @('ai-baseline-probe','PASS: baseline copied scene stayed open without AI operations'),
        @('ai-assertion-probe','PASS: staged AI assertion investigation completed'),
        @('ai-dock-layout-probe','PASS: AI dock shares the full right-side editor tab group'),
        @('ai-box-handle-probe','PASS: editor-only AI box handle supports transform and is not saved'),
        @('ai-box-ui-probe','PASS: mouse placement and gizmo scaling update the AI box'),
        @('ai-height-probe','PASS: bounded height samples survived copied-scene save and reopen'),
        @('ai-smooth-probe','PASS: bounded smoothing reduced an isolated peak and survived copied-scene save and reopen'),
        @('ai-flatten-probe','PASS: trial mode three moved both test areas toward their target and survived reopen'),
        @('ai-placed-flora-probe','PASS: placed-flora count survived copied-scene save and reopen'),
        @('entity-guid-probe','PASS: read-only existing-entity GUID probe completed'),
        @('native-probe','native profile inspection completed without modifying the scene'),
        @('layer-schema-probe','PASS: read-only live layer identifiers match the copied scene'),
        @('saved-live-comparison-probe','PASS: live layer dump created inside isolated trial for saved-file comparison'),
        @('editor-tick-probe','editor presentation tick passed native scene and Qt-thread checks'),
        @('close-paired-trial','PASS: paired close trial completed'),
        @('object-paired-trial','PASS: original prefab remained deleted after save and reopen'),
        @('paint-product-paired-trial','paired coordinator editor trial finished'),
        @('paint-coordinator-paired-trial','paired coordinator editor trial finished'),
        @('paint-paired-trial','paired editor trial finished'),
        @('paint-multi-node-trial','multi-node trial finished'),
        @('paint-full-capture-trial','full-layer capture trial finished'),
        @('paint-two-way-trial','two-way copied-scene trial finished'),
        @('paint-apply-trial','paint apply trial finished'),
        @('paint-trial','paint trial finished')
    )) {
        if (Test-Path -LiteralPath (Join-Path $Root $taskCase[0]) -PathType Leaf) { return $taskCase[1] }
    }
    return 'PASS: native save persisted an entity after reopening the copied test scene'
}
$taskOldRoot = [Environment]::GetEnvironmentVariable('FORGELINK_TRIAL_ROOT','Process')
$taskConfig = Join-Path $taskProfile 'Documents\Mount and Blade II Bannerlord\Configs\engine_config.txt'
$taskConfigBefore = if(Test-Path -LiteralPath $taskConfig) { [IO.File]::ReadAllBytes($taskConfig) } else { $null }
$taskTrial = $null
$taskSecondTrial = $null
$taskOwnedTrials = @()
$taskRoomProcess = $null
$taskTestManifest = $null
$taskTestManifestHash = $null
$taskRoomEnvironment = @{}
foreach ($taskName in @('FORGELINK_ROOM_KEY','FORGELINK_OWNER_TOKEN','FORGELINK_PARENT_PID','FORGELINK_TRIAL_ROOM_PORT','FORGELINK_TRIAL_PAIR_DIR','FORGELINK_TRIAL_PAIR_ROLE')) {
    $taskRoomEnvironment[$taskName] = [Environment]::GetEnvironmentVariable($taskName,'Process')
}
try {
    if ($WithProductModule) {
        $taskSoloResourceProbe = -not $taskSecondRoot -and ((Test-Path -LiteralPath (Join-Path $taskRoot 'ai-fresh-terrain-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'resource-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-product-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-live-codex-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-baseline-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-assertion-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-dock-layout-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-box-handle-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-box-ui-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-height-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-smooth-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-flatten-probe') -PathType Leaf) -or (Test-Path -LiteralPath (Join-Path $taskRoot 'ai-placed-flora-probe') -PathType Leaf))
        if (-not $taskSoloResourceProbe -and (-not $taskSecondRoot -or -not $WithTerrainRoom)) { throw 'Product trial requires two isolated editors and a loopback room.' }
        $taskProductRoots = if ($taskSecondRoot) { @($taskRoot,$taskSecondRoot) } else { @($taskRoot) }
        foreach ($taskProductRoot in $taskProductRoots) {
            $taskProduct=if ($taskLanSurface) { Join-Path $taskProductRoot 'Modules\ForgeTools' } else { Join-Path $taskProductRoot 'Modules\ForgeLinkProductTrial' }
            if (-not (Test-Path -LiteralPath (Join-Path $taskProductRoot 'paint-product-paired-trial') -PathType Leaf) -or
                -not (Test-Path -LiteralPath (Join-Path $taskProduct 'SubModule.xml') -PathType Leaf) -or
                ((Get-Item -LiteralPath $taskProduct).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Product trial module is missing or linked.' }
        }
        # Compatibility.Check resolves the kit manifest two levels above each
        # isolated runtime; create only our own short-lived workspace fixture.
        $taskTestManifest=Join-Path $taskWorkspace 'work\appmanifest_1393600.acf'
        if (Test-Path -LiteralPath $taskTestManifest) { throw 'A workspace kit manifest already exists; not replacing it.' }
        [IO.File]::WriteAllText($taskTestManifest,'"AppState" { "buildid" "26566104" }',[Text.UTF8Encoding]::new($false))
        $taskTestManifestHash=(Get-FileHash -LiteralPath $taskTestManifest -Algorithm SHA256).Hash
    }
    if ($WithTerrainRoom) {
        $taskRoomDll=Join-Path $taskWorkspace 'src\ForgeLink.Room\bin\Release\net8.0\ForgeLink.Room.dll'
        if (-not (Test-Path -LiteralPath $taskRoomDll -PathType Leaf)) { throw 'Build the isolated terrain room first.' }
        $taskReservation=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        try { $taskReservation.Start(); $taskRoomPort=([Net.IPEndPoint]$taskReservation.LocalEndpoint).Port }
        finally { $taskReservation.Stop() }
        [Environment]::SetEnvironmentVariable('FORGELINK_ROOM_KEY',([Guid]::NewGuid().ToString('N')+[Guid]::NewGuid().ToString('N')),'Process')
        [Environment]::SetEnvironmentVariable('FORGELINK_OWNER_TOKEN',[Guid]::NewGuid().ToString('N'),'Process')
        [Environment]::SetEnvironmentVariable('FORGELINK_PARENT_PID',[string]$PID,'Process')
        [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_ROOM_PORT',[string]$taskRoomPort,'Process')
        $taskDotnet=(Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
        $taskRoomProcess=Start-Process -FilePath $taskDotnet -ArgumentList @(('"'+$taskRoomDll+'"'),'127.0.0.1',[string]$taskRoomPort,'forgelink_trial_scene') -WindowStyle Hidden -PassThru
        $taskRoomDeadline=[DateTime]::UtcNow.AddSeconds(10); $taskReady=$false
        while (-not $taskReady -and [DateTime]::UtcNow -lt $taskRoomDeadline) {
            if ($taskRoomProcess.HasExited) { throw 'The isolated terrain room exited before becoming ready.' }
            $taskSocket=[Net.Sockets.TcpClient]::new()
            try { $taskSocket.Connect([Net.IPAddress]::Loopback,$taskRoomPort); $taskReady=$true }
            catch [Net.Sockets.SocketException] { Start-Sleep -Milliseconds 150 }
            finally { $taskSocket.Dispose() }
        }
        if (-not $taskReady) { throw 'The isolated terrain room did not start.' }
        Write-Output 'Isolated loopback terrain room ready.'
    }
    [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_ROOT',$taskRoot,'Process')
    if ($taskSecondRoot) {
        $taskPairDirectory=Join-Path $taskRoot 'pair-control'
        if (Test-Path -LiteralPath $taskPairDirectory) { throw 'Pair coordination directory already exists.' }
        New-Item -ItemType Directory -Path $taskPairDirectory | Out-Null
        [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_PAIR_DIR',$taskPairDirectory,'Process')
        [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_PAIR_ROLE','guest','Process')
    }
    if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord|Bannerlord\.Native|TaleWorlds\.MountAndBlade\.Launcher)$' }) { throw 'Bannerlord or its launcher started during preparation; background trial not started.' }
    $taskModules = if ($taskLanSurface) { 'Native*ForgeTools*ForgeLinkTerrainTrial' } elseif ($WithProductModule) { 'Native*ForgeLinkProductTrial*ForgeLinkTerrainTrial' } else { 'Native*ForgeLinkTerrainTrial' }
    $taskTrial = [ForgeLinkHiddenDesktopTrial]::StartGame($taskExecutable,$taskBin,$taskModules)
    if ($taskLanSurface) {
        $taskChild = Get-Process -Id $taskTrial.ProcessId
        $taskChild.PriorityClass = [Diagnostics.ProcessPriorityClass]::BelowNormal
        $taskTrial.LimitTrialCpu(25)
    }
    $taskOwnedTrials += @{Trial=$taskTrial;Root=$taskRoot}
    Write-Output "Background trial process: $($taskTrial.ProcessId) on $($taskTrial.DesktopPath)"
    if ($taskSecondRoot) {
        $taskReadyName=if (Test-Path -LiteralPath (Join-Path $taskRoot 'paint-product-paired-trial')) { 'guest-product-ready' }
            elseif (Test-Path -LiteralPath (Join-Path $taskRoot 'paint-coordinator-paired-trial')) { 'guest-coordinator-ready' }
            elseif (Test-Path -LiteralPath (Join-Path $taskRoot 'paint-paired-trial')) { 'guest-ready' }
            else { throw 'Paired trial mode is missing.' }
        $taskReadyPath=Join-Path $taskPairDirectory $taskReadyName
        $taskStartupDeadline=[DateTime]::UtcNow.AddSeconds(100)
        while (-not (Test-Path -LiteralPath $taskReadyPath -PathType Leaf) -and [DateTime]::UtcNow -lt $taskStartupDeadline) {
            if ($taskTrial.Wait(0)) { throw 'The first isolated editor exited before its pair was ready.' }
            [void]$taskTrial.Wait(400)
        }
        if (-not (Test-Path -LiteralPath $taskReadyPath -PathType Leaf)) { throw 'The first isolated editor did not become ready.' }
        [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_ROOT',$taskSecondRoot,'Process')
        [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_PAIR_ROLE','owner','Process')
        $taskSecondTrial=[ForgeLinkHiddenDesktopTrial]::StartGame($taskSecondExecutable,$taskSecondBin,$taskModules)
        $taskOwnedTrials += @{Trial=$taskSecondTrial;Root=$taskSecondRoot}
        Write-Output ('Second background trial process: ' + $taskSecondTrial.ProcessId)
    }
    $taskDeadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $taskStopAfterEvidence = $false
    do {
        $taskDone=$taskTrial.Wait(0)
        if ($taskLanSurface -and ((Get-Process -Name 'Bannerlord','Bannerlord.Native','TaleWorlds.MountAndBlade.Launcher' -ErrorAction SilentlyContinue |
            Where-Object { $_.Id -ne $taskTrial.ProcessId }) -or (Test-Path -LiteralPath (Join-Path $taskWorkspace 'cancel-test')))) {
            throw 'Trial stopped because the user opened the editor or requested a stop.'
        }
        $taskSecondDone=if ($taskSecondTrial) { $taskSecondTrial.Wait(0) } else { $true }
        $taskFailedEarly=$false
        foreach ($taskPair in $taskOwnedTrials) {
            $taskPairLog=Join-Path $taskPair.Root 'trial.log'
            if ((Test-Path -LiteralPath $taskPairLog -PathType Leaf) -and
                (Select-String -LiteralPath $taskPairLog -SimpleMatch 'FAILED:' -Quiet)) { $taskFailedEarly=$true }
        }
        if ($taskFailedEarly) { break }
        if (-not $taskDone -and -not $taskSecondTrial -and
            -not (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-flora-normal-exit') -PathType Leaf) -and
            ($taskLanSurface -or (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-box-observation-product') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-independent-view') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-layer-settings-probe') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-flora-ui-guard') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-observe-placed-flora') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-existing-flora-brush') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-scatter-preset-inspect') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-prefab-core') -PathType Leaf) -or
             (Test-Path -LiteralPath (Join-Path $taskRoot 'new-blank-mock-codex') -PathType Leaf)) -and
            (Test-Path -LiteralPath (Join-Path $taskRoot 'trial.log') -PathType Leaf) -and
            (Select-String -LiteralPath (Join-Path $taskRoot 'trial.log') -SimpleMatch (Get-TaskCompletionMarker $taskRoot) -Quiet)) {
            $taskStopAfterEvidence = $true
            break
        }
        if (-not $taskDone) { [void]$taskTrial.Wait(400) }
        elseif (-not $taskSecondDone) { [void]$taskSecondTrial.Wait(400) }
    } while ((-not $taskDone -or -not $taskSecondDone) -and [DateTime]::UtcNow -lt $taskDeadline)
    $taskTimedOut=(-not $taskFailedEarly -and -not $taskStopAfterEvidence -and (-not $taskDone -or -not $taskSecondDone))
    if ($taskTimedOut) {
        Write-Output 'Background trial timed out; only its isolated process groups were stopped.'
    }
    elseif ($taskFailedEarly) { Write-Output 'A background trial reported failure; its isolated process groups will be stopped.' }
    elseif ($taskStopAfterEvidence) {
        Write-Output 'Feature assertions finished; the isolated editor will be stopped by the test harness. Normal editor shutdown is not tested.'
    }
    else {
        Write-Output ('Background trial exit code: ' + $taskTrial.ExitCode())
        if ($taskSecondTrial) { Write-Output ('Second background trial exit code: ' + $taskSecondTrial.ExitCode()) }
        if ($taskTrial.ExitCode() -ne 0 -or ($taskSecondTrial -and $taskSecondTrial.ExitCode() -ne 0)) {
            throw 'An isolated editor exited with a nonzero status; feature results are not a clean process run.'
        }
    }
    $taskLog = Join-Path $taskRoot 'trial.log'
    if (Test-Path -LiteralPath $taskLog) { Get-Content -LiteralPath $taskLog }
    if ($taskSecondRoot) {
        $taskSecondLog=Join-Path $taskSecondRoot 'trial.log'
        if (Test-Path -LiteralPath $taskSecondLog) { Get-Content -LiteralPath $taskSecondLog }
    }
    if ($taskFailedEarly -or $taskTimedOut) { throw 'The isolated trial did not complete successfully.' }
    if ($taskStopAfterEvidence -and $taskTrial.Wait(0)) {
        throw 'The isolated editor exited before the test harness stopped it; its shutdown state is not verified.'
    }
    foreach ($taskPair in $taskOwnedTrials) {
        $taskPairLog=Join-Path $taskPair.Root 'trial.log'
        if (-not (Test-Path -LiteralPath $taskPairLog -PathType Leaf) -or
            (Select-String -LiteralPath $taskPairLog -SimpleMatch 'FAILED:' -Quiet) -or
            -not (Select-String -LiteralPath $taskPairLog -SimpleMatch (Get-TaskCompletionMarker $taskPair.Root) -Quiet)) {
            throw ('The isolated trial did not produce its required completion evidence: '+$taskPair.Root)
        }
    }
}
finally {
    if ($taskTrial) { $taskTrial.Dispose() }
    if ($taskSecondTrial) { $taskSecondTrial.Dispose() }
    if ($taskRoomProcess) {
        try { if (-not $taskRoomProcess.HasExited) { $taskRoomProcess.Kill(); $taskRoomProcess.WaitForExit() } }
        finally { $taskRoomProcess.Dispose() }
    }
    if ($taskTestManifest -and (Test-Path -LiteralPath $taskTestManifest -PathType Leaf) -and
        (Get-FileHash -LiteralPath $taskTestManifest -Algorithm SHA256).Hash -eq $taskTestManifestHash) {
        Remove-Item -LiteralPath $taskTestManifest -Force
    }
    foreach ($taskName in $taskRoomEnvironment.Keys) { [Environment]::SetEnvironmentVariable($taskName,$taskRoomEnvironment[$taskName],'Process') }
    [Environment]::SetEnvironmentVariable('FORGELINK_TRIAL_ROOT',$taskOldRoot,'Process')
    $taskConfigBackup = Join-Path $taskRoot 'profile-config-backups'
    if (Restore-ForgeLinkTrialCleanExit $taskConfigBefore $taskConfig $taskConfigBackup) {
        Write-Output 'Restored the test-only clean-exit flag.'
    }
}
