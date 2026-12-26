param(
    [string]$BannerlordDir = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord',
    [switch]$StageOnly,
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$id = [Guid]::NewGuid().ToString('N')
$output = Join-Path $root ('work\gpu-release\' + $id)
$module = Join-Path $output 'ForgeTools'
$source = Join-Path $root 'src\ForgeLink.Editor\bin\Release\net472'
$editor = Join-Path $root 'src\ForgeLink.Editor\ForgeLink.Editor.csproj'
$gpu = Join-Path $root 'src\ForgeLink.GpuBake\ForgeLink.GpuBake.csproj'
$shaders = Join-Path $root 'research\gpu-prt\RayBake\RayBake.csproj'
$server = Join-Path $root 'src\ForgeLink.Room\ForgeLink.Room.csproj'
$roomOut = Join-Path $output 'room'
$gpuOut = Join-Path $output 'worker'
if (Test-Path -LiteralPath $output) { throw 'Release path already in use.' }
New-Item -ItemType Directory -Path $module | Out-Null
if (-not $NoRestore) {
    dotnet restore $editor
    if ($LASTEXITCODE) { throw 'Editor restore failed.' }
    dotnet restore $server -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true
    if ($LASTEXITCODE) { throw 'Room restore failed.' }
    foreach ($p in @($shaders,$gpu)) {
        dotnet restore $p --locked-mode
        if ($LASTEXITCODE) { throw "GPU restore failed for $p" }
    }
}
dotnet build $editor -c Release --no-restore -p:UseSharedCompilation=false "-p:BannerlordDir=$BannerlordDir"
if ($LASTEXITCODE) { throw 'Editor build failed.' }
dotnet publish $server -c Release -p:AssemblyName=ForgeTools.Room --no-restore -r win-x64 --self-contained true -p:PublishSingleFile=true -p:UseSharedCompilation=false -o $roomOut
if ($LASTEXITCODE) { throw 'Room server publish failed.' }
dotnet publish $gpu -c Release -p:AssemblyName=ForgeTools.GpuBake --no-restore -p:UseSharedCompilation=false -o $gpuOut
if ($LASTEXITCODE) { throw 'GPU baker publish failed.' }

# Build only from explicit files. Never gather data from a local game or a previous release.
function Copy-ForgeLinkReleaseFile([string]$From, [string]$RelativePath) {
    $dest = Join-Path $module $RelativePath
    New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
    Copy-Item -LiteralPath $From -Destination $dest
}
foreach ($target in @('bin\Win64_Shipping_wEditor', 'bin\Win64_Shipping_Client')) {
    foreach ($name in @('ForgeTools.Editor.dll','0Harmony.dll','Newtonsoft.Json.dll','K4os.Compression.LZ4.dll',
        'System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll')) {
        Copy-ForgeLinkReleaseFile (Join-Path $source $name) (Join-Path $target $name)
    }
}
foreach ($name in @('SubModule.xml','BannerlordSage-LICENSE.txt')) {
    Copy-ForgeLinkReleaseFile (Join-Path $root ('src\ForgeLink.Editor\' + $name)) $name
}
foreach ($name in @('K4os.Compression.LZ4-LICENSE.txt','Microsoft-System-LICENSE.txt','Microsoft-System-NOTICES.txt',
    'Microsoft-Unsafe-NOTICES.txt','GPU-ThirdParty.txt')) {
    Copy-ForgeLinkReleaseFile (Join-Path $root ('licenses\' + $name)) ('Licenses\' + $name)
}
foreach ($name in @('SKILL.md','references\native-guide.md','references\assets.tsv','references\terrain.tsv',
    'references\flora.tsv','references\scenes.tsv')) {
    $relative = 'Skills\bannerlord-map-making\' + $name
    Copy-ForgeLinkReleaseFile (Join-Path $root ('src\ForgeLink.Editor\' + $relative)) $relative
}
Copy-ForgeLinkReleaseFile (Join-Path $roomOut 'ForgeTools.Room.exe') 'Server\ForgeTools.Room.exe'
Copy-ForgeLinkReleaseFile (Join-Path $gpuOut 'ForgeTools.GpuBake.exe') 'Gpu\ForgeTools.GpuBake.exe'
Copy-ForgeLinkReleaseFile (Join-Path $root 'docs\GPU-baking.zh-CN.md') 'Gpu\README.zh-CN.md'
$translation = Join-Path $root 'third_party\EditorChinese'
if ((Get-FileHash -LiteralPath "$translation\EditorChinese.Native.dll").Hash -ne '62B58DAAA1434A99CD9329A3FE968FDF44599912068A58A15927F6F64FEF91A3') {
    throw 'Unexpected native translation bridge.'
}
Copy-ForgeLinkReleaseFile "$translation\EditorChinese.Native.dll" 'bin\Win64_Shipping_wEditor\EditorChinese.Native.dll'
foreach ($language in @('ForgeTools','ru','ja','ko','fr','de','es')) {
    Copy-ForgeLinkReleaseFile (Join-Path $root "src\ForgeLink.Editor\Languages\$language.tsv") "ModuleData\$language.tsv"
}
Copy-ForgeLinkReleaseFile "$translation\zh-CN.tsv" 'ModuleData\zh-CN.tsv'
$dictionary = Join-Path $module 'ModuleData\zh-CN.tsv'
$extra = [IO.File]::ReadAllText((Join-Path $root 'src\ForgeLink.Editor\EditorChinese.extra.tsv')).TrimEnd()
[IO.File]::AppendAllText($dictionary, [Environment]::NewLine + $extra + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
Copy-ForgeLinkReleaseFile (Join-Path $root 'docs\EditorChinese.zh-CN.md') 'EditorChinese.zh-CN.md'

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $output 'ForgeTools.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($module,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
[IO.Compression.ZipFile]::ExtractToDirectory($zip,(Join-Path $output 'extracted'))
Write-Output "Staged $id"
Write-Output "Test this module $(Join-Path $output 'extracted\ForgeTools')"
if (-not $StageOnly) { & (Join-Path $PSScriptRoot 'publish-editor.ps1') -ReleaseId $id }
