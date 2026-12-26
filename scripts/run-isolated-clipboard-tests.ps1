$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskExe = Join-Path $taskWorkspace 'tests\ForgeLink.ClipboardImageTests\bin\Release\net472\ForgeLink.ClipboardImageTests.exe'
if (-not (Test-Path -LiteralPath $taskExe -PathType Leaf)) { throw 'Build the clipboard test first.' }
$taskRoot = Join-Path $taskWorkspace ('work\clipboard-fixtures\test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskRoot -Force | Out-Null
# The test uses in-memory IDataObject values and never touches the OS clipboard.
& $taskExe $taskRoot
$taskExit = $LASTEXITCODE
if (Test-Path -LiteralPath (Join-Path $taskRoot 'result.txt')) { Get-Content -LiteralPath (Join-Path $taskRoot 'result.txt') }
if (Test-Path -LiteralPath (Join-Path $taskRoot 'error.txt')) { Get-Content -LiteralPath (Join-Path $taskRoot 'error.txt') }
if ($taskExit -ne 0) { throw ('In-memory clipboard-data test failed: exit=' + $taskExit) }
