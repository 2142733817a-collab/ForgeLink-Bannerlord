param([string]$BannerlordDir = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord')
$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskName = 'ForgeLink-AI-Preview-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$taskOutput = Join-Path $taskWorkspace ('dist\' + $taskName)
$taskModule = Join-Path $taskOutput 'ForgeLink'
if (Test-Path -LiteralPath $taskOutput) { throw 'Preview destination already exists.' }
New-Item -ItemType Directory -Path $taskModule | Out-Null
dotnet build (Join-Path $taskWorkspace 'src\ForgeLink.Editor\ForgeLink.Editor.csproj') -c Release "-p:BannerlordDir=$BannerlordDir"
if ($LASTEXITCODE -ne 0) { throw 'Editor build failed.' }
dotnet publish (Join-Path $taskWorkspace 'src\ForgeLink.Room\ForgeLink.Room.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o (Join-Path $taskModule 'Server')
if ($LASTEXITCODE -ne 0) { throw 'Room server publish failed.' }
$taskSource = Join-Path $taskWorkspace 'src\ForgeLink.Editor\bin\Release\net472'
foreach ($taskVariant in @('Win64_Shipping_wEditor', 'Win64_Shipping_Client')) {
    $taskDestination = Join-Path $taskModule ('bin\' + $taskVariant)
    New-Item -ItemType Directory -Path $taskDestination -Force | Out-Null
    foreach ($taskFile in @('ForgeLink.Editor.dll','0Harmony.dll','Newtonsoft.Json.dll','K4os.Compression.LZ4.dll',
        'System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll')) {
        Copy-Item -LiteralPath (Join-Path $taskSource $taskFile) -Destination $taskDestination
    }
}
Copy-Item -LiteralPath (Join-Path $taskWorkspace 'src\ForgeLink.Editor\SubModule.xml') -Destination $taskModule
Copy-Item -LiteralPath (Join-Path $taskWorkspace 'src\ForgeLink.Editor\BannerlordSage-LICENSE.txt') -Destination $taskModule
$taskSkillSource = Join-Path $taskWorkspace 'src\ForgeLink.Editor\Skills\bannerlord-map-making'
$taskSkillTarget = Join-Path $taskModule 'Skills\bannerlord-map-making'
New-Item -ItemType Directory -Path (Join-Path $taskSkillTarget 'references') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $taskSkillSource 'SKILL.md') -Destination $taskSkillTarget
foreach ($taskName in @('native-guide.md','assets.tsv','terrain.tsv','flora.tsv','scenes.tsv')) {
    Copy-Item -LiteralPath (Join-Path $taskSkillSource ('references\'+$taskName)) -Destination (Join-Path $taskSkillTarget 'references')
}
$taskLicenses = Join-Path $taskModule 'Licenses'
New-Item -ItemType Directory -Path $taskLicenses | Out-Null
foreach ($taskFile in @('K4os.Compression.LZ4-LICENSE.txt','Microsoft-System-LICENSE.txt','Microsoft-System-NOTICES.txt','Microsoft-Unsafe-NOTICES.txt')) {
    Copy-Item -LiteralPath (Join-Path $taskWorkspace ('licenses\' + $taskFile)) -Destination $taskLicenses
}
Copy-Item -LiteralPath (Join-Path $taskWorkspace 'docs\AI助手实验说明.md') -Destination $taskOutput
Write-Output ('Preview package: ' + $taskModule)
