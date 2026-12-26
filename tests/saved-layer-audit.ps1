param([string]$BannerlordDir = 'F:\steam\steamapps\common\Mount & Blade II Bannerlord')
$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskTool = Join-Path $taskWorkspace 'work\terrain-layer-audit\bin\Release\net8.0\TerrainLayerAudit.dll'
$taskFirst = Join-Path $BannerlordDir 'Modules\Native\SceneEditData\mp_battle_map_002\terrain_ed.bin'
$taskSecond = Join-Path $BannerlordDir 'Modules\Native\SceneEditData\mp_tdm_map_001\terrain_ed.bin'
$taskFirstScene = Join-Path $BannerlordDir 'Modules\Native\SceneObj\mp_battle_map_002\scene.xscene'
if (-not (Test-Path -LiteralPath $taskTool) -or -not (Test-Path -LiteralPath $taskFirst) -or -not (Test-Path -LiteralPath $taskSecond)) { throw 'Build the audit tool and provide the two local Native terrain files.' }
$taskBefore = (Get-FileHash -LiteralPath $taskFirst -Algorithm SHA256).Hash
$taskOutput = & dotnet $taskTool --compare $taskFirst $taskFirst 2>&1
if ($LASTEXITCODE -ne 0 -or ($taskOutput -join "`n") -notmatch 'changed nodes=0; changed local pixels=0; changed layer weights=0') { throw 'Identical saved file did not compare equal.' }
$taskOutput = & dotnet $taskTool --compare $taskFirst $taskSecond 2>&1
if ($LASTEXITCODE -ne 2 -or ($taskOutput -join "`n") -notmatch 'comparison refused') { throw 'Different map dimensions were not rejected.' }
$taskFixtureDir = Join-Path $taskWorkspace ('work\terrain-layer-audit\fixtures\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $taskFixtureDir -Force | Out-Null
$taskOutput = & dotnet $taskTool --compare-scenes $taskFirstScene $taskFirst $taskFirstScene $taskFirst 2>&1
if ($LASTEXITCODE -ne 0 -or ($taskOutput -join "`n") -notmatch 'changed nodes=0.*saved definitions match=True') { throw 'Identical saved layer definitions were not confirmed.' }
$taskSceneA = Join-Path $taskFixtureDir 'scene-a.xscene'
$taskSceneB = Join-Path $taskFixtureDir 'scene-b.xscene'
[IO.File]::WriteAllText($taskSceneA, '<scene><terrain><layers><layer name="snow" /></layers></terrain></scene>')
[IO.File]::WriteAllText($taskSceneB, '<scene><terrain><layers><layer name="mud" /></layers></terrain></scene>')
$taskOutput = & dotnet $taskTool --compare-scenes $taskSceneA $taskFirst $taskSceneB $taskFirst 2>&1
if ($LASTEXITCODE -ne 2 -or ($taskOutput -join "`n") -notmatch 'layer definitions differ') { throw 'Changed layer definitions were not rejected.' }
$taskBroken = Join-Path $taskFixtureDir 'truncated.bin'
[IO.File]::WriteAllBytes($taskBroken, [byte[]]::new(20))
$taskOutput = & dotnet $taskTool $taskBroken 2>&1
if ($LASTEXITCODE -ne 2 -or ($taskOutput -join "`n") -notmatch '^REJECT:') { throw 'Truncated data was not rejected.' }
if ((Get-FileHash -LiteralPath $taskFirst -Algorithm SHA256).Hash -ne $taskBefore) { throw 'Source terrain changed during a read-only audit.' }
Write-Output 'PASS: read-only saved-layer comparison, layout rejection and truncated-file rejection'
