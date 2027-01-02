// Velocity is expressed in fractions of the local domain per second.
// Density is dimensionless, negative values mark solid voxels.
struct WindField { float4 originRadius; float4 axisSpeed; float4 wave; };
cbuffer Simulation : register(b10)
{
    row_major float4x4 Domain;
    float4 Tick; // atlas block, elapsed seconds, time, reset
    row_major float4x4 InverseDomain;
    float4 Source; // centre in box space, radius in metres
    float4 Flow; // air velocity in world space, smoke injection rate
    float4 Dynamics; // buoyancy, dissipation, turbulence, number of wind zones
    float4 AxisWeight; // normalised inverse square voxel size, number of solids
    WindField Wind[4];
    row_major float4x4 Solid[8]; // from domain space to unit box or sphere
};
Texture3D<float4> State : register(t0);
Texture3D<float2> Poisson : register(t1);
SamplerState LinearClamp : register(s2);
RWTexture3D<float4> Next : register(u0);
RWTexture3D<float2> Pressure : register(u1);

static const float Grid=32;
static const int3 X=int3(1,0,0), Y=int3(0,1,0), Z=int3(0,0,1);

[numthreads(4,4,4)]
void CSAdvect(uint3 id:SV_DispatchThreadID)
{
    float3 uvw=(id+.5)/Grid;
    float3 local=uvw-.5;
    [loop] for (int k=0;k<(int)AxisWeight.w;k++)
    {
        float3 q=abs(mul(float4(local,1),Solid[k]).xyz);
        bool inside=Solid[k]._44==0 ? dot(q,q)<.25 : all(q<.5);
        if (inside) { Next[id]=float4(0,0,0,-1); return; }
    }
    float dt=Tick.y;
    float3 p=mul(float4(local,1),Domain).xyz;
    float3 wind=Flow.xyz;
    [loop] for (int i=0;i<(int)Dynamics.w;i++)
    {
        WindField zone=Wind[i];
        float f=zone.originRadius.w>0 ? saturate(1-distance(p,zone.originRadius.xyz)/zone.originRadius.w) : 1;
        // Keep the gust phase in sync with WindField.Evaluate. The unscaled
        // direction is independent of signed strength and smoke response.
        float phase=Tick.z*zone.axisSpeed.w-1.7*dot(p,zone.wave.xyz);
        float pulse=sin(phase)+.32*sin(phase*2.3+p.x+p.z);
        wind+=zone.axisSpeed.xyz*f*(1+zone.wave.w*pulse);
    }
    float3 ambient=mul(float4(wind,0),InverseDomain).xyz;
    float4 carried=0;
    if (Tick.w<.5)
    {
        // Semi-Lagrangian backtrace, with open inflow boundaries. Limiting
        // speed to a voxel per step prevents jumping over solid cells.
        float3 back=uvw-State[id].xyz*dt;
        if (all(back>0) && all(back<1)) carried=State.SampleLevel(LinearClamp,back,0);
    }
    float density=max(0,carried.w)*exp(-dt*Dynamics.y);
    float3 offset=mul(float4(local-Source.xyz,0),Domain).xyz / Source.w;
    float injection=Flow.w*exp(-dot(offset,offset)*1.65);
    density=min(4,density+injection*(Tick.w>.5 ? .25 : dt));
    // Two travelling, divergence-free eddies: the component on each
    // axis depends only on coordinates transverse to it.
    float3 v=local*13+float3(.4,-1,.6)*Tick.z;
    float3 eddy=(sin(v.yzx)*cos(v.zxy)+.48*cos(v.zxy*2.3+1.1)*sin(v.yzx*1.8));
    float3 acceleration=Dynamics.z*eddy+float3(0,Dynamics.x*saturate(density+injection*.18),0);
    float3 velocity=lerp(ambient,carried.xyz,Tick.w>.5 ? 0 : exp(-dt*1.5));
    velocity+=mul(float4(acceleration,0),InverseDomain).xyz*dt;
    velocity*=min(1,.98/(Grid*dt*max(.00001,length(velocity))));
    Next[id]=float4(velocity,density);
}

[numthreads(4,4,4)]
void CSDivergence(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    float d=State[p+X].x-State[p-X].x+State[p+Y].y-State[p-Y].y+State[p+Z].z-State[p-Z].z;
    Pressure[id]=float2(.5*d,0);
}

// Keep the divergence in R and iterate pressure in G. A scale factor
// common to the divergence and gradient cancels between the two passes.
[numthreads(4,4,4)]
void CSRelax(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    float rhs=Poisson[p].x;
    float3 sum=float3(Poisson[p+X].y+Poisson[p-X].y,
                     Poisson[p+Y].y+Poisson[p-Y].y,
                     Poisson[p+Z].y+Poisson[p-Z].y);
    Pressure[id]=float2(rhs,.5*(dot(sum,AxisWeight.xyz)-rhs));
}

[numthreads(4,4,4)]
void CSProject(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    float4 state=State[p];
    if (state.w<0) { Next[id]=0; return; }
    float3 grad=float3(Poisson[p+X].y-Poisson[p-X].y,
                       Poisson[p+Y].y-Poisson[p-Y].y,
                       Poisson[p+Z].y-Poisson[p-Z].y);
    state.xyz-=.5*grad*AxisWeight.xyz;
    if (AxisWeight.w>0)
    {
        // Free slip: remove only the component directed into a solid.
        if (State[p+(state.x>0 ? X:-X)].w<0) state.x=0;
        if (State[p+(state.y>0 ? Y:-Y)].w<0) state.y=0;
        if (State[p+(state.z>0 ? Z:-Z)].w<0) state.z=0;
    }
    Next[id]=state;
}
