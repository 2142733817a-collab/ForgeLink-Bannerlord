using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
#if !BAKED_SHADERS
using Vortice.Dxc;
#endif
using System.Diagnostics;
using System.Runtime.InteropServices;
using static Vortice.Direct3D12.D3D12;
using static Vortice.DXGI.DXGI;
using ASInputs = Vortice.Direct3D12.BuildRaytracingAccelerationStructureInputs;
using Res = Vortice.Direct3D12.ID3D12Resource;
using State = Vortice.Direct3D12.ResourceStates;

// One static BLAS per distinct TPAC submesh. Instance masks select a town level.
// No descriptor heaps, screen capture or CPU fallback in this renderer.
sealed class Tracer : IDisposable
{
    readonly Stack<IDisposable> resources = new();
    readonly ID3D12Device5 device;
    readonly ID3D12CommandQueue queue;
    readonly ID3D12CommandAllocator allocator;
    readonly ID3D12GraphicsCommandList4 cmd;
    readonly ID3D12Fence fence;
    readonly ID3D12RootSignature root;
    readonly AutoResetEvent done = new(false);
    readonly Dictionary<string,ID3D12PipelineState> shaders = new();
    readonly ulong[] addresses = new ulong[6];
    ulong seq;
    public readonly string Adapter;
    public readonly uint Tier;
    public readonly string Model;
    public ulong AccelBytes;
    public int UniqueMeshes, Instances, Triangles, Lights;
    public double BuildSeconds, CompileSeconds, UploadSeconds;
    public double MaxBatchMs;
    public long Dispatches;
    public Action<string,int,int>? Report { get; set; }
    public bool IsolateLevels { get; set; }
    byte[]? allInstances;
    Res? topData;
    ulong bottomBytes;
    T Keep<T>(T value) where T:IDisposable { resources.Push(value);return value; }
    public void Dispose(){
        topData?.Dispose();
        while(resources.Count>0) resources.Pop().Dispose();
        done.Dispose();
    }

    public Tracer() {
        using var factory=CreateDXGIFactory2<IDXGIFactory6>(false);
        using var gpu=factory.EnumAdapterByGpuPreference<IDXGIAdapter1>(0,GpuPreference.HighPerformance);
        if((gpu.Description1.Flags&AdapterFlags.Software)!=0)throw new NotSupportedException("Hardware adapter required");
        device=Keep(D3D12CreateDevice<ID3D12Device5>(gpu,FeatureLevel.Level_12_0));
        Adapter=gpu.Description1.Description;
        Tier=(uint)device.Options5.RaytracingTier;
        var sm=device.CheckHighestShaderModel(ShaderModel.Model6_6);
        Model=sm.ToString();
        Console.WriteLine($"{Adapter} DXR tier code {Tier}, {Model}");
        if(Tier<11 || sm<ShaderModel.Model6_5)throw new NotSupportedException("DXR 1.1 and Shader Model 6.5 required");
        queue=Keep(device.CreateCommandQueue(CommandListType.Direct));
        allocator=Keep(device.CreateCommandAllocator(CommandListType.Direct));
        cmd=Keep(device.CreateCommandList<ID3D12GraphicsCommandList4>(CommandListType.Direct,allocator));
        fence=Keep(device.CreateFence(0));
        var parameters=new RootParameter[9];
        parameters[0]=new RootParameter(new RootConstants{ShaderRegister=0,RegisterSpace=0,Num32BitValues=21},ShaderVisibility.All);
        for(uint i=0;i<7;i++)parameters[1+i]=new RootParameter(RootParameterType.ShaderResourceView,new RootDescriptor(i,0),ShaderVisibility.All);
        parameters[8]=new RootParameter(RootParameterType.UnorderedAccessView,new RootDescriptor(0,0),ShaderVisibility.All);
        root=Keep(device.CreateRootSignature(new RootSignatureDescription(RootSignatureFlags.None,parameters,null),RootSignatureVersion.Version10));
        var watch=Stopwatch.StartNew();
        foreach(var entry in new[]{"Place","Refine","Integrate"}){
            shaders[entry]=Keep(device.CreateComputePipelineState(new ComputePipelineStateDescription{
                RootSignature=root,ComputeShader=Shader(entry)}));
        }
        CompileSeconds=watch.Elapsed.TotalSeconds;
    }

    internal static byte[] Shader(string entry) {
#if BAKED_SHADERS
        using var blob=typeof(Tracer).Assembly.GetManifestResourceStream(entry+".dxil")
            ?? throw new InvalidDataException($"缺少着色器 {entry}");
        var bytes=new byte[checked((int)blob.Length)];
        blob.ReadExactly(bytes);
        return bytes;
#else
        var code=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Paths.hlsl"));
        using var result=DxcCompiler.Compile(code,["-E",entry,"-T","cs_6_5","-O3","-HV","2021"]);
        var errors=result.GetErrors();
        if(!string.IsNullOrEmpty(errors))Console.WriteLine(errors);
        result.GetStatus().CheckError();
        return result.GetObjectBytecodeArray();
#endif
    }

    void Submit() {
        cmd.Close();
        queue.ExecuteCommandList(cmd);
        queue.Signal(fence,++seq).CheckError();
        if(fence.CompletedValue<seq) {
            fence.SetEventOnCompletion(seq,done).CheckError();
            if(!done.WaitOne(60_000))throw new TimeoutException("GPU did not signal completion");
        }
        if(fence.CompletedValue==ulong.MaxValue)device.DeviceRemovedReason.CheckError();
        allocator.Reset();
        cmd.Reset(allocator);
    }

    Res Allocate(ulong bytes, State state, HeapType heap=HeapType.Default) {
        if(bytes==0||bytes>2048ul*1024*1024)throw new InvalidDataException($"Unexpected buffer size {bytes}");
        var flags=(state==State.RaytracingAccelerationStructure || state==State.UnorderedAccess)
            ?ResourceFlags.AllowUnorderedAccess:ResourceFlags.None;
        return device.CreateCommittedResource(heap,ResourceDescription.Buffer(bytes,flags),state);
    }

    Res Upload(byte[] b,State target=State.NonPixelShaderResource) {
        using var transfer=Allocate((ulong)b.Length,State.GenericRead,HeapType.Upload);
        b.CopyTo(transfer.Map<byte>(0,b.Length));
        transfer.Unmap(0);
        var dest=target==State.UnorderedAccess?
            device.CreateCommittedResource(HeapType.Default,ResourceDescription.Buffer((ulong)b.Length,ResourceFlags.AllowUnorderedAccess),State.CopyDest):
            Allocate((ulong)b.Length,State.CopyDest);
        cmd.CopyBufferRegion(dest,0,transfer,0,(ulong)b.Length);
        cmd.ResourceBarrierTransition(dest,State.CopyDest,target);
        Submit();
        return dest;
    }

    static int Count(BinaryReader f,int upper){
        int a=f.ReadInt32();
        return (a>=1 && a<=upper)?a:throw new InvalidDataException($"Unexpected item count {a}");
    }
    static byte[] Field(BinaryReader f,int n) {
        var b=f.ReadBytes(n);if(b.Length!=n)throw new EndOfStreamException();
        return b;
    }
    static ulong Round(ulong a)=>(a+255)&~255UL;

    // Bucket point lights by the AABBs of their influence spheres. Keep the
    // original summation order and still check the exact radius in the shader.
    static byte[] LightGrid(byte[] data,int count) {
        var f=MemoryMarshal.Cast<byte,float>(data);
        float[] lo=[float.MaxValue,float.MaxValue,float.MaxValue],hi=[float.MinValue,float.MinValue,float.MinValue];
        var dim=new int[3];
        if(count==0)return new byte[32];
        for(int i=0;i<count;i++) {
            float radius=f[i*12+3];
            if(!(radius>0 && radius<=5000))throw new InvalidDataException("Lamp radius");
            for(int j=0;j<3;j++){
                float x=f[i*12+j];
                if(!float.IsFinite(x) || Math.Abs(x)>1000000)throw new InvalidDataException("Lamp coordinates");
                lo[j]=Math.Min(lo[j],x-radius-.01f);
                hi[j]=Math.Max(hi[j],x+radius+.01f);
            }
        }
        float cell=8;
        for(;;cell*=2) {
            for(int k=0;k<3;k++)dim[k]=(int)((hi[k]-lo[k])/cell)+1;
            if((long)dim[0]*dim[1]*dim[2]<500000)break;
        }
        var buckets=new List<int>?[dim[0]*dim[1]*dim[2]];
        int[] a=new int[3],b=new int[3];
        int entries=0;
        for(int i=0;i<count;i++) {
            float radius=f[i*12+3]+.005f;
            for(int k=0;k<3;k++) {
                a[k]=Math.Max(0,(int)((f[i*12+k]-radius-lo[k])/cell));
                b[k]=Math.Min(dim[k]-1,(int)((f[i*12+k]+radius-lo[k])/cell));
            }
            for(int z=a[2];z<=b[2];z++)for(int y=a[1];y<=b[1];y++)for(int x=a[0];x<=b[0];x++){
                if(++entries>8000000)throw new InvalidDataException("Light grid too dense");
                (buckets[(z*dim[1]+y)*dim[0]+x]??=new()).Add(i);
            }
        }
        int list=32+8*buckets.Length,begin=list+entries*4;
        var block=new byte[begin+data.Length];
        var u=MemoryMarshal.Cast<byte,int>(block);
        for(int i=0;i<3;i++){
            u[i]=BitConverter.SingleToInt32Bits(lo[i]);
            u[4+i]=dim[i];
        }
        u[3]=BitConverter.SingleToInt32Bits(1/cell);
        u[7]=begin;
        for(int i=0;i<buckets.Length;i++){
            var bucket=buckets[i];
            if(bucket==null)continue;
            u[8+2*i]=list;u[9+2*i]=bucket.Count;
            foreach(int id in bucket){u[list/4]=begin+id*48;list+=4;}
        }
        data.CopyTo(block,begin);
        return block;
    }

    public void Load(string path) {
        using var file=File.OpenRead(path);
        Load(file);
    }
    public void Load(Stream input) {
        var timer=Stopwatch.StartNew();
        using var f=new BinaryReader(input,System.Text.Encoding.UTF8,true);
        if(f.ReadUInt32()!=0x31444c46)throw new InvalidDataException("Expected FLD1");
        UniqueMeshes=Count(f,100_000);Instances=Count(f,1_000_000);
        int nv=Count(f,40_000_000),ni=Count(f,180_000_000),np=Count(f,100_000_000);
        Triangles=ni/3;
        Lights=f.ReadInt32();
        if(Lights<0 || Lights>4096)throw new InvalidDataException("Light count");
        var geo=MemoryMarshal.Cast<byte,uint>(Field(f,16*UniqueMeshes));
        var draws=Field(f,72*Instances);
        var cut=new bool[UniqueMeshes];
        for(int i=0;i<Instances;i++){
            var d=MemoryMarshal.Cast<byte,uint>(draws.AsSpan(72*i,72));
            if(d[0]>=UniqueMeshes || d[1]>255 || d[1]==0 || d[3]==0 || d[4]==0 || d[2]+(ulong)d[3]*d[4]>(uint)np)
                throw new InvalidDataException("Draw index");
            if(d[5]>0)cut[d[0]]=true;
        }
        var vertex=Keep(Upload(Field(f,20*nv)));
        var indexBytes=Field(f,4*ni);
        var indices=MemoryMarshal.Cast<byte,uint>(indexBytes);
        var index=Keep(Upload(indexBytes));
        var colors=Keep(Upload(Field(f,4*np)));
        var lamps=Keep(Upload(LightGrid(Field(f,48*Lights),Lights)));
        if(f.BaseStream.Position!=f.BaseStream.Length)throw new InvalidDataException("Trailing data");
        addresses[1]=vertex.GPUVirtualAddress;
        addresses[2]=index.GPUVirtualAddress;
        addresses[4]=colors.GPUVirtualAddress;
        addresses[5]=lamps.GPUVirtualAddress;
        UploadSeconds=timer.Elapsed.TotalSeconds;
        timer.Restart();
        var bottom=new ASInputs[UniqueMeshes];
        var offsets=new ulong[UniqueMeshes];
        ulong total=0,scratchMax=0;
        for(int i=0;i<UniqueMeshes;i++) {
            uint first=geo[4*i],vc=geo[4*i+1],start=geo[4*i+2],ic=geo[4*i+3];
            if(ic<3 || ic%3!=0 || vc<3 || first+(long)vc>nv || start+(long)ic>ni)throw new InvalidDataException("Mesh ranges");
            foreach(uint k in indices.Slice((int)start,(int)ic))
                if(k>=vc)throw new InvalidDataException("Mesh index out of bounds");
            var triangles=new RaytracingGeometryTrianglesDescription{
                VertexBuffer=new GpuVirtualAddressAndStride(addresses[1]+first*20ul,20),VertexCount=vc,
                VertexFormat=Format.R32G32B32_Float,IndexFormat=Format.R32_UInt,
                IndexCount=ic,IndexBuffer=addresses[2]+start*4ul
            };
            var b=bottom[i]=new ASInputs{Type=RaytracingAccelerationStructureType.BottomLevel,
                Flags=RaytracingAccelerationStructureBuildFlags.PreferFastTrace,
                DescriptorsCount=1,Layout=ElementsLayout.Array,
                GeometryDescriptions=[new RaytracingGeometryDescription(triangles,cut[i]?RaytracingGeometryFlags.None:RaytracingGeometryFlags.Opaque)]};
            var size=device.GetRaytracingAccelerationStructurePrebuildInfo(b);
            if(size.ResultDataMaxSizeInBytes==0)throw new InvalidOperationException("BLAS empty");
            scratchMax=Math.Max(scratchMax,size.ScratchDataSizeInBytes);
            offsets[i]=total;total+=Round(size.ResultDataMaxSizeInBytes);
        }
        Console.WriteLine($"{UniqueMeshes} meshes, {Instances} instances, {Triangles} unique triangles, BLAS {total/1048576} MiB");
        var bottomData=Keep(Allocate(total,State.RaytracingAccelerationStructure));
        var inst=new byte[64*Instances];
        var table=new uint[8*Instances];
        for(int i=0;i<Instances;i++) {
            var id=MemoryMarshal.Cast<byte,uint>(draws.AsSpan(72*i,72));
            var g=checked((int)id[0]);
            var t=table.AsSpan(i*8,8);
            t[0]=geo[4*g]; t[1]=geo[4*g+2];
            id.Slice(2,4).CopyTo(t.Slice(2));
            // Native D3D12_RAYTRACING_INSTANCE_DESC with the 3x4 row-major transform.
            var desc=inst.AsSpan(64*i,64);
            draws.AsSpan(72*i+24,48).CopyTo(desc);
            foreach(float a in MemoryMarshal.Cast<byte,float>(desc[..48]))
                if(!float.IsFinite(a))throw new InvalidDataException("Non-finite frame");
            BitConverter.TryWriteBytes(desc[48..],(uint)i|(id[1]<<24));
            BitConverter.TryWriteBytes(desc[56..],bottomData.GPUVirtualAddress+offsets[g]);
        }
        addresses[3]=Keep(Upload(MemoryMarshal.AsBytes(table.AsSpan()).ToArray())).GPUVirtualAddress;
        bottomBytes=total;
        using var scratch=Allocate(Math.Max(256UL,scratchMax),State.UnorderedAccess);
        for(int i=0;i<UniqueMeshes;i++) {
            cmd.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription{
                Inputs=bottom[i],DestinationAccelerationStructureData=bottomData.GPUVirtualAddress+offsets[i],
                ScratchAccelerationStructureData=scratch.GPUVirtualAddress});
            cmd.ResourceBarrierUnorderedAccessView(scratch);
            if((i+1)%256==0){Submit();Report?.Invoke("Build",i+1,UniqueMeshes);}
        }
        cmd.ResourceBarrierUnorderedAccessView(bottomData);
        Submit();
        if(IsolateLevels)allInstances=inst;
        else BuildTop(inst);
        BuildSeconds=timer.Elapsed.TotalSeconds;
    }

    // A masked-out object can change hierarchy traversal order and the winning
    // hit on overlapping triangles. Use a separate instance list for each level.
    // The expensive per-mesh geometry, textures and BLAS remain shared.
    public void SelectLevel(uint mask) {
        if(allInstances==null)return;
        if(mask==0 || mask>255 || (mask&(mask-1))!=0)throw new ArgumentOutOfRangeException(nameof(mask));
        int count=0;
        for(int p=0;p<allInstances.Length;p+=64)
            if((allInstances[p+51]&mask)!=0)count++;
        if(count==0)throw new InvalidDataException("当前层级没有可烘焙的静态网格。");
        var selected=new byte[count*64];
        int offset=0;
        for(int p=0;p<allInstances.Length;p+=64){
            if((allInstances[p+51]&mask)==0)continue;
            allInstances.AsSpan(p,64).CopyTo(selected.AsSpan(offset));
            offset+=64;
        }
        Console.WriteLine($"Isolated layer mask {mask}: {count} visible instances.");
        BuildTop(selected);
    }

    void BuildTop(byte[] descriptors) {
        topData?.Dispose();
        topData=null;
        addresses[0]=0;
        using var instances=Upload(descriptors);
        var top=new ASInputs{Type=RaytracingAccelerationStructureType.TopLevel,
            DescriptorsCount=(uint)(descriptors.Length/64),Layout=ElementsLayout.Array,InstanceDescriptions=instances.GPUVirtualAddress,
            Flags=RaytracingAccelerationStructureBuildFlags.PreferFastTrace};
        var topInfo=device.GetRaytracingAccelerationStructurePrebuildInfo(top);
        AccelBytes=bottomBytes+topInfo.ResultDataMaxSizeInBytes;
        topData=Allocate(topInfo.ResultDataMaxSizeInBytes,State.RaytracingAccelerationStructure);
        using var scratch=Allocate(Math.Max(256UL,topInfo.ScratchDataSizeInBytes),State.UnorderedAccess);
        cmd.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription{
            Inputs=top,DestinationAccelerationStructureData=topData.GPUVirtualAddress,
            ScratchAccelerationStructureData=scratch.GPUVirtualAddress});
        cmd.ResourceBarrierUnorderedAccessView(topData);
        Submit();addresses[0]=topData.GPUVirtualAddress;
    }

    // Integrate overwrites all six faces. Only the per-probe dependency bits are
    // accumulated with InterlockedOr. Do not upload a second zero-filled copy
    // of the complete lighting array just to clear those bits.
    Res OutputBuffer(int bytes,int clearFrom) {
        if(clearFrom==bytes)return Allocate((ulong)bytes,State.UnorderedAccess);
        int n=bytes-clearFrom;
        using var zeros=Allocate((ulong)n,State.GenericRead,HeapType.Upload);
        zeros.Map<byte>(0,n).Clear();
        zeros.Unmap(0);
        var dest=device.CreateCommittedResource(HeapType.Default,
            ResourceDescription.Buffer((ulong)bytes,ResourceFlags.AllowUnorderedAccess),State.CopyDest);
        try {
            cmd.CopyBufferRegion(dest,(ulong)clearFrom,zeros,0,(ulong)n);
            cmd.ResourceBarrierTransition(dest,State.CopyDest,State.UnorderedAccess);
            Submit();
            return dest;
        } catch {dest.Dispose();throw;}
    }

    public byte[] Dispatch(string kernel, uint[] constants, byte[] input, int bytes, int groups, int batch, bool clear=false) {
        return DispatchCore(kernel,constants,input,bytes,groups,batch,clear?0:bytes,bytes).Main;
    }

    // Read both arrays directly from the mapped buffer. Large levels no longer
    // need the extra intermediate managed copy of the transfer + dependency data.
    public (byte[] Transfer,byte[] Dependencies) TraceLighting(uint[] constants,byte[] input,int batch) {
        if(input.Length==0||input.Length%16!=0||constants.Length!=21||constants[7]!=Lights||
           (constants[17]&8)==0||Lights<0||Lights>4096)throw new InvalidDataException("Invalid lighting dispatch");
        int count=input.Length/16;
        int size=checked(count*480),extra=checked(count*((Lights+31)/32)*4);
        constants[20]=(uint)size;
        return DispatchCore("Integrate",constants,input,checked(size+extra),count*6,batch,size,size);
    }

    (byte[] Main,byte[] Extra) DispatchCore(string kernel,uint[] constants,byte[] input,int bytes,int groups,int batch,int clearFrom,int split) {
        if(addresses[0]==0)throw new InvalidOperationException("Missing ray tracing scene.");
        if(batch<=0||groups<=0||bytes<=0||clearFrom<0||clearFrom>bytes||split<0||split>bytes)
            throw new InvalidDataException("Invalid GPU workload.");
        using var srv=Upload(input);
        using var output=OutputBuffer(bytes,clearFrom);
        using var read=Allocate((ulong)bytes,State.CopyDest,HeapType.Readback);
        // A single bounded dispatch per submission keeps cancellation responsive.
        for(int first=0;first<groups;first+=batch) {
            var t=Stopwatch.StartNew();
            cmd.SetComputeRootSignature(root);
            cmd.SetPipelineState(shaders[kernel]);
            for(uint i=0;i<6;i++)cmd.SetComputeRootShaderResourceView(i+1,addresses[i]);
            cmd.SetComputeRootShaderResourceView(7,srv.GPUVirtualAddress);
            cmd.SetComputeRootUnorderedAccessView(8,output.GPUVirtualAddress);
            constants[0]=(uint)first;
            cmd.SetComputeRoot32BitConstants<uint>(0,constants,0);
            cmd.Dispatch((uint)Math.Min(groups-first,batch),1,1);
            cmd.ResourceBarrierUnorderedAccessView(output);
            Submit();
            Dispatches++;
            MaxBatchMs=Math.Max(MaxBatchMs,t.Elapsed.TotalMilliseconds);
            Report?.Invoke(kernel,Math.Min(first+batch,groups),groups);
        }
        cmd.ResourceBarrierTransition(output,State.UnorderedAccess,State.CopySource);
        cmd.CopyBufferRegion(read,0,output,0,(ulong)bytes);
        Submit();
        var data=read.Map<byte>(0,bytes);
        try {return (data[..split].ToArray(),data[split..].ToArray());}
        finally {read.Unmap(0);}
    }
}
