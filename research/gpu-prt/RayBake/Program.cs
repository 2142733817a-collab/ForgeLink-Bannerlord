using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

if(args is ["--emit",string output]){
    Directory.CreateDirectory(output);
    foreach(var entry in new[]{"Place","Refine","Integrate"})
        File.WriteAllBytes(Path.Combine(output,entry+".dxil"),Tracer.Shader(entry));
    return;
}
var wall=Stopwatch.StartNew();
using var tracer=new Tracer();
Console.WriteLine($"Compiled DXR kernels in {tracer.CompileSeconds:F3}s");
if(args.Length==0)return;
tracer.Load(args[0]);
foreach(string jobFile in args.Skip(1)){
    var job=JsonSerializer.Deserialize<Job>(File.ReadAllText(jobFile))??throw new InvalidDataException("Missing bake settings");
    var dir=Path.GetDirectoryName(Path.GetFullPath(jobFile))!;
    string Local(string file){
        if(string.IsNullOrWhiteSpace(file)||Path.GetFileName(file)!=file)throw new InvalidDataException("Use plain local filenames");
        return Path.Combine(dir,file);
    }
    void Save(string name,byte[] data) {
        using var target=new FileStream(Local(name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        target.Write(data);
    }
    var timer=Stopwatch.StartNew();
    if(job.Grid.Length!=3||job.Step.Length!=3||job.Low.Length!=3||job.Grid.Any(x=>x<=0 || x>4096)||
        job.Step.Any(x=>!(x>=.1f && x<=100))||job.Low.Any(x=>!float.IsFinite(x))||
        job.Level<1 || job.Level>255 || job.Bounces<0 || job.Bounces>8 || job.Paths<64 || job.Paths%64!=0 || job.Paths>4096||
        !(job.Reach>=.1f && job.Reach<=100)||!(job.Attenuation>=.001f && job.Attenuation<=100)||
        !(job.Reflectance>=0 && job.Reflectance<=4)||!(job.Margin>=0 && job.Margin<=2))throw new InvalidDataException("Invalid settings");
    int nx=job.Grid[0],ny=job.Grid[1],nz=job.Grid[2],cells=checked(nx*ny*nz);
    if(cells>32_000_000)throw new InvalidDataException("Grid too large");
    uint F(float x)=>BitConverter.SingleToUInt32Bits(x);
    uint[] constants=[0,(uint)job.Level,(uint)job.Paths,(uint)job.Bounces,
        (uint)nx,(uint)ny,(uint)nz,(uint)tracer.Lights,
        F(job.Low[0]),F(job.Low[1]),F(job.Low[2]),F(job.Reach),
        F(job.Step[0]),F(job.Step[1]),F(job.Step[2]),F(job.Attenuation),
        job.Seed,job.Style,F(job.Reflectance),F(job.Margin),0];
    byte[] source=File.ReadAllBytes(Local(job.Input));
    if(source.Length==0 || source.Length%16!=0)throw new InvalidDataException("Input length");
    foreach(var a in MemoryMarshal.Cast<byte,float>(source))if(!float.IsFinite(a))throw new InvalidDataException("Nonfinite coordinates");
    byte[] points;
    int added=0;
    long before=tracer.Dispatches;
    tracer.MaxBatchMs=0;
    if(job.Generate){
        var keys=MemoryMarshal.Cast<byte,uint>(tracer.Dispatch("Place",constants,source,4*cells,source.Length/16,8192,true));
        var xyz=new List<float>();
        for(int i=0;i<keys.Length;i++){
            uint key=keys[i];
            if(key==0)continue;
            xyz.Add(job.Low[0]+job.Step[0]*(i/nz%nx+(key&255)/255f));
            xyz.Add(job.Low[1]+job.Step[1]*(i/nz/nx+((key>>8)&255)/255f));
            xyz.Add(job.Low[2]+job.Step[2]*(i%nz+((key>>16)&255)/255f));
            xyz.Add(0);
        }
        added=xyz.Count/4;
        if(added==0 || added>=524288)throw new InvalidDataException($"Invalid number of active cells {added}");
        points=tracer.Dispatch("Refine",constants,MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(xyz)).ToArray(),added*16,added,8192);
    }else points=source;
    int count=points.Length/16;
    if(count>=524288)throw new InvalidDataException("Too many probes");
    Save("points.bin",points);
    double placeSeconds=timer.Elapsed.TotalSeconds;
    Console.WriteLine($"Level {job.Level}: {added} generated, {count} probes, layout in {placeSeconds:F3}s");
    timer.Restart();
    if(!job.PlacementOnly){
        int batch=6*Math.Clamp(196608/(job.Paths*Math.Max(1,job.Bounces)),8,1024);
        int bytes=count*480;
        int extra=(job.Style&8)!=0?count*((tracer.Lights+31)/32)*4:0;
        constants[20]=(uint)bytes;
        var result=tracer.Dispatch("Integrate",constants,points,checked(bytes+extra),count*6,batch,extra>0);
        foreach(var a in MemoryMarshal.Cast<byte,float>(result.AsSpan(0,bytes)))if(!float.IsFinite(a))throw new InvalidDataException("Nonfinite transfer");
        if(extra>0)Save("dependencies.bin",result[bytes..]);
        Save("transfer.bin",extra>0?result[..bytes]:result);
    }
    double bakeSeconds=timer.Elapsed.TotalSeconds;
    long rays=(long)count*6*job.Paths;
    var log=new {tracer.Adapter,tracer.Tier,tracer.Model,tracer.CompileSeconds,tracer.UploadSeconds,tracer.BuildSeconds,
        tracer.AccelBytes,tracer.UniqueMeshes,tracer.Instances,tracer.Triangles,tracer.Lights,
        job.Level,job.Paths,job.Bounces,generated=added,probes=count,placeSeconds,bakeSeconds,
        primaryRays=job.PlacementOnly?0:rays,dispatches=tracer.Dispatches-before,tracer.MaxBatchMs,totalElapsed=wall.Elapsed.TotalSeconds};
    Save("dxr.json",JsonSerializer.SerializeToUtf8Bytes(log,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine($"Level {job.Level}: transfer + readback in {bakeSeconds:F3}s, total {wall.Elapsed.TotalSeconds:F3}s");
}
sealed class Job {
    public int[] Grid {get;set;}=[];
    public float[] Step {get;set;}=[];
    public float[] Low {get;set;}=[];
    public int Level {get;set;}=1;
    public int Paths {get;set;}=256;
    public int Bounces {get;set;}=3;
    public float Reach {get;set;}=12;
    public float Attenuation {get;set;}=1;
    public float Reflectance {get;set;}=1;
    public float Margin {get;set;}=.08f;
    public uint Seed {get;set;}=437;
    public uint Style {get;set;}=1;
    public bool Generate {get;set;}=true;
    public bool PlacementOnly {get;set;}
    public string Input {get;set;}="source.bin";
}
