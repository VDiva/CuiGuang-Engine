// One local 24^3 air domain. xyz is world velocity in metres per second.
// A negative w marks a solid. Pressure stores (divergence, dt * pressure / density).
struct WindSource { float4 OriginRadius, AxisSpeed, Wave, Drive; };
cbuffer AirDomain : register(b11)
{
    float4 MinimumStep; // world minimum, dt
    float4 ExtentTime;  // full world dimensions, seconds
    float4 Config;      // damping, vorticity, source count, solid count
    float4 Parameters;  // reset, cloth response, reserved
    WindSource Sources[8];
    row_major float4x4 Solid[16]; // world to unit box. _44 = 0 tags a sphere
    uint4 MeshCells[108];
};
Texture3D<float4> State : register(t0);
Texture3D<float2> Pressure : register(t1);
Texture3D<float4> Feedback : register(t2);
SamplerState LinearClamp : register(s2);
RWTexture3D<float4> Next : register(u0);
RWTexture3D<float2> Solve : register(u1);

static const int Side=24;
static const int3 X=int3(1,0,0), Y=int3(0,1,0), Z=int3(0,0,1);
static const float4 Wall=float4(0,0,0,-1);

float3 CellSize() { return max(ExtentTime.xyz/Side,1e-4); }

bool MeshWall(uint3 id)
{
    uint i=id.x+24*(id.y+24*id.z);
    return (MeshCells[i>>7][(i>>5)&3] & (1u<<(i&31)))!=0;
}

bool SolidAt(float3 p,float3 h)
{
    [loop] for(int i=0;i<(int)Config.w;i++)
    {
        float3 q=mul(float4(p,1),Solid[i]).xyz;
        if (Solid[i]._44==0)
        {
            if (dot(q,q)<=.25) return true;
        }
        else
        {
            // Sub-voxel panes must still cover one layer of cell centres.
            float3 span=mul(h,abs((float3x3)Solid[i]));
            if (all(abs(q)<=max(.5,.5001*span))) return true;
        }
    }
    return false;
}

// Clip a local wind source against the physical solids. An unoccluded radial
// falloff alone would create air on the other side of a closed window.
bool Blocked(float3 from,float3 to)
{
    [branch] if(Parameters.z>0)
    {
        float3 a=(from-MinimumStep.xyz)/CellSize(), b=(to-MinimumStep.xyz)/CellSize();
        float3 delta=a-b;
        float span=max(max(abs(delta.x),abs(delta.y)),abs(delta.z));
        float3 stride=delta/max(1,span);
        [loop] for(int stepIndex=1;stepIndex<=min(span,24);++stepIndex)
        {
            float3 at=b+stepIndex*stride;
            if(any(at<0)||any(at>=24)) break;
            if(MeshWall((uint3)at)) return true;
        }
    }
    [loop] for(int i=0;i<(int)Config.w;i++)
    {
        float3 a=mul(float4(from,1),Solid[i]).xyz;
        float3 d=mul(float4(to-from,0),Solid[i]).xyz;
        if (Solid[i]._44==0)
        {
            float3 q=a+d*saturate(-dot(a,d)/max(dot(d,d),1e-12));
            if (dot(q,q)<=.25) return true;
        }
        else
        {
            float3 inv=(step(0,d)*2-1)/max(abs(d),1e-8);
            float3 t0=(-.5-a)*inv,t1=(.5-a)*inv;
            float3 lo=min(t0,t1),hi=max(t0,t1);
            if (max(max(lo.x,lo.y),max(0,lo.z))<=min(min(hi.x,hi.y),min(1,hi.z))) return true;
        }
    }
    return false;
}

float3 LimitSpeed(float3 v)
{
    // Keep each backtrace within the immediately adjacent cells.
    float3 travel=abs(v)*MinimumStep.w/CellSize();
    return v*min(1,.97/max(1e-6,max(travel.x,max(travel.y,travel.z))));
}

[numthreads(4,4,4)]
void CSAdvect(uint3 id:SV_DispatchThreadID)
{
    float3 uvw=(id+.5)/Side;
    float3 p=MinimumStep.xyz+uvw*ExtentTime.xyz;
    if ((Parameters.z>0 && MeshWall(id)) || SolidAt(p,CellSize())) { Next[id]=Wall; return; }
    float dt=MinimumStep.w;
    bool reset=Parameters.x>.5;
    float3 v=0;
    [branch] if (!reset)
    {
        float3 back=uvw-LimitSpeed(State[id].xyz)*dt/max(ExtentTime.xyz,1e-4);
        if (all(back>=0) && all(back<=1))
            v=State.SampleLevel(LinearClamp,back,0).xyz*exp(-dt*Config.x);
    }
    float response=0;
    float3 drive=0;
    [loop] for(int k=0;k<(int)Config.z;k++)
    {
        WindSource zone=Sources[k];
        if (zone.Drive.x<=0 || zone.Drive.y<=0) continue;
        float3 offset=p-zone.OriginRadius.xyz;
        float radius=zone.OriginRadius.w;
        float gain=1;
        if (radius>0)
        {
            gain=saturate(1-length(offset)/max(radius,1e-6));
            if (gain<=0) continue;
            if (Blocked(zone.OriginRadius.xyz,p)) continue;
        }
        // Match WindField.Evaluate, including signed strength and crosswind.
        float3 axis=zone.AxisSpeed.xyz;
        float phase=ExtentTime.w*zone.AxisSpeed.w-1.7*dot(p,axis);
        float gust=sin(phase)+.32*sin(2.3*phase+p.x+p.z);
        float3 signal=(1+zone.Wave.y*gust)*axis;
        if (zone.Wave.z>0)
        {
            float3 right=cross(abs(axis.y)<.97 ? float3(0,1,0) : float3(1,0,0),axis);
            right*=rsqrt(max(1e-10,dot(right,right)));
            float3 up=cross(axis,right);
            float side=sin(.69*phase+1.29*dot(offset,up));
            float lift=sin(1.13*phase-1.73*dot(offset,right)+1.2);
            signal+=min(zone.Wave.z,2)*(side*right+.62*lift*up);
        }
        float rate=reset ? 1 : 1-exp(-dt*zone.Drive.x*saturate(4*gain));
        response=max(response,rate);
        drive+=signal*(rate*gain*zone.Wave.x*saturate(zone.Drive.y));
    }
    v=v*(1-response)+drive;
    if (Parameters.y>0)
    {
        float4 impulse=Feedback[id];
        v+=impulse.xyz*(Parameters.y/max(1,impulse.w));
    }
    Next[id]=float4(LimitSpeed(v),0);
}

// The exterior has zero normal velocity derivative and zero pressure.
float4 Cell(int3 p) { return State[clamp(p,0,Side-1)]; }

float3 Curl(int3 p,float3 inv)
{
    float3 dx=(Cell(p+X).xyz-Cell(p-X).xyz)*inv.x;
    float3 dy=(Cell(p+Y).xyz-Cell(p-Y).xyz)*inv.y;
    float3 dz=(Cell(p+Z).xyz-Cell(p-Z).xyz)*inv.z;
    return float3(dy.z-dz.y,dz.x-dx.z,dx.y-dy.x);
}

[numthreads(4,4,4)]
void CSCurl(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    float4 cell=State[p];
    if (cell.w<0 || Config.y<=0) { Next[p]=cell; return; }
    float3 h=CellSize(),inv=.5/h;
    float3 omega=Curl(p,inv);
    float3 g=float3(length(Curl(p+X,inv))-length(Curl(p-X,inv)),
                    length(Curl(p+Y,inv))-length(Curl(p-Y,inv)),
                    length(Curl(p+Z,inv))-length(Curl(p-Z,inv)))*inv;
    float3 n=g*rsqrt(max(1e-10,dot(g,g)));
    float strength=Config.y*MinimumStep.w*min(h.x,min(h.y,h.z));
    Next[p]=float4(LimitSpeed(cell.xyz+strength*cross(n,omega)),0);
}

[numthreads(4,4,4)]
void CSDivergence(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    float4 c=State[p];
    if (c.w<0) { Solve[p]=0; return; }
    float4 a=Cell(p-X),b=Cell(p+X),d=Cell(p-Y),e=Cell(p+Y),f=Cell(p-Z),g=Cell(p+Z);
    // Integrate the six face fluxes with exactly zero transport through a wall.
    float3 lo=float3(a.w<0 ? 0 : c.x+a.x,d.w<0 ? 0 : c.y+d.y,f.w<0 ? 0 : c.z+f.z);
    float3 hi=float3(b.w<0 ? 0 : c.x+b.x,e.w<0 ? 0 : c.y+e.y,g.w<0 ? 0 : c.z+g.z);
    Solve[p]=float2(dot(hi-lo,.5/CellSize()),0);
}

[numthreads(4,4,4)]
void CSRelax(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    if (State[p].w<0) { Solve[p]=0; return; }
    float2 here=Pressure[p];
    float3 h=CellSize(),weight=1/(h*h);
    // Neumann at solids (remove blocked faces from the diagonal). D3D
    // out-of-bounds loads return zero, giving Dirichlet at open boundaries.
    float3 lo=float3(State[p-X].w>=0,State[p-Y].w>=0,State[p-Z].w>=0);
    float3 hi=float3(State[p+X].w>=0,State[p+Y].w>=0,State[p+Z].w>=0);
    float3 sum=float3(Pressure[p-X].y+Pressure[p+X].y,
                      Pressure[p-Y].y+Pressure[p+Y].y,
                      Pressure[p-Z].y+Pressure[p+Z].y);
    float diagonal=dot(weight,lo+hi);
    float potential=diagonal>0 ? (dot(weight,sum)-here.x)/max(diagonal,1e-12) : 0;
    Solve[p]=float2(here.x,lerp(here.y,potential,.84));
}

[numthreads(4,4,4)]
void CSProject(uint3 id:SV_DispatchThreadID)
{
    int3 p=id;
    float4 cell=State[p];
    if (cell.w<0) { Next[p]=Wall; return; }
    float centre=Pressure[p].y;
    bool3 lo=bool3(State[p-X].w<0,State[p-Y].w<0,State[p-Z].w<0);
    bool3 hi=bool3(State[p+X].w<0,State[p+Y].w<0,State[p+Z].w<0);
    float3 a=float3(lo.x ? centre : Pressure[p-X].y,lo.y ? centre : Pressure[p-Y].y,lo.z ? centre : Pressure[p-Z].y);
    float3 b=float3(hi.x ? centre : Pressure[p+X].y,hi.y ? centre : Pressure[p+Y].y,hi.z ? centre : Pressure[p+Z].y);
    float3 v=cell.xyz-(b-a)*(.5/CellSize());
    // Preserve tangential flow while blocking the component entering a wall.
    if (v.x<0 ? lo.x : hi.x) v.x=0;
    if (v.y<0 ? lo.y : hi.y) v.y=0;
    if (v.z<0 ? lo.z : hi.z) v.z=0;
    Next[p]=float4(LimitSpeed(v),0);
}
