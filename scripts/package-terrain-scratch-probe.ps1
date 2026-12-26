param([string]$BannerlordDir = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ForgeLink.TerrainScratchProbe\ForgeLink.TerrainScratchProbe.csproj'
dotnet build $project -c Release "-p:BannerlordDir=$BannerlordDir"
if ($LASTEXITCODE -ne 0) { throw 'Terrain scratch probe build failed.' }
$module = Join-Path $root 'dist\ForgeLinkTerrainScratchProbe'
$source = Join-Path $root 'src\ForgeLink.TerrainScratchProbe\bin\Release\net472'
foreach ($target in @('bin\Win64_Shipping_wEditor', 'bin\Win64_Shipping_Client')) {
    $destination = Join-Path $module $target
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $source 'ForgeLink.TerrainScratchProbe.dll') -Destination $destination -Force
    Copy-Item -LiteralPath (Join-Path $source '0Harmony.dll') -Destination $destination -Force
}
Copy-Item -LiteralPath (Join-Path $root 'src\ForgeLink.TerrainScratchProbe\SubModule.xml') -Destination $module -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\ForgeLink地形临时场景探针说明.md') -Destination $module -Force
Write-Host "Scratch probe package: $module"
