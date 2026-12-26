param([Parameter(Mandatory=$true)][string]$HistoryDirectory)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($HistoryDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$manifestPath = Join-Path $root 'manifest.json'
if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'No completed manifest.json found.' }
$manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
if ($manifest.Version -ne 1 -or !$manifest.Files) { throw 'Invalid or unsupported history manifest.' }
foreach ($item in $manifest.Files) {
    $relative = [string]$item.Relative
    if ([IO.Path]::IsPathRooted($relative)) { throw 'Absolute history path is invalid.' }
    $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (!$path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw 'History path escapes its folder.' }
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing file: $relative" }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $item.Sha256) { throw "Checksum mismatch: $relative" }
}
$shared = Join-Path $root 'shared_state.json'
if (!(Test-Path -LiteralPath $shared -PathType Leaf) -or (Get-FileHash -LiteralPath $shared -Algorithm SHA256).Hash -ne $manifest.SharedStateSha256) {
    throw 'Shared object record is missing or has a checksum mismatch.'
}
Write-Host "Checksums valid: $($manifest.Module) / $($manifest.Scene) / $($manifest.CapturedUtc)"
Write-Host 'This verifies file integrity only. It does not prove that unsaved editor changes were captured.'
