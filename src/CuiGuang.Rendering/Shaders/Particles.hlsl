// Numeric ids are persisted by FxGraph. Append new styles in the same order.
#define LEGACY -1
#define GLOW 0
#define SMOKE 1
#define STREAK 2
#define RIBBON 3
#define DECAL 4
#define SHOCKWAVE 5
#define DISSOLVE 6
#define SPARK 7
#define LIGHTNING 8
#define DISTORTION 9
#define MESH 10
#define BEAM 11
#define VOLUME 12
#define FLUID 13
#define SCREEN 14

struct Sprite
{
    float4 head; // world xyz, world radius (legacy radius in pixels)
    float4 tint;
    float4 tail; // world xyz and endpoint flag, or initial velocity and lifetime
    float4 life; // seconds, normalized age, atlas frame, seed
    float4 velocity; // world velocity at birth, or after a scene collision
};
StructuredBuffer<Sprite> Sprites : register(t4);
StructuredBuffer<float4> MeshVertices : register(t7);
StructuredBuffer<float3> GridVectors : register(t8);
StructuredBuffer<float3> TargetPoints : register(t9);
RWStructuredBuffer<Sprite> Advanced : register(u0);
RWStructuredBuffer<uint> SortedSlots : register(u1);
StructuredBuffer<uint> DrawOrder : register(t10);
cbuffer ParticleView : register(b4)
{
    row_major float4x4 VP;
    float4 ViewInfo; // inverse width/height, pixel scale, vertical projection scale
    float4 DepthInfo; // projection elements 33,34,43,44
    float4 Material; // style, soft intersection distance, first particle, has atlas
    float4 Atlas; // columns, rows, half texel xy
    float4 PlaneX;
    float4 PlaneZ;
    float4 Force;       // world acceleration, air resistance
    float4 Speed;       // first four speed keys at intervals of .25
    float4 Motion;      // final speed, curl, trail duration (-1 for none), dispatch count
    float4 Detail;      // tail width, repeats, scrolling speed and density
    float4 Quality;     // overdraw, quality level, mesh vertices, spin radians/sec
    float4 Clock;
    float4 Field;       // type, strength, field radius, target count
    float4 GridSize;
    float4 Gather;      // normalized gather time, scale
    row_major float4x4 ToLocal;
    row_major float4x4 ToWorld;
    float4 Launch;       // generate, first live id, id stride after LOD, sort extent
    float4 Stream;       // local time, burst size, rate, lifetime
    float4 Shape;        // shape, path, spread cosine, speed
    float4 EmitterOrigin;// local xyz, shape radius
    float4 StartColor;   // sRGB bytes, random stream (bit cast)
    float4 EndColor;     // sRGB bytes, output scale
    float4 SizeKeys;
    float4 AlphaKeys;
    float4 MixKeys;
    float4 LastKeys;
    float4 Display;      // fps, emission gain, linearize
};
Texture2D<float> SceneDepth : register(t3);
Texture2D<float4> Image : register(t6);
Texture2D<float4> Background : register(t5);
SamplerState ClampLinear : register(s2);
struct V
{
    float4 pos : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
    nointerpolation float4 segment : TEXCOORD1; // pixel length and radius, tail and head depths
    nointerpolation float4 life : TEXCOORD2;
    nointerpolation float4 cgHead : TEXCOORD8;
    nointerpolation float3 cgVelocity : TEXCOORD9;
};

bool ClipHalfSpace(inout float4 a, inout float4 b, float da, float db)
{
    if (da >= 0 && db >= 0) return true;
    if (da < 0 && db < 0) return false;
    float4 hit = lerp(a,b,da/(da-db));
    if (da < 0) a = hit; else b = hit;
    return true;
}

float3 gridAt(uint3 node)
{
    uint3 size = (uint3)GridSize.xyz;
    uint3 u = min(node,size-1);
    return GridVectors[u.x + size.x*(u.y + size.y*u.z)];
}
float3 fieldAt(float3 local)
{
    float3 p = local/Field.z;
    if(Field.x == 1) return float3(-p.z,.25,p.x)/max(1,length(p));
    if(Field.x == 2) return .5*(sin(p.yzx)+cos(p.zxy));
    float3 pos = saturate((p+1)*.5)*(GridSize.xyz-1);
    uint3 u = (uint3)pos;
    float3 f = frac(pos);
    float3 a = lerp(lerp(gridAt(u),gridAt(u+uint3(1,0,0)),f.x),
                    lerp(gridAt(u+uint3(0,1,0)),gridAt(u+uint3(1,1,0)),f.x),f.y);
    u.z++;
    float3 b = lerp(lerp(gridAt(u),gridAt(u+uint3(1,0,0)),f.x),
                    lerp(gridAt(u+uint3(0,1,0)),gridAt(u+uint3(1,1,0)),f.x),f.y);
    return lerp(a,b,f.z);
}

// Same closed-form drag, gravity and speed integral as ParticleTrajectory.At.
// Sampling by age keeps reverse seeks and missed frames deterministic.
float3 positionAt(Sprite s, float age)
{
    float4 span = clamp(age/s.tail.w - float4(0,.25,.5,.75), 0, .25);
    float travel = s.tail.w * dot(span, Speed + 2*span*(float4(Speed.yzw,Motion.x)-Speed));
    float inertia = age*age*.5;
    if (Force.w >= .001)
    {
        float2 distances = (1-exp(-Force.w*float2(age,travel)))/Force.w;
        inertia = (age-distances.x)/Force.w;
        travel = distances.y;
    }
    float3 direction = PlaneX.xyz*sin(s.life.w+4*age) + PlaneZ.xyz*cos(s.life.w-4*age);
    float3 world = s.head.xyz + s.tail.xyz*travel + Force.xyz*inertia + direction*min(1,age*3)*Motion.y;
    if(Field.x == 0 && Field.w == 0) return world;
    float3 local = mul(float4(world,1),ToLocal).xyz;
    if(Field.x > 0)
    {
        int steps = clamp((int)(age*8)+1,1,16);
        float h = Field.y*age/steps;
        [loop] for(int j=0;j<steps;j++) local += fieldAt(local+fieldAt(local)*(.5*h))*h;
    }
    if(Field.w > 0)
    {
        uint idx = ((uint)s.life.w*2654435761u) % (uint)Field.w;
        local = lerp(local,TargetPoints[idx]*Gather.y,smoothstep(0,Gather.x,age/s.tail.w));
    }
    return mul(float4(local,1),ToWorld).xyz;
}

float randomUnit(inout uint seed)
{
    seed = seed*1664525u+1013904223u;
    return (seed>>8)*(1.0/16777216.0);
}

float curveValue(float4 keys, float last, float t)
{
    uint k=min((uint)(t*4),3u);
    return lerp(keys[k],float4(keys.yzw,last)[k],saturate(t*4-k));
}

// Match FxSampler's random stream, including the number of draws consumed
// by each shape. Birth ids remain stable across seeks and recycled slots.
Sprite emitSprite(uint id)
{
    uint seed=asuint(StartColor.w)+id*4813u;
    float birth=id<(uint)Stream.y?0:(id-Stream.y+1)/max(.0001,Stream.z);
    float age=max(0,Stream.x-birth);
    float t=saturate(age/Stream.w);
    float theta=6.28318530718*randomUnit(seed);
    float ct=cos(theta),st=sin(theta);
    float u=randomUnit(seed);
    float y=Shape.x==1 ? 2*u-1 : 1-(1-Shape.z)*u;
    float k=sqrt(max(0,1-y*y));
    float3 direction=float3(k*ct,y,k*st);
    float3 offset=0;
    if(Shape.x==1)offset=direction;
    else if(Shape.x==2)offset=float3(ct,0,st)*sqrt(randomUnit(seed));
    else if(Shape.x==3)
    {
        offset.x=2*randomUnit(seed)-1;
        offset.y=2*randomUnit(seed)-1;
        offset.z=2*randomUnit(seed)-1;
    }
    else if(Shape.x==5)offset=float3(ct,0,st);
    else if(Shape.x==6)offset.x=2*randomUnit(seed)-1;
    float phase=birth*5;
    float3 path=0;
    if(Shape.y==1)path=float3(1.6*cos(phase),.3*sin(phase*2),1.6*sin(phase));
    if(Shape.y==2)path=float3(2.5*cos(phase),1.4*sin(phase),.6*cos(phase*2));
    float3 position=EmitterOrigin.xyz+offset*EmitterOrigin.w+path;
    float3 velocity=direction*Shape.w*(.6+randomUnit(seed)*.6);
    float radius=EndColor.w*curveValue(SizeKeys,LastKeys.x,t);
    float opacity=curveValue(AlphaKeys,LastKeys.y,t);
    float mix=curveValue(MixKeys,LastKeys.z,t);
    float3 rgb=floor(lerp(StartColor.xyz,EndColor.xyz,saturate(mix)))/255.0;
    if(Display.z>0)rgb=pow(abs(rgb),2.2);
    float frames=Atlas.x*Atlas.y;
    float frame=Display.x>0?fmod(floor(age*Display.x),frames):min(frames-1,floor(t*frames));
    Sprite s;
    s.head=float4(mul(float4(position,1),ToWorld).xyz,radius);
    s.tint=float4(rgb*Display.y,opacity);
    s.velocity=mul(float4(velocity,0),ToWorld);
    s.tail=float4(s.velocity.xyz,Stream.w);
    s.life=float4(age,t,frame,id);
    return s;
}

uint poolSlot(uint lane)
{
    if(Launch.x==0)return lane;
    // Consecutive live ids are a ring. Each new birth reuses an expired slot.
    return ((uint)Launch.y/(uint)Launch.z+lane)%(uint)Motion.w;
}

float advanceOne(uint lane)
{
    uint base=(uint)Material.z;
    Sprite s;
    if(Launch.x>0)s=emitSprite((uint)Launch.y+lane*(uint)Launch.z);
    else s=Sprites[base+lane];
    float3 position = positionAt(s,s.life.x);
    float3 end = Motion.z < 0 ? position : positionAt(s,max(0,s.life.x-Motion.z));
    s.head.xyz = position;
    s.tail = float4(end,Motion.z < 0 ? 0 : 1);
    Advanced[base+poolSlot(lane)] = s;
    float4 clip=mul(float4(position,1),VP);
    return clip.z/max(.00001,clip.w);
}

// This source is also compiled for VS and PS. The two arrays are CS-only.
#pragma warning(disable:3579)
groupshared float SortDepth[1024];
groupshared uint SortId[1024];

[numthreads(64,1,1)]
void CSAdvance(uint3 tid:SV_DispatchThreadID, uint thread:SV_GroupIndex)
{
    uint count=(uint)Motion.w;
    uint extent=(uint)Launch.w;
    if(extent==0)
    {
        if(tid.x<count)advanceOne(tid.x);
        return;
    }
    // A single group handles this output (max 700 records). Only keys and
    // indices move through shared memory. Stable ties preserve emission order.
    [loop] for(uint i=thread;i<extent;i+=64)
    {
        float key=-3.4e38;
        if(i<count)key=advanceOne(i);
        SortDepth[i]=key;
        SortId[i]=i;
    }
    GroupMemoryBarrierWithGroupSync();
    [loop] for(uint size=2;size<=extent;size*=2)
    [loop] for(uint span=size/2;span>0;span/=2)
    {
        [loop] for(uint pair=thread;pair<extent/2;pair+=64)
        {
            uint a=(pair/span)*(span*2)+pair%span;
            uint b=a+span;
            float da=SortDepth[a],db=SortDepth[b];
            uint ia=SortId[a],ib=SortId[b];
            bool before=da>db || (da==db && ia<ib);
            if(before==((a&size)!=0))
            {
                SortDepth[a]=db;SortDepth[b]=da;
                SortId[a]=ib;SortId[b]=ia;
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }
    [loop] for(uint j=thread;j<count;j+=64)
        SortedSlots[(uint)Material.z+j]=poolSlot(SortId[j]);
}

V VS(uint id : SV_VertexID)
{
    static const float2 corners[6] = {
        float2(-1,-1), float2(1,-1), float2(-1,1),
        float2(1,-1), float2(1,1), float2(-1,1)
    };
    int style = (int)Material.x;
    uint stride = style == MESH ? (Quality.z > 0 ? (uint)Quality.z : 24) : 6;
    uint lane=id/stride;
    uint slot=Launch.w>0?DrawOrder[(uint)Material.z+lane]:poolSlot(lane);
    Sprite s = Sprites[(uint)Material.z + slot];
    float2 corner = corners[id % 6];
    V v = (V)0;
    v.pos = float4(0,0,-1,1);
    v.color = s.tint;
    v.life = s.life;
    v.cgHead = s.head;
    v.cgVelocity = s.velocity.xyz;
    v.uv = corner;
    if (s.head.w <= 0 || s.tint.a <= 0) return v;
    if (style == SCREEN)
    {
        v.pos = float4(corner,0,1);
        return v;
    }
    if (style == MESH)
    {
        // Rotating octahedron. Submit 8 faces and discard rear faces in the PS
        // so a translucent crystal stays single-layered.
        static const float3 rim[4] = {
            float3(1,0,0),float3(0,0,1),float3(-1,0,0),float3(0,0,-1)
        };
        uint face = id % 24 / 3;
        uint side = face % 4;
        float3 pole = float3(0, face < 4 ? 1.55 : -1.55, 0);
        float3 a = rim[(side + (face < 4 ? 1 : 0)) % 4];
        float3 b = rim[(side + (face < 4 ? 0 : 1)) % 4];
        float3 local = id%3 == 0 ? pole : id%3 == 1 ? a : b;
        if (Quality.z > 0)
        {
            uint index = id % stride;
            uint first = index - index % 3;
            pole = MeshVertices[first].xyz;
            a = MeshVertices[first+1].xyz;
            b = MeshVertices[first+2].xyz;
            local = MeshVertices[index].xyz;
            v.uv = float2(local.x,-local.y);
        }
        else v.uv = float2(id%3 == 0 ? 0 : id%3 == 1 ? -1 : 1, -local.y / 1.55);
        float angle = s.life.x*Quality.w + s.life.w;
        float sn,cs; sincos(angle,sn,cs);
        float2x2 spin = float2x2(cs,-sn,sn,cs);
        float3 n = normalize(cross(a-pole,b-pole));
        n.xz = mul(spin,n.xz);
        local.xz = mul(spin,local.xz);
        v.color.rgb *= .46 + .92*saturate(dot(n,normalize(float3(-.5,.7,.45))));
        v.pos = mul(float4(s.head.xyz+local*s.head.w,1),VP);
        return v;
    }
    if (style == SHOCKWAVE || style == DECAL)
    {
        if(style == DECAL)
        {
            float sn,cs; sincos(Quality.w*s.life.x,sn,cs);
            corner = mul(float2x2(cs,-sn,sn,cs),corner);
        }
        float3 position = s.head.xyz + s.head.w*(corner.x*PlaneX.xyz + corner.y*PlaneZ.xyz);
        v.pos = mul(float4(position,1),VP);
        return v;
    }
    float4 head = mul(float4(s.head.xyz,1),VP);
    float2 pixel = 2*ViewInfo.xy;
    // A ribbon starts with a zero-length segment. Give it exactly the same
    // antialiased end cap and projected width as the following segments.
    if (s.tail.w > 0 || style == RIBBON)
    {
        float4 tail = mul(float4(s.tail.xyz,1),VP);
        if (!ClipHalfSpace(head,tail,head.w-.01,tail.w-.01)) return v;
        if (!ClipHalfSpace(head,tail,head.z,tail.z)) return v;
        if (!ClipHalfSpace(head,tail,head.w-head.z,tail.w-tail.z)) return v;
        float width = abs(DepthInfo.y) > .0001 ? s.head.w*ViewInfo.w/(pixel.y*head.w) : 10*s.head.w*ViewInfo.z;
        head.xyz /= head.w;
        tail.xyz /= tail.w;
        float2 delta = (head.xy-tail.xy)/pixel;
        float span = length(delta);
        float2 axis = span > 1e-4 ? delta/span : float2(1,0);
        float radius = .5*max(1,width);
        float jitter = style == LIGHTNING ? min(24,span*.16) : 0;
        float bound = radius*max(1,Detail.x)+.5;
        v.uv = corner * float2(bound,bound+jitter);
        v.uv.x += corner.x > 0 ? span : 0;
        float2 offset = axis*v.uv.x + float2(-axis.y,axis.x)*v.uv.y;
        v.pos = float4(tail.xy + offset*pixel, saturate(head.z), 1);
        v.segment = float4(span, radius, saturate(tail.z), saturate(head.z));
        return v;
    }
    if (head.w <= .01 || head.z < 0 || head.z > head.w) return v;
    float size = style == LEGACY ? s.head.w*ViewInfo.z : s.head.w*ViewInfo.w/(pixel.y*head.w);
    if (style == SPARK && Material.w == 0) size *= 2;
    v.pos = head;
    v.pos.xy += corner*max(.5,size)*pixel*head.w;
    return v;
}

float hash(float2 n)
{
    float3 h = frac(float3(n.xyx)*float3(.1031,.1030,.0973));
    h += dot(h, h.yzx+33.33);
    return frac((h.x+h.y)*h.z);
}
float viewZ(float depth)
{
    float d = depth * DepthInfo.y - DepthInfo.x;
    return abs((DepthInfo.z-depth*DepthInfo.w)/(abs(d)<1e-7 ? 1e-7 : d));
}

// CG_GRAPH_PROGRAM
float4 PS(V i, bool front : SV_IsFrontFace, out float4 reactiveCoverage : SV_Target1) : SV_Target0
{
    int style = (int)Material.x;
    if (style == MESH && Quality.z == 0 && !front) discard;
    float depth = i.pos.z;
    float coverage = 1;
    float3 color = i.color.rgb;
    float2 uv = i.uv;
    if (i.segment.y > 0)
    {
        float along = clamp(uv.x,0,i.segment.x);
        float t = along/max(.0001,i.segment.x);
        float off = uv.y;
        if (style == LIGHTNING)
        {
            float2 cell = float2(floor(t*9), floor(i.life.x*17)+i.life.w*37);
            float jitter = lerp(hash(cell),hash(cell+float2(1,0)),frac(t*9))*2-1;
            off -= jitter*min(24,i.segment.x*.16)*sin(t*3.14159265);
            color += .56*saturate(1-abs(off)/max(.6,i.segment.y*.5));
        }
        float d = length(float2(uv.x-along,off));
        float radius = i.segment.y*lerp(Detail.x,1,t);
        coverage = saturate(radius+.5-d);
        if (style == BEAM)
        {
            float r = saturate(d/max(1,radius));
            coverage *= 1-smoothstep(.15,1,r);
            color += .85*(1-smoothstep(.02,.42,r));
        }
        depth = i.segment.x > 1e-4 ? lerp(i.segment.z,i.segment.w,t) : min(i.segment.z,i.segment.w);
        float u = (Detail.y == 1 && Detail.z == 0) ? t : frac(t*Detail.y+Clock.x*Detail.z);
        uv = float2(u*2-1,off/max(.01,radius));
    }
    else if (style == SCREEN)
    {
        if (Material.w == 0)
            coverage = smoothstep(.14,1,length(uv))*(.55+.35*cos(6*i.life.x));
    }
    else if ((Material.w < .5 && style != MESH) || style == VOLUME || style == FLUID)
    {
        float d = length(uv);
        float aa = max(fwidth(d),.001);
        coverage = saturate((1-d)/aa);
        if (style == VOLUME)
        {
            // Integrate along the chord of a unit sphere in local space.
            // Step length scales with the sample count to conserve extinction.
            float h = sqrt(saturate(1-d*d));
            int steps = 4+4*(int)Quality.y;
            float step = 2*h/steps;
            float tau = 0;
            [loop] for(int j=0;j<steps;j++)
            {
                float3 p = float3(uv,(j+.5)*step-h);
                float3 q = p*5 + float3(i.life.w, i.life.x, i.life.x*.45);
                float noise = .5 + .34*sin(q.x+sin(q.y))*sin(q.z+cos(q.x))+.16*cos(q.y*2+q.z);
                tau += saturate(1-dot(p,p))*noise*step;
            }
            coverage *= 1-exp(-tau*Detail.w);
            color *= (.9-.3*uv.y)*exp(-.4*tau);
        }
        else if (style == FLUID)
        {
            float3 n = float3(uv,sqrt(saturate(1-d*d)));
            float spec = pow(saturate(dot(n,normalize(float3(-.4,.55,1)))),36);
            color = color*(.5+.5*n.z)+.6*spec+.32*pow(1-n.z,3);
            coverage *= 1-exp(-2*n.z*Detail.w);
        }
        else if (style == GLOW || style == SMOKE)
        {
            float halo = (1-smoothstep(.04,1,d));
            coverage *= style == GLOW ? saturate(.55*halo + .8*(1-smoothstep(.03,.43,d))) : halo;
        }
        else if (style == SPARK)
        {
            float2 arms = (1-smoothstep(0,aa*1.2,abs(uv))) * saturate(1-abs(uv.yx)*float2(1.3,2));
            coverage *= saturate(max(arms.x,arms.y)+.52*(1-smoothstep(0,1,d)));
        }
        else if (style == DECAL || style == SHOCKWAVE)
        {
            float rim = 1-smoothstep(.008,.008+aa,min(abs(d-.96),abs(d-.82)));
            coverage = saturate(rim+.32*(1-smoothstep(.012,.1,abs(d-.94))));
            if (style == DECAL)
            {
                float angle = atan2(uv.y,uv.x+.000001);
                float tick = abs(frac(angle*3.819719+.5)-.5);
                float tri = abs(frac(angle*.477465+.5)-.5)*2.094395;
                float star = min(abs(d*cos(tri)-.393),abs(d*cos(1.047198-tri)-.393));
                coverage = max(coverage,1-smoothstep(.007,.007+aa,star));
                if (d>.84 && d<.95 && tick<.06) coverage = 1;
            }
        }
        else if (style == DISSOLVE)
        {
            float2 cell = round(uv*14);
            float density = hash(cell)*.46+(.5-cell.y/28)*.54;
            if (abs(cell.x)+abs(cell.y)>14 || density<i.life.y) discard;
            coverage = 1;
            if (density-i.life.y < .08) color = float3(1,.96,.85);
        }
        else if (style == DISTORTION)
        {
            float2 offset = uv*(1-d)*(.5+.5*sin(18*d-7*i.life.x))*36;
            float2 screen = (i.pos.xy+offset)*ViewInfo.xy;
            color = Background.SampleLevel(ClampLinear,screen,0).rgb;
            coverage *= 1-smoothstep(.7,1,d);
        }
    }
    float scene = SceneDepth.Load(int3(i.pos.xy,0));
    if (depth > scene + 1e-5) discard;
    if (style != SCREEN && Material.y > 0 && scene < .999999)
        coverage *= saturate(abs(viewZ(scene)-viewZ(depth))/Material.y);
    if (Material.w > .5)
    {
        float2 tile = float2(fmod(i.life.z,Atlas.x),floor(i.life.z/Atlas.x));
        float2 pad = min(Atlas.zw,.5/Atlas.xy);
        float2 tex = (tile + saturate(uv*.5+.5))/Atlas.xy;
        tex = clamp(tex,tile/Atlas.xy+pad,(tile+1)/Atlas.xy-pad);
        #ifdef CG_PARTICLE_GRAPH
        float4 sampleColor = CgShadeParticle(i,tex,scene,depth);
        #else
        float4 sampleColor = Image.SampleLevel(ClampLinear,tex,0);
        #endif
        color *= sampleColor.rgb;
        coverage *= sampleColor.a;
    }
    float alpha = saturate(i.color.a * coverage);
    // The optional R8 MRT tracks visible particles after atlas, soft depth
    // and lifetime fades, including fast streaks with no geometric velocity.
    reactiveCoverage = saturate(alpha).xxxx;
    if (Quality.x > .5) return alpha > .001 ? float4(.035,.11,.22,1) : 0;
    return float4(color * alpha, alpha);
}
