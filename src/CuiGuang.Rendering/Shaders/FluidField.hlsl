// Coordinates and velocities are in metres and metres/second on the field plane.
struct Source
{
    float4 Segment; // previous, current position
    float4 Force;   // target velocity, density per second, coupling per second
    float4 Brush;   // radii, shape (brush, ellipse, box), tangential speed
};
cbuffer FluidDomain : register(b11)
{
    float4 Grid;     // side, cell width, dt, source count
    float4 Origin;   // world minimum, integer shift from previous grid
    float4 Dynamics; // velocity and density decay, confinement, buoyancy
    float4 Flow;     // target velocity, coupling, foam decay
    float4 KeepCoordinates;
    Source Sources[32];
};
Texture2D<float4> State : register(t0);
Texture2D<float2> Pressure : register(t1);
Texture2D<float4> Coordinates : register(t2);
SamplerState LinearClamp : register(s2);
RWTexture2D<float4> Next : register(u0);
RWTexture2D<float2> Solve : register(u1);

static const int2 X=int2(1,0), Y=int2(0,1);
static const float4 Wall=float4(0,0,0,-1);
// Store h * divergence and dt * pressure / (h * density) in velocity units.
// A reserved value in the first channel saves five State reads per Jacobi pass.
static const float Blocked=4096;

float H() { return max(Grid.y,1e-5); }
float2 LimitSpeed(float2 v)
{
    // Bound tracing cost and keep the half precision pressure iterations finite.
    float limit=min(256,4*H()/max(Grid.z,1e-6));
    return v*min(1,limit*rsqrt(max(dot(v,v),1e-12)));
}

float4 History(int2 p,bool transport)
{
    int2 old=p+int2(Origin.zw);
    // A full-width shift resets the entire field, including after a mode switch.
    if (any(old<0) || any(old>=int(Grid.x))) return 0;
    float4 c=State[old];
    if (c.w<0) return 0;
    if (!transport) return c;

    // Trace against the previous obstacle mask in its own grid, before painting
    // the new positions. Stop short of a wall even at several cells per step.
    float2 start=float2(old)+.5;
    float2 travel=LimitSpeed(c.xy)*(Grid.z/H());
    int steps=clamp((int)ceil(2*max(abs(travel.x),abs(travel.y))),1,8);
    float2 delta=travel/steps;
    float2 back=start;
    [loop] for (int i=0;i<steps;++i)
    {
        float2 q=back-delta;
        if (any(q<0) || any(q>=Grid.x)) return 0;
        if (State[int2(q)].w<0) break;
        back=q;
    }
    float4 history=State.SampleLevel(LinearClamp,back/Grid.x,0);
    history.w=max(0,history.w);
    return history;
}

float4 Paint(int2 p,bool transport)
{
    float dt=Grid.z;
    float4 c=History(p,transport);
    c*=exp(-dt*max(float4(Dynamics.xxy,Flow.w),0));
    if (transport)
    {
        c.xy=lerp(c.xy,Flow.xy,1-exp(-dt*max(Flow.z,0)));
        c.y+=Dynamics.w*c.z*dt;
    }
    float2 world=Origin.xy+(float2(p)+.5)*H();
    [loop] for (int k=0;k<min(32,(int)Grid.w);++k)
    {
        Source s=Sources[k];
        bool solid=s.Brush.z>.5;
        bool box=s.Brush.z>1.5;
        // Cover at least one cell even at a grid intersection. A soft stamp
        // needs extra reach so the closest sample retains at least half gain.
        float2 radius=max(s.Brush.xy,(solid ? (box ? .501 : .708) : 1)*H());
        float2 nearEnd=world-s.Segment.zw;
        if (solid)
        {
            // Only the current footprint is solid. Its swept wake remains fluid.
            float2 q=nearEnd/radius;
            if (box ? all(abs(q)<=1) : dot(q,q)<=1) return Wall;
            if (!transport || s.Force.w<=0) continue;
            radius+=max(1.5*H(),.35*radius);
        }
        // Closest point in brush space, including a stationary stamp.
        float2 a=nearEnd/radius;
        float2 ab=(s.Segment.xy-s.Segment.zw)/radius;
        float2 d=a-ab*saturate(dot(a,ab)/max(dot(ab,ab),1e-10));
        float r2=box ? max(d.x*d.x,d.y*d.y) : dot(d,d);
        if (r2>=1) continue;
        float weight=1-smoothstep(solid ? .42 : 0,1,r2);
        float amount=dt*weight;
        float2 target=s.Force.xy+s.Brush.w*float2(-d.y,d.x)*rsqrt(max(.04,r2));
        c.xy=lerp(c.xy,target,1-exp(-amount*max(0,s.Force.w)));
        if (!solid) c.z+=s.Force.z*amount;
    }
    return float4(LimitSpeed(c.xy),saturate(c.zw));
}

[numthreads(8,8,1)]
void CSAdvect(uint3 id:SV_DispatchThreadID)
{
    Next[id.xy]=Paint(id.xy,true);
}

[numthreads(8,8,1)]
void CSTracks(uint3 id:SV_DispatchThreadID)
{
    Next[id.xy]=Paint(id.xy,false);
}

// Two staggered sets of material coordinates follow the projected velocity.
// Store displacements in metres so a window rebase does not slide the detail.
// Each set is reset at zero weight to limit stretching in persistent vortices.
[numthreads(8,8,1)]
void CSCoordinates(uint3 id:SV_DispatchThreadID)
{
    float4 c=State[id.xy];
    float2 delta=c.xy*Grid.z;
    float2 uv=(float2(id.xy)+.5+Origin.zw-delta/H())/Grid.x;
    float4 value=0;
    if (c.w>=0 && all(uv>=0) && all(uv<=1))
        value=Coordinates.SampleLevel(LinearClamp,uv,0)-delta.xyxy;
    Next[id.xy]=value*KeepCoordinates;
}

// Open edges copy the nearest velocity and use zero exterior pressure.
float4 Cell(int2 p) { return State[clamp(p,0,int(Grid.x)-1)]; }

[numthreads(8,8,1)]
void CSDivergence(uint3 id:SV_DispatchThreadID)
{
    int2 p=id.xy;
    float4 c=State[p];
    if (c.w<0) { Solve[p]=float2(Blocked,0); return; }
    float4 l=Cell(p-X),r=Cell(p+X),b=Cell(p-Y),t=Cell(p+Y);
    // Centred face fluxes with zero transport across solid faces.
    float lo=(l.w<0 ? 0 : c.x+l.x)+(b.w<0 ? 0 : c.y+b.y);
    float hi=(r.w<0 ? 0 : c.x+r.x)+(t.w<0 ? 0 : c.y+t.y);
    Solve[p]=float2(.5*(hi-lo),0);
}

// Height and vertical velocity of the free surface in metres and m/s.
// Out-of-bounds loads (and the first frame's null history) return zero.
[numthreads(8,8,1)]
void CSRipple(uint3 id:SV_DispatchThreadID)
{
    int2 p=id.xy, q=p+int2(Origin.zw);
    float flux=Pressure[p].x;
    if (flux>=Blocked) { Solve[p]=0; return; }
    float2 hv=State[q].xy;
    float lap=State[q-X].x+State[q+X].x+State[q-Y].x+State[q+Y].x-4*hv.x;
    float dt=Grid.z;
    // Keep the 2D explicit wave stencil below the Courant stability limit.
    float courant=min(.66,2.72*dt/H());
    int2 border=min(p,int(Grid.x)-1-p);
    float sponge=1-smoothstep(0,9,min(border.x,border.y));
    float impulse=clamp(-flux/H(),-11,11);
    float v=hv.y+(courant*courant/dt)*lap+dt*(impulse*6.1-hv.x*5);
    v=clamp(v*exp(-dt*(1.29+28*sponge)),-1.4,1.4);
    Solve[p]=float2(clamp(hv.x+dt*v,-.1,.1)*(1-.13*sponge),v);
}

[numthreads(8,8,1)]
void CSRelax(uint3 id:SV_DispatchThreadID)
{
    int2 p=id.xy;
    float2 c=Pressure[p];
    if (c.x==Blocked) { Solve[p]=c; return; }
    // D3D loads outside the texture return zero. Remove solid faces from
    // the diagonal to enforce a zero normal pressure gradient there.
    float2 l=Pressure[p-X],r=Pressure[p+X],b=Pressure[p-Y],t=Pressure[p+Y];
    float count=dot(float4(l.x,r.x,b.x,t.x)!=Blocked,float4(1,1,1,1));
    float potential=(l.y+r.y+b.y+t.y-c.x)/max(count,1);
    Solve[p]=float2(c.x,lerp(c.y,potential,.84));
}

float Curl(int2 p)
{
    return .5*(Cell(p+X).y-Cell(p-X).y-Cell(p+Y).x+Cell(p-Y).x);
}

[numthreads(8,8,1)]
void CSProject(uint3 id:SV_DispatchThreadID)
{
    int2 p=id.xy;
    float4 c=State[p];
    if (c.w<0) { Next[p]=Wall; return; }
    float2 centre=Pressure[p];
    float2 l=Pressure[p-X],r=Pressure[p+X],b=Pressure[p-Y],t=Pressure[p+Y];
    float2 lo=float2(l.x==Blocked ? centre.y : l.y,b.x==Blocked ? centre.y : b.y);
    float2 hi=float2(r.x==Blocked ? centre.y : r.y,t.x==Blocked ? centre.y : t.y);
    float2 v=c.xy-.5*(hi-lo);
    float omega=Curl(p); // h times the scalar vorticity
    [branch] if (Dynamics.z>0)
    {
        float2 g=float2(abs(Curl(p+X))-abs(Curl(p-X)),abs(Curl(p+Y))-abs(Curl(p-Y)));
        float2 n=g*rsqrt(max(dot(g,g),1e-8));
        v+=float2(n.y,-n.x)*(omega*Dynamics.z*Grid.z);
    }
    if (v.x<0 ? l.x==Blocked : r.x==Blocked) v.x=0;
    if (v.y<0 ? b.x==Blocked : t.x==Blocked) v.y=0;

    // Compression and shear create foam. A uniform stream stays clear.
    float turbulence=(.35*abs(omega)+max(0,-centre.x))/H();
    float production=clamp(turbulence-.3,0,12);
    float foam=1-(1-c.w)*exp(-production*Grid.z);
    Next[p]=float4(LimitSpeed(v),c.z,saturate(foam));
}
