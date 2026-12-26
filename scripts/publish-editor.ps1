param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-f]{32}$')][string]$ReleaseId,
    [switch]$VerifyOnly
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root=[IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$source=Join-Path $root ('work\gpu-release\'+$ReleaseId)
$zip=Join-Path $source 'ForgeTools.zip'
$test=Join-Path $source 'extracted'
$dist=Join-Path $root 'dist'
$current=Join-Path $dist 'ForgeTools'
$archive=Join-Path $dist 'ForgeTools.zip'
$prev=Join-Path $source 'previous'
$ready=Join-Path $source 'publish'
function Test-ForgeToolsLocalPath([string]$Path) {
    $full=[IO.Path]::GetFullPath($Path)
    if(-not $full.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Expected a release path in this repository.' }
    while($full -ne $root) {
        if((Test-Path -LiteralPath $full) -and ((Get-Item -LiteralPath $full -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked release path $full" }
        $full=Split-Path -Parent $full
    }
}
foreach($p in @($zip,$test,$current,$archive,$prev,$ready)) { Test-ForgeToolsLocalPath $p }
$container=[IO.Compression.ZipFile]::OpenRead($zip)
try {
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($entry in $container.Entries) {
        $relative=$entry.FullName.Replace('\','/')
        if($relative -notmatch '^ForgeTools/[A-Za-z0-9_./-]+$' -or $relative.Contains('..') -or !$seen.Add($relative)){throw "Invalid entry $relative"}
        $inputStream=$entry.Open()
        $sha=[Security.Cryptography.SHA256]::Create()
        try { $digest=[BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace('-','') }
        finally { $inputStream.Dispose(); $sha.Dispose() }
        foreach($tree in @($source,$test)){
            $path=Join-Path $tree $relative
            Test-ForgeToolsLocalPath $path
            if((Get-FileHash -LiteralPath $path).Hash -ne $digest){throw "Tested file differs from archive $relative"}
        }
    }
    foreach ($language in @('ForgeTools','ru','ja','ko','fr','de','es')) {
        if (!$seen.Contains("ForgeTools/ModuleData/$language.tsv")) { throw "Missing localization: $language" }
    }
    if($seen.Count -ne 42 -or !$seen.Contains('ForgeTools/SubModule.xml') -or !$seen.Contains('ForgeTools/Gpu/ForgeTools.GpuBake.exe') -or
       !$seen.Contains('ForgeTools/bin/Win64_Shipping_wEditor/EditorChinese.Native.dll') -or
       !$seen.Contains('ForgeTools/EditorChinese.zh-CN.md') -or !$seen.Contains('ForgeTools/ModuleData/zh-CN.tsv') -or
       !$seen.Contains('ForgeTools/Server/ForgeTools.Room.exe')){throw 'Incomplete release'}
}
finally { $container.Dispose() }
$sha256=(Get-FileHash -LiteralPath $zip).Hash
Write-Output "Verified $($seen.Count) files, SHA256 $sha256"
if($VerifyOnly){return}
if((Test-Path -LiteralPath $prev) -or (Test-Path -LiteralPath $ready)){throw 'Release already used. Keep the backup and stage a new build.'}
if((Test-Path -LiteralPath $current) -and ([xml](Get-Content -LiteralPath (Join-Path $current 'SubModule.xml') -Raw)).Module.Id.value -ne 'ForgeTools'){throw 'Different module in dist.'}
New-Item -ItemType Directory -Path $dist -Force|Out-Null
New-Item -ItemType Directory -Path $prev,$ready | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$ready)
Copy-Item -LiteralPath $zip -Destination (Join-Path $ready 'ForgeTools.zip')
# Keep the previous folder and archive together. No installed game files are touched.
$moved=[Collections.Generic.List[object]]::new()
function Move-ForgeToolsRelease([string]$From,[string]$To) {
    Test-ForgeToolsLocalPath $From
    Test-ForgeToolsLocalPath $To
    if((Resolve-Path -LiteralPath $From).Path -ne $From -or (Test-Path -LiteralPath $To)){throw "Invalid release destination $To"}
    Move-Item -LiteralPath $From -Destination $To
    $moved.Add([pscustomobject]@{From=$From;To=$To})
}
try {
    foreach($name in @('ForgeTools','ForgeTools.zip')) {
        $dest=Join-Path $dist $name
        if(Test-Path -LiteralPath $dest){Move-ForgeToolsRelease $dest (Join-Path $prev $name)}
        Move-ForgeToolsRelease (Join-Path $ready $name) $dest
    }
    if((Get-FileHash -LiteralPath $archive).Hash -ne $sha256){throw 'Archive checksum mismatch.'}
} catch {
    for($i=$moved.Count-1;$i -ge 0;$i--){
        $item=$moved[$i]
        Test-ForgeToolsLocalPath $item.From
        Test-ForgeToolsLocalPath $item.To
        if((Resolve-Path -LiteralPath $item.To).Path -eq $item.To -and !(Test-Path -LiteralPath $item.From)){
            Move-Item -LiteralPath $item.To -Destination $item.From
        }
    }
    throw
}
Write-Output "Published $archive"
Write-Output "Previous release $prev"
