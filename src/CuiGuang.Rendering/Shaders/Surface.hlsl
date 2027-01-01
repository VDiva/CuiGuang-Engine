// Procedural models. Model IDs mirror SurfaceModel and retain the original
// serialized mesh kind values. Slot data is resolved before batching on the CPU.
static const float MODEL_STANDARD = 0;
static const float MODEL_WATER = 1;
static const float MODEL_FOLIAGE = 4;
static const float MODEL_LAMP = 6;
static const float MODEL_DISTANT = 7;
static const float MODEL_SPARKS = 17;
bool surfaceIsWater() { return Material.w == MODEL_WATER; }

Texture2DArray<float4> WaterInteraction : register(t16);
Texture2DArray<float2> NearShore : register(t18);

float gridEdge(float2 cell)
{
    float2 edge=min(cell,255-cell);
    return min(edge.x,edge.y);
}

// xy = bottom and barrier losses, z = coverage of surveyed bed. Both
// displacement and surf use the same crossfade at a cascade boundary.
float3 coastAt(float2 p)
{
    if (Contact.w<=0) return 0;
    float2 cell=(p-Contact.xy)/max(.0001,Contact.z);
    float nearWeight=OuterContact.z>0 ? smoothstep(8,24,gridEdge(cell)) : smoothstep(.5,12,gridEdge(cell));
    float3 coast=0;
    if (Transmission.z>.5 && nearWeight>0)
        coast=nearWeight*float3(NearShore.SampleLevel(PostSampler,float3((cell+.5)/256,0),0),1);
    [branch] if (OuterContact.w>0 && nearWeight<1)
    {
        float2 outer=(p-OuterContact.xy)/OuterContact.z;
        float weight=(1-nearWeight)*smoothstep(8,24,gridEdge(outer));
        coast+=weight*float3(NearShore.SampleLevel(PostSampler,float3((outer+.5)/256,1),0),1);
    }
    return coast;
}

float2 coastalLoss(float2 p)
{
    return coastAt(p).xy*saturate(Contact.w);
}

// An oblique camera ray can reach the side of a reef several metres
// behind a crest. Recover vertical depth from the bottom attenuation
// (see WaterPatch.UpdateCoast) before classifying shallow breakers.
float surfDepth(float3 p, float gap)
{
    if (Swell.z<=0) return gap;
    float3 coast=coastAt(p.xz);
    float loss=coast.x/max(.0001,coast.z);
    float depth=-log(max(.0001,loss))*clamp(1.2*Swell.z,.06,1.25);
    return lerp(gap,max(0,depth+p.y-Transmission.x),coast.z*saturate(Contact.w));
}

// World-anchored height, persistent foam and outward wall vector. The last
// metre fades to the undisturbed waves instead of clamping the texture.
float4 contactAt(float2 p)
{
    float2 cell = (p-Contact.xy)/max(.0001,Contact.z);
    float blend = OuterContact.z>0 ? smoothstep(8,24,gridEdge(cell)) : smoothstep(.5,9,gridEdge(cell));
    float4 result=0;
    if (blend>0) result=WaterInteraction.SampleLevel(PostSampler,float3((cell+.5)/256,0),0)*blend;
    [branch] if (OuterContact.z>0 && blend<1)
    {
        float2 outer=(p-OuterContact.xy)/OuterContact.z;
        result+=WaterInteraction.SampleLevel(PostSampler,float3((outer+.5)/256,1),0)
            *((1-blend)*smoothstep(8,24,gridEdge(outer)));
    }
    return result;
}

// Redistribute the grid around the eye in local metres. Keep the outermost
// vertices exactly on the four edges even when the camera is outside the sea.
float oceanCoordinates(inout Vertex v, float4x4 world)
{
    float2 axisX = world[0].xz, axisZ = world[2].xz;
    float2 size = max(float2(length(axisX),length(axisZ)),.0001);
    float2 eye = CameraTime.xz - world[3].xz;
    float2 focus = clamp(float2(dot(eye,axisX),dot(eye,axisZ))/size,-size*.49,size*.49);
    float2 side = sign(v.Position.xz);
    float2 reach = size*.5-side*focus;
    float2 t = abs(v.Position.xz)*2;
    float2 a = min(1,2.6*Swell.w/max(reach,.0001));
    float2 u = a*t / max(1-t+a*t,1e-8);
    v.Position.xz = (focus+side*reach*u)/size;
    v.UV = v.Position.xz+.5;
    float2 width=1-t+a*t;
    float2 spacing=reach*a*Transmission.y/max(width*width,1e-8);
    return max(spacing.x,spacing.y);
}

// Four Gerstner components at a time in the heading/right basis. Filter
// unresolved detail before accumulating both displacement and derivatives.
void oceanBands(float2 p, float seconds, float spacing, float4 along, float4 across,
                float4 ratio, float4 weight, float4 phase, inout float3 surface,
                inout float2 offset, inout float3 jacobian)
{
    const float orbit = .64;
    float wavelength = max(2,Swell.w);
    float4 k = (6.2831853/wavelength)*ratio;
    float4 a = Swell.z*weight*(1-smoothstep(.13,.44,(spacing/wavelength)*ratio));
    float4 theta = k*(p.x*along+p.y*across)+(phase-sqrt(9.81*k)*seconds);
    float4 s,c;
    sincos(theta,s,c);
    float4 h = a*s, u = a*c;
    offset += orbit*float2(dot(u,along),dot(u,across));
    surface += float3(dot(a,s),dot(u*k,along),dot(u*k,across));
    jacobian -= orbit*float3(dot(h*k,along*along),dot(h*k,along*across),dot(h*k,across*across));
}

// Keep directions, frequency ratios, weights and phases in sync with
// WaterFlow.Volume. pos is the undisplaced world XZ of a particle.
float3 oceanWave(float2 pos, float seconds, float spacing, out float2 horizontal, out float compression)
{
    float2 d = Swell.xy, side = float2(d.y,-d.x);
    float2 p = float2(dot(pos,d),dot(pos,side));
    float3 surface = 0, j = float3(1,0,1);
    float2 offset = 0;
    oceanBands(p,seconds,spacing,float4(1,.92050,.97030,.79864),float4(0,-.39073,.24192,.60182),
        float4(1,.81,1.37,1.73),float4(.37,.14,.14,.13),float4(0,-1.2,1.35,1.7),surface,offset,j);
    oceanBands(p,seconds,spacing,float4(.73135,.96126,.60182,.40674),float4(-.68200,-.27564,.79864,-.91355),
        float4(2.20,2.87,3.56,4.83),float4(.08,.065,.045,.03),float4(2.65,4.1,5.15,3.6),surface,offset,j);
    horizontal = d*offset.x+side*offset.y;
    // Convert derivatives to the displaced world position using J^(-T).
    float area=j.x*j.z-j.y*j.y;
    float2 grad = (j.zx*surface.yz-j.y*surface.zy)/area;
    // A converging patch traps air before it reaches its highest point.
    // Use the same area change for white water and detached spray.
    compression=saturate((1-area)*2.35);
    return float3(surface.x,d*grad.x+side*grad.y);
}

// Reconstruct a short ballistic flight from the wave height at launch.
// The emission lattice stays fixed to the world as the camera crosses cells.
Drop VSSpray(uint id : SV_VertexID)
{
    Drop o = (Drop)0;
    uint index = id/6, corner = id%6;
    float2 cell = float2(index%160,index/160)-80 + floor(CameraTime.xz*5);
    float2 source = (cell+float2(hash(cell+82),hash(cell+13)))*.2;
    float2 delta = source-CameraTime.xz;
    float fade = 1-smoothstep(10,15,length(delta));
    float2 x = World[0].xz, z = World[2].xz, local = source-World[3].xz;
    if (fade<=0 || abs(dot(local,x))>.5*dot(x,x) || abs(dot(local,z))>.5*dot(z,z))
    {
        o.Position = float4(2,2,2,1);
        return o;
    }
    float rand = hash(cell+6.44);
    float4 hit=0;
    [branch] if (Contact.w>0) hit=contactAt(source);
    float splash = saturate((hit.y-.23)*1.56*Contact.w)*(Swell.z>0 ? RenderFlags.w : 1);
    float lift = max(saturate(Swell.z*2.2),splash);
    float life = (.20+.31*rand)*lift;
    float u = frac(CameraTime.w/max(.01,life)+hash(cell+1.55));
    float age = u*life;
    float3 wave = 0;
    float2 excursion=0;
    float compression=0;
    if(Swell.z>0)
    {
        wave=oceanWave(source,CameraTime.w-age,0,excursion,compression);
        float2 loss=coastalLoss(source+excursion);
        float attenuation=(1-loss.x)*(1-loss.y);
        wave*=attenuation;
        compression*=attenuation;
        excursion*=attenuation;
    }
    float crest = lerp(wave.x/max(.001,Swell.z),compression,.54) - .46*dot(wave.yz,Swell.xy);
    float energy = smoothstep(.43,.80,crest+.11*Weather.z)*RenderFlags.w*saturate(18*Swell.z/max(2,Swell.w));
    energy = max(energy,splash);
    float spread = hash(cell-84.3)-.5;
    float2 drift = Swell.xy*(.7+rand*1.27) + float2(Swell.y,-Swell.x)*spread;
    drift = lerp(drift,hit.zw*(1.2+.9*rand)+spread,splash);
    float3 world;
    world.xz = source+excursion+age*drift;
    world.y = Transmission.x+wave.x+hit.x*Contact.w+4.905*age*(life-age);
    float4 clipPos = mul(float4(world,1),ViewProjection);
    float2 quad = float2(corner==0 || corner==3 || corner==5 ? -1 : 1,
                         corner==0 || corner==1 || corner==3 ? -1 : 1);
    float size = hash(cell+54.81);
    float radius = (.007+.024*size*size)*saturate(lift*1.36);
    clipPos.xy += quad*float2(1/Flags.w,1.2)*radius;
    o.Position = clipPos;
    o.Offset = quad;
    o.Alpha = fade*energy*(1-u*u)*smoothstep(0,.14,u)*Grain.z*Tint.a;
    return o;
}

SceneOutput PSSpray(Drop d)
{
    SceneOutput o;
    float light = (.25*Sky.w+.75*SunIntensity.w)*(1-.21*Weather.x-.32*Weather.z+.5*Atmosphere.y);
    o.Color = float4(float3(.87,.95,1)*light, d.Alpha*(1-smoothstep(.02,1,dot(d.Offset,d.Offset))));
    o.Mask = 0;
    return o;
}

// Matches WaterPatch.Spray. Project velocity through the same camera as
// the water so the thin strands follow their ballistic arcs in screen space.
struct ImpactDrop
{
    float3 position; float radius;
    float3 velocity; float age;
    float kind, life, seed, opacity;
};
StructuredBuffer<ImpactDrop> Breakers : register(t17);
struct SurfPoint
{
    float4 Position : SV_POSITION;
    float2 Offset : TEXCOORD0;
    nointerpolation float4 Style : TEXCOORD1;
};
SurfPoint VSImpact(uint id : SV_VertexID)
{
    ImpactDrop d=Breakers[id/6];
    SurfPoint o;
    float4 p=mul(float4(d.position,1),ViewProjection);
    float4 turn=mul(float4(d.velocity,0),ViewProjection);
    float2 track=(turn.xy-p.xy*(turn.w/max(.01,p.w)))*float2(Flags.w,1);
    float2 axis=normalize(track+float2(.00001,.00001));
    float2 side=float2(axis.y,-axis.x);
    uint corner=id%6;
    float2 q=float2(corner==0||corner==3||corner==5 ? -1 : 1,
                    corner==0||corner==1||corner==3 ? -1 : 1);
    float scale=length(float3(ViewProjection[0].y,ViewProjection[1].y,ViewProjection[2].y));
    float sheet=saturate(1-d.age*2.35);
    float radius=d.radius*scale;
    float tail=min(.015*length(track),radius*2.8);
    float alpha=d.opacity*Tint.w*smoothstep(0,.04,d.age);
    if(d.kind==2)
    {
        radius*=.64+1.8*d.age;
        alpha*=.148*pow(saturate(1-d.age/d.life),1.42);
        tail*=.26;
    }
    else if(d.kind==1)
    {
        radius*=.05+.96*sheet;
        tail*=.22+2.45*sheet;
        alpha*=.29+.32*sheet;
    }
    else
    {
        alpha*=.76;
        tail*=.58;
    }
    float minRadius=p.w*WaterMirror.w*1.55;
    alpha*=saturate(radius/max(minRadius,.00001));
    radius=max(radius,minRadius);
    p.xy+=(q.x*radius*side+q.y*(radius+tail)*axis)*float2(1/Flags.w,1);
    o.Position=p;
    o.Offset=q;
    o.Style=float4(d.kind,d.seed,d.age,alpha);
    return o;
}

SceneOutput PSImpact(SurfPoint d)
{
    float2 uv=d.Offset;
    float r2=dot(uv,uv);
    float mask=1-smoothstep(.18,1,r2);
    float variation=d.Style.y;
    [branch] if(d.Style.x>.5)
    {
        float2 u=uv*float2(3.7,2.6)+d.Style.y*93.6+float2(0,d.Style.z*1.2);
        float ridges=fbm(u);
        float holes=noise(3.7*u+.94*ridges);
        variation=lerp(ridges,holes,.35);
        float mass=1-r2+1.1*(variation-.52);
        mask=d.Style.x>1.5 ? mask*(.18+variation) :
            smoothstep(.02,.5,mass)*smoothstep(.28,.59,variation);
    }
    float light=(.30*Sky.w+.70*SunIntensity.w)*(1-.21*Weather.x-.33*Weather.z+.50*Atmosphere.y);
    float3 col=lerp(float3(.29,.48,.58),float3(1.06,1.14,1.19),variation)*light;
    col*=d.Style.x>1.5 ? 1 : .79+.28*saturate(d.Style.z*5);
    SceneOutput o;
    o.Color=float4(col,mask*d.Style.w);
    o.Mask=0;
    return o;
}

float3 framePosition(Vertex v)
{
#ifdef CG_STUDIO
    if(Material.w == MODEL_SPARKS)
    {
        float t=frac(v.UV.x+CameraTime.w*1.58);
        v.Position.y+=4*t*(1-t)*v.UV.y;
        v.Position.x-=t*.41;
        v.Position.z+=sign(v.Position.z)*t*.12;
    }
#endif
    return v.Position;
}

// Water reuses the local position interpolator for distances across and
// along the current, and half-width. UVTransform only affects material maps.
float3 surfaceCoordinates(Vertex v, float4x4 world)
{
    [branch] if (!surfaceIsWater() || Grain.w == 0) return v.Position;
    float2 scale = float2(length(world[0].xyz), length(world[2].xyz));
    if (Grain.w < 0) return float3(v.Position.xz * scale, .5*scale.x);
    float width = Grain.w * scale.x;
    return float3((v.UV.x-.5)*width, v.UV.y*scale.y, .5*width);
}

float3 waterLight(float3 p, float3 v, float vis, float3 color, float3 r, float fres, float ripple)
{
    float3 base = lerp(float3(.008,.227,.282), color*.57,.38);
    float separation = length(r.xz-SunIntensity.xz);
    float3 reflection = lerp(float3(.116,.37,.419),float3(1,.61,.24),exp2(-4.8*separation));
    float3 sky = SceneFlags.x>0 ? environment(r,.13)*Sky.z : reflection;
    sky=cloudReflection(sky,p,r);
    if (SceneFlags.x<=0) reflection=sky;
    float bright = exp2(-21*separation);
    float glint = exp2(-49*length(r-SunIntensity.xyz));
    float3 col = lerp(base, reflection, fres * .87 + .12);
    col *= (.91 + vis*.09) * (1 + ripple*4.8);
    col = lerp(col,float3(.081,.34,.376), saturate(v.y)*.17);
    col += float3(1,.565,.146) * (glint*6+bright*fres*.52) * vis;
    [branch] if (SceneFlags.x > 0)
        col = lerp(col, sky, .18+.73*fres);
    return col * (.34+.66*SunIntensity.w);
}

float3 lake(float3 p, float3 v, float vis, float3 color)
{
    float t = CameraTime.w * .29;
    float2 uv = p.xz * float2(.91,7.32);
    float2 footprint = fwidth(uv);
    float detail = 1 - smoothstep(.4,4,footprint.y);
    float wave = noise(uv*.56 + float2(t,t*.44));
    float fine = noise(uv * 2.85 + float2(-t, t*1.17));
    float ripple = (wave-.5)*.18 + (fine-.5)*.16*detail;
    float3 r = reflect(-v, normalize(float3(ripple*.38,1,ripple)));
    float fres = .04 + .96 * pow5(1-saturate(v.y + ripple));
    return waterLight(p,v,vis,color,r,fres,ripple);
}

Texture2D<float4> FlowReflection : register(t15);

// The local axes rotate with a rectangular volume and follow the UVs at river bends.
// Recover their directions from the Jacobian, including mirrored objects.
float2 flowGradient(float2 p, float2 uv, float2 slope)
{
    float2 dx = ddx(uv), dy = ddy(uv);
    float2 across = ddx(p)*dy.y - ddy(p)*dx.y;
    float2 along = ddy(p)*dx.x - ddx(p)*dy.x;
    across *= rsqrt(max(1e-20,dot(across,across)));
    along *= rsqrt(max(1e-20,dot(along,along)));
    return (slope.x*across + slope.y*along) * sign(dx.x*dy.y-dx.y*dy.x);
}

// At the bank and at intersecting hulls the water column approaches zero.
// Reconstruct from the unmodified depth, before perturbing the colour lookup.
float waterColumn(float2 uv, float z, float level)
{
    float4 world = mul(float4(uv*float2(2,-2)+float2(-1,1),z,1),InverseViewProjection);
    return z >= .999999 ? 100 : level - world.y / max(1e-7,world.w);
}

// The shallow bed defines the shape of the surf, even around a curved shore.
// Reject flat floors, cliffs and discontinuities in the opaque depth buffer.
float breakingFoam(float2 pos, float gap, float travel, float wash)
{
    float2 dx = ddx(pos), dy = ddy(pos);
    float det = abs(dx.x*dy.y - dx.y*dy.x);
    float slope = length(dx*ddy(gap) - dy*ddx(gap)) / max(det,1e-9);
    float shoal = smoothstep(.012,.06,slope)*(1-smoothstep(.23,.62,slope))
                * (1-smoothstep(.32,.83,gap));
    float width = fwidth(gap)*1.8;
    [branch] if (shoal <= 0 || width > .35) return 0;
    float2 beach = pos + float2(.04,-.07)*travel;
    float curl = fbm(beach*.84 + wash*.14);
    float froth = noise(beach*10.3 + curl*2.7);
    float surge = noise(beach*.24 + curl*.3);
    float phase = gap*(3.62-.8*gap) + travel*.53 + .36*curl + .055*froth + .84*surge;
    float d = frac(phase+.5)-.5;
    float front = 1-smoothstep(.003,.009+width+.032*froth,abs(d));
    float trail = smoothstep(-.025,.06,d)*(1-smoothstep(.1,.48,d));
    float bubbles = .56*froth+.44*wash;
    float foam = front*smoothstep(.29,.62,.46*curl+.54*froth)
               + trail*smoothstep(.44,.78,bubbles)*.48;
    return shoal * foam * (1-smoothstep(.03,.24,width)) * (.44+.56*surge);
}

float2 rainRipples(float2 p, float t)
{
    float2 cell = floor(p);
    float rnd = hash(cell);
    float2 delta = frac(p)-.5 + (float2(rnd,hash(cell+29))-.5)*.18;
    float age = frac(t*1.75+rnd*7.1);
    float radius = length(delta);
    float x = (radius-.4*age)*21;
    return delta/max(.01,radius)*x*exp2(-x*x*1.4)*(1-age);
}

// Steep whitecaps break first on the forward face. A wider, torn wake
// lingers behind them, advecting with the swell rather than the river current.
float whitecaps(float3 p, float2 normalXZ, float depth, float footprint, float compression)
{
    float height = (p.y-Transmission.x)/max(.001,Swell.z);
    float steepness = saturate(19*Swell.z/Swell.w);
    float shoal = 1-smoothstep(.15,.45+1.8*Swell.z,depth);
    float facing = dot(normalXZ,Swell.xy);
    float2 drift = Swell.xy*(sqrt(1.5613*Swell.w)*CameraTime.w);
    float2 q = p.xz-drift*.75;
    float curl = fbm(q*1.23 + .14*CameraTime.w);
    float boil = noise(q*6.1+curl*2.4);
    float fine = noise((p.xz-.49*drift)*23.5+boil*1.89);
    float froth = .42*curl+.34*boil+.24*fine;
    float fade = 1-smoothstep(.17,.82,footprint);
    float cap = lerp(height,compression,.54)+.38*facing + (froth-.5)*.64 + .07*Weather.z;
    float lip = smoothstep(.51,.79,cap + .19*shoal);
    float wake = smoothstep(.22,.64,height-.58*facing+shoal*.26);
    // Foam breaks into threads around the perimeter of each receding pool.
    float strand = 1-smoothstep(.007,.036,abs(.48-.5*boil-.32*curl-.18*fine));
    float lace = smoothstep(.47,.69,froth) + strand*.56;
    float edge = (1-smoothstep(.012,.06+Swell.z*.12,depth))*smoothstep(.33,.66,froth);
    float broken = lip*(.12+.88*lace) + .19*wake*lace + edge*.62;
    return min(.94,broken)*RenderFlags.w*steepness*fade;
}

float3 flowingWater(float3 p, float3 v, float vis, float3 tint, float3 uvw, float2 pixel, float compression, inout float3 n)
{
    float2 screen = pixel*WaterMirror.zw;
    float distanceToBank = max(0,uvw.z-abs(uvw.x));
    float footprint = length(fwidth(uvw.xy));
    float detail = 1 - smoothstep(.035,.21,footprint);
    float travel = CameraTime.w*Grain.x;
    float2 uv = uvw.xy - float2(0,travel);
    float4 hit=0;
    float2 induced=0;
    [branch] if (Contact.w>0)
    {
        hit = contactAt(p.xz);
        float2 dx=float2(Contact.z,0);
        float2 dz=dx.yx;
        induced = float2(contactAt(p.xz-dx).x-contactAt(p.xz+dx).x,
                         contactAt(p.xz-dz).x-contactAt(p.xz+dz).x) * (.5*Contact.w/Contact.z);
        // Bend current streamlines around the upstream face. Work in the
        // ribbon's UV frame so this also follows a curving bank.
        float2 along=flowGradient(p.xz,uvw.xy,float2(0,1));
        float2 across=flowGradient(p.xz,uvw.xy,float2(1,0));
        float2 wall = float2(dot(across,hit.zw),dot(along,hit.zw));
        float block = saturate(length(wall)*abs(Grain.x)*Contact.w);
        uv += float2(-wall.x,wall.y)*(.59*block);
    }
    float drift = noise(uv*float2(.98,.62))-.5;
    float2 q = uv + float2(.26,.46)*drift;
    float swell = noise(q*float2(1.3,2.4)+12.7)-.5;
    float wave = noise(q*float2(3.8,5.6)+.68*swell)-.5;
    float small = noise(q*float2(7,13)-wave+float2(.04,.052)*travel)-.5;

    // Superpose slopes of wind waves with different headings, attenuating
    // each band independently when a pixel spans more than half a wavelength.
    float3 phase = q.x*float3(-5,24,-54)+q.y*float3(16,31,43)
                 + float3(swell*3,wave*4,small*3) + travel*float3(.7,-1.1,1.45);
    float3 waves = sin(phase)*(1-smoothstep(1.8,4.4,fwidth(phase)));
    float2 slope = float2(.075*swell+.068*wave, .096*wave-.052*drift)
                 * (1-smoothstep(.14,.68,footprint));
    // Long swells remain visible beyond the range of the capillary ripples.
    float crest = noise(uv*float2(.32,1.04)+drift)-.5;
    slope += float2(.041*drift,.062*crest)*(1-smoothstep(.5,2.7,footprint));
    slope += float2(-.006,.019)*waves.x + float2(.016,.021)*waves.y
           + float2(-.019,.015)*waves.z + detail*float2(.064,.097)*small;
    float2 slopeXZ = n.xz;
    float2 offset = flowGradient(p.xz,uvw.xy,slope*Grain.y*(1+.47*Weather.x+.4*Weather.z));
    offset += induced*rsqrt(1+10*dot(induced,induced));
    // Cel water follows the large wave normals. Fine capillary normals
    // would make the reflection bands flicker as they cross a pixel.
    if (PipelineStyle.z > .5)
        offset *= .34;
    else if (Swell.z > 0)
    {
        // Capillary waves travel across the swell even in a zero current.
        // Band-limit them at grazing angles to avoid a flickering horizon.
        float2 chop = float2(dot(p.xz,Swell.xy),dot(p.xz,Swell.yx*float2(1,-1)));
        float2 wind = chop*float2(15,8) + float2(-2.8,.65)*CameraTime.w + 1.4*wave;
        float2 grain = float2(noise(wind),noise(wind.yx*1.73-2.3*wave))-.5;
        float2 microWaves = chop.x*float2(83,56)+chop.y*float2(36,-98)+
                            float2(-28,-32)*CameraTime.w+grain*4.3;
        grain += .17*sin(microWaves)*(1-smoothstep(1.8,4.2,fwidth(microWaves)));
        offset += (grain.x*Swell.xy+grain.y*Swell.yx*float2(1,-1))*(.31*Grain.y*detail);
    }
    [branch] if (Weather.x > 0 && detail > 0)
        offset += .16*Weather.x*detail*rainRipples(p.xz*2.6,CameraTime.w);
    n = normalize(n + float3(offset.x,0,offset.y));
    float3 r = reflect(-v,n);
    if (Swell.z > 0) offset += slopeXZ*.26;
    float2 distortion = mul(float4(offset.x,0,offset.y,0),ViewProjection).xy * float2(.5,-.5);

    // Transmitted light is rapidly absorbed in the red channel. Wide colour
    // changes come from depth and lighting, not pixel-sized noise.
    float sun = SunIntensity.w;
    float lit = .35*Sky.w + .65*sun*vis;
    float3 deep = float3(.003,.018,.033) + tint * float3(.34,.31,.31);
    float3 shoal = float3(.017,.14,.11) + tint * float3(.67,.82,.65);
    float gap = 100;
    float3 bed = 0;
    float opticalGap = gap;
    bool refractScene = RenderFlags.x > .5 && CameraTime.w >= -5 && Lens.z < .5;
    [branch] if (refractScene)
    {
        gap = max(0,waterColumn(screen,PostDepth.Load(int3(pixel,0)),p.y));
        float2 shifted = saturate(screen - distortion * (.20*smoothstep(0,.65,gap)));
        // Reject the entire bilinear footprint if even the nearest of the
        // four colour taps could come from a foreground rock or boat.
        float4 taps = PostDepth.GatherRed(PostSampler,shifted);
        float nearZ = min(min(taps.x,taps.y),min(taps.z,taps.w));
        float2 bedUV = waterColumn(shifted,nearZ,p.y) > .002 ? shifted : screen;
        // Colour and absorption must follow the same ray. Only shoreline
        // foam needs the original gap directly below the visible pixel.
        opticalGap=gap;
        if (Swell.z>0)
            opticalGap=max(0,waterColumn(bedUV,PostDepth.SampleLevel(PostSampler,bedUV,0),p.y));
        bed = PostColor.SampleLevel(PostSampler,bedUV,0).rgb;
    }
    // WorldBuilder ribbons skim the height field. Use their cross-section for
    // the optical depth while keeping the measured gap for contact effects.
    float channel = 1 - exp2(-1.75*distanceToBank);
    float depth = min(opticalGap,.14+1.95*channel);
    if (Grain.w > 0) depth = max(depth,channel*1.36*smoothstep(.01,.055,gap));
    float3 dye = lerp(shoal,deep,1-exp2(-2.2*depth));
    float3 transmit = exp2(-float3(3.45,1.55,1.26)*depth/max(Swell.z>0 ? .22 : .48,v.y));
    transmit *= opticalGap < 90 ? .97 : 0;
    float3 water = lerp(dye*lit,bed,transmit);
    water *= 1 + Grain.y*(.34*swell+.15*wave);
    if (Swell.z > 0)
    {
        float ridge = saturate(.32+.86*(p.y-Transmission.x)/Swell.z);
        float scatter = ridge*ridge*(.46+.54*saturate(dot(-v,SunIntensity.xyz)));
        water = water*float3(.61,.96,1.12) + float3(.003,.166,.139)*scatter*lit;
    }

    // Reflect scenery over the sky. The mirrored texture is premultiplied,
    // with zero alpha wherever the mirror camera could see the sky.
    float facing = saturate(dot(v,n));
    float fresnel = pow5(1-facing);
    float horizon = pow(1-saturate(r.y),3);
    float3 sky = lerp(float3(.12,.24,.38),float3(.74,.84,.89),horizon)*Sky.z*(.22+.78*sun);
    if (Background.w > .5) sky = Background.rgb;
    else if (SceneFlags.x > 0) sky = environment(r,Material.x)*Sky.z;
    else if ((PipelineStyle.x > .5 || PipelineStyle.z > .5) && WaterMirror.y == 0)
    {
        // Match the procedural sky in linear space when there is no
        // mirror pass to occlude its bright horizon along the shore.
        sky = lerp(float3(.09,.21,.34),fromSRGB(horizonTint(r)),horizon)
            * Sky.z*saturate(.20+.80*sun);
    }
    if (Background.w < .5) sky = weatherSky(sky,r);
    float4 mirror = 0;
    float planeError = abs((Swell.z > 0 ? Transmission.x : p.y)-WaterMirror.x);
    [branch] if (WaterMirror.y > 0 && planeError < .4)
    {
        // Project the change in reflected direction. At grazing angles a
        // forward-facing wave stretches the reflection vertically on screen.
        float4 turn = mul(float4(r-float3(-v.x,v.y,-v.z),0),ViewProjection);
        float2 delta = turn.xy - (screen*float2(2,-2)+float2(-1,1))*turn.w;
        float2 reflectedUV = screen + delta * float2(.12,-.14);
        if (Swell.z > 0)
        {
            float2 shift=delta*float2(.084,-.079);
            reflectedUV = screen+shift*rsqrt(1+dot(shift,shift)*76);
        }
        float2 blur = Grain.y * (WaterMirror.zw*2 + float2(.002,.008));
        mirror = FlowReflection.SampleLevel(PostSampler,reflectedUV,0)*.5;
        mirror += FlowReflection.SampleLevel(PostSampler,reflectedUV+blur,0)*.25;
        mirror += FlowReflection.SampleLevel(PostSampler,reflectedUV-blur,0)*.25;
        mirror *= 1-smoothstep(.025,.40,planeError);
    }
    [branch] if (mirror.a<1 && Transmission.w>0)
        sky=cloudReflection(sky,p,r);
    float3 reflected = sky*(1-mirror.a)+mirror.rgb;
    float reflectivity = lerp(.092+.18*mirror.a,1,saturate(fresnel+.18*(1-facing)));
    if (Swell.z>0) reflectivity=lerp(.035+.085*mirror.a,1,fresnel);
    [branch] if (PipelineStyle.x > .5 && WaterMirror.y == 0 && Swell.z > 0)
    {
        // With only an environment map, rays tilted into a neighbouring
        // wave still sample the full sky. Approximate crest masking over
        // the swell's slope range and fade it out for unresolved waves.
        float slopeRange = max(.02,6.283185*Swell.z/Swell.w);
        float blocked = 1-smoothstep(-slopeRange,slopeRange,r.y);
        reflectivity *= 1-.74*blocked*(1-smoothstep(.2,1.2,footprint));
    }
    [branch] if (PipelineStyle.z > .5)
    {
        // Soft steps keep the swell legible while leaving the refracted
        // riverbed and the artist's reflection strength intact.
        float bands = .08 + .24*smoothstep(.16,.27,reflectivity)
                          + .31*smoothstep(.41,.54,reflectivity)
                          + .30*smoothstep(.71,.86,reflectivity);
        reflectivity = lerp(reflectivity,bands,.76);
    }
    float3 col = lerp(water,reflected,reflectivity*saturate(Transmission.w));
    float shine = saturate(dot(r,SunIntensity.xyz));
    col += SunColor.rgb*(sun*vis*(1-mirror.a))*(.035*pow(shine,48)+1.22*pow(shine,2100));

    // Thin, broken filaments touch the shore. Leave open water clear.
    float lace = noise(q*float2(17,5)+swell*1.6);
    float shore = distanceToBank + .12*wave + .14*swell;
    float foam = (1-smoothstep(.01,.11,shore))*smoothstep(.21,.72,lace+wave*.4);
    foam += (1-smoothstep(.003,.021,gap))*smoothstep(.18,.89,lace)*.72;
    foam *= detail;
    [branch] if (Grain.w < 0 && Grain.z > 0)
    {
        float column=surfDepth(p,gap);
        foam += breakingFoam(p.xz,column,travel,lace);
        if (Swell.z>0) foam=max(.73*foam,whitecaps(p,slopeXZ,column,footprint,compression));
    }
    [branch] if (Contact.w>0)
    {
        float energy = saturate(hit.y*Contact.w);
        float2 advected = p.xz+hit.zw*.22 + float2(.12,-.05)*CameraTime.w;
        float eddy = fbm(advected*3.4+wave*.4);
        float bubbles = noise(advected*20.1+eddy*3.6);
        float fizz = noise(advected*56.3+bubbles*2.1);
        float density = .46*eddy+.34*bubbles+.2*fizz;
        float web = 1-smoothstep(.009,.063,abs(.46-density));
        float froth = .09+.51*web+.83*smoothstep(.44,.69,density);
        foam = max(foam,saturate(energy*1.68)*froth);
        col += float3(.019,.115,.119)*saturate(hit.x*7*Contact.w)*lit;
    }
    float3 white = float3(.84,.94,1)*lit;
    white *= (1-.23*Weather.x-.39*Weather.z-.21*Weather.w+.15*Atmosphere.y) * (1-.25*saturate(-slopeXZ.x*3));
    float coverage = saturate(foam*Grain.z);
    if (PipelineStyle.z > .5)
        coverage = lerp(coverage,smoothstep(.12,.48,coverage),.68);
    return lerp(col,white,coverage);
}

float3 lanterns(float3 p, float3 n, float3 eye, float rough, float3 base)
{
    float3 result = 0;
    [unroll] for (int i=0; i<6; ++i)
    {
        float radius = Lights[i].w * 1.48;
        float3 delta = Lights[i].xyz - p;
        float d2 = dot(delta,delta);
        [branch] if (d2 < radius*radius)
        {
            float3 l = delta * rsqrt(d2 + .0001);
            float atten = 1 - d2 / (radius*radius);
            atten = atten * atten / (.33 + d2);
            float3 warm = Lights[i].w > 1.95 ? float3(.7,.156,.036) : float3(2.35,.981,.235);
            float spec = pow(saturate(dot(n,normalize(eye+l))), 80-66*rough);
            result += warm * atten * (base*(.04+.94*saturate(dot(n,l)))+.062*spec);
        }
    }
    return result;
}

float3 surfaceWater(float3 p, float3 v, float vis, float3 base, float3 uvw, float2 pixel, float compression, inout float3 n)
{
    [branch] if (Grain.w != 0) return flowingWater(p,v,vis,base,uvw,pixel,compression,n);
#ifdef CG_STILL
    return stillWater(p,v,vis);
#else
    return lake(p,v,vis,base);
#endif
}

void surfaceDetail(float3 q, float3 p, float3 v, inout float3 n, inout float3 base, inout float rough)
{
    // Detail follows local coordinates as the mesh moves.
    [branch] if (Grain.z > 0)
    {
        float2 uv = q.xz + q.y * float2(.658,-.713);
        float variation = fbm(uv*Grain.xy) - .5;
        float fleck = noise(uv*45.8) - .5;
        base *= 1 + variation * Grain.z + fleck * Grain.w;
        rough = clamp(rough + variation*.19, .11, 1);
    }
#ifdef CG_STILL
    stillSurface(p,Material.w,n,v,base,rough);
#endif
#ifdef CG_STUDIO
    workshopSurface(p,Material.w,n,base,rough);
#endif
}

float3 surfaceLighting(float3 color, float3 base, float3 n, float3 v, float3 l, float3 p, float rough, float vis,
                       float kind, float3 transmission)
{
    if (any(transmission > 0))
    {
        // Thin foliage transmits warm backlight at sunset.
        float forward = saturate(dot(-v,l));
        float canopy = smoothstep(1.5,5.5,p.y);
        color += base * transmission * (forward*forward + .13) *
                 (.17 + .83*vis) * SunIntensity.w * (.34+.94*canopy);
        color += pow5(1 - saturate(dot(n,v))) * vis * float3(.225,.097,.013);
    }
#ifdef CG_MOON
    if (kind == MODEL_FOLIAGE) color *= float3(.25,.58,1.04);
#endif
    if (kind != MODEL_LAMP) color += lanterns(p,n,v,rough,base);
    else color += base * base * float3(1,.38,.06) * .7;
    return color;
}

float3 surfaceAtmosphere(float3 color, float3 base, float3 p, float3 v, float3 l, float kind, float emission, float flow)
{
    bool water = kind == MODEL_WATER;
    float distanceToEye = length(CameraTime.xyz-p);
    float fog = 1 - exp2(-max(0, distanceToEye-6) * (water ? .014 : .0045) * Fog.w);
    float towardSun = saturate(dot(-v,l));
    float3 air = lerp(float3(.25,.523,.61),float3(1.25,.74,.34),pow5(towardSun));
    bool preview = CameraTime.w < -5;
    if (!preview)
        color = lerp(color, air * fromSRGB(saturate(Fog.rgb)) * (.19+.81*SunIntensity.w), water ? saturate(.028*Fog.w) : fog);
#ifdef CG_MOON
    if (kind == MODEL_STANDARD && emission > .3 && emission < .5) color += base*float3(.13,.32,.53);
#endif
#ifdef CG_STUDIO
    color += float3(.0035,.0016,.0008);
#else
    color += float3(.001,.003,.007);
#endif
    if (kind == MODEL_DISTANT && !preview)
    {
        float3 slate = lerp(float3(.136,.318,.377), float3(.545,.567,.538),
                            saturate(.76 - p.y*.16));
        float3 distant = fromSRGB(lerp(slate,horizonTint(-v),.27)) * saturate(.20+.80*SunIntensity.w);
        color = lerp(color, distant, .76);
    }
    if (water && !preview && (flow == 0 || (SceneFlags.x == 0 && Background.w < .5)))
        color = lerp(color, fromSRGB(horizonTint(-v)) * saturate(.20+.80*SunIntensity.w),
                     flow == 0 ? smoothstep(21,70,distanceToEye) : smoothstep(55,190,distanceToEye)*.58);
#ifdef CG_MOON
    if (kind == MODEL_DISTANT) color = lerp(color*float3(.32,.57,.97),fromSRGB(float3(.08,.18,.26)),.24);
    if (water) color = lerp(color,fromSRGB(float3(.055,.139,.20)),smoothstep(26,70,distanceToEye));
#endif
    return color;
}

float surfaceReflection(float rough, float metal)
{
    if (Grade.w <= 0 || Lens.z >= .5) return 0;
    if (surfaceIsWater() && Grain.w != 0) return 0; // The depth buffer here describes the riverbed.
#ifdef CG_STILL
    if (surfaceIsWater()) return 0; // The planar pass already contains the scenery.
#endif
    return Transmission.w >= 0 ? Transmission.w : (1-rough)*(.12+.88*metal);
}
