param(
    [string]$ModuleDirectory = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord\Modules\ForgeTools',
    [string]$PackageDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\ForgeTools')
)
$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
# PowerShell can change location without changing the process working directory.
$taskTarget = (Convert-Path -LiteralPath $ModuleDirectory).TrimEnd('\')
$taskPackage = (Convert-Path -LiteralPath $PackageDirectory).TrimEnd('\')
if ([IO.Path]::GetFileName($taskTarget) -ne 'ForgeTools' -or [IO.Path]::GetFileName($taskPackage) -ne 'ForgeTools') { throw 'Unexpected module directory.' }
if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord.*|TaleWorlds\.MountAndBlade\.Launcher.*|ForgeTools\.Room|ForgeTools\.GpuBake)$' }) { throw 'Close Bannerlord, Modding Kit and ForgeTools before installing.' }
foreach ($taskDirectory in @($taskTarget,$taskPackage)) {
    if (-not (Test-Path -LiteralPath $taskDirectory -PathType Container) -or
        ((Get-Item -LiteralPath $taskDirectory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Module directory is missing or is a link.' }
    $taskManifest = Join-Path $taskDirectory 'SubModule.xml'
    $taskXml = [xml](Get-Content -LiteralPath $taskManifest -Raw)
    if ($taskXml.Module.Id.value -ne 'ForgeTools') { throw 'Unexpected module identity.' }
}
$taskVersion = ([xml](Get-Content -LiteralPath (Join-Path $taskPackage 'SubModule.xml') -Raw)).Module.Version.value
if ($taskVersion -ne 'v0.5.69') { throw 'Unexpected package version.' }
$taskFiles = [Collections.Generic.List[string]]::new()
foreach ($taskName in @('BannerlordSage-LICENSE.txt',
    'Gpu\ForgeTools.GpuBake.exe','Gpu\README.zh-CN.md','Licenses\GPU-ThirdParty.txt',
    'Server\ForgeTools.Room.exe','Licenses\K4os.Compression.LZ4-LICENSE.txt','Licenses\Microsoft-System-LICENSE.txt',
    'Licenses\Microsoft-System-NOTICES.txt','Licenses\Microsoft-Unsafe-NOTICES.txt',
    'Skills\bannerlord-map-making\SKILL.md', 'Skills\bannerlord-map-making\references\native-guide.md',
    'Skills\bannerlord-map-making\references\assets.tsv', 'Skills\bannerlord-map-making\references\terrain.tsv',
    'Skills\bannerlord-map-making\references\flora.tsv', 'Skills\bannerlord-map-making\references\scenes.tsv')) { $taskFiles.Add($taskName) }
foreach ($taskVariant in @('Win64_Shipping_wEditor','Win64_Shipping_Client')) {
    foreach ($taskName in @('ForgeTools.Editor.dll','0Harmony.dll','Newtonsoft.Json.dll','K4os.Compression.LZ4.dll',
        'System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll')) {
        $taskFiles.Add(('bin\' + $taskVariant + '\' + $taskName))
    }
}
foreach ($taskName in @('EditorChinese.zh-CN.md','bin\Win64_Shipping_wEditor\EditorChinese.Native.dll','ModuleData\zh-CN.tsv')) {
    $taskFiles.Add($taskName)
}
foreach ($language in @('ForgeTools','ru','ja','ko','fr','de','es')) {
    $taskFiles.Add("ModuleData\$language.tsv")
}
# Publish the version marker last, only after every program file is installed.
$taskFiles.Add('SubModule.xml')
$taskBackupRoot = Join-Path $taskWorkspace ('work\install-backups\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskBackupRoot | Out-Null
$taskUpdated = [Collections.Generic.List[object]]::new()
$taskTemporary = $null
$taskRetired = $null
try {
    foreach ($taskRelative in $taskFiles) {
        $taskSource = Join-Path $taskPackage $taskRelative
        if (-not (Test-Path -LiteralPath $taskSource -PathType Leaf) -or
            ((Get-Item -LiteralPath $taskSource -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw ('Missing or linked package file: ' + $taskRelative) }
        $taskDestination = Join-Path $taskTarget $taskRelative
        $taskParent = $taskTarget
        $taskParts = $taskRelative -split '\\'
        for ($taskIndex=0; $taskIndex -lt $taskParts.Length-1; $taskIndex++) {
            $taskParent = Join-Path $taskParent $taskParts[$taskIndex]
            if (-not (Test-Path -LiteralPath $taskParent)) { New-Item -ItemType Directory -Path $taskParent | Out-Null }
            $taskParentItem = Get-Item -LiteralPath $taskParent -Force
            if (-not $taskParentItem.PSIsContainer -or ($taskParentItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Installation path contains a link.' }
        }
        $taskExisted = Test-Path -LiteralPath $taskDestination -PathType Leaf
        if ((Test-Path -LiteralPath $taskDestination) -and -not $taskExisted) { throw 'Installation target is not a file.' }
        $taskBackup = Join-Path $taskBackupRoot $taskRelative
        if ($taskExisted) {
            if ((Get-Item -LiteralPath $taskDestination -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Installation file is a link.' }
            New-Item -ItemType Directory -Path (Split-Path -Parent $taskBackup) -Force | Out-Null
            Copy-Item -LiteralPath $taskDestination -Destination $taskBackup
        }
        $taskTemporary = Join-Path $taskParent ('.forgelink-update-' + [Guid]::NewGuid().ToString('N') + '.tmp')
        Copy-Item -LiteralPath $taskSource -Destination $taskTemporary
        $taskHash = (Get-FileHash -LiteralPath $taskSource -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath $taskTemporary -Algorithm SHA256).Hash -ne $taskHash) { throw 'Staged file hash mismatch.' }
        if ($taskExisted) {
            $taskRetired = Join-Path $taskParent ('.forgelink-previous-' + [Guid]::NewGuid().ToString('N') + '.tmp')
            [IO.File]::Replace($taskTemporary,$taskDestination,$taskRetired)
        }
        else { [IO.File]::Move($taskTemporary,$taskDestination) }
        $taskTemporary = $null
        $taskUpdated.Add([pscustomobject]@{ Destination=$taskDestination; Backup=$taskBackup; Existed=$taskExisted; Hash=$taskHash })
        if ($taskRetired) { Remove-Item -LiteralPath $taskRetired -Force; $taskRetired = $null }
        if ((Get-FileHash -LiteralPath $taskDestination -Algorithm SHA256).Hash -ne $taskHash) { throw 'Installed file hash mismatch.' }
    }
    Write-Output ('Installed ' + $taskVersion + ' at ' + $taskTarget)
    Write-Output ('Previous program files retained at ' + $taskBackupRoot)
}
catch {
    if ($taskTemporary -and (Test-Path -LiteralPath $taskTemporary -PathType Leaf)) { Remove-Item -LiteralPath $taskTemporary -Force }
    if ($taskRetired -and (Test-Path -LiteralPath $taskRetired -PathType Leaf)) { Remove-Item -LiteralPath $taskRetired -Force }
    for ($taskIndex=$taskUpdated.Count-1; $taskIndex -ge 0; $taskIndex--) {
        $taskItem = $taskUpdated[$taskIndex]
        if ($taskItem.Existed) { Copy-Item -LiteralPath $taskItem.Backup -Destination $taskItem.Destination -Force }
        elseif ((Test-Path -LiteralPath $taskItem.Destination -PathType Leaf) -and
            (Get-FileHash -LiteralPath $taskItem.Destination -Algorithm SHA256).Hash -eq $taskItem.Hash) { Remove-Item -LiteralPath $taskItem.Destination -Force }
    }
    throw
}
