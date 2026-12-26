# Run after building the x64 GPU worker. Exercises its production grid choices
# without a graphics device, an editor installation, or any user scene files.
using namespace System.Numerics
using namespace System.Xml.Linq
param([string]$Configuration='Release')
$ErrorActionPreference='Stop'
$bin="$PSScriptRoot\..\..\src\ForgeLink.GpuBake\bin\$Configuration\net8.0\win-x64"
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath "$bin\ForgeLink.GpuBake.dll").Path)
$type=$asm.GetType('BakeBounds',$true)
$step=[Vector3]::new(1.5,1.5,2.5)
$xml=[XElement]::Parse('<scene><terrain min_height="80" max_height="170" /></scene>')
$nav=[Activator]::CreateInstance($asm.GetType('Navigation'),[object[]]@(0))
$job=[Activator]::CreateInstance($asm.GetType('ForgeLink.Prt.BakeRequest'))
$job.Terrain=$true
$job.Borders=[float[][]]@(@(191.074,183.682,128.274),@(644.779,847.081,217.690))
$job.HardStones=[float[][]]@(@(-50,-40,95),@(1400,1100,110),@(0,1200,105))
$job.SoftStones=[float[][]]@(@(200,300,100),@(600,320,105),@(590,740,102))
function Assert-Grid([bool]$ok,[string]$failure) { if(!$ok){throw $failure} }
$auto=$type::Select($job,$xml,$nav,$step)
Assert-Grid ($auto.Label.StartsWith('软边界石') -and $auto.Low.X -eq 197 -and $auto.High.Y -eq 743) 'Perimeters were merged or wrong marker used'
Assert-Grid ($auto.Low.Z -lt 80 -and $auto.High.Z -gt 170) 'Terrain fallback did not include the vertical span'
$job.ForceProbeBounds=$true
$explicit=$type::Select($job,$xml,$nav,$step).Fit($step,$true)
Assert-Grid ($explicit.Cells -eq 4671940 -and $explicit.Step -eq $step) 'Dual point selection unexpectedly reduced density'
$job.ForceProbeBounds=$false
$job.SoftStones=[float[][]]@(@(3,4,95),@(3,400,95))
$outer=$type::Select($job,$xml,$nav,$step)
Assert-Grid ($outer.Label.StartsWith('硬边界石')) 'Degenerate soft markers blocked the hard boundary'
$big=$outer.Fit($step,$true)
Assert-Grid ($big.Cells -le 8000000 -and $big.Step.X -gt 1.5 -and $big.Step.Z -eq 2.5) 'Adaptive fit or height precision'
Assert-Grid ($big.High.X -ge $outer.High.X -and $big.High.Y -ge $outer.High.Y -and $big.High.Z -ge $outer.High.Z) 'Clipped outer bound'
$span=$outer.High-$outer.Low
$smaller=[Math]::Round($big.Step.X-.05,2)
$cells=[Math]::Ceiling($span.X/$smaller)*[Math]::Ceiling($span.Y/$smaller)*$big.Z
Assert-Grid ($cells -gt 8000000) 'Density reduced more than necessary'
$job.HardStones=$null
Assert-Grid ($type::Select($job,$xml,$nav,$step).Label -eq 'PRT 双点') 'Dual fallback'
$job.Borders=$null
$job.SoftStones=[float[][]]@(@(70,30,100),@(10,20,99))
Assert-Grid ($type::Select($job,$xml,$nav,$step).Label.StartsWith('软边界石')) 'Two diagonal stones without PRT markers'
$job.ForceProbeBounds=$true
$bad=$false
try {[void]$type::Select($job,$xml,$nav,$step)}catch [IO.InvalidDataException]{$bad=$true}
Assert-Grid $bad 'Missing PRT markers accepted in explicit mode'
$job.ForceProbeBounds=$false
$job.SoftStones=$null
$triType=$asm.GetType('NavTriangle')
$nav.Triangles.Add([Activator]::CreateInstance($triType,[object[]]@([Vector3]::new(10,10,80),[Vector3]::new(20,10,81),[Vector3]::new(10,20,95),0)))
Assert-Grid ($type::Select($job,$xml,$nav,$step).Label -eq '导航范围') 'Navigation fallback'
$job.HardStones=[float[][]]@(@(8,8,83),@(30,30,82))
$nav.Triangles.Add([Activator]::CreateInstance($triType,[object[]]@([Vector3]::new(210,20,-90),[Vector3]::new(230,30,450),[Vector3]::new(200,45,280),0)))
$near=$type::Select($job,$xml,$nav,$step)
Assert-Grid ($near.Low.Z -eq 75 -and $near.High.Z -eq 145) 'Off-map geometry distorted stone height'
'PASS automatic, hard, soft, two-marker, navigation, large-grid and height checks'

$outlineType=$asm.GetType('StoneOutline',$true)
$stones=[float[][]]@(@(0,0,80),@(10,0,80),@(10,10,80),@(5,6,80),@(0,10,80))
$poly=$outlineType::Create($stones,$false)
Assert-Grid ($poly.Contains(0,0) -and $poly.Contains(5,6) -and $poly.Contains(10,5) -and $poly.Contains(0,5)) 'Vertex or vertical edge omitted'
Assert-Grid ($poly.Contains(7.5,8) -and $poly.Contains(5,0) -and $poly.Contains(5,5.999)) 'Sloped/horizontal edge omitted'
Assert-Grid (!$poly.Contains(5,6.001) -and !$poly.Contains(5,9) -and !$poly.Contains(10.01,1)) 'Concavity/outer edge filled'
function Get-OutlineKey($shape) {
    $stream=[IO.MemoryStream]::new()
    $writer=[IO.BinaryWriter]::new($stream)
    try { $shape.Fingerprint($writer);$writer.Flush();[Convert]::ToHexString($stream.ToArray()) }
    finally {$writer.Dispose();$stream.Dispose()}
}
$key=Get-OutlineKey $poly
foreach($case in @(@(0,3,1,2,4,0),@(2,0,1,4,3),@(3,4,0,1,2),@(4,3,2,1,0))){
    $other=$outlineType::Create([float[][]]$stones[$case],$false)
    Assert-Grid ((Get-OutlineKey $other) -eq $key) 'Re-enumerated stones changed the ring'
}
Assert-Grid ((Get-OutlineKey $outlineType::Create([float[][]]$stones[2,1,0,4,3],$true)) -eq $key) 'Reversed or rotated loop invalidated the cache'
$job.SoftStones=$stones
$job.HardStones=$null
$nav.Triangles.Clear()
function New-TestNavFace($a,$b,$c) { [Activator]::CreateInstance($triType,[object[]]@([Vector3]::new($a[0],$a[1],$a[2]),[Vector3]::new($b[0],$b[1],$b[2]),[Vector3]::new($c[0],$c[1],$c[2]),0)) }
$inside=New-TestNavFace @(2,1,81) @(4,6,82) @(7,2,84)
$notch=New-TestNavFace @(4,9,499) @(5,7.1,480) @(6,9,492)
$whole=New-TestNavFace @(-30,-30,90) @(60,-30,91) @(-30,60,92)
$crossing=New-TestNavFace @(-1,3,89) @(11,4,90) @(-1,5,89)
Assert-Grid ($poly.Overlaps($inside) -and !$poly.Overlaps($notch) -and $poly.Overlaps($whole) -and $poly.Overlaps($crossing)) 'Triangle/outline intersection'
$nav.Triangles.Add($inside);$nav.Triangles.Add($notch)
$grid=$type::Select($job,$xml,$nav,$step).Fit($step,$true)
Assert-Grid ($grid.High.Z -lt 140 -and $grid.Outline.Count -eq 5) 'Notch distorted Z limits or outline lost'
$mask=$grid.Outline.ColumnMask($grid)
for($i=0;$i -lt $grid.Area;$i++){
    $x=$grid.Low.X+($i%$grid.X+.5)*$grid.Step.X
    $y=$grid.Low.Y+([math]::Floor($i/$grid.X)+.5)*$grid.Step.Y
    $expected=$x -ge 0 -and $x -le 10 -and $y -ge 0 -and $y -le (6+.8*[Math]::Abs($x-5))
    $bit=($mask[$i -shr 5] -shr ($i -band 31)) -band 1
    Assert-Grid ([bool]$bit -eq $expected) "Wrong column bit $i"
}
$stones[3][1]=7
Assert-Grid ((Get-OutlineKey $outlineType::Create($stones,$true)) -ne $key) 'Changed notch reused prior fingerprint'
$job.SoftStones=[float[][]]@(@(0,0,80),@(2,2,80),@(4,4,80))
$bad=$false
try {[void]$type::Select($job,$xml,$nav,$step)}catch [IO.InvalidDataException]{$bad=$true}
Assert-Grid $bad 'Invalid loop silently baked a larger area'
$job.ForceProbeBounds=$true
$job.Borders=[float[][]]@(@(0,0,80),@(10,10,90))
Assert-Grid ($null -eq $type::Select($job,$xml,$nav,$step).Outline) 'Stone clipping leaked into explicit dual mode'
'PASS boundary outline, cutouts, stable cache, column masks and explicit dual mode'
