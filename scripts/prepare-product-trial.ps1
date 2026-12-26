param([Parameter(Mandatory=$true)][string[]]$RuntimeRoot)
$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskParent = [IO.Path]::GetFullPath((Join-Path $taskWorkspace 'work\isolated-terrain-trial')).TrimEnd('\')
$taskSource = Join-Path $taskWorkspace 'src\ForgeLink.Editor\bin\Release\net472'
$taskManifest = @'
<Module><Name value="ForgeLink isolated product trial"/><Id value="ForgeLinkProductTrial"/><Version value="v0.0.1"/>
<SingleplayerModule value="true"/><MultiplayerModule value="false"/><DependedModules><DependedModule Id="Native"/></DependedModules>
<SubModules><SubModule><Name value="ForgeLink product trial"/><DLLName value="ForgeLink.Editor.dll"/>
<SubModuleClassType value="ForgeLink.Editor.SubModule"/><Tags><Tag key="DedicatedServerType" value="none"/>
<Tag key="IsNoRenderModeElement" value="false"/></Tags></SubModule></SubModules></Module>
'@
foreach ($taskInput in $RuntimeRoot) {
    $taskRoot=[IO.Path]::GetFullPath($taskInput).TrimEnd('\')
    if ([IO.Path]::GetDirectoryName($taskRoot) -ne $taskParent -or [IO.Path]::GetFileName($taskRoot) -notmatch '^trial-[0-9a-f]{32}$' -or
        (Get-Item -LiteralPath $taskRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected product trial directory.' }
    $taskModule=Join-Path $taskRoot 'Modules\ForgeLinkProductTrial'
    if (Test-Path -LiteralPath $taskModule) { throw 'Product trial module already exists.' }
    foreach ($taskVariant in @('Win64_Shipping_wEditor','Win64_Shipping_Client')) {
        $taskDestination=Join-Path $taskModule ('bin\'+$taskVariant)
        New-Item -ItemType Directory -Path $taskDestination -Force | Out-Null
        foreach ($taskName in @('ForgeLink.Editor.dll','0Harmony.dll','Newtonsoft.Json.dll','K4os.Compression.LZ4.dll',
            'System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll')) {
            Copy-Item -LiteralPath (Join-Path $taskSource $taskName) -Destination $taskDestination
        }
    }
    [IO.File]::WriteAllText((Join-Path $taskModule 'SubModule.xml'),$taskManifest,[Text.UTF8Encoding]::new($false))
    $taskSkillSource=Join-Path $taskWorkspace 'src\ForgeLink.Editor\Skills\bannerlord-map-making'
    $taskSkillTarget=Join-Path $taskModule 'Skills\bannerlord-map-making'
    New-Item -ItemType Directory -Path (Join-Path $taskSkillTarget 'references') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $taskSkillSource 'SKILL.md') -Destination $taskSkillTarget
    foreach ($taskName in @('native-guide.md','assets.tsv','terrain.tsv','flora.tsv','scenes.tsv')) {
        Copy-Item -LiteralPath (Join-Path $taskSkillSource ('references\'+$taskName)) -Destination (Join-Path $taskSkillTarget 'references')
    }
    New-Item -ItemType File -Path (Join-Path $taskRoot 'paint-product-paired-trial') | Out-Null
    Write-Output ('Prepared isolated product module: ' + $taskRoot)
}
