// Inline DXR 1.1 queries. All six levels may share geometry; ray masks keep
// their buildings, occluders and light lists separate.
cbuffer Params : register(b0) {
    uint first, levelMask, paths, bounces;
    uint3 dims; uint lampCount;
    float3 lower; float reach;
    float3 stepSize; float attenuation;
    uint seed, style; float reflectance, margin;
    uint dependencyBase;
}
RaytracingAccelerationStructure world : register(t0);
ByteAddressBuffer vertices : register(t1);
ByteAddressBuffer indices : register(t2);
ByteAddressBuffer draws : register(t3);
ByteAddressBuffer pixels : register(t4);
ByteAddressBuffer lamps : register(t5);
ByteAddressBuffer inputs : register(t6);
RWByteAddressBuffer output : register(u0);

uint hash32(uint a) {
    a^=a>>16; a*=0x7feb352du; a^=a>>15; a*=0x846ca68bu; a^=a>>16;
    return a;
}
float uniform01(uint h) {return (h>>8)*(1.0/16777216.0);}
float3 sphere(uint i,float turn) {
    float z=(i+0.5)*(2.0/64.0)-1, r=sqrt(max(0,1-z*z)), s,c;
    sincos(6.28318530718*frac(turn+0.618033989*i),s,c);
    return float3(c*r,s*r,z);
}
float3 cosineRay(float u,float v) {
    float s,c;
    sincos(6.28318530718*v,s,c);
    float r=sqrt(u);
    return float3(r*c,r*s,sqrt(saturate(1-u)));
}
float3 lobe(float3 b,uint f) {
    if(f==0)return b.zxy;
    if(f==1)return b.yzx;
    if(f==2)return float3(-b.z,b.x,-b.y);
    if(f==3)return float3(-b.y,-b.z,b.x);
    if(f==4)return float3(b.x,-b.y,-b.z);
    return b;
}
uint3 corners(uint drawID,uint primitiveID) {
    uint2 range=draws.Load2(32*drawID);
    return range.x+indices.Load3((range.y+3*primitiveID)*4);
}
float3 weights(float2 bary) {return float3(1-bary.x-bary.y,bary);}
float2 texcoord(uint3 t,float2 bary) {
    float3 w=weights(bary);
    return w.x*asfloat(vertices.Load2(20*t.x+12))+w.y*asfloat(vertices.Load2(20*t.y+12))+
           w.z*asfloat(vertices.Load2(20*t.z+12));
}
float4 decode(uint v) {
    float4 a=float4(v&255,(v>>8)&255,(v>>16)&255,v>>24)*(1.0/255);
    return float4(a.xyz*a.xyz,a.w);
}
float4 color(uint4 mat,int2 pos) {
    int2 n=int2(mat.yz);
    pos=(pos+n)%n;
    return decode(pixels.Load((mat.x+pos.x+pos.y*mat.y)*4));
}
float4 bilinear(uint4 mat,float2 uv) {
    float2 p=frac(uv)*float2(mat.yz)-0.5;
    int2 a=int2(floor(p));
    float2 uvw=frac(p);
    return lerp(lerp(color(mat,a),color(mat,a+int2(1,0)),uvw.x),
                lerp(color(mat,a+int2(0,1)),color(mat,a+int2(1,1)),uvw.x),uvw.y);
}
bool covered(uint drawID,uint primitiveID,float2 bary) {
    uint4 mat=draws.Load4(32*drawID+8);
    if(!mat.w)return true;
    return bilinear(mat,texcoord(corners(drawID,primitiveID),bary)).w*255.0>=mat.w;
}
float distanceToHit(float3 start,float3 dir,float limit) {
    RayDesc r={start,0.00025,dir,limit};
    RayQuery<RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES> q;
    q.TraceRayInline(world,0,levelMask,r);
    while(q.Proceed()) {
        if(covered(q.CandidateInstanceID(),q.CandidatePrimitiveIndex(),q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    return q.CommittedStatus()==COMMITTED_TRIANGLE_HIT?q.CommittedRayT():limit;
}
bool blocked(float3 start,float3 dir,float limit) {
    if(limit<=0.00025)return false;
    RayDesc r={start,0.00025,dir,limit};
    RayQuery<RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    q.TraceRayInline(world,0,levelMask,r);
    while(q.Proceed()) {
        if(covered(q.CandidateInstanceID(),q.CandidatePrimitiveIndex(),q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    return q.CommittedStatus()==COMMITTED_TRIANGLE_HIT;
}
bool shade(float3 start,float3 dir,out float3 normal,out float3 rgb,out float dist) {
    RayDesc r={start,0.00025,dir,10000.0};
    RayQuery<RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES> q;
    q.TraceRayInline(world,0,levelMask,r);
    while(q.Proceed()) {
        if(covered(q.CandidateInstanceID(),q.CandidatePrimitiveIndex(),q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    normal=rgb=0;dist=0;
    if(q.CommittedStatus()==COMMITTED_NOTHING)return false;
    uint id=q.CommittedInstanceID();
    uint3 tri=corners(id,q.CommittedPrimitiveIndex());
    float3 a=asfloat(vertices.Load3(20*tri.x)), b=asfloat(vertices.Load3(20*tri.y)), c=asfloat(vertices.Load3(20*tri.z));
    float3x3 rot=(float3x3)q.CommittedObjectToWorld3x4();
    float3 v=cross(mul(rot,b-a),mul(rot,c-a));
    float d2=dot(v,v);
    normal=d2>1.e-20?v*rsqrt(max(1.e-20,d2)):-dir;
    if(dot(normal,dir)>0)normal=-normal;
    uint4 mat=draws.Load4(32*id+8);
    rgb=bilinear(mat,texcoord(tri,q.CommittedTriangleBarycentrics())).xyz;
    dist=q.CommittedRayT();
    return true;
}

// Seed rays start on the navigation surface at standing and seated heights.
// Keep the visible candidate nearest the centre of each cell. The complete
// Place uses the last constant as the offset of a packed XY column mask
// following the anchors. Integrate reuses it for the lamp dependency offset.
bool allowedColumn(uint2 xy) {
    if(dependencyBase==0)return true;
    uint i=xy.y*dims.x+xy.x;
    return (inputs.Load(dependencyBase+(i>>5)*4)&(1u<<(i&31)))!=0;
}
// score + local position is an atomic key, so ordering never splits a record.
[numthreads(64,1,1)]
void Place(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint id=first+group.x;
    float4 anchor=asfloat(inputs.Load4(id*16));
    float3 pos=anchor.xyz;
    float3 dir=sphere(lane,uniform01(hash32(id+seed)));
    if(lane==0)dir=float3(0,0,1);
    if(lane==63)dir=float3(0,0,-1);
    float dt=min(stepSize.x,min(stepSize.y,stepSize.z))*.32;
    float len=min(reach,anchor.w);
    float hit=distanceToHit(pos,dir,len);
    float end=hit-margin;
    bool distant=(style&4)!=0;
    // Save open sky space in exterior grids but cover upper walls and roof
    // lines that can be seen from walkable ground.
    if(distant)end=min(end,1.65*stepSize.z);
    for(float t=0;t<=end;t+=dt) {
        float3 cell=(pos+t*dir-lower)/stepSize;
        if(any(cell<0)||any(cell>=dims))continue;
        uint3 ijk=uint3(cell);
        if(!allowedColumn(ijk.xy))continue;
        float3 local=frac(cell), delta=local-.5;
        uint3 key=uint3(clamp(round(local*255),1,254));
        uint score=1+(uint)(254*saturate(1-dot(delta,delta)*1.25-.02*t/len));
        uint index=(ijk.y*dims.x+ijk.x)*dims.z+ijk.z;
        output.InterlockedMax(index*4,(score<<24)|(key.z<<16)|(key.y<<8)|key.x);
    }
    if(distant && hit<len && hit>1.65*stepSize.z) {
        for(uint s=0;s<2;s++){
            float t=hit-margin-s*dt*1.8;
            float3 cell=(pos+t*dir-lower)/stepSize;
            if(any(cell<0)||any(cell>=dims))continue;
            uint3 ijk=uint3(cell);
            if(!allowedColumn(ijk.xy))continue;
            float3 local=frac(cell),delta=local-.5;
            uint3 key=uint3(clamp(round(local*255),1,254));
            uint score=1+(uint)(254*saturate(1-dot(delta,delta)*1.25-.02*t/len));
            uint index=(ijk.y*dims.x+ijk.x)*dims.z+ijk.z;
            output.InterlockedMax(index*4,(score<<24)|(key.z<<16)|(key.y<<8)|key.x);
        }
    }
}

groupshared float4 tile[64];
float4 groupSum(float4 val,uint lane) {
    tile[lane]=val;GroupMemoryBarrierWithGroupSync();
    [unroll]for(uint i=32;i;i>>=1) {
        if(lane<i)tile[lane]+=tile[lane+i];
        GroupMemoryBarrierWithGroupSync();
    }
    float4 result=tile[0];
    GroupMemoryBarrierWithGroupSync();
    return result;
}
[numthreads(64,1,1)]
void Refine(uint3 group : SV_GroupID,uint lane : SV_GroupIndex) {
    uint id=first+group.x;
    float3 p=asfloat(inputs.Load3(id*16));
    float3 d=sphere(lane,.17);
    float range=length(d*stepSize);
    float t=distanceToHit(p,d,range*1.35);
    float close=saturate(1-t/(.34*range));
    float score=saturate(1-t/(1.35*range))*(1-.75*max(0,-d.z));
    float4 push=groupSum(float4(-d*close,score),lane);
    if(!lane) {
        float3 cell=floor((p-lower)/stepSize);
        float3 center=lower+stepSize*(cell+.5);
        float3 dest=clamp(p+push.xyz*stepSize*.045,center-.485*stepSize,center+.485*stepSize);
        float move=length(dest-p);
        if(move>.0005 && !blocked(p,(dest-p)/move,move+.015))p=dest;
        output.Store4(id*16,asuint(float4(p,push.w/64.0)));
    }
}

groupshared uint dependencies[128];
float3 pointLighting(float3 p,float3 n) {
    float3 sum=0;
    if(!lampCount)return sum;
    float4 region=asfloat(lamps.Load4(0));
    uint3 extent=lamps.Load3(16);
    float3 location=(p-region.xyz)*region.w;
    if(any(location<0)||any(location>=extent))return sum;
    uint3 ijk=uint3(location);
    uint cell=(ijk.z*extent.y+ijk.y)*extent.x+ijk.x;
    uint2 range=lamps.Load2(32+8*cell);
    for(uint i=0;i<range.y;i++){
        uint base=lamps.Load(range.x+4*i);
        uint2 mask=lamps.Load2(base+32);
        if(!(mask.x&levelMask))continue;
        float4 source=asfloat(lamps.Load4(base)),power=asfloat(lamps.Load4(base+16));
        float3 delta=source.xyz-p;
        float r2=dot(delta,delta), c=dot(n,delta), radius2=source.w*source.w;
        if(r2>=radius2||c<=0||r2<=1.e-6)continue;
        float dist=sqrt(r2);
        if((mask.y||!(style&1)) && blocked(p,delta/dist,dist-.005))continue;
        if(style&8) {
            uint number=(base-lamps.Load(28))/48;
            InterlockedOr(dependencies[number>>5],1u<<(number&31));
        }
        float f=r2/radius2;
        float cut=1-((style&2)?f:f*f);
        sum+=power.rgb*(power.w*cut*cut*(c/dist)*max(1.0,attenuation)/(attenuation+r2));
    }
    return sum*.31830988618379;
}

// One cosine-weighted estimator per face. Each path can escape directly,
// reach the environment after one or more diffuse hits and sample visible
// point lights at every hit. Fifth vector records first-hit light and work.
[numthreads(64,1,1)]
void Integrate(uint3 group : SV_GroupID,uint lane : SV_GroupIndex) {
    uint id=first+group.x;
    uint words=(lampCount+31)/32;
    if(style&8) {
        for(uint i=lane;i<words;i+=64)dependencies[i]=0;
        GroupMemoryBarrierWithGroupSync();
    }
    float4 probe=asfloat(inputs.Load4((id/6)*16));
    uint base=hash32(asuint(probe.x)^hash32(asuint(probe.y))^hash32(asuint(probe.z))^(id%6)^seed);
    float turn=uniform01(base);
    float3 dc=0,mx=0,my=0,mz=0,lit=0,direct=0;
    float sky=0,events=0;
    for(uint j=lane;j<paths;j+=64) {
        float3 dir=lobe(cosineRay((j+.5)/paths,frac(turn+uniform01(reversebits(j)))),id%6);
        float3 pos=probe.xyz, throughput=1;
        uint rng=hash32(base+j+0x4958abefu);
        [loop]for(uint depth=0;depth<=bounces;depth++){
            float3 n,albedo;float dist;
            if(!shade(pos,dir,n,albedo,dist)) {
                if(depth==0)sky+=1;
                else {dc+=throughput;mx+=throughput*dir.x;my+=throughput*dir.y;mz+=throughput*dir.z;}
                break;
            }
            if(depth==bounces)break;
            events+=1;
            pos+=dist*dir+.00065*n;
            throughput*=min(.96,albedo*reflectance);
            float3 irradiance=throughput*pointLighting(pos,n);
            lit+=irradiance;
            if(depth==0)direct+=irradiance;
            if(max(throughput.r,max(throughput.g,throughput.b))<.0001)break;
            float3 tangent=normalize(cross(n,abs(n.z)<.99?float3(0,0,1):float3(1,0,0)));
            rng=hash32(rng+depth*17+1);
            float3 b=cosineRay(uniform01(rng),uniform01(hash32(rng+151)));
            dir=b.x*tangent+b.y*cross(n,tangent)+b.z*n;
        }
    }
    if(style&8) {
        GroupMemoryBarrierWithGroupSync();
        for(uint i=lane;i<words;i+=64) {
            uint bits=dependencies[i];
            if(bits)output.InterlockedOr(dependencyBase+4*((id/6)*words+i),bits);
        }
    }
    float4 v[5]={float4(dc,sky),float4(mx,lit.r),float4(my,lit.g),float4(mz,lit.b),float4(direct,events)};
    [unroll]for(uint k=0;k<5;k++){
        float4 result=groupSum(v[k],lane);
        if(!lane)output.Store4(id*80+k*16,asuint(result/paths));
    }
}
