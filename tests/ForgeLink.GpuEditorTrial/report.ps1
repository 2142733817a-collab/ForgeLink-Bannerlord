param(
    [Parameter(Mandatory=$true)][string]$Product,
    [Parameter(Mandatory=$true)][string]$Town,
    [Parameter(Mandatory=$true)][string]$Photos,
    [Parameter(Mandatory=$true)][string]$Outdoor
)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath("$PSScriptRoot\..\..")
$lab=Join-Path $repo 'work\prt-writeback'
$html=[IO.File]::ReadAllText("$PSScriptRoot\report.html")
$paths=@{product=$Product; town=$Town; photos=$Photos; outdoor=$Outdoor}
foreach($key in $paths.Keys) {
    $id=$paths[$key]
    if($id -notmatch '^trial-v3-[0-9a-f]{8}$'){throw 'Expected isolated editor trial names'}
    if((Get-Content -LiteralPath "$lab\$id\exit.txt") -ne '0' -or !(Select-String -LiteralPath "$lab\$id\editor.log" -Pattern 'PASS all scenes' -Quiet)){
        throw "Failed trial $id"
    }
    $html=$html.Replace('@@'+$key+'@@',$id)
}
$log=[IO.File]::ReadAllText("$lab\$Product\editor.log")
$step=@{quick=11;quality=13;reuse=15}
foreach($name in $step.Keys){
    $match=[regex]::Match($log,('Finished '+$step[$name]+' [^\r\n]*?· ([0-9.]+) 秒'))
    if(!$match.Success){throw "No measurement $name"}
    $html=$html.Replace('@@'+$name+'@@',$match.Groups[1].Value)
}
$shots=[IO.File]::ReadAllText("$lab\$Photos\editor.log")
foreach($mode in @('quality','quick')){
    $hash=(Get-FileHash -LiteralPath "$lab\$Product\$mode.bin").Hash
    if([regex]::Matches($shots,("Capture prt_lab_v3_"+$mode+"61 \d .* helpers False PRT "+$hash)).Count -ne 3){
        throw "Screenshot source differs from package result $mode"
    }
}
function Get-FrameDimensions([string]$Path){
    $r=[IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try{
        if($r.ReadUInt16() -ne 0x4d42 -or $r.ReadInt32() -ne $r.BaseStream.Length){throw "Invalid frame $Path"}
        $r.BaseStream.Position=18
        return ([string]$r.ReadInt32()+'x'+$r.ReadInt32())
    }finally{$r.Dispose()}
}
$sizes=foreach($label in @('cpufull','quick61','quality61','none')){
    foreach($i in 0..2){Get-FrameDimensions (Join-Path "$lab\$Photos" ('prt_lab_v3_'+$label+'_'+$i+'.bmp'))}
}
if(($sizes | Sort-Object -Unique).Count -ne 1){throw 'Different indoor framing'}
$outer=foreach($f in @('sun-off','sun-on','sun-before')){Get-FrameDimensions "$lab\$Outdoor\$f.bmp"}
if(($outer | Sort-Object -Unique).Count -ne 1 -or $html.Contains('@@')){throw 'Different outdoor framing or missing data'}
$file=Join-Path $lab 'ForgeLink-GPU.html'
[IO.File]::WriteAllText($file,$html)
Write-Output "Created $file ($($sizes[0]) indoor, $($outer[0]) outdoor)"
