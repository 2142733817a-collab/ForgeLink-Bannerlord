param(
    [Parameter(Mandatory=$true)][string[]]$ScenePaths,
    [string]$ModuleRoot = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord\Modules'
)
$ErrorActionPreference = 'Stop'
if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord.*|TaleWorlds\.MountAndBlade\.Launcher.*|ForgeLink\.Room)$' }) {
    throw 'Close Bannerlord and Modding Kit before changing scene files.'
}
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskModuleRoot = [IO.Path]::GetFullPath($ModuleRoot).TrimEnd('\') + '\'
if (-not (Test-Path -LiteralPath $taskModuleRoot -PathType Container) -or
    ((Get-Item -LiteralPath $taskModuleRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid Modules directory.' }
$taskNamePattern = '^forgelink_[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
$taskElementPattern = '<tag\s+name\s*=\s*(?<q>["''])forgelink_[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\k<q>\s*/>'
$taskRegex = [regex]::new($taskElementPattern, [Text.RegularExpressions.RegexOptions]::CultureInvariant)
$taskByteEncoding = [Text.Encoding]::GetEncoding(28591)

function Read-SceneDocument([byte[]]$taskBytes) {
    $taskSettings = [Xml.XmlReaderSettings]::new()
    $taskSettings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $taskSettings.XmlResolver = $null
    $taskStream = [IO.MemoryStream]::new($taskBytes, $false)
    $taskReader = [Xml.XmlReader]::Create($taskStream, $taskSettings)
    try {
        $taskDocument = [Xml.XmlDocument]::new()
        $taskDocument.XmlResolver = $null
        $taskDocument.PreserveWhitespace = $true
        $taskDocument.Load($taskReader)
        return $taskDocument
    } finally { $taskReader.Dispose(); $taskStream.Dispose() }
}
function Get-Sha256([byte[]]$taskBytes) {
    $taskHash = [Security.Cryptography.SHA256]::Create()
    try { return [Convert]::ToHexString($taskHash.ComputeHash($taskBytes)) } finally { $taskHash.Dispose() }
}

$taskPlan = [Collections.Generic.List[object]]::new()
$taskSeen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($taskPath in $ScenePaths) {
    $taskFull = [IO.Path]::GetFullPath($taskPath)
    if (-not $taskFull.StartsWith($taskModuleRoot, [StringComparison]::OrdinalIgnoreCase) -or -not $taskSeen.Add($taskFull)) { throw 'Unexpected or duplicate scene path.' }
    $taskParts = $taskFull.Substring($taskModuleRoot.Length).Split('\')
    if ($taskParts.Length -ne 4 -or $taskParts[1] -ne 'SceneObj' -or $taskParts[3] -ne 'scene.xscene') { throw 'Scene is not a primary map file.' }
    $taskCurrent = $taskModuleRoot.TrimEnd('\')
    foreach ($taskPart in $taskParts) {
        $taskCurrent = Join-Path $taskCurrent $taskPart
        $taskItem = Get-Item -LiteralPath $taskCurrent -Force
        if ($taskItem.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Scene path contains a link.' }
    }
    if ($taskItem.PSIsContainer) { throw 'Scene path is not a file.' }
    $taskOriginal = [IO.File]::ReadAllBytes($taskFull)
    $taskDocument = Read-SceneDocument $taskOriginal
    $taskLegacy = @($taskDocument.SelectNodes('//tags/tag') | Where-Object { $_.GetAttribute('name') -cmatch $taskNamePattern })
    $taskText = $taskByteEncoding.GetString($taskOriginal)
    $taskMatches = $taskRegex.Matches($taskText)
    if ($taskMatches.Count -ne $taskLegacy.Count) { throw 'Legacy tags have an unexpected XML shape; file was not changed.' }
    if ($taskMatches.Count -eq 0) { continue }
    $taskUpdated = $taskByteEncoding.GetBytes($taskRegex.Replace($taskText, ''))
    $taskAfter = Read-SceneDocument $taskUpdated
    if (@($taskAfter.SelectNodes('//tags/tag') | Where-Object { $_.GetAttribute('name') -cmatch $taskNamePattern }).Count -ne 0) { throw 'Legacy tags remain after preparation.' }
    $taskPlan.Add([pscustomobject]@{ Path=$taskFull; Module=$taskParts[0]; Scene=$taskParts[2]; Count=$taskMatches.Count;
        OriginalHash=(Get-Sha256 $taskOriginal); UpdatedHash=(Get-Sha256 $taskUpdated); Updated=$taskUpdated; Backup=$null })
}
if ($taskPlan.Count -eq 0) { Write-Output 'No matching ForgeLink tags found.'; return }

$taskBackupRoot = Join-Path $taskWorkspace ('work\tag-cleanup-backups\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskBackupRoot | Out-Null
foreach ($taskItem in $taskPlan) {
    $taskBackupDir = Join-Path (Join-Path $taskBackupRoot $taskItem.Module) $taskItem.Scene
    New-Item -ItemType Directory -Path $taskBackupDir -Force | Out-Null
    $taskItem.Backup = Join-Path $taskBackupDir 'scene.xscene'
    Copy-Item -LiteralPath $taskItem.Path -Destination $taskItem.Backup
    if ((Get-FileHash -LiteralPath $taskItem.Backup -Algorithm SHA256).Hash -ne $taskItem.OriginalHash) { throw 'Scene changed before backup.' }
}
if (Get-Process | Where-Object { $_.ProcessName -match '^(Bannerlord.*|TaleWorlds\.MountAndBlade\.Launcher.*|ForgeLink\.Room)$' }) {
    throw 'Editor started during preparation; scene files were not changed.'
}
$taskApplied = [Collections.Generic.List[object]]::new()
try {
    foreach ($taskItem in $taskPlan) {
        if ((Get-FileHash -LiteralPath $taskItem.Path -Algorithm SHA256).Hash -ne $taskItem.OriginalHash) { throw 'Scene changed during preparation.' }
        $taskTemp = Join-Path (Split-Path -Parent $taskItem.Path) ('.forgelink-tags-' + [Guid]::NewGuid().ToString('N') + '.tmp')
        $taskRetired = Join-Path (Split-Path -Parent $taskItem.Path) ('.forgelink-retired-' + [Guid]::NewGuid().ToString('N') + '.tmp')
        try {
            $taskStream = [IO.FileStream]::new($taskTemp, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $taskStream.Write($taskItem.Updated, 0, $taskItem.Updated.Length); $taskStream.Flush($true) } finally { $taskStream.Dispose() }
            if ((Get-FileHash -LiteralPath $taskTemp -Algorithm SHA256).Hash -ne $taskItem.UpdatedHash) { throw 'Staged scene hash mismatch.' }
            [IO.File]::Replace($taskTemp, $taskItem.Path, $taskRetired)
            $taskApplied.Add($taskItem)
            if ((Get-FileHash -LiteralPath $taskItem.Path -Algorithm SHA256).Hash -ne $taskItem.UpdatedHash) { throw 'Updated scene hash mismatch.' }
        } finally {
            if (Test-Path -LiteralPath $taskTemp -PathType Leaf) { Remove-Item -LiteralPath $taskTemp -Force }
            if (Test-Path -LiteralPath $taskRetired -PathType Leaf) { Remove-Item -LiteralPath $taskRetired -Force }
        }
    }
} catch {
    foreach ($taskItem in $taskApplied) {
        if ((Get-FileHash -LiteralPath $taskItem.Path -Algorithm SHA256).Hash -ne $taskItem.UpdatedHash) { throw 'An updated map changed before rollback; backup was retained.' }
        Copy-Item -LiteralPath $taskItem.Backup -Destination $taskItem.Path -Force
    }
    throw
}
$taskManifest = @($taskPlan | ForEach-Object { [pscustomobject]@{ Module=$_.Module; Scene=$_.Scene; RemovedTags=$_.Count; BeforeSha256=$_.OriginalHash; AfterSha256=$_.UpdatedHash; Backup=$_.Backup } })
$taskManifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $taskBackupRoot 'manifest.json') -Encoding utf8
$taskManifest | Select-Object Module,Scene,RemovedTags | Format-Table -AutoSize
Write-Output ('Original scenes retained at: ' + $taskBackupRoot)
