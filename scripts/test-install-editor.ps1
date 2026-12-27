param([string]$PackageDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\ForgeTools'))
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskFixture = Join-Path $taskRoot ('work\install-fixtures\' + [Guid]::NewGuid().ToString('N'))
$taskGood = Join-Path $taskFixture 'success\ForgeTools'
$taskBad = Join-Path $taskFixture 'rollback\ForgeTools'
$taskIncomplete = Join-Path $taskFixture 'incomplete\ForgeTools'
$taskSkillTarget = Join-Path $taskFixture 'skill-rollback\ForgeTools'
$taskSkillPackage = Join-Path $taskFixture 'missing-skill\ForgeTools'
foreach ($taskDirectory in @($taskGood,$taskBad,$taskIncomplete,$taskSkillTarget,$taskSkillPackage)) { New-Item -ItemType Directory -Path $taskDirectory -Force | Out-Null }
$taskOldXml = '<Module><Id value="ForgeTools"/><Version value="v0.5.13"/></Module>'
foreach ($taskDirectory in @($taskGood,$taskBad,$taskSkillTarget)) {
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'SubModule.xml'),$taskOldXml)
    New-Item -ItemType Directory -Path (Join-Path $taskDirectory 'SceneObj\personal_map'),(Join-Path $taskDirectory 'ModuleData') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'SceneObj\personal_map\scene.xscene'),'keep personal map')
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'ModuleData\personal.json'),'keep personal data')
    New-Item -ItemType Directory -Path (Join-Path $taskDirectory 'AutoSave\Backups') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'AutoSave\Language.txt'),'fr')
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'AutoSave\Settings.xml'),'keep original settings')
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'AutoSave\Backups\my_map.zip'),'keep map archive')
    [IO.File]::WriteAllText((Join-Path $taskDirectory 'ForgeTools联机操作说明.md'),'old instruction')
}
$taskInstaller = Join-Path $PSScriptRoot 'install-editor.ps1'
$taskPackage = Convert-Path -LiteralPath $PackageDirectory
# Exercise both relative paths after changing location, just as in a shell
# opened outside the repository. Keep the failure cases below absolute.
Push-Location -LiteralPath (Split-Path -Parent $taskFixture)
try {
    $relativeTarget = Resolve-Path -LiteralPath $taskGood -Relative
    $relativePackage = Resolve-Path -LiteralPath $taskPackage -Relative
    & $taskInstaller -ModuleDirectory $relativeTarget -PackageDirectory $relativePackage
}
finally { Pop-Location }
if ([IO.File]::ReadAllText((Join-Path $taskGood 'AutoSave\Language.txt')) -ne 'fr') { throw 'Personal language changed.' }
foreach ($language in @('ForgeTools','ru','ja','ko','fr','de','es')) {
    $relative = "ModuleData\$language.tsv"
    if ((Get-FileHash -LiteralPath (Join-Path $taskGood $relative)).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $taskPackage $relative)).Hash) { throw "Language install failed: $language" }
}
if (([xml](Get-Content -LiteralPath (Join-Path $taskGood 'SubModule.xml') -Raw)).Module.Version.value -ne 'v0.5.72' -or
    (Get-Content -LiteralPath (Join-Path $taskGood 'AutoSave\Settings.xml') -Raw) -ne 'keep original settings' -or
    (Get-Content -LiteralPath (Join-Path $taskGood 'AutoSave\Backups\my_map.zip') -Raw) -ne 'keep map archive' -or
    (Get-FileHash -LiteralPath (Join-Path $taskGood 'bin\Win64_Shipping_wEditor\EditorChinese.Native.dll')).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $taskPackage 'bin\Win64_Shipping_wEditor\EditorChinese.Native.dll')).Hash -or
    (Get-FileHash -LiteralPath (Join-Path $taskGood 'ModuleData\zh-CN.tsv')).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $taskPackage 'ModuleData\zh-CN.tsv')).Hash -or
    (Test-Path -LiteralPath (Join-Path $taskGood 'bin\Win64_Shipping_Client\EditorChinese.Native.dll')) -or
    (Get-Content -LiteralPath (Join-Path $taskGood 'SceneObj\personal_map\scene.xscene') -Raw) -ne 'keep personal map' -or
    (Get-Content -LiteralPath (Join-Path $taskGood 'ModuleData\personal.json') -Raw) -ne 'keep personal data' -or
    -not (Test-Path -LiteralPath (Join-Path $taskGood 'Skills\bannerlord-map-making\SKILL.md') -PathType Leaf) -or
    (Get-FileHash -LiteralPath (Join-Path $taskGood 'Gpu\ForgeTools.GpuBake.exe')).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $taskPackage 'Gpu\ForgeTools.GpuBake.exe')).Hash -or
    -not (Test-Path -LiteralPath (Join-Path $taskGood 'Gpu\README.zh-CN.md') -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $taskGood 'Licenses\GPU-ThirdParty.txt') -PathType Leaf) -or
    (Get-FileHash -LiteralPath (Join-Path $taskGood 'Server\ForgeTools.Room.exe')).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $taskPackage 'Server\ForgeTools.Room.exe')).Hash) { throw 'Successful installation did not preserve user data or match the package.' }
Copy-Item -LiteralPath (Join-Path $taskPackage 'SubModule.xml') -Destination $taskIncomplete
Copy-Item -LiteralPath (Join-Path $taskPackage 'BannerlordSage-LICENSE.txt') -Destination $taskIncomplete
$taskFailed = $false
try { & $taskInstaller -ModuleDirectory $taskBad -PackageDirectory $taskIncomplete }
catch { $taskFailed = $true }
if (-not $taskFailed -or (Get-Content -LiteralPath (Join-Path $taskBad 'ForgeTools联机操作说明.md') -Raw) -ne 'old instruction' -or
    (Get-Content -LiteralPath (Join-Path $taskBad 'SubModule.xml') -Raw) -ne $taskOldXml -or
    (Get-Content -LiteralPath (Join-Path $taskBad 'SceneObj\personal_map\scene.xscene') -Raw) -ne 'keep personal map') {
    throw 'Failed installation did not roll back while preserving user data.'
}
foreach ($taskRelative in @('SubModule.xml','BannerlordSage-LICENSE.txt','Server\ForgeTools.Room.exe',
    'Gpu\ForgeTools.GpuBake.exe','Gpu\README.zh-CN.md','Licenses\GPU-ThirdParty.txt',
    'Licenses\K4os.Compression.LZ4-LICENSE.txt','Licenses\Microsoft-System-LICENSE.txt',
    'Licenses\Microsoft-System-NOTICES.txt','Licenses\Microsoft-Unsafe-NOTICES.txt',
    'Skills\bannerlord-map-making\SKILL.md','Skills\bannerlord-map-making\references\native-guide.md',
    'Skills\bannerlord-map-making\references\assets.tsv','Skills\bannerlord-map-making\references\terrain.tsv')) {
    $taskDestination=Join-Path $taskSkillPackage $taskRelative
    New-Item -ItemType Directory -Path (Split-Path -Parent $taskDestination) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $taskPackage $taskRelative) -Destination $taskDestination
}
$taskFailed=$false
try { & $taskInstaller -ModuleDirectory $taskSkillTarget -PackageDirectory $taskSkillPackage }
catch { $taskFailed=$_.Exception.Message.Contains('flora.tsv') }
if (-not $taskFailed -or (Get-Content -LiteralPath (Join-Path $taskSkillTarget 'SubModule.xml') -Raw) -ne $taskOldXml -or
    (Get-Content -LiteralPath (Join-Path $taskSkillTarget 'SceneObj\personal_map\scene.xscene') -Raw) -ne 'keep personal map' -or
    (Test-Path -LiteralPath (Join-Path $taskSkillTarget 'Gpu\ForgeTools.GpuBake.exe') -PathType Leaf) -or
    (Test-Path -LiteralPath (Join-Path $taskSkillTarget 'Skills\bannerlord-map-making\SKILL.md') -PathType Leaf)) {
    throw 'A missing skill reference did not roll back the installation.'
}
Write-Output 'PASS: installer replaces only program files, preserves personal scenes, and rolls back a partial failure'
