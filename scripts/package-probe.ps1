param(
    [string]$BannerlordDir = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ForgeLink.EditorProbe\ForgeLink.EditorProbe.csproj'
dotnet build $project -c Release "-p:BannerlordDir=$BannerlordDir"
if ($LASTEXITCODE -ne 0) { throw 'Editor probe build failed.' }
$module = Join-Path $root 'dist\ForgeLinkEditorProbe'
$source = Join-Path $root 'src\ForgeLink.EditorProbe\bin\Release\net472'
foreach ($target in @('bin\Win64_Shipping_wEditor', 'bin\Win64_Shipping_Client')) {
    $destination = Join-Path $module $target
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $source 'ForgeLink.EditorProbe.dll') -Destination $destination -Force
    Copy-Item -LiteralPath (Join-Path $source '0Harmony.dll') -Destination $destination -Force
}
Copy-Item -LiteralPath (Join-Path $root 'src\ForgeLink.EditorProbe\SubModule.xml') -Destination $module -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\ForgeLink地形只读探针说明.md') -Destination $module -Force
Write-Host "Probe package: $module"
