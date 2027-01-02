// CuiGuang • D3D11 forward and deferred passes. Positions are right handed, Y-up.
// CPU colors are sRGB. Light accumulation and BRDF evaluation are linear.
struct LocalLight
{
    float4 PositionRange;
    float4 RadianceInner;
    float4 AxisOuter;
    float4 Shadow;       // one-based first slice, shadow texel size
    float4 Filter;       // solid + transparent channels, signed fog strength, inverse cookie rotation/scale
};
cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProjection;
    row_major float4x4 InverseViewProjection;
    row_major float4x4 LightViewProjection;
    float4 CameraTime;   // eye.xyz, seconds
    float4 SunIntensity; // unit vector towards sun, radiance scale
    float4 Flags;        // shadow texel size, shadows, grid, aspect ratio
    float4 Lights[6];    // emissive centers and influence radii
    row_major float4x4 FarLightViewProjection;
    float4 EyeAxis;      // camera backward.xyz, orthographic
    float4 SceneFlags;   // panorama mip levels, local lights, outline, far-shadow texel
    float4 Sky;          // sin yaw, cos yaw, sky gain, ambient gain
    float4 Fog;          // tint, density
    float4 Effects;      // linear exposure, bloom, SSAO, vignette
    float4 Grade;        // saturation, contrast, temperature, screen reflection strength
    float4 Lens;         // focus distance, blur radius, wireframe, HDR panorama
    float4 SunColor;     // linear sun color rgb, diffuse bounce strength
    LocalLight LocalLights[64];
    row_major float4x4 LocalShadows[12];
    float4 Background;   // linear RGB, solid background enabled
    float4 WaterMirror;  // plane Y, pass (negative mirror, 0 off, positive main, |2| includes fog), inverse viewport size
    float4 Weather;      // rain, snow, thunderstorm, fog
    float4 Atmosphere;   // signed wind, lightning flash, cloud cover, daylight
    float4 TileScale;
    uint4 TileLights[72];
    float4 PipelineStyle; // x: lightweight shadows, y: filmic, z: cel shading, w: cel wave depth
    float4 ViewMode;      // x: SceneViewMode, y: external background, z: ink radius, w: specular AA
    float4 MaterialOptions; // compact G-buffer, albedo mip bias, High60 (2: occlude in lighting), GI phase
    float4 Shot; // rain film, authored wetness, focus preview, reflection diagnostics
};
cbuffer ObjectData : register(b1)
{
    row_major float4x4 World;
    row_major float4x4 NormalMatrix;
    float4 Tint;
    float4 Material;    // roughness, metallic, emission, surface type
    float4 ObjectFlags; // selected, base color texture, normal strength, ORM texture
    float4 UVTransform;
    float4 RenderFlags; // x: blend, y: alpha cutoff, z: unlit 2D, w: breaking waves
    float4 Grain;        // object-space frequency.xy, color and fleck amplitudes
                         // water: speed, ripples, foam, river width (-1 plane, 0 legacy lake)
                         // tiled 2D: cell size.xy, half a texel.zw
    float4 Transmission; // linear RGB, screen reflection override (-1 uses BRDF)
    float4 Swell;        // water: heading XZ, crest height, wavelength. Solid: wet line, enabled, 0, 0
    float4 Contact;      // first cell in world XZ, cell spacing, response
    float4 OuterContact; // wide grid origin, spacing (zero if inactive), bed map enabled
    float4 BakeOrigin, BakeScale, ProbeAmbient;
    float4 Toon; // material kind, shadow threshold, feather, highlight
    float4 ToonShade, ToonDeepShade; // sRGB multipliers, w: use custom color
    float4 SurfaceMotion; // sin, cos - 1, project world XZ, dissolve threshold
    float4 SurfaceGlow;   // rim strength, exponent, pulse, independent emission map
    float4 CoatParams, ScatterParams, DetailParams, GlassParams, RimParams, DisplayParams, LayerMaps;
    float4 Coating; // receiver mask XOR 1, independent top normal and coverage weights
    float4 UvFlags;
    uint InstanceOffset; // first pose of this draw in the shared write-discard page
};
Texture2D<float4> EmissionMap : register(t28);
// Mirrors ToonMaterialKind. Zero selects the unmodified generic path.
static const float TOON_SKIN = 2, TOON_FACE = 3, TOON_HAIR = 4, TOON_CLOTH = 5, TOON_METAL = 6;
Buffer<float> HeadWeights : register(t27);
Buffer<float2> SecondaryUV : register(t71);
struct Pose
{
    row_major float4x4 World;
    row_major float4x4 Normal;
    float4 Tint;
};
StructuredBuffer<Pose> Instances : register(t11);
Texture2D<float> ShadowMap : register(t0);
SamplerComparisonState ShadowSampler : register(s0);
Texture2D<float4> BaseColorTexture : register(t1);
SamplerState BaseColorSampler : register(s1);
// Opaque scene during water shading, complete scene during post-processing.
Texture2D<float4> PostColor : register(t2);
Texture2D<float> PostDepth : register(t3);
SamplerState PostSampler : register(s2);
Texture2D<float4> NormalMap : register(t4);
Texture2D<float4> PackedORM : register(t5);
Texture2D<float4> Panorama : register(t6);
Texture2D<float> FarShadowMap : register(t7);
Texture2D<float4> NearReflectors : register(t19);
Texture2D<float4> FarReflectors : register(t20);
Texture2DArray<float> LocalShadowMap : register(t14);
Texture2D<float4> LightAtlas : register(t25);
cbuffer LightQuality : register(b5)
{
    float4 ProbeCounts; // sky, automatic probes, reflection boxes, SH volumes
    float4 SkySH[9];
    float4 LightAxes[128]; // local right and up, w is half extent for a rectangular emitter
    float4 ProbeGrid[32];
    float4 ReflectionBoxes[24];
    float4 ProbeVolumes[12];
    float4 VolumeSH[1500]; // 4 volumes x 125 samples x 3 colour channels
    float4 ProbeClearance[1000]; // +XYZ and -XYZ distances to the nearest surface
    float4 BarnDoors[64];
    float4 IesTables[512]; // 4 distributions x 16 azimuths x 32 polar samples
};
float iesAt(uint baseIndex, uint column)
{
    return IesTables[baseIndex+column/4][column&3];
}
// Direction points out of the luminaire, along local -Z at the centre.
float fixtureFilter(uint i, LocalLight lamp, float3 direction)
{
    float z=dot(lamp.AxisOuter.xyz,direction);
    float2 radial=float2(dot(LightAxes[2*i].xyz,direction),dot(LightAxes[2*i+1].xyz,direction));
    float4 doors=BarnDoors[i];
    float result=1;
    if (doors.z>0)
    {
        if (z<=0) return 0;
        float2 weight=saturate((doors.xy-abs(radial)/z)*doors.zw);
        result=weight.x*weight.y;
    }
    uint distribution=((uint)lamp.Shadow.z)>>3;
    [branch] if(distribution>1)
    {
        float polar=acos(clamp(z,-1,1))*(31/3.14159265);
        float phi=atan2(radial.y,abs(radial.x)+abs(radial.y)>0 ? radial.x : 1)*(16/6.2831853)+16;
        uint k=min(30,(uint)polar);
        uint first=(distribution-2)*128;
        uint row=first+8*((uint)phi&15), next=first+8*(((uint)phi+1)&15);
        result*=lerp(lerp(iesAt(row,k),iesAt(row,k+1),polar-k),
                     lerp(iesAt(next,k),iesAt(next,k+1),polar-k),frac(phi));
    }
    return result;
}
Texture2DArray<float4> SpecularAtlas : register(t40);
Texture2D<float2> EnvironmentBRDF : register(t41);
Texture2D<float4> LightCookie0 : register(t42);
Texture2D<float4> LightCookie1 : register(t43);
Texture2D<float4> LightCookie2 : register(t44);
Texture2D<float4> LightCookie3 : register(t45);
SamplerState ProbeSampler : register(s5);

struct Vertex
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float4 Color : COLOR;
    float2 UV : TEXCOORD0;
};
struct Surface
{
    float4 Position : SV_POSITION;
    float3 WorldPos : TEXCOORD0;
    float3 Normal : TEXCOORD1;
    float4 Color : COLOR;
    float3 LocalPos : TEXCOORD2;
    float2 UV : TEXCOORD3;
    float Compression : TEXCOORD4;
    float FaceWeight : TEXCOORD5;
    float2 UV2 : TEXCOORD6;
    float WaterClip : SV_ClipDistance0;
};
struct SceneOutput
{
    float4 Color : SV_TARGET0;
    float4 Mask : SV_TARGET1; // selection, SSR, hair coverage, face coverage
};
struct SkyVertex
{
    float4 Position : SV_POSITION;
    float3 Ray : TEXCOORD0;
};

float3 fromSRGB(float3 c)
{
    return c * (c * (c * .305306 + .682171) + .012523);
}

float3 environment(float3 direction, float roughness)
{
    float2 horizontal = float2(Sky.y*direction.x - Sky.x*direction.z,Sky.x*direction.x + Sky.y*direction.z);
    float2 uv = float2(.5 + (atan2(horizontal.x,-horizontal.y) * .15915494),
                       acos(clamp(direction.y,-1,1)) * .31830989);
    uv.y = clamp(uv.y,.0005,.9995);
    return Panorama.SampleLevel(BaseColorSampler,uv,roughness * max(0,SceneFlags.x-2)).rgb;
}

float3 skyDirection(float3 d)
{
    return float3(Sky.y*d.x-Sky.x*d.z, d.y, Sky.x*d.x+Sky.y*d.z);
}

float3 skyIrradiance(float3 d)
{
    return max(0, SkySH[0].rgb + SkySH[1].rgb*d.x + SkySH[2].rgb*d.y + SkySH[3].rgb*d.z +
        SkySH[4].rgb*(d.x*d.y) + SkySH[5].rgb*(d.y*d.z) + SkySH[6].rgb*(d.z*d.x) +
        SkySH[7].rgb*(d.x*d.x-d.y*d.y) + SkySH[8].rgb*(3*d.z*d.z-1));
}

float3 prefiltered(float3 d, float rough, uint layer)
{
    float2 uv = float2(.5+atan2(d.x,-d.z)*.15915494, acos(clamp(d.y,-1,1))*.31830989);
    return SpecularAtlas.SampleLevel(ProbeSampler,float3(uv,layer),rough*5).rgb;
}

float regionWeight(float3 delta, float4 halfSize, float gain)
{
    float3 edge = halfSize.xyz-abs(delta);
    return gain*smoothstep(0,halfSize.w,min(edge.x,min(edge.y,edge.z)));
}

// At equal priority all overlapping boxes blend continuously. The residual weight
// passes to lower-priority regions and then the global environment.
float localEnvironment(float3 p, float3 n, float3 r, float rough, inout float3 ambient, inout float3 env)
{
    [branch] if (ProbeCounts.y>0)
    {
        float3 a=0, e=0;
        float total=0;
        [loop] for (uint i=0;i<(uint)ProbeCounts.y;i++)
        {
            float3 delta=p-ProbeGrid[2*i].xyz;
            float w=rcp(.04+dot(delta,delta));
            w*=w;
            a+=ProbeGrid[2*i+1].rgb*w;
            e+=prefiltered(r,rough,1+i)*w;
            total+=w;
        }
        ambient=lerp(ambient,a/max(total,1e-20),ProbeGrid[0].w);
        env=lerp(env,e/max(total,1e-20),ProbeGrid[0].w);
    }
    float3 sum=0;
    float weights=0, priority=0, remaining=1;
    float3 layers=0;
    [loop] for (uint j=0;j<(uint)ProbeCounts.z;j++)
    {
        float4 center=ReflectionBoxes[3*j], extents=ReflectionBoxes[3*j+1];
        float2 options=ReflectionBoxes[3*j+2].xy;
        float3 delta=p-center.xyz;
        float w=regionWeight(delta,extents,center.w);
        if (w<=0) continue;
        if (weights>0 && priority!=options.y)
        {
            layers+=remaining*sum/max(1,weights);
            remaining*=1-saturate(weights);
            if (remaining<=0) break;
            weights=0; sum=0;
        }
        priority=options.y;
        float3 ray=r;
        if (options.x>0)
        {
            float3 t=(extents.xyz-delta*sign(r))/max(abs(r),.000001);
            ray=normalize(delta+r*min(t.x,min(t.y,t.z)));
        }
        sum+=prefiltered(ray,rough,17+j)*w;
        weights+=w;
    }
    env=layers+remaining*(sum/max(1,weights)+(1-saturate(weights))*env);
    float coverage=1-remaining*(1-saturate(weights));
    sum=0; weights=0; remaining=1; layers=0;
    [loop] for (uint k=0;k<(uint)ProbeCounts.w;k++)
    {
        float4 center=ProbeVolumes[3*k], extents=ProbeVolumes[3*k+1];
        float2 params=ProbeVolumes[3*k+2].xy;
        float3 delta=p-center.xyz;
        float w=regionWeight(delta,extents,center.w);
        if (w<=0) continue;
        if (weights>0 && priority!=params.y)
        {
            layers+=remaining*sum/max(1,weights);
            remaining*=1-saturate(weights);
            if (remaining<=0) break;
            weights=0; sum=0;
        }
        priority=params.y;
        uint grid=(uint)params.x;
        float3 at=saturate(.5+.5*delta/extents.xyz)*(grid-1);
        uint3 cell=min((uint3)at,grid-2);
        float3 blend=at-cell;
        float3 light=0;
        float accepted=0;
        float bias=ProbeVolumes[3*k+2].z;
        [loop] for (uint corner=0;corner<8;corner++)
        {
            uint3 offset=(corner>>uint3(0,1,2))&1;
            uint3 ijk=cell+offset;
            float3 factor=lerp(1-blend,blend,offset);
            uint sampleIndex=125*k+ijk.x+grid*(ijk.y+grid*ijk.z);
            uint index=3*sampleIndex;
            float weight=factor.x*factor.y*factor.z;
            [branch] if(bias>0)
            {
                float3 distanceToPoint=(at-ijk)*(2*extents.xyz/(grid-1));
                float3 limit=lerp(ProbeClearance[2*sampleIndex+1].xyz,ProbeClearance[2*sampleIndex].xyz,step(0,distanceToPoint));
                float3 excess=abs(distanceToPoint)-limit;
                weight*=saturate(1-max(excess.x,max(excess.y,excess.z))/max(bias,.0001));
            }
            accepted+=weight;
            float4 basis=float4(n,1);
            light+=float3(dot(basis,VolumeSH[index]),dot(basis,VolumeSH[index+1]),
                dot(basis,VolumeSH[index+2]))*weight;
        }
        if (bias>0)
        {
            light/=max(.0001,accepted);
            w*=saturate(accepted*8);
        }
        sum+=max(0,light)*w;
        weights+=w;
    }
    ambient=layers+remaining*(sum/max(1,weights)+(1-saturate(weights))*ambient);
    return coverage;
}

float3 display(float3 c)
{
    // Soft highlight shoulder with a long linear interval for saturated pigments.
    c = max(c, 0);
    float3 excess = max(c - .58, 0);
    c = min(c, .58) + excess / (1 + excess * 2.381);
    return max(1.055 * pow(saturate(c), 1 / 2.4) - .055, 0);
}

float hash(float2 p)
{
    float3 q = frac(p.xyx * float3(.1031,.1030,.0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float noise(float2 p)
{
    float2 i = floor(p), t = frac(p);
    t = t * t * (3 - 2 * t);
    return lerp(lerp(hash(i), hash(i + float2(1,0)), t.x),
                lerp(hash(i + float2(0,1)), hash(i + 1), t.x), t.y);
}

float fbm(float2 p)
{
    return .57 * noise(p) + .28 * noise(p * 2.13 - 5.6) + .15 * noise(p * 4.71 + 1.8);
}

// Overlay a meter grid in world space. fwidth keeps distant lines from aliasing.
float3 grid(float3 c, float2 p)
{
    float2 w = max(fwidth(p), .0001);
    float2 d = abs(frac(p - .5) - .5) / w;
    float mask = (1 - smoothstep(.12, 1, min(d.x,d.y))) *
                 (1 - smoothstep(.07, .47, max(w.x,w.y)));
    float3 ink = lerp(float3(.81,.91,1), float3(.25,.65,1), 1 - step(w.x, abs(p.x)));
    ink = lerp(ink, float3(1,.28,.15), 1 - step(w.y, abs(p.y)));
    return lerp(c, fromSRGB(ink), mask * .45);
}

SkyVertex VSSky(uint id : SV_VertexID)
{
    SkyVertex o;
    float2 corner = float2((id << 1) & 2, id & 2);
    o.Position = float4(corner * 2 - 1, 1, 1);
    float4 world = mul(float4(o.Position.xy, .5, 1), InverseViewProjection);
    o.Ray = world.xyz - CameraTime.xyz * world.w;
    return o;
}

// Angular height profiles rather than background textures: contiguous at 360 degrees
// and invariant under camera translation. Higher octaves sculpt the broken ridge line.
float ridge(float2 p)
{
    float mass = noise(p);
    return mass * mass * .66 + .21 * noise(p * 2.6) + .09 * noise(p * 7.8)
         + .032 * noise(p * 22) + .018 * hash(floor(p * 54));
}

float3 horizonTint(float3 r)
{
    return lerp(float3(.62,.754,.774),float3(1,.844,.558),
        exp2(-4.15*length(r-SunIntensity.xyz)));
}

// CG_RENDER_QUALITY

float3 sunset(float3 r)
{
    float2 d = r.xz * rsqrt(max(dot(r.xz,r.xz), .0001));
    float y = r.y;
    float3 sun = SunIntensity.xyz;
    float dist = length(r - sun);
    float aa = max(fwidth(y)*.68,.0011);
    float3 glow = float3(.19,.13,.036) * exp2(-33 * dist);
    // Below this band the horizon blend is opaque and h0 hides the disc.
    [branch] if (y <= -.023 && y + aa <= .018)
        return saturate(horizonTint(r) + glow);
    float horizon = smoothstep(.015, .55, y);
    float3 sky = lerp(float3(1,.744,.51), float3(.44,.665,.77), horizon);
    sky = lerp(sky, float3(.135,.307,.497), smoothstep(.45,1,y));
    sky += float3(.06,.108,.108) * exp2(-7 * dist);

    // Long streaks of stratified cloud between gold and cool blue.
    [branch] if (y > .02 && AirProfile.w==0)
    {
        float2 uv = r.xz / max(y + .22,.15) * float2(1.8,4.1);
        uv.x += CameraTime.w * .005;
        uv.y += .21 * noise(uv * .85);
        float vapor = fbm(uv);
        float wisps = fbm(uv * float2(1.93,3.8));
        float field = vapor * .75 + wisps * .25;
        float3 cloud = lerp(float3(1,.864,.694), float3(.82,.561,.501),
                            smoothstep(.43, .7, field));
        sky = lerp(sky, cloud, smoothstep(.39,.68,field) * .86 * smoothstep(.02,.15,y));
    }
    sky += float3(.19,.086,.053) * exp2(-3.8 * dist);
    sky = lerp(sky, float3(1,.953,.702), exp2(-8.5 * dist));

    // ridge() is bounded by the sum of its weights (1.01). Test the
    // direction-dependent upper bound, retaining the AA and both mist bands.
    float side = smoothstep(.045,.62,length(d - float2(.076,-.997)));
    const float maxRidge = 1.011;
    float minY = y - aa;
    [branch] if (y >= .16 && minY > .018 + (.036 + side * .47) * maxRidge)
    {
        sky = lerp(sky, float3(1,.998,.866), 1-smoothstep(.034-aa,.034+aa,dist));
        return saturate(sky + glow);
    }

    // Share a valley near the opening in the courtyard but vary peak silhouettes,
    // hue and fog independently at each distance.
    float2 bend = d + .018 * float2(noise(d * 26 + 11),noise(d * 14 - 22));
    float skyMist = exp2(-7 * dist);
    float3 haze = lerp(float3(.88,.757,.634), float3(1,.853,.608), skyMist);
    float h0 = .018 + (.036 + side * .47) * ridge(bend * 7.4 + 61.5);
    float h1 = .014, h2 = .006, h3 = -.021;
    [branch] if (minY <= h1 + (.019 + side * .40) * maxRidge)
        h1 += (.019 + side * .40) * ridge(bend * 5.3 - 20.4);
    [branch] if (minY <= h2 + (.024 + side * .289) * maxRidge)
        h2 += (.024 + side * .289) * ridge(bend * 6.1 + 87.3);
    [branch] if (minY <= h3 + (.009 + side * .176) * maxRidge)
        h3 += (.009 + side * .176) * ridge(bend * 4.4 - 9.6);
    float cliff = fbm(bend * 67 + float2(y * 22, y * 38)) - .5;
    float3 farColor = lerp(float3(.617,.555,.597) + cliff*.104, haze, .32+.54*skyMist);
    float3 midColor = lerp(float3(.34,.46,.539) + cliff*.179, haze, .28+.60*skyMist);
    float3 nearColor = lerp(float3(.161,.339,.409) + cliff*.155, haze, .2+.58*skyMist);
    float3 edgeColor = lerp(float3(.072,.22,.244) + cliff*.085,haze,.13+.46*skyMist);
    sky = lerp(sky, farColor, smoothstep(-aa,aa,h0-y));
    sky = lerp(sky, midColor, smoothstep(-aa,aa,h1-y));
    float mist = noise(float2(d.x * 8, y * 49 + d.y)) * .2;
    sky = lerp(sky, haze, (mist + .38) * (1-smoothstep(.01,.16,y)));
    sky = lerp(sky, nearColor, smoothstep(-aa,aa,h2-y));
    sky = lerp(sky, haze, (mist + .2) * (1-smoothstep(.02,.12,y)));
    sky = lerp(sky, edgeColor, smoothstep(-aa,aa,h3-y));
    sky = lerp(sky, horizonTint(r), smoothstep(-.061,.023,-y));
    float sunShape = (1-smoothstep(.034-aa,.034+aa,dist)) * smoothstep(-aa,aa,y-h0);
    sky = lerp(sky, float3(1,.998,.866), sunShape);
    sky += glow;
    return saturate(sky);
}

float3 encodeSRGB(float3 c)
{
    return lerp(12.92*c,1.055*pow(c,1/2.4)-.055,step(.0031308,c));
}

// CG_STILL_FUNCTIONS
float3 toneMap(float3 c)
{
#if defined(CG_STILL) || defined(CG_STUDIO)
    return stillFilm(c);
#else
    [branch] if (PipelineStyle.y > .5)
    {
        // Filmic shoulder for bright specular highlights in the HDR scene buffer.
        float3 x = max(c,0)*.72;
        // Separate dark material values while keeping true black. Ease a
        // little of the original hue back into bright, saturated reflections.
        float3 toe = lerp(.112,.03,smoothstep(0,.12,x));
        float3 linearColor = saturate((x*(2.51*x+toe))/(x*(2.43*x+.59)+.14));
        float peak = max(x.r,max(x.g,x.b));
        float mapped = max(linearColor.r,max(linearColor.g,linearColor.b));
        linearColor = lerp(linearColor,x*(mapped/max(peak,1e-5)),.16*smoothstep(.55,2.2,peak));
        return encodeSRGB(linearColor);
    }
    [branch] if (PipelineStyle.z > .5)
    {
        // Compress the brightest channel and scale the other two with it.
        // Independent shoulders turn warm painted highlights chalk white.
        c = max(c,0);
        float peak = max(c.r,max(c.g,c.b));
        float excess = max(peak-.72,0);
        float mapped = min(peak,.72) + excess/(1+excess/.28);
        c *= mapped/max(peak,1e-6);
        return encodeSRGB(c);
    }
    return display(c);
#endif
}

// CG_WEATHER_FUNCTIONS

SceneOutput PSSky(SkyVertex input)
{
    SceneOutput output;
    output.Mask = 0;
    if (ViewMode.y > .5)
    {
        output.Color = 0;
        return output;
    }
    if (CameraTime.w < -5)
    {
        output.Color = float4(fromSRGB(float3(48,52,58) / 255.0), 1);
        return output;
    }
    float3 r = EyeAxis.w > .5 ? -EyeAxis.xyz : normalize(input.Ray);
    float3 sky;
    [branch] if (ViewMode.x > .5) sky = ViewMode.x > 1.5 ? .18 : .028;
    else if (Background.w > .5) sky = Background.rgb;
    else if (SceneFlags.x > 0) sky = environment(r,0) * Sky.z;
    else
    {
#ifdef CG_STILL
        sky = fromSRGB(photoSky(r)) * Sky.z;
#else
        sky = sunset(r);
        sky = lerp(sky, float3(.07,.148,.21),smoothstep(.05,.45,-r.y));
        sky = fromSRGB(sky) * saturate(.20 + .80*SunIntensity.w) * Sky.z;
#endif
    }
    if (ViewMode.x < .5 && Background.w < .5) sky = weatherSky(sky,r);
    [branch] if (ViewMode.x < .5 && Background.w < .5 && AirProfile.w>0)
        sky=qualitySky(sky,r,input);
    // Front/back orthographic views use the sprite plane. Orthographic
    // input.Ray contains a per-pixel world offset, not a view direction.
    if (Flags.z > .5 && EyeAxis.w > .5 && abs(r.z) > .999)
    {
        float3 origin = CameraTime.xyz + input.Ray;
        sky = grid(sky, origin.xy - r.xy * (origin.z / r.z));
    }
    else if (Flags.z > .5 && r.y < -.0001 && CameraTime.y > 0)
    {
        float3 origin = CameraTime.xyz + (EyeAxis.w > .5 ? input.Ray : 0);
        sky = grid(sky, origin.xz - r.xz * (origin.y / r.y));
    }
    output.Color = float4(max(sky, 0), 1);
    return output;
}

float pow5(float x) { float s=x*x; return s*s*x; }

// CG_SURFACE_FUNCTIONS

struct ShadowVertex
{
    float4 Position : SV_POSITION;
    float2 UV : TEXCOORD0;
    float4 Color : COLOR;
    float3 WorldPos : TEXCOORD1;
};
float2 materialUV(float2 uv, float3 position)
{
    if (SurfaceMotion.z > .5) uv = position.xz;
    float2 delta = uv - .5;
    uv += delta * SurfaceMotion.y + float2(-delta.y, delta.x) * SurfaceMotion.x;
    return uv * UVTransform.xy + UVTransform.zw;
}

float dissolveEdge(float2 uv)
{
    [branch] if (SurfaceMotion.w > 0)
    {
        float threshold = SurfaceMotion.w;
        float d = noise(uv * 17) * .73 + noise(uv * 55) * .27 - threshold;
        clip(d - .00001);
        return 1 - smoothstep(0, .045, d);
    }
    return 0;
}

ShadowVertex shadowVertex(Vertex v, float4x4 world, float4x4 light)
{
    ShadowVertex o;
    float4 p = mul(float4(framePosition(v),1), world);
    o.WorldPos = p.xyz;
    o.Position = mul(p, light);
    o.UV = materialUV(v.UV,p.xyz);
    o.Color = saturate(v.Color);
    o.Color.a = saturate(v.Color.a * Tint.a);
    return o;
}

float shadowThreshold(float2 pixel)
{
    if (RenderFlags.x <= .5) return RenderFlags.y;
    // Bayer coverage is anchored in shadow texels. PCF integrates the
    // transmissive gaps, including in the reflective and volume passes.
    uint2 p = (uint2)pixel;
    uint2 bits = uint2(p.x ^ p.y, p.y);
    uint rank = ((bits.x & 1)<<3) | ((bits.y & 1)<<2) | (bits.x & 2) | ((bits.y & 2)>>1);
    return (rank+.5)/16;
}

void PSShadowMask(ShadowVertex s)
{
    dissolveEdge(s.UV);
    float alpha = ObjectFlags.y > .5 ? BaseColorTexture.Sample(BaseColorSampler,s.UV).a : 1;
    clip(s.Color.a * alpha - shadowThreshold(s.Position.xy));
}

// Reflective shadow maps store the first hit seen from the sun. Use RGB565
// in sqrt space and two bytes for an octahedral normal (4 bytes per texel).
float2 octFold(float2 v)
{
    return (1-abs(v.yx))*float2(v.x >= 0 ? 1 : -1, v.y >= 0 ? 1 : -1);
}

float4 PSReflector(ShadowVertex s) : SV_TARGET
{
    float3 n = cross(ddx(s.WorldPos),ddy(s.WorldPos));
    n *= dot(n,SunIntensity.xyz) < 0 ? -1 : 1;
    n /= max(dot(abs(n),1.0),1e-12);
    float2 oct = n.z < 0 ? octFold(n.xy) : n.xy;
    float4 tex = ObjectFlags.y > .5 ? BaseColorTexture.Sample(BaseColorSampler,s.UV) : 1;
    dissolveEdge(s.UV);
    clip(s.Color.a * tex.a - shadowThreshold(s.Position.xy));
    float metal = saturate(Material.y);
    if (ObjectFlags.w > 0) metal *= PackedORM.Sample(BaseColorSampler,s.UV).b;
    float3 albedo = fromSRGB(s.Color.rgb) * fromSRGB(saturate(Tint.rgb)) * tex.rgb * (1-metal);
    uint3 rgb = (uint3)round(sqrt(saturate(albedo)) * float3(31,63,31));
    uint bits = (rgb.r << 11) | (rgb.g << 5) | rgb.b;
    return float4(float2(bits & 255,bits >> 8)/255,oct*.5+.5);
}

ShadowVertex VSShadow(Vertex v)
{
    return shadowVertex(v,World,LightViewProjection);
}

ShadowVertex VSFarShadow(Vertex v)
{
    return shadowVertex(v,World,FarLightViewProjection);
}

ShadowVertex VSShadowBatch(Vertex v, uint id : SV_InstanceID)
{
    return shadowVertex(v,Instances[InstanceOffset + id].World,LightViewProjection);
}

ShadowVertex VSFarShadowBatch(Vertex v, uint id : SV_InstanceID)
{
    return shadowVertex(v,Instances[InstanceOffset + id].World,FarLightViewProjection);
}

// CG_GRAPH_PROGRAM
Surface vertexSurface(Vertex v, float4x4 world, float4x4 normal, float4 instanceTint, uint vertexId)
{
    Surface o;
    // Skin with no associated skeleton reads zero from the unbound D3D11 SRV.
    o.FaceWeight = Toon.x == TOON_FACE ? 1 : 0;
    [branch] if (Toon.x == TOON_SKIN) o.FaceWeight = HeadWeights[vertexId];
    o.Compression=0;
    float spacing=0;
    [branch] if (Swell.w > 0) spacing=oceanCoordinates(v,world);
    float4 p = mul(float4(framePosition(v),1), world);
    o.Normal = mul(float4(v.Normal,0), normal).xyz;
#ifdef CG_VERTEX_OFFSET
    CgValues graph = CgEvaluate(materialUV(v.UV,p.xyz),p.xyz,normalize(o.Normal),normalize(CameraTime.xyz-p.xyz));
    p.xyz += graph.offsetWS;
#endif
    [branch] if (Swell.w > 0)
    {
        float3 wave = 0;
        if (Swell.z > 0)
        {
            float2 horizontal;
            wave=oceanWave(p.xz,CameraTime.w,spacing,horizontal,o.Compression);
            // Preserve the authored ocean footprint. Only taper the
            // horizontal orbit at the outermost ring of the finite mesh.
            float2 border=(.5-abs(v.Position.xz))*float2(length(world[0].xz),length(world[2].xz));
            float2 loss=coastalLoss(p.xz+horizontal);
            float attenuation=(1-loss.x)*(1-loss.y);
            p.xz+=horizontal*attenuation*smoothstep(0,max(.15,1.5*Swell.z),min(border.x,border.y));
            wave*=attenuation;
            o.Compression*=attenuation;
        }
        [branch] if (Contact.w > 0)
        {
            float4 local = contactAt(p.xz);
            wave.x += local.x*Contact.w;
        }
        p.y += wave.x;
        o.Normal = float3(-wave.y,1,-wave.z);
    }
    o.Position = mul(p, ViewProjection);
    o.WaterClip = WaterMirror.y < 0 ? p.y - WaterMirror.x : 1;
    o.WorldPos = p.xyz;
    o.Color = float4(fromSRGB(saturate(v.Color.rgb)) * fromSRGB(saturate(instanceTint.rgb)), saturate(v.Color.a * instanceTint.a));
    o.LocalPos = surfaceCoordinates(v,world);
    o.UV = materialUV(v.UV,p.xyz);
    o.UV2 = o.UV;
    [branch] if (any(UvFlags>0)) o.UV2=materialUV(SecondaryUV[vertexId],p.xyz);
    return o;
}

Surface VSMain(Vertex v, uint vertexId : SV_VertexID) { return vertexSurface(v,World,NormalMatrix,Tint,vertexId); }
Surface VSBatch(Vertex v, uint id : SV_InstanceID, uint vertexId : SV_VertexID)
{
    id += InstanceOffset;
    return vertexSurface(v,Instances[id].World,Instances[id].Normal,Instances[id].Tint,vertexId);
}

// Immutable per-vertex data and a streamed palette. Separate entry points
// keep the ordinary mesh and instancing paths free of skinning work.
struct Influence { uint4 joints; float4 weights; };
struct Bone { row_major float4x4 transform; };
StructuredBuffer<Influence> Influences : register(t12);
StructuredBuffer<Bone> Palette : register(t13);
Vertex skinVertex(Vertex v, uint id)
{
    Influence inf = Influences[id];
    float4x4 m = Palette[inf.joints.x & 0x7fffffffu].transform * inf.weights.x;
    [unroll] for (int i=1; i<4; i++)
        if (inf.weights[i] > 0) m += Palette[inf.joints[i]].transform * inf.weights[i];
    [branch] if ((inf.joints.x & 0x80000000u) != 0)
    {
        uint count, stride;
        Influences.GetDimensions(count, stride);
        Influence more = Influences[id + count / 2];
        [unroll] for (int j=0; j<4; j++)
            if (more.weights[j] > 0) m += Palette[more.joints[j]].transform * more.weights[j];
    }
    v.Position = mul(float4(v.Position,1),m).xyz;
    // Inverse-transpose up to a uniform scale. Preserve the determinant sign
    // for mirrored or non-uniform bone scaling, as in the CPU implementation.
    float3 a = cross(m[1].xyz,m[2].xyz);
    float3 b = cross(m[2].xyz,m[0].xyz);
    float3 c = cross(m[0].xyz,m[1].xyz);
    float3 n = a*v.Normal.x + b*v.Normal.y + c*v.Normal.z;
    if (dot(n,n) > 1e-16) v.Normal = normalize(n) * (dot(a,m[0].xyz)<0 ? -1 : 1);
    return v;
}
Surface VSSkin(Vertex v, uint id : SV_VertexID)
{
    return vertexSurface(skinVertex(v,id),World,NormalMatrix,Tint,id);
}
ShadowVertex VSSkinShadow(Vertex v, uint id : SV_VertexID)
{
    return VSShadow(skinVertex(v,id));
}
ShadowVertex VSSkinFarShadow(Vertex v, uint id : SV_VertexID)
{
    return VSFarShadow(skinVertex(v,id));
}

float distantVisibility(float3 p, float nl)
{
    float3 q = mul(float4(p,1),FarLightViewProjection).xyz;
    float2 uv = q.xy * float2(.5,-.5) + .5;
    if (any(uv < 0) || any(uv > 1) || q.z < 0 || q.z > 1) return 1;
    float z = q.z - max(.00015,(1-nl)*.00045);
    float2 d = SceneFlags.w * float2(.58,.34);
    [branch] if (SunColor.w > 0)
    {
        z = q.z - max(.000055,(1-nl)*.00024);
        float2 e = float2(-d.y,d.x);
        return .25*(FarShadowMap.SampleCmpLevelZero(ShadowSampler,uv+d,z)
                   +FarShadowMap.SampleCmpLevelZero(ShadowSampler,uv-d,z)
                   +FarShadowMap.SampleCmpLevelZero(ShadowSampler,uv+e,z)
                   +FarShadowMap.SampleCmpLevelZero(ShadowSampler,uv-e,z));
    }
    return .5 * (FarShadowMap.SampleCmpLevelZero(ShadowSampler, uv+d, z)
                + FarShadowMap.SampleCmpLevelZero(ShadowSampler, uv-d, z));
}

float visibility(float3 p, float nl)
{
    if (Flags.y < .5) return 1;
    float4 light = mul(float4(p,1), LightViewProjection);
    float3 pos = light.xyz / light.w;
    float2 uv = pos.xy * float2(.5,-.5) + .5;
    float edge = max(max(abs(pos.x),abs(pos.y)),abs(pos.z*2-1));
    float split = SceneFlags.w > 0 ? max(smoothstep(.81,.99,edge),
        smoothstep(15,21,dot(CameraTime.xyz-p,EyeAxis.xyz))) : 0;
    [branch] if (split >= 1) return distantVisibility(p,nl);
    if (edge > 1) return 1;
    float depth = pos.z - max(.00006, (1-nl)*.0003);
    [branch] if (PipelineStyle.x > .5 || CloudProfile.w >= 1.5)
    {
        // One hardware-filtered comparison instead of the five-tap shadow kernel.
        float nearVis = ShadowMap.SampleCmpLevelZero(ShadowSampler,uv,depth);
        if (split > 0) return lerp(nearVis,distantVisibility(p,nl),split);
        return nearVis;
    }
    // Contact-hardening PCF. Measure blocker separation in the near orthographic
    // depth map, then widen the penumbra only on receivers far from their casters.
    [branch] if (PipelineStyle.y>.5 && CloudProfile.w < .5)
    {
        float separation=0, blockers=0;
        float2 disk=float2(1,0);
        [unroll] for (int k=0;k<6;k++)
        {
            float gap=depth-ShadowMap.SampleLevel(PostSampler,uv+disk*(2.5*Flags.x),0);
            if (gap>.00045) { separation+=gap; blockers+=1; }
            disk=float2(.5*disk.x-.8660254*disk.y,.8660254*disk.x+.5*disk.y);
        }
        float radius=Flags.x*(1+min(3.8,36*separation/max(1,blockers)));
        float filtered=0;
        disk=float2(.96126,.27564);
        [unroll] for (int j=0;j<12;j++)
        {
            float2 offset=disk*radius*sqrt((j+.5)/12);
            filtered+=ShadowMap.SampleCmpLevelZero(ShadowSampler,uv+offset,depth);
            disk=float2(-.73737*disk.x-.67549*disk.y,.67549*disk.x-.73737*disk.y);
        }
        return lerp(filtered/12,split>0 ? distantVisibility(p,nl) : 1,split);
    }
    float2 o = Flags.x * float2(.38, 1.12);
    [branch] if (MaterialOptions.z > .5 && PipelineStyle.y > .5)
    {
        // Estimate caster separation from the centre tap. Limit the radius
        // of the sparse cross so distant shadows do not break into dots.
        float gap = depth - ShadowMap.SampleLevel(PostSampler,uv,0);
        o *= .82 + 1.2*smoothstep(.00045,.058,gap);
    }
    float vis = ShadowMap.SampleCmpLevelZero(ShadowSampler, uv, depth) * 2;
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + o, depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv - o, depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(o.y,-o.x), depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(-o.y,o.x), depth);
    [branch] if (split > 0) return lerp(vis / 6,distantVisibility(p,nl),split);
    return vis / 6;
}

float2 rotateSunTap(float2 d, float2 turn)
{
    return float2(turn.x*d.x-turn.y*d.y,turn.y*d.x+turn.x*d.y);
}

// A non-negative lane selects an MSAA stratum. -1 evaluates one pixel,
// while this path gathers the complete disk for a shared irradiance texel.
static const int SHARED_BOUNCE = -2;

// Gather one diffuse bounce in the sun's orthographic projection. Each
// sample represents a disk sector of *projected* area, which already
// includes the incident cosine. Off-camera surfaces contribute as well.
float3 gatherSun(float3 q, float3 n, float4x4 light, float texel,
                 Texture2D<float> depths, Texture2D<float4> reflectors, int bounceLane)
{
    float3 x = float3(light[0].x,light[1].x,light[2].x);
    float3 y = float3(light[0].y,light[1].y,light[2].y);
    float3 z = float3(light[0].z,light[1].z,light[2].z);
    float2 scale = float2(length(x),-length(y))*.5;
    x /= dot(x,x)*.5;
    y /= dot(y,y)*-.5;
    z /= dot(z,z);
    float2 center = q.xy*float2(.5,-.5)+.5;
    float3 irradiance = 0;
    // A fixed golden-angle spiral in light space stays still as the camera moves.
    // Use the full disk in every mode. Each tap represents 1, 2 or 3 of
    // the original radial sectors, with the same phase in both cascades.
    int count = bounceLane <= SHARED_BOUNCE ? 24 : (CloudProfile.w > 1.5 ? 8 : (CloudProfile.w > .5 ? 12 : 24));
    float sectors = count == 8 ? 3.0 : (count == 12 ? 2.0 : 1.0);
    const float radius = 5;
    float radialStep = (radius/24)*sectors;
    // Lanes below SHARED_BOUNCE visit the even or odd points. As with
    // the four MSAA strata, scale only integrated energy, not radius.
    bool interleaved = bounceLane < SHARED_BOUNCE;
    int first = interleaved ? SHARED_BOUNCE-1-bounceLane : max(0,bounceLane);
    int stride = interleaved ? 2 : (bounceLane < 0 ? 1 : 4);
    const float2 turn = float2(-.737369,.675490);
    const float2 twice = rotateSunTap(turn,turn);
    float2 stepDir = interleaved ? twice : (bounceLane < 0 ? turn : rotateSunTap(twice,twice));
    float2 dir = float2(.8,.6);
    [unroll] for (int j = 0; j < 3; ++j)
        if (j < first) dir = rotateSunTap(dir,turn);
    [loop] for (int i = first; i < count; i += stride)
    {
        float r = (i+.5)*radialStep;
        float2 uv = center + dir * r * scale;
        dir = rotateSunTap(dir,stepDir);
        if (any(uv < 0) || any(uv >= 1)) continue;
        int3 at = int3(uv/texel,0);
        float depth = depths.Load(at);
        if (depth >= 1) continue;
        float2 d = (at.xy+.5)*texel-center;
        float3 delta = x*d.x+y*d.y+z*(depth-q.z);
        float dist2 = max(dot(delta,delta),1e-5);
        float3 wi = delta*rsqrt(dist2);
        // Keep all depth taps, but skip the reflector fetch and normal decode
        // when the receiver cosine or the distance falloff is already zero.
        float receiver = saturate(dot(n,wi)-.025);
        [branch] if (receiver <= 0 || dist2 >= 49) continue;
        float4 data = reflectors.Load(at);
        float2 oct = data.zw*2-1;
        float3 source = float3(oct,1-abs(oct.x)-abs(oct.y));
        if (source.z < 0) source.xy = octFold(source.xy);
        float cosine = receiver*saturate(-dot(normalize(source),wi)-.025);
        uint bits = (uint)round(data.x*255) | ((uint)round(data.y*255) << 8);
        float3 albedo = float3(bits >> 11,(bits >> 5) & 63,bits & 31)/float3(31,63,31);
        // Keep the near-field softening footprint fixed across modes.
        // Scale integrated area only, so fewer samples don't darken the bounce.
        float area = 2*r*radius/24;
        float weight = cosine * area/(dist2+area*.65) * saturate(1-dist2/49);
        irradiance += albedo*albedo*weight;
    }
    return irradiance * (sectors * stride);
}

float3 bouncedSun(float3 p, float3 n, int bounceLane)
{
    float3 q = mul(float4(p,1),LightViewProjection).xyz;
    float edge = max(max(abs(q.x),abs(q.y)),abs(q.z*2-1));
    float blend = smoothstep(.72,.98,edge);
    if (SceneFlags.w > 0) blend = max(blend,smoothstep(15,21,dot(CameraTime.xyz-p,EyeAxis.xyz)));
    float3 result = 0;
    [branch] if (blend < 1)
        result += (1-blend)*gatherSun(q,n,LightViewProjection,Flags.x,ShadowMap,NearReflectors,bounceLane);
    [branch] if (blend > 0 && SceneFlags.w > 0)
    {
        q = mul(float4(p,1),FarLightViewProjection).xyz;
        float fade = 1-smoothstep(.92,1,max(max(abs(q.x),abs(q.y)),abs(q.z*2-1)));
        if (fade > 0) result += blend*fade*gatherSun(q,n,FarLightViewProjection,SceneFlags.w,FarShadowMap,FarReflectors,bounceLane);
    }
    return result*.31831;
}

// GGX normal distribution, correlated Smith masking and Schlick Fresnel.
float3 directBRDF(float3 diffuse, float3 f0, float rough, float3 n, float3 v, float3 l)
{
    float3 h = normalize(v + l);
    float nv=max(dot(n,v),.001), nl=saturate(dot(n,l));
    float nh=saturate(dot(n,h)), vh=saturate(dot(v,h));
    float a = rough*rough, a2 = a*a;
    float denom = (nh*a2 - nh)*nh + 1;
    float D = a2 / max(3.141593 * denom * denom,.000001);
    float SmithV = nl * sqrt(nv*nv * (1-a2)+a2);
    float SmithL = nv * sqrt(nl*nl * (1-a2)+a2);
    float G = .5 / max(SmithV + SmithL,.0001);
    float3 F = f0 + (1-f0) * pow5(1-vh);
    return ((1-F)*diffuse*.31831 + D*G*F) * nl;
}

// Reconstruct tangents from gradients so OBJ/glTF meshes need no extra tangent vertex stream.
float3 tangentToWorld(Surface s, float3 n, float3 map)
{
    float3 dx = ddx(s.WorldPos), dy = ddy(s.WorldPos);
    float2 du = ddx(s.UV), dv = ddy(s.UV);
    float det = du.x * dv.y - dv.x * du.y;
    float3 t = (dx * dv.y - dy * du.y) * sign(det);
    t -= n * dot(t,n);
    if (dot(t,t) < 1e-22) return n;
    t = normalize(t);
    float3 b = cross(n,t);
    b *= sign(dot(b,(dy * du.x - dx * dv.x) * sign(det)));
    return normalize(t*map.x + b*map.y + n*max(map.z,.001));
}

float3 mappedNormal(Surface s, float3 n, float3 liveNormal)
{
    if (UvFlags.x>0) s.UV=s.UV2;
    float3 map = ObjectFlags.z>0 ? NormalMap.Sample(MaterialSampler,s.UV).xyz*2-1 : float3(0,0,1);
    map.xy *= ObjectFlags.z;
#ifdef CG_GRAPH_NORMAL
    map = liveNormal * 2-1;
#endif
    [branch] if (DetailParams.y>0)
    {
        float2 detailUV=s.UV*DetailParams.x;
        float3 detail = (LayerMaps.y>0 ? DetailTexture.Sample(MaterialSampler,detailUV).xyz
            : NormalMap.Sample(MaterialSampler,detailUV).xyz)*2-1;
        map.xy += detail.xy*DetailParams.y;
        map=normalize(map);
    }
    return tangentToWorld(s,n,map);
}

float localVisibility(LocalLight source, float3 p, float3 d, float nl)
{
    uint slice = (uint)source.Shadow.x - 1;
    if (source.AxisOuter.w < -1)
    {
        float3 a = abs(d);
        // d points towards the light. Cube faces use the opposite direction.
        slice += (a.x >= a.y && a.x >= a.z) ? (d.x <= 0 ? 0 : 1) :
                 (a.y >= a.z ? (d.y <= 0 ? 2 : 3) : (d.z <= 0 ? 4 : 5));
    }
    float4 clipPos = mul(float4(p,1),LocalShadows[slice]);
    if (clipPos.w <= 0) return 1;
    float3 q = clipPos.xyz / clipPos.w;
    if (any(abs(q.xy) > 1) || q.z < 0 || q.z > 1) return 1;
    float2 uv = q.xy * float2(.5,-.5) + .5;
    float z = q.z - max(.000035, (1 - nl) * .00025);
    float2 stepUV = float2(.54,.33) * source.Shadow.y;
    [branch] if (PipelineStyle.y>.5 || source.Shadow.w!=0)
    {
        // A perspective depth gap is proportional to 1/blocker - 1/receiver.
        // Gather raw taps before comparison to retain sub-texel blockers.
        // Keep this near plane in sync with ReserveLocalShadows.
        float4 gaps = max(0,z-LocalShadowMap.GatherRed(PostSampler,float3(uv,slice)));
        float nPlane = min(.05,source.PositionRange.w*.01);
        float cone = max(0,source.AxisOuter.w);
        float projection = source.AxisOuter.w < -1 ? 1 : cone*rsqrt(max(.0001,1-cone*cone));
        float emitter = source.Shadow.w!=0 ? abs(source.Shadow.w) : min(.1,.009*source.PositionRange.w);
        float penumbra = dot(gaps,.25)*(.5*emitter*projection/max(.0001,nPlane));
        float radius = .88*source.Shadow.y + min(2.8*source.Shadow.y,penumbra);
        float2 disk=float2(1,0);
        float filtered=0;
        [unroll] for (int j=0;j<6;j++)
        {
            filtered+=LocalShadowMap.SampleCmpLevelZero(ShadowSampler,
                float3(uv+disk*radius*sqrt((j+.5)/6),slice),z);
            disk=float2(-.73737*disk.x-.67549*disk.y,.67549*disk.x-.73737*disk.y);
        }
        return filtered/6;
    }
    return .5 * (LocalShadowMap.SampleCmpLevelZero(ShadowSampler,float3(uv+stepUV,slice),z) +
                 LocalShadowMap.SampleCmpLevelZero(ShadowSampler,float3(uv-stepUV,slice),z));
}

// Only material evaluation reads the object constant buffer. Lighting must also
// work on a full-screen triangle, where the last bound object is unrelated.
struct SurfaceMaterial
{
    float4 Cel;
    float4 Shade, DeepShade;
    float Face;
    float4 StaticAmbient;
    float3 Base;
    float3 Normal;
    float Roughness;
    float Metallic;
    float AO;
    float3 Transmission;
    float Emission;
    float3 IndependentGlow;
    float4 Finish;
    float3 CoatNormal;
    uint Channels;
    float3 Tangent;
    float Fibers;
    bool LocalContact;
    float Kind;
    bool Selected;
};

// A narrow, tinted glint for polished surfaces. Fade it out on matte paint
// and cloth so neither the key nor a nearby point light stamps a white disc.
float3 celGlint(SurfaceMaterial m, float3 v, float3 l)
{
    float3 h = v + l;
    float nh = saturate(dot(m.Normal,h)*rsqrt(max(dot(h,h),1e-6)));
    float gloss = 1 - m.Roughness;
    float cutoff = lerp(.96,.996,gloss);
    float mask = smoothstep(cutoff-.006,cutoff+.004,nh);
    float3 tint = lerp(.32 + .14*m.Base, m.Base*1.3, m.Metallic);
    float intensity = m.Cel.x > 0 ? 2*m.Cel.w : 1;
    if (m.Cel.x == TOON_CLOTH) intensity *= .22;
    return tint * (mask * gloss * smoothstep(.12,.78,gloss) * intensity * (1-m.Face));
}

float3 sampleCookie(uint id, float2 uv)
{
    if (any(uv<0) || any(uv>1)) return 0;
    float4 cookie;
    [branch] if (id==1) cookie=LightCookie0.SampleLevel(PostSampler,uv,0);
    else if (id==2) cookie=LightCookie1.SampleLevel(PostSampler,uv,0);
    else if (id==3) cookie=LightCookie2.SampleLevel(PostSampler,uv,0);
    else cookie=LightCookie3.SampleLevel(PostSampler,uv,0);
    return cookie.rgb*cookie.a;
}

uint receiverChannels()
{
    return ((uint)Coating.x ^ 1u) & 7u;
}

// One projection for opaque, transparent, and volumetric receivers. Rotate
// around the lens centre in light space, independently of shadow caching.
float3 projectedCookie(uint i, LocalLight source, float3 d)
{
    float c=source.AxisOuter.w;
    float radius=max(.00001,dot(-d,source.AxisOuter.xyz)*sqrt(saturate(1-c*c))/max(.0001,c));
    float2 offset=float2(dot(-d,LightAxes[2*i].xyz),dot(d,LightAxes[2*i+1].xyz));
    float2 rot=source.Filter.zw;
    float2 uv=.5+.5*float2(dot(offset,rot),dot(offset,float2(-rot.y,rot.x)))/radius;
    return sampleCookie((uint)source.Shadow.z&7u,uv);
}

#if SAMPLES == 1
float lampContact(float3 p,float3 n,float3 l,float distance2);
#endif

float3 localLighting(SurfaceMaterial m, float3 p, float3 v, float2 pixel)
{
    float3 n = m.Normal;
    float3 diffuse = m.Base*(1-m.Metallic), f0 = lerp(.04,m.Base,m.Metallic);
    bool cel = PipelineStyle.z > .5 && m.Kind != MODEL_WATER;
    float3 sum = 0;
    bool canTrace=m.LocalContact;
    bool tiled = TileScale.z > 0 && WaterMirror.y >= 0;
    uint2 bits=uint2(0,0);
    uint count=(uint)SceneFlags.y;
    if(tiled)
    {
        uint2 tile = min((uint2)(pixel*TileScale.xy), uint2(15,8));
        uint address=tile.x+16*tile.y;
        uint4 pair=TileLights[address>>1];
        bits=(address&1)!=0 ? pair.zw : pair.xy;
        count=countbits(bits.x)+countbits(bits.y);
    }
    [loop] for (uint j=0; j<count; ++j)
    {
        uint i=j;
        if(tiled)
        {
            if(bits.x!=0) { i=firstbitlow(bits.x); bits.x&=bits.x-1; }
            else { i=32+firstbitlow(bits.y); bits.y&=bits.y-1; }
        }
        LocalLight source = LocalLights[i];
        if (((uint)source.Filter.x & m.Channels)==0) continue;
        float3 d = source.PositionRange.xyz - p;
        float d2 = dot(d,d);
        float range2 = source.PositionRange.w * source.PositionRange.w;
        bool back = dot(d,n) < 0;
        if (d2 < range2 && d2 > .000001 && (!back || any(m.Transmission > 0)))
        {
            float3 l = d * rsqrt(d2);
            float fade = saturate(1 - d2/range2);
            float bulb=min(0,source.Shadow.w);
            float att = fade*fade / max(max(.05,bulb*bulb),d2);
            if (source.AxisOuter.w > -1)
                att *= smoothstep(source.AxisOuter.w,source.RadianceInner.w,dot(-l,source.AxisOuter.xyz));
            [branch] if(source.Shadow.z>=8 && att>0) att*=fixtureFilter(i,source,-l);
            [branch] if (((uint)source.Shadow.z&7u)!=0 && att>0)
                source.RadianceInner.rgb*=projectedCookie(i,source,d);
            [branch] if (source.Shadow.x > 0 && att > 0)
                att *= localVisibility(source,p,d,abs(dot(l,n)));
            if (att<=0) continue;
#if SAMPLES == 1
            // One short ray per receiving pixel at most. The local list is
            // already priority-sorted. Skip dim or distant fill lights.
            [branch] if (canTrace && !back && d2<36 && dot(source.RadianceInner.rgb,float3(.21,.72,.07))*att>.04)
            {
                att *= lampContact(p,n,l,d2);
                canTrace=false;
            }
#endif
            // A diffuse bounce is an extended patch, not a second polished
            // copy of the lamp. Apply material AO and omit point glints.
            [branch] if (source.AxisOuter.w == 0)
            {
                sum += diffuse * source.RadianceInner.rgb * (att*m.AO*saturate(dot(l,n))*.31831);
                continue;
            }
            // Diffuse backlighting of thin surfaces. Geometry still casts
            // occlusion between a lamp and the lit side of the sheet.
            [branch] if (back)
            {
                float wrap = saturate(.22-.78*dot(n,l));
                sum += diffuse * m.Transmission * source.RadianceInner.rgb * (att * wrap * .318309886);
                continue;
            }
            // Four-point Gaussian quadrature over the emitting plane. Preserve
            // integrated intensity as the artist changes the rectangle's size.
            // The broader surface layers are evaluated once at the centre.
            [branch] if (!cel && m.Finish.x+m.Finish.z+m.Fibers>0)
            {
                float3 h=(l+v)*rsqrt(max(1e-8,dot(l+v,l+v)));
                float nv=saturate(dot(n,v)), nl=saturate(dot(n,l));
                float grazing=1-saturate(dot(h,v));
                float3 dye=sqrt(saturate(m.Base));
                float3 extra=m.Finish.z*dye*(grazing*grazing*grazing*grazing*nl);
                [branch] if (m.Fibers>0)
                    extra+=lerp(m.Base,dye,.72)*m.Fibers*fiberLobe(nv,nl,saturate(dot(n,h)));
                [branch] if (m.Finish.x>0)
                {
                    float D=coatDistribution(m.CoatNormal,h,m.Tangent,max(.23,m.Finish.y),m.Finish.w);
                    extra+=m.Finish.x*(.04+.96*pow5(grazing))*(.25*saturate(dot(m.CoatNormal,l))*D);
                }
                sum+=extra*source.RadianceInner.rgb*att;
            }
            [branch] if (source.Shadow.w>0 && !cel)
            {
                float4 right=LightAxes[2*i], up=LightAxes[2*i+1];
                float3 integrated=0;
                [unroll] for (uint k=0;k<4;k++)
                {
                    float3 ray=d+.57735027*(right.xyz*right.w*((k&1)!=0?1:-1)+up.xyz*up.w*((k&2)!=0?1:-1));
                    float distance2=max(.000001,dot(ray,ray));
                    ray*=rsqrt(distance2);
                    float weight=saturate(dot(-ray,source.AxisOuter.xyz))/max(.05,distance2);
                    integrated+=directBRDF(diffuse,f0,m.Roughness,n,v,ray)*weight;
                }
                sum+=integrated*source.RadianceInner.rgb*(.25*att*max(.05,d2));
                continue;
            }
            [branch] if (cel)
            {
                // Keep the lamp's hue and distance falloff, with a soft limit
                // near the bulb so a fill light doesn't erase the shadow band.
                float3 light = source.RadianceInner.rgb * att;
                float peak = max(light.r,max(light.g,light.b));
                float facing = smoothstep(.02,.35,dot(n,l));
                sum += (m.Base + celGlint(m,v,l)) * light * (.23*facing*(1-.48*m.Face)/(1+.44*peak));
            }
            else
            {
                float alpha=m.Roughness*m.Roughness;
                float rough=bulb<0 ? sqrt(saturate(alpha-.5*bulb*rsqrt(d2))) : m.Roughness;
                sum += directBRDF(diffuse,f0,rough,n,v,l) * source.RadianceInner.rgb * att;
            }
        }
    }
    return sum;
}

// CG_VISUAL_COMPONENTS
SurfaceMaterial readMaterial(Surface s, float3 v, out float alpha, out float nl)
{
    SurfaceMaterial result = (SurfaceMaterial)0;
    nl = 0;
    [branch] if(DisplayParams.z>0) s.UV=reliefUV(s,v);
    float4 texSample;
    if (RenderFlags.z > .5 && Swell.z == 0 && SpriteAmbient.w > 0)
        texSample = ObjectFlags.y > .5 ? BaseColorTexture.SampleLevel(SpritePoint,s.UV,0) : 1;
    else if (RenderFlags.z > 1.5)
    {
        // Keep bilinear filtering inside each cell. Lower mip levels of
        // tightly packed atlases also contain colours from adjacent tiles.
        float2 cell = floor(s.UV / Grain.xy) * Grain.xy;
        float2 inset = min(Grain.zw, .5 * Grain.xy);
        float2 uv = clamp(s.UV, cell + inset, cell + Grain.xy - inset);
        texSample = BaseColorTexture.SampleLevel(BaseColorSampler, uv, 0);
    }
    else if(RenderFlags.z>.5)
        texSample = ObjectFlags.y > .5 ? BaseColorTexture.Sample(BaseColorSampler,s.UV) : 1;
    else
    {
        // Leave the alpha-test footprint in sync with cutout shadow casters.
        float bias = RenderFlags.x == 0 && RenderFlags.y == 0 ? MaterialOptions.y : 0;
        texSample = ObjectFlags.y > .5 ? BaseColorTexture.SampleBias(MaterialSampler, s.UV,bias) : float4(1, 1, 1, 1);
    }
#ifdef CG_GRAPH
    CgValues graph = CgEvaluate(s.UV,s.WorldPos,normalize(s.Normal),v);
#ifdef CG_GRAPH_COLOR
    texSample.rgb = fromSRGB(saturate(graph.color));
#endif
#ifdef CG_GRAPH_ALPHA
    texSample.a = saturate(graph.alpha);
#endif
#endif
    float edgeGlow = dissolveEdge(s.UV);
    float3 base = s.Color.rgb * texSample.rgb;
    alpha = s.Color.a * texSample.a;
    bool transparent = RenderFlags.x > .5;
    result.Channels=receiverChannels() << (transparent ? 3u : 0u);
    if (transparent)
    {
        if (alpha <= .001) discard;
    }
    else
    {
        if (!useCoverage()) clip(alpha - RenderFlags.y);
    }
    if (RenderFlags.z > .5 || ViewMode.x == 1)
    {
        result.Base = base;
        result.Normal = normalize(s.Normal);
        if (RenderFlags.z > .5) shadeSprite(s,result.Base,alpha,result.Normal);
        else if (VisualCount.x > 0 && !surfaceIsWater())
        {
            float unusedRough = 1;
            projectDecals(s.WorldPos,result.Normal,result.Base,unusedRough);
        }
        return result;
    }
    float3 p = s.WorldPos;
    float3 n = normalize(s.Normal);
    if (dot(n,v) < 0) n = -n;
    float3 geometryNormal=n;
#ifdef CG_GRAPH_NORMAL
    n = mappedNormal(s,n,graph.normalTS);
#else
    [branch] if (ObjectFlags.z > 0 || LayerMaps.y>0) n = mappedNormal(s,n,0);
#endif
    nl = saturate(dot(n,SunIntensity.xyz));
    float rough = clamp(Material.x,.095,1), metal = saturate(Material.y);
    float materialAO = 1;
    [branch] if (ObjectFlags.w > 0)
    {
        float3 orm = PackedORM.Sample(MaterialSampler,UvFlags.z>0 ? s.UV2 : s.UV).rgb;
        [branch] if(UvFlags.y!=UvFlags.z)
            orm.r=PackedORM.Sample(MaterialSampler,UvFlags.y>0 ? s.UV2 : s.UV).r;
        materialAO = orm.r;
        rough = max(.095,rough * orm.g);
        metal *= orm.b;
    }
    #ifdef CG_GRAPH_ROUGH
        rough = clamp(graph.rough,.095,1);
    #endif
    #ifdef CG_GRAPH_METAL
        metal = saturate(graph.metal);
    #endif
    #ifdef CG_GRAPH_AO
        materialAO = saturate(graph.ao);
    #endif
    [branch] if (!surfaceIsWater())
    {
        surfaceDetail(s.LocalPos,p,v,n,base,rough);
        // Porous stone absorbs spray below the high-water mark. Break up
        // the edge in world space so neighbours share the same tide line.
        [branch] if (Swell.y > 0 && p.y < Swell.x+.3)
        {
            float2 shore = p.xz + p.y*float2(.37,.67);
            float wet = 1-smoothstep(-.35,.18,p.y-Swell.x+.26*(fbm(shore*3)-.5));
            base *= 1-.22*wet;
            // Broaden distant highlights as the normal map becomes subpixel.
            float filter = smoothstep(10,40,length(CameraTime.xyz-p));
            rough = lerp(rough,min(rough,.25+rough*.15+.11*filter),wet);
        }
        [branch] if (VisualCount.x > 0)
        {
            projectDecals(p,n,base,rough);
            nl = saturate(dot(n,SunIntensity.xyz));
        }
        weatherSurface(p,n,base,rough,metal);
        [branch] if (DetailParams.z+DetailParams.w>0)
        {
            float snow=DetailParams.z*smoothstep(.25,.76,n.y+.28*(noise(p.xz*3)-.5));
            float wetness=saturate(DetailParams.w*Shot.y);
            base=lerp(base*(1-.28*wetness),float3(.81,.89,.97),snow);
            rough=lerp(lerp(rough,min(rough,.14),wetness),.78,snow);
            metal*=1-snow;
        }
        // Filter the GGX lobe in slope space before writing the G-buffer.
        // Take derivatives on the original primitive, never across depth edges.
        [branch] if (ViewMode.w > 0)
        {
            float3 dx = ddx(n), dy = ddy(n);
            float variance = dot(dx,dx) + dot(dy,dy);
            float a = rough * rough;
            // A smooth normal can still have a subpixel gloss pattern.
            // For a one-pixel box the second-order term of E[rough^4]
            // is 6*rough^2*|grad(rough)|^2 / 12. Keep the same broadening cap.
            float2 dr = float2(ddx(rough),ddy(rough));
            float gloss = MaterialOptions.z > .5 && PipelineStyle.y > .5 ? .5*a*dot(dr,dr) : 0;
            float kernel = min(.008, .16 * variance + gloss);
            rough = kernel > 1e-8 ? sqrt(sqrt(saturate(a*a + kernel))) : rough;
        }
    }
    result.Base = base;
    result.Normal = n;
    result.Roughness = rough;
    result.Metallic = metal;
    result.AO = materialAO;
    result.Transmission = Transmission.rgb;
    result.Finish = CoatParams;
    result.Fibers = LayerMaps.z;
    [branch] if (CoatParams.x>0)
    {
        result.CoatNormal=n;
        [branch] if (Coating.y>0)
        {
            float3 top=CoatNormalTexture.Sample(MaterialSampler,s.UV).xyz*2-1;
            top.xy*=Coating.y;
            result.CoatNormal=tangentToWorld(s,geometryNormal,top);
        }
        [branch] if (Coating.z>0)
            result.Finish.x*=lerp(1,CoatMaskTexture.Sample(MaterialSampler,s.UV).r,Coating.z);
        result.Tangent=finishTangent(result.CoatNormal,p,s.UV);
    }
    result.Emission = Material.z * SurfaceGlow.z;
    [branch] if (SurfaceGlow.w > .5)
    {
        result.IndependentGlow = EmissionMap.Sample(MaterialSampler,UvFlags.w>0 ? s.UV2 : s.UV).rgb * result.Emission;
        result.Emission = 0;
    }
#ifdef CG_GRAPH_EMISSION
    result.IndependentGlow = max(graph.emission,0)*SurfaceGlow.z;
    result.Emission = 0;
#endif
    [branch] if (SurfaceGlow.x > 0)
        result.Emission += SurfaceGlow.x * pow(1 - saturate(dot(n,v)), SurfaceGlow.y) * SurfaceGlow.z;
    result.Emission += edgeGlow * 3;
    result.Kind = Material.w;
    result.Selected = ObjectFlags.x > .5;
    result.Cel = Toon;
    result.Face = smoothstep(.3,.85,s.FaceWeight);
    result.Shade = ToonShade;
    result.DeepShade = ToonDeepShade;
    return result;
}

// A camera-relative band follows the curved hair surface even with only UV0.
// Keep it subtle on pale, painted hair. No texture coordinates are repurposed.
float3 hairSheen(float3 base, float3 n, float3 v, float3 l, float sunlit)
{
    float3 up = normalize(InverseViewProjection[1].xyz);
    float facing = saturate(dot(n,v));
    float arch = dot(n,up) - .12*(1-facing) - .28*dot(l,up);
    float aa = clamp(fwidth(arch),.024,.12);
    float band = 1-smoothstep(.055,.095+aa,abs(arch));
    band *= smoothstep(.35,.83,facing)*smoothstep(-.25,.48,dot(n,l));
    float3 tint = lerp(base,float3(1,.91,.97),.38);
    return tint * (.34*band*lerp(.46,1,sunlit));
}

float3 celLighting(SurfaceMaterial m, float3 v, float vis)
{
    float3 n = m.Normal, l = SunIntensity.xyz;
    float nl = dot(n,l);
    float kind = m.Cel.x;
    bool hair = kind == TOON_HAIR, cloth = kind == TOON_CLOTH;
    bool skin = kind == TOON_SKIN || kind == TOON_FACE;
    float3 sliders = kind > 0 ? m.Cel.yzw : .5;
    float highlight = 2*sliders.z;
    float stepOffset = (sliders.x-.5)*1.2;
    float feather = skin ? .12 : (hair ? .105 : (cloth ? .045 : .075));
    float width = max(min(.65*fwidth(nl),.19),.004+(feather-.004)*4*sliders.y*sliders.y);
    float key = nl-stepOffset;
    float mid = smoothstep(-.045-width,-.045+width,key);
    float high = smoothstep(.57-width,.57+width,key);
    float sunlit = lerp(vis,smoothstep(.15,.83,vis),.55);
    float3 deep = float3(.36,.29,.46) + saturate(m.Base)*float3(.15,.13,.065);
    if (cloth) deep *= float3(.79,.77,.92);
    if (hair) deep *= float3(.81,.86,1.06);
    if (skin)
    {
        // Gentle warm shadows on skin. Suppress nose and socket gradients
        // without flattening the limbs sharing the exact same material.
        deep = lerp(float3(.58,.38,.45),float3(.74,.60,.63),m.Face);
        mid = lerp(mid,smoothstep(-.54-width,-.54+width,key),m.Face);
        high = lerp(high,smoothstep(.08-width,.08+width,key),m.Face);
    }
    [branch] if (SceneFlags.x > 0)
        deep *= lerp(1,clamp(environment(n,1)*Sky.z,.35,1.65),.12);
    float3 shade = lerp(deep,m.StaticAmbient.rgb,m.StaticAmbient.a) * (Sky.w*m.AO);
    float3 sun = SunColor.rgb * (.235*SunIntensity.w);
    float3 lit = shade + sun*(skin ? .55-.37*m.Face : (hair ? .56 : .68));
    float3 first = shade + sun*(skin ? .40-.26*m.Face : (cloth ? .36 : (hair ? .31 : .51)));
    // A custom shadow multiplier never recolors the lit band or emission.
    float3 indirect = Sky.w*m.AO;
    first = lerp(first,fromSRGB(m.Shade.rgb)*(indirect*.60+sun*.45),m.Shade.w);
    float3 second = lerp(shade,fromSRGB(m.DeepShade.rgb)*indirect,m.DeepShade.w);
    float3 band = lerp(second,lerp(lerp(second,first,mid),lit,high),sunlit);
    float rim = (1-smoothstep(.21,.37,dot(n,v))) * smoothstep(.02,.55,nl);
    float3 edge = rim * (.085 + .38*m.Base) * (1-m.Face) * (cloth ? .6 : 1);
    float3 glint = celGlint(m,v,l) * smoothstep(.05,.3,nl);
    float3 color = m.Base * (band + m.Emission) + sun * sunlit * (glint + edge);
    [branch] if (hair) color += sun * hairSheen(m.Base,n,v,l,sunlit) * highlight;
    [branch] if (cloth)
    {
        // Broad fabric highlight, tinted by the dyed fibers. Matte cloth
        // stays subtle, even on the curved part of a sleeve or hat brim.
        float3 h = l+v;
        float nh = dot(n,h)*rsqrt(max(1e-6,dot(h,h)));
        float sheen = smoothstep(.87,.96,nh)*(.36-.28*m.Roughness);
        color += (.55*m.Base+.45*sqrt(max(m.Base,0)))*sun*(sunlit*highlight*sheen);
    }
    // Break up polished metal with a sky/ground split and a reflected
    // strip of light. This stays visible in shade and tracks the view.
    float polish = m.Metallic*(1-m.Roughness);
    if (kind == TOON_METAL) polish = max(polish,.62-.24*m.Roughness);
    polish *= highlight;
    [branch] if (polish > 0)
    {
        float elevation = reflect(-v,n).y;
        float sky = smoothstep(-.12,.12,elevation);
        float strip = 1-smoothstep(.05,.17,abs(elevation-.32));
        color += polish * (m.Base * shade * (sky-.68) + strip*(m.Base+.42)*(Sky.w*m.AO));
    }
    return color;
}

float3 shadeMaterial(SurfaceMaterial m, float3 p, float3 v, float2 pixel, float vis, float sunVis,
                     float3 waterColor, float flow, int bounceLane, float3 filteredBounce)
{
    float3 base = m.Base, n = m.Normal, l = SunIntensity.xyz;
    float rough = m.Roughness, metal = m.Metallic, materialAO = m.AO;
    float3 color = waterColor;
    [branch] if (PipelineStyle.z > .5 && m.Kind != MODEL_WATER)
        color = celLighting(m,v,sunVis);
    else if (m.Kind != MODEL_WATER)
    {
        float3 diffuse = base*(1-metal);
        float3 f0 = lerp(.04,base,metal);
        float skyWeight = saturate(n.y*.5+.5);
        float3 ambient = lerp(float3(.086,.057,.069),float3(.499,.749,.905),skyWeight);
        float sideBounce = saturate(dot(n, float3(-.64,.24,.68)));
        ambient += float3(.46,.238,.104) * sideBounce;
        float3 refl = reflect(-v,n);
        float skyMix = smoothstep(-.18-rough*.22,.03+rough*.32,refl.y);
        float3 env = lerp(float3(.06,.059,.063),float3(.66,.83,.98),skyMix);
        env += float3(1,.59,.232)*exp2(-abs(refl.y)*6);
        [branch] if (ProbeCounts.x>0)
        {
            ambient=skyIrradiance(skyDirection(n))*Sky.z;
            env=prefiltered(skyDirection(refl),rough,0);
            if (rough<.2) env=lerp(environment(refl,0),env,smoothstep(.04,.2,rough));
            env*=Sky.z;
        }
        else if (SceneFlags.x > 0)
        {
            ambient = environment(n,.89)*Sky.z;
            env = environment(refl,rough)*Sky.z;
        }
        float localWeight=0;
        [branch] if (any(ProbeCounts.yzw>0)) localWeight=localEnvironment(p,n,refl,rough,ambient,env);
        ambient = lerp(ambient,m.StaticAmbient.rgb,m.StaticAmbient.a);
        float edge = pow5(1 - saturate(dot(n,v)));
        float3 fresnel = f0 + (max(1-rough,f0) - f0) * edge;
        float3 IBL = diffuse * ambient + fresnel * env * (1 - .85*rough);
        [branch] if (any(ProbeCounts.xy>0) || localWeight>0)
        {
            float2 brdf = EnvironmentBRDF.SampleLevel(PostSampler,float2(saturate(dot(n,v)),rough),0);
            float3 spec = saturate(f0*brdf.x+brdf.y);
            IBL = lerp(IBL,diffuse*(1-spec)*ambient + spec*env,saturate(ProbeCounts.x+ProbeCounts.y+localWeight));
        }
        IBL *= (.74 + .26 * vis) * materialAO * Sky.w;
        float3 direct = directBRDF(diffuse,f0,rough,n,v,l);
        float3 sun = SunColor.rgb * SunIntensity.w;
#ifdef CG_STILL
        stillLighting(n, v, p, rough, m.Kind, IBL, sun);
#endif
#ifdef CG_STUDIO
        IBL = workshopIndirect(p,n,v,diffuse,f0,rough,metal,vis)*materialAO*Sky.w;
#endif
        if(CameraTime.w < -5)
        {
            IBL = diffuse*.405 + fresnel*env*(1-.65*rough);
        }
        color = IBL * (.30 + .70*SunIntensity.w) + sun * direct * sunVis;
        [branch] if (SunColor.w > 0)
        {
            float3 irradiance = bounceLane == SHARED_BOUNCE ? filteredBounce : bouncedSun(p,n,bounceLane);
            color += diffuse * sun * irradiance * (materialAO * SunColor.w);
        }
        color = surfaceLighting(color,base,n,v,l,p,rough,sunVis,m.Kind,m.Transmission) + base * m.Emission;
    }
    [branch] if (SceneFlags.y > 0)
        color += localLighting(m,p,v,pixel);
    color = surfaceAtmosphere(color + m.IndependentGlow,base,p,v,l,m.Kind,m.Emission,flow);
    color = weatherHaze(color,p);
    if (m.Selected)
        color = lerp(color, fromSRGB(float3(1,.72,.32)), .048);
    if (Flags.z > .5 && n.y > .625)
        color = grid(color, p.xz);
    return max(color,0);
}

SceneOutput shadeForward(Surface s, SurfaceMaterial m, float3 v, float alpha, float nl)
{
    float3 p = s.WorldPos;
    SceneOutput output;
    [branch] if (ViewMode.x > .5 || RenderFlags.z > .5)
    {
        float3 rgb = ViewMode.x > 1.5 ? .5 + .5*m.Normal : m.Base;
        if (ViewMode.x == 3) rgb=m.Roughness;
        if (ViewMode.x == 4) rgb=m.Metallic;
        if (ViewMode.x == 5) rgb=m.AO;
        if (ViewMode.x == 6) rgb=encodeSRGB(saturate(m.IndependentGlow+m.Emission*m.Base));
        if (ViewMode.x == 7)
        {
            float3 q = mul(float4(p,1),LightViewProjection).xyz;
            rgb = max(abs(q.x),abs(q.y))<1 && q.z>0 && q.z<1 ? float3(.27,.81,.51)
                 : SceneFlags.w>0 ? float3(.27,.56,.97) : .19;
        }
        if (ViewMode.x == 8)
        {
            float3 a=0, b=0;
            localEnvironment(p,m.Normal,reflect(-v,m.Normal),m.Roughness,a,b);
            rgb=encodeSRGB(saturate(a+b));
        }
        if (ViewMode.x==9)
        {
            float count=0;
            [loop] for(uint j=0;j<(uint)SceneFlags.y;j++)
            {
                LocalLight light=LocalLights[j];
                if (((uint)light.Filter.x & m.Channels)==0) continue;
                float3 delta=p-light.PositionRange.xyz;
                if(dot(delta,delta)<light.PositionRange.w*light.PositionRange.w &&
                    dot(delta,light.AxisOuter.xyz)>=length(delta)*light.AxisOuter.w) count++;
            }
            rgb=lerp(lerp(float3(.015,.02,.055),float3(.03,.76,.72),saturate(count/4)),
                float3(1,.095,.015),saturate((count-4)/8));
        }
        if (ViewMode.x==10)
        {
            rgb=RenderFlags.x>.5 ? float3(1,.39,.085) : float3(.02,.035,.06);
            alpha=alpha>.002 ? .24 : 0;
        }
        if (Flags.z > .5 && RenderFlags.z < .5 && m.Normal.y > .625)
            rgb = grid(rgb, p.xz);
        output.Color = float4(rgb, RenderFlags.x > .5 || RenderFlags.z > .5 ? alpha : 1);
        output.Mask = float4(ObjectFlags.x,0,0,0);
        return output;
    }
    float vis = DisplayParams.w>0 ? 1 : visibility(p,nl);
    if (PipelineStyle.z>.5) m.StaticAmbient=ProbeAmbient;
    [branch] if (BakeOrigin.w > 0)
    {
        float3 q = saturate((p-BakeOrigin.xyz)*BakeScale.xyz);
        float3 n = s.Normal, a = abs(n);
        int face = a.x >= a.y && a.x >= a.z ? 0 : a.y >= a.z ? 1 : 2;
        float2 coord = face == 0 ? q.yz : (face == 1 ? q.zx : q.xy);
        float2 chart = float2(face,n[face] < 0 ? 1 : 0);
        float2 uv = (chart + (coord*(BakeOrigin.w-1)+.5)/BakeOrigin.w) / float2(3,2);
        float4 baked = LightAtlas.SampleLevel(BaseColorSampler,uv,0);
        m.StaticAmbient = float4(baked.rgb,1);
        if (BakeScale.w > 0 && DisplayParams.w==0) vis = min(vis,baked.a);
    }
    float sunVis = DisplayParams.w>0 ? 1 : vis*cloudSunVisibility(p);
    float3 water = 0;
    [branch] if (surfaceIsWater())
        water = surfaceWater(p,v,sunVis,m.Base,s.LocalPos,s.Position.xy,s.Compression,m.Normal);
    [branch] if (RenderFlags.x>.5 && m.Fibers>0 && m.Finish.z>0 &&
                 GlassParams.w==0 && DisplayParams.x==0 && !surfaceIsWater())
    {
        // A slanted weave covers more of the view. Use the moving sheet's
        // normal before embroidery detail, so individual stitches don't flicker.
        // Bound the projected density and keep both holes and solid hems intact.
        float3 sheet=normalize(s.Normal);
        float facing=saturate(abs(dot(sheet,v)));
        float density=m.Fibers*(1-facing)/(.55+facing);
        alpha=alpha*(1+density)/(1+alpha*density);

        // Redistribute the existing soft lobes between warp and weft.
        // Squared projections are invariant to back faces and mirrored UVs.
        float across=dot(finishTangent(sheet,p,s.UV),v);
        float weave=m.Finish.w*(2*across*across+facing*facing-1);
        m.Fibers=saturate(m.Fibers*(1+.32*weave));
        m.Finish.z=saturate(m.Finish.z*(1+.52*weave));
    }
    float3 color = shadeMaterial(m,p,v,s.Position.xy,vis,sunVis,water,Grain.w,-1,0);
    float4 refraction=0;
    [branch] if (layered())
        color = layerLighting(color,m.Base,m.Normal,v,p,s.UV,s.Position.xy*WaterMirror.zw,sunVis,m.Tangent,
                              float2(m.Fibers,m.Finish.z),m.CoatNormal,m.Finish.x,refraction);
    // The refracted background was already drawn through the cloud layer.
    color = cloudsToSurface(color,p,v,s.Position.xy,1-refraction.a)+refraction.rgb;
    [branch] if (WaterMirror.y < -1.5 && QualityOptions.z > 0) color = composeMirrorMist(color,p);
    output.Color = float4(color, RenderFlags.x > .5 ? alpha : 1.0);
    float cover = RenderFlags.x > .5 ? alpha : 1;
    output.Mask = float4(m.Selected ? 1.0 : 0.0, saturate(surfaceReflection(m.Roughness,m.Metallic)),
                         m.Cel.x == TOON_HAIR ? cover : 0, m.Face*cover);
    return output;
}

SceneOutput PSMain(Surface s, out uint mask : SV_Coverage)
{
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-s.WorldPos);
    float alpha, nl;
    SurfaceMaterial m = readMaterial(s,v,alpha,nl);
    mask = coverageMask(alpha);
    return shadeForward(s,m,v,alpha,nl);
}

#ifndef SAMPLES
#define SAMPLES 1
#endif
Texture2D<float2> AmbientOcclusion : register(t34);

float rangeOcclusion(float2 pixel, float2 texel, float range, float slope)
{
    // Only integer and half-integer positions occur. Duplicating each
    // coincident tap keeps the bilateral weights normalized at odd edges.
    int2 pos = int2(pixel);
    int2 lo = pos >> 1;
    int2 hi = min((pos+1) >> 1,(int2(round(1/texel))-1) >> 1);
    float2 a = AmbientOcclusion.Load(int3(lo,0));
    float2 b = AmbientOcclusion.Load(int3(hi.x,lo.y,0));
    float2 c = AmbientOcclusion.Load(int3(lo.x,hi.y,0));
    float2 d = AmbientOcclusion.Load(int3(hi,0));
    // Adjacent rows on grazing surfaces can be much farther apart than a
    // front-facing pixel. Cap the extra tolerance at depth discontinuities.
    float invRadius = rcp(max(.01,range*texel.y*4 + min(range*.025,2*slope)));
    float4 w = saturate(1-abs(float4(a.y,b.y,c.y,d.y)-range)*invRadius);
    w *= w;
    return dot(w,float4(a.x,b.x,c.x,d.x))/max(dot(w,1),.04);
}

// The deferred path samples the opaque depth attachment. Other paths use
// resolved depth, which can include the front surface of displaced water.
float contactVisibility(Texture2D<float> depthMap, float2 texel, float3 p, float3 normal, float range)
{
    float facing=saturate(dot(normal,SunIntensity.xyz));
    [branch] if (facing<=0) return 1;
    float block=0;
    float3 origin=p+normal*.012;
    float3 stepWorld=SunIntensity.xyz*.038;
    float4 start=mul(float4(origin,1),ViewProjection);
    float4 stepClip=mul(float4(stepWorld,0),ViewProjection);
    // In a perspective view with clip.w = -view.z, comparing
    // eye depths gives the same gap as reconstructing both XYZs.
    // Expose the independent loads together instead of waiting for
    // each depth before issuing the next one. Preserve all 8 taps.
    [branch] if (MaterialOptions.z > .5 && all(ViewProjection._14_24_34 == -EyeAxis.xyz))
    {
        bool inside=true;
        [unroll] for (int j=1;j<=8;++j)
        {
            float4 c=start+stepClip*j;
            float2 ndc=c.xy/max(c.w,1e-6);
            inside = inside && all(abs(ndc)<1) && c.w>0;
            float2 at=ndc*float2(.5,-.5)+.5;
            float depth=depthMap.Load(int3(clamp(at/texel,.5,1/texel-.5),0));
            float invW=dot(float4(ndc,depth,1),InverseViewProjection._14_24_34_44);
            float delta=c.w-rcp(invW);
            float hit=smoothstep(.012,.024,delta)*(1-smoothstep(.082,.115,delta));
            block=max(block,inside ? hit*(1-j*.1) : 0);
        }
    }
    else
    {
        [loop] for (int j=1;j<=8;++j)
        {
            float4 c=start+stepClip*j;
            float2 at=c.xy/c.w*float2(.5,-.5)+.5;
            if (any(at<=0) || any(at>=1) || c.w<=0) break;
            float2 pixel=clamp(at/texel,.5,1/texel-.5);
            float depth=depthMap.Load(int3(pixel,0));
            float4 q=mul(float4(pixel*texel*float2(2,-2)+float2(-1,1),depth,1),InverseViewProjection);
            float delta=dot(q.xyz/q.w-(origin+stepWorld*j),EyeAxis.xyz);
            float hit=smoothstep(.012,.024,delta)*(1-smoothstep(.082,.115,delta));
            block=max(block,hit*(1-j*.1));
            if (block>=.9-j*.1) break;
        }
    }
    return 1-.42*block*facing*(1-smoothstep(20,32,range));
}

// CG_DEFERRED_FUNCTIONS

// Optional screen-space pass. The first sample represents depth in MSAA mode;
// color has already been resolved. Reconstruct neighbors without an extra G-buffer.
#if SAMPLES > 1
// Reuse sample zero at full resolution. Averaging would create false
// surfaces at edges and change the SSR/SSAO hit tests.
Texture2DMS<float,SAMPLES> MultisampleDepth : register(t9);
float PSDepth(SkyVertex s) : SV_TARGET
{
    return MultisampleDepth.Load(int2(s.Position.xy),0);
}
#else
Texture2D<float> OpaqueDepth : register(t9);
#endif
Texture2D<float4> PostMask : register(t10);

float3 reconstruct(float2 pixel, float2 texel)
{
    pixel = clamp(pixel, .5, 1 / texel - .5);
    float depth = PostDepth.Load(int3(pixel,0));
    float2 xy = pixel * texel * float2(2,-2) + float2(-1,1);
    float4 q = mul(float4(xy,depth,1),InverseViewProjection);
    return q.xyz / q.w;
}

float3 shorter(float3 a,float3 b) { return dot(a,a) < dot(b,b) ? a : b; }

float3 surfaceNormal(float2 pixel, float2 texel, float3 p)
{
    float2 x = float2(1,0), y = float2(0,1);
    float3 right = shorter(reconstruct(pixel+x,texel)-p,p-reconstruct(pixel-x,texel));
    float3 down = shorter(reconstruct(pixel+y,texel)-p,p-reconstruct(pixel-y,texel));
    float3 normal = cross(down,right);
    return normal * rsqrt(dot(normal,normal)+1e-15);
}

float occlusion(float2 pixel, float2 texel, float3 p, float range, float3 normal)
{
    // Widen the world-space footprint over the distant cascade so roof
    // overhangs and adjoining walls retain their contact shadows.
    float span = 1+saturate(SunColor.w)*smoothstep(10,55,range);
    float radius = min(38,.39*span/(range*texel.y));
    float sum = 0;
    float theta = frac(52.982 * frac(dot(pixel,float2(.06711056,.00583715)))) * 2.1;
    float2 dir = float2(cos(theta),sin(theta));
    [unroll] for (int i=0;i<14;i++)
    {
        float2 offset = round(dir*(1+radius * (i+.5)/14));
        float3 delta = reconstruct(pixel+offset,texel)-p;
        float d2 = max(dot(delta,delta),.000001);
        float occ = saturate(dot(delta,normal)*rsqrt(d2)-.092);
        sum += occ * saturate(1 - d2*4.4/(span*span));
        dir = float2(-.73737*dir.x-.67549*dir.y,.67549*dir.x-.73737*dir.y);
    }
    return saturate(sum / 14);
}

cbuffer PostSettings : register(b8)
{
    float4 PostMeter;    // min EV, max EV, adaptation fraction, automatic weight
    float4 PostFilter;   // linear tint, display LUT strength
    float4 PostGlow;     // bloom tint, linear threshold
    float4 PostControls; // scatter, FXAA, sharpness, temporal history weight
    float4 PostScreen;   // inverse viewport, manual exposure, previous meter valid
    row_major float4x4 PostReprojection;
    float4 PostPreviousLook;
    float4 PostLensFX, PostShadowsTint, PostMidtonesTint, PostHighlightsTint;
    row_major float4x4 PostCameraMotion;
    float4 PostPercentile, PostLocal;
};
Texture2D<float> PostExposure : register(t30);
Texture2D<float> LocalMeter : register(t39);
Texture2D<float4> PostBloom : register(t33);
Texture2D<float4> ColorLut : register(t35);
Texture2D<float4> PreviousColorLut : register(t36);

float2 PSAmbientOcclusion(float4 position : SV_POSITION) : SV_TARGET
{
    float2 texel = WaterMirror.zw;
    // Fast profiles shade the top-left full-resolution sample of each 2x2
    // cell, including the final row/column of odd-sized targets.
    float2 pixel = CloudProfile.w > .5 ? floor(position.xy)*2+.5 : position.xy;
    float3 p = reconstruct(pixel,texel);
    float range = length(p-CameraTime.xyz);
    if (range >= lerp(20,84,saturate(SunColor.w))) return 0;
    // High60 stores range next to obscurance. R16 targets ignore channel 1.
    return float2(occlusion(pixel,texel,p,max(range,.01),surfaceNormal(pixel,texel,p)),range);
}

float upsampleOcclusion(float2 pixel, float2 texel, float3 p, float3 normal, float range)
{
    // Bilinear weights are modulated by distance from the receiving plane.
    // If a thin foreground object has no reliable sample, avoid bleeding
    // background occlusion across its silhouette.
    float2 at = (pixel-.5)*.5;
    float2 f = frac(at);
    int2 last = int2(round(1/texel)-1)/2;
    float radius = max(.002,range*texel.y);
    float weighted = 0, total = 0;
    [unroll] for (int i=0;i<4;i++)
    {
        int2 offset = int2(i&1,i>>1);
        int2 q = min(int2(at)+offset,last);
        float2 blend = lerp(1-f,f,float2(offset));
        float3 delta = reconstruct(float2(q)*2+.5,texel)-p;
        float weight = blend.x*blend.y*exp2(-2*abs(dot(normal,delta))/radius -
            dot(delta,delta)/(.001+36*radius*radius));
        weighted += weight*AmbientOcclusion.Load(int3(q,0)).x;
        total += weight;
    }
    return weighted/max(total,.01);
}

float filterOcclusion(float2 pixel, float2 texel, float3 p, float3 normal, float range)
{
    [branch] if (CloudProfile.w > .5) return upsampleOcclusion(pixel,texel,p,normal,range);
    // Reject neighbours across silhouettes and strong changes of surface plane.
    float weighted = AmbientOcclusion.Load(int3(pixel,0)).x*2;
    float total = 2;
    float2 d = float2(1,0);
    [unroll] for (int i=0;i<4;i++)
    {
        float2 q = clamp(pixel + d, .5, 1/texel-.5);
        float3 delta = reconstruct(q,texel)-p;
        float radius = max(.002,range*texel.y);
        float weight = exp2(-2*abs(dot(normal,delta))/radius - dot(delta,delta)/(.001+16*radius*radius));
        weighted += weight*AmbientOcclusion.Load(int3(q,0)).x;
        total += weight;
        d = float2(-d.y,d.x);
    }
    return weighted/total;
}

float3 applyColorLut(Texture2D<float4> lut, float3 color)
{
    uint width, height;
    lut.GetDimensions(width,height);
    float3 coord = saturate(color)*(height-1);
    float slice = floor(coord.b);
    float2 uv = (coord.rg+.5+float2(slice*height,0))/float2(width,height);
    float3 a = lut.SampleLevel(PostSampler,uv,0).rgb;
    float3 b = lut.SampleLevel(PostSampler,uv+float2(1.0/height,0),0).rgb;
    return lerp(a,b,frac(coord.b));
}

// Only valid intersections populate history. Keep the reflected radiance
// separate from the receiver, fog, exposure and the final TAA resolve.
Texture2D<uint2> PriorReflection : register(t78);

float3 stabilizeReflection(float3 current, float3 p, float3 normal, float distanceHit,
    float2 texel, float confidence, out uint2 record)
{
    float4 clip = mul(float4(p,1),ViewProjection);
    float3 radiance = max(0,current);
    [branch] if (PostLocal.w>1.5)
    {
        float4 old = mul(clip,PostReprojection);
        float2 uv = old.xy/max(1e-6,old.w)*float2(.5,-.5)+.5;
        if (old.w>0 && all(uv>0) && all(uv<1))
        {
            uint2 info = PriorReflection.Load(int3(uv/texel,0));
            float depth = f16tof32(info.x & 65535u);
            float3 axis = float3((info.x >> uint3(16,21,26)) & 31u)/15.5-1;
            float travel = (info.y >> 24u)*(32.0/255);
            // Reject disocclusion, a new surface or a ray which suddenly
            // reaches a different object. Invalid pixels have zero depth.
            if (depth>0 && abs((1-old.z/old.w)-depth)<max(1e-5,.03*depth)
                && dot(normal,normalize(axis))>.985 && abs(travel-distanceHit)<.19+.065*distanceHit)
            {
                float3 packed = float3((info.y >> uint3(0,8,16)) & 255u)/255;
                float3 previous = packed*packed/max(.0001,1-packed*packed);
                float3 bound = .032+.28*radiance;
                float delta = dot(abs(radiance-previous)/(.1+radiance+previous),float3(.21,.72,.07));
                float weight = .73*confidence*(1-smoothstep(.12,.52,delta));
                radiance = lerp(radiance,clamp(previous,radiance-bound,radiance+bound),weight);
            }
        }
    }
    uint3 n = uint3(round(saturate(normal*.5+.5)*31));
    uint3 c = uint3(min(254,round(sqrt(radiance/(1+radiance))*255)));
    uint t = uint(round(saturate(distanceHit/32)*255));
    record = uint2(f32tof16(max(1e-7,1-clip.z/clip.w)) | (n.x<<16) | (n.y<<21) | (n.z<<26),
                   c.x | (c.y<<8) | (c.z<<16) | (t<<24));
    return radiance;
}

float3 traceReflection(float3 color, float3 p, float3 normal, float3 view, float2 texel, float amount, out uint2 record)
{
    record = 0;
    float roughness = 0;
#if SAMPLES == 1
    [branch] if (MaterialOptions.z > 1.5)
    {
        float4 receiver = mul(float4(p,1),ViewProjection);
        float2 uv = receiver.xy/receiver.w*float2(.5,-.5)+.5;
        int3 pixel = int3(clamp(uv/texel,.5,1/texel-.5),0);
        roughness = abs(GBase.Load(pixel).w);
        if (roughness>0)
        {
            float3 mapped = deferredNormal(GNormal.Load(pixel).xy);
            normal=normalize(lerp(normal,mapped,.22));
        }
    }
#endif
    float3 dir = reflect(-view,normal);
    float nv = saturate(dot(view,normal));
    float fresnel = .26+.74*pow5(1-nv);
    if (amount*fresnel<.025 || nv<=0) return color;
    // Project once per ray. Both clip position and distance along the
    // camera axis are affine in ray distance, including orthographic views.
    float3 start = p + normal*.032;
    float4 origin = mul(float4(start,1),ViewProjection);
    float4 stepClip = mul(float4(dir,0),ViewProjection);
    float z0 = dot(CameraTime.xyz-start,EyeAxis.xyz);
    float dz = -dot(dir,EyeAxis.xyz);
    bool perspective = all(ViewProjection._14_24_34 == -EyeAxis.xyz);
    float travel = 0;
    bool fast = MaterialOptions.z > .5 && perspective;
    float stride = fast ? .155 : .1;
    int steps = fast ? 11 : 24;
    [loop] for (int i=0; i<steps; ++i)
    {
        float previous = travel;
        travel += stride;
        stride *= fast ? 1.51 : 1.19;
        float4 clip = origin + travel*stepClip;
        if (clip.w <= 0 || clip.z < 0 || clip.z > clip.w) break;
        float2 uv = clip.xy / clip.w * float2(.5,-.5) + .5;
        float2 border = min(uv,1-uv);
        if (min(border.x,border.y) <= 0) break;
        float z = PostDepth.Load(int3(uv/texel,0));
        float4 hit = mul(float4(clip.xy/clip.w,z,1),InverseViewProjection);
        float depth = perspective ? rcp(hit.w) : dot(CameraTime.xyz-hit.xyz/hit.w,EyeAxis.xyz);
        float gap = z0 + travel*dz - depth;
        if (gap > .012 && gap < .07 + stride*.88)
        {
            // Refine the crossing before reading colour. This avoids jumps of
            // a whole march step in moving reflections at grazing angles.
            [loop] for(int k=0;k<(fast ? 3 : 4);k++)
            {
                float mid = (previous+travel)*.5;
                float4 projected = origin + mid*stepClip;
                float2 at = projected.xy/projected.w*float2(.5,-.5)+.5;
                float zHit = PostDepth.Load(int3(saturate(at)/texel,0));
                float diff = projected.z/projected.w-zHit;
                if (diff > 0) { travel = mid; uv = at; }
                else previous = mid;
            }
            gap = z0+travel*dz-dot(CameraTime.xyz-reconstruct(uv/texel,texel),EyeAxis.xyz);
            border = min(uv,1-uv);
            float fade = smoothstep(0,.1,min(border.x,border.y)) * (1-smoothstep(5,29,travel));
            fade *= 1-smoothstep(.045,.15+stride*.16,abs(gap));
            float3 reflection = PostColor.SampleLevel(PostSampler,uv,0).rgb;
            // Fixed footprint in screen space. Avoid stochastic glints in
            // highlights and widen the reflected lobe with distance.
            float cone = min(6,roughness*roughness*travel*3);
            [branch] if (cone>.45)
            {
                float2 r = texel*cone;
                float2 d = r*float2(1,-1);
                reflection = .28*reflection+.18*(
                    PostColor.SampleLevel(PostSampler,uv+r,0).rgb+
                    PostColor.SampleLevel(PostSampler,uv-r,0).rgb+
                    PostColor.SampleLevel(PostSampler,uv+d,0).rgb+
                    PostColor.SampleLevel(PostSampler,uv-d,0).rgb);
                fade*=1-.6*roughness;
            }
            if(Shot.w>.5) return float3(.06,fade,.24);
            [branch] if (PostLocal.w>.5 && fade>.04)
                reflection = stabilizeReflection(reflection,p,normal,travel,texel,fade,record);
            return lerp(color,reflection,saturate(amount*fade*fresnel));
        }
    }
    return color;
}

float3 lensBlur(float3 color, float2 uv, float2 texel, float depth)
{
    float coc = (Lens.x-depth)/max(depth,.01);
    float radius = saturate(abs(coc)) * Lens.y;
#if !defined(CG_STUDIO) && !defined(CG_STILL)
    // Reserve a sharp band around focus. Preserve distant texture at
    // moderate apertures, while the near circle can grow to the lens limit.
    radius *= coc<0 ? .46 : 1;
#endif
#ifdef CG_STUDIO
    radius = min(12, radius*radius / max(Lens.y*.45, .1));
#endif
    [branch] if (radius < .6) return color;
    float2 dir = float2(1,0);
    float3 sum = color;
    float weight = 1;
    int taps = MaterialOptions.z > .5 ? (radius<1.55 ? 4 : 8) : 12;
    [loop] for (int i=0; i<taps; ++i)
    {
        float2 tap = clamp(uv + dir*texel*radius*sqrt((i+.5)/taps),.5*texel,1-.5*texel);
        // A bilinear tap can straddle a focused silhouette even if its
        // centre passes the depth test. In that case use a matched pair
        // of unfiltered colour and depth from the closest texel centre.
        float4 footprint = PostDepth.GatherRed(PostSampler,tap);
        float nearest = min(min(footprint.x,footprint.y),min(footprint.z,footprint.w));
        float farthest = max(max(footprint.x,footprint.y),max(footprint.z,footprint.w));
        if (farthest-nearest>max(1e-5,.04*(1-nearest))) tap=(floor(tap/texel)+.5)*texel;
        float3 neighbor = reconstruct(tap/texel,texel);
        float z = dot(CameraTime.xyz-neighbor,EyeAxis.xyz);
        // Do not let the sharp foreground bleed into defocused background pixels.
        float dz = max(.04,.06*depth);
        float w = coc>0 ? 1-smoothstep(dz,3*dz,z-depth) : smoothstep(-dz,0,z-depth);
        float3 c = max(0,PostColor.SampleLevel(PostSampler,tap,0).rgb);
        w *= 1+1.2*saturate(dot(c,float3(.2126,.7152,.0722))-.4);
        sum += w*c;
        weight += w;
        dir = float2(-.73737*dir.x-.67549*dir.y,.67549*dir.x-.73737*dir.y);
    }
    return lerp(color,sum/weight,smoothstep(.6,1.45,radius));
}

float outline(float2 uv, float2 texel, float sel)
{
    float2 d = texel*1.65;
    float4 neighbors = float4(
        PostMask.SampleLevel(PostSampler,uv+float2(d.x,0),0).r,
        PostMask.SampleLevel(PostSampler,uv-float2(d.x,0),0).r,
        PostMask.SampleLevel(PostSampler,uv+float2(0,d.y),0).r,
        PostMask.SampleLevel(PostSampler,uv-float2(0,d.y),0).r);
    float lo = min(min(neighbors.x,neighbors.y),min(neighbors.z,neighbors.w));
    float hi = max(max(neighbors.x,neighbors.y),max(neighbors.z,neighbors.w));
    return smoothstep(.18,.59,hi-sel) + .48*smoothstep(.28,.78,sel-lo);
}

float inkDepth(int2 pixel, int id)
{
#if SAMPLES > 1
    return MultisampleDepth.Load(pixel,id);
#else
    return PostDepth.Load(int3(pixel,0));
#endif
}

float celOutline(int2 pixel, int2 size, float coverage)
{
    // Post depth follows the wave surface for focus. Discard ink on crests
    // and on submerged geometry by comparing the sample used in PSDepth.
    [branch] if (PipelineStyle.w > .5)
    {
#if SAMPLES > 1
        float opaque = inkDepth(pixel,0);
#else
        float opaque = OpaqueDepth.Load(int3(pixel,0));
#endif
        if (PostDepth.Load(int3(pixel,0)) < opaque) return 0;
    }
    int radius = (int)ViewMode.z;
    int2 lo = max(pixel-radius,0), hi = min(pixel+radius,size-1);
    // Device-depth change over one pixel of view-space distance. Scale the
    // threshold with zoom and projection instead of the camera's clip range.
    float span = 2*radius*length(InverseViewProjection[1].xyz)/size.y;
    float ortho = span/max(length(InverseViewProjection[2].xyz),1e-6);
    float farZ = -InverseViewProjection[3].w/min(InverseViewProjection[2].w,-1e-6);
    float ink = 0;
    [unroll] for (int id=0; id<SAMPLES; ++id)
    {
        float center = inkDepth(pixel,id);
        if (center >= 1) continue;
        float4 d = float4(inkDepth(int2(lo.x,pixel.y),id),inkDepth(int2(hi.x,pixel.y),id),
                          inkDepth(int2(pixel.x,lo.y),id),inkDepth(int2(pixel.x,hi.y),id));
        // Positive curvature marks only the near side of a depth jump.
        // A sloping plane cancels out, and overlapping parts get a finer line.
        float jump = max(d.x+d.y,d.z+d.w) - 2*center;
        float unit = max(2e-7, EyeAxis.w > .5 ? ortho : span*abs(farZ-center));
        float inner = smoothstep(1.25*unit,3.5*unit,jump);
        ink += any(d >= 1) ? 1 : inner * lerp(.53,.85,smoothstep(6*unit,30*unit,jump));
    }
    // PSPost returns straight alpha. The compositor applies coverage once.
    return saturate(ink/max(1,coverage*SAMPLES));
}

// Sample toward the projected key light. Both widths are in display pixels
// and follow the same supersampling scale as the ink pass.
float3 celContact(float3 color, float2 at, float2 texel, float3 p, float2 masks)
{
    float3 l = SunIntensity.xyz;
    float2 sun = float2(dot(normalize(InverseViewProjection[0].xyz),l),
                       -dot(normalize(InverseViewProjection[1].xyz),l));
    float strength = saturate(length(sun)*2) * saturate(SunIntensity.w) * saturate(max(SunColor.r,max(SunColor.g,SunColor.b)));
    float2 offset = sun * (ViewMode.z/max(length(sun),.35));
    float depth = PostDepth.Load(int3(at,0));
    [branch] if (strength > 0 && depth < 1)
    {
        // Only add a thin rim on the near side of a silhouette. A small
        // depth discontinuity inside the model should not split the paint.
        float2 tap = clamp(at + 3.1*offset,.5,1/texel-.5);
        float pitch = 2*texel.y*length(InverseViewProjection[1].xyz);
        if (EyeAxis.w < .5) pitch *= abs(dot(CameraTime.xyz-p,EyeAxis.xyz));
        float pixelSpan = max(1e-6,pitch*ViewMode.z);
        float behind = dot(p-reconstruct(floor(tap)+.5,texel),EyeAxis.xyz);
        float background = PostDepth.Load(int3(tap,0)) >= 1 ? 1 : smoothstep(45,95,behind/pixelSpan);
        float3 rim = float3(1,.83,.74) * (.22+.32*color);
        color += rim * (strength*background*(1-masks.y));
        [branch] if (masks.y > 0 && Flags.y > .5)
        {
            // Project visible bangs onto the face only. Reject hair behind
            // the cheek or far in front of the character.
            float2 fringe = clamp(at+6*offset,.5,1/texel-.5);
            float hair = PostMask.SampleLevel(PostSampler,fringe*texel,0).b;
            float gap = dot(reconstruct(floor(fringe)+.5,texel)-p,EyeAxis.xyz);
            float distancePx = gap / pixelSpan;
            float contact = smoothstep(-1,1,distancePx)*(1-smoothstep(85,155,distancePx));
            color *= 1 - float3(.19,.36,.33)*(strength*hair*contact*masks.y*(1-masks.x));
        }
    }
    return color;
}

float4 postScene(SkyVertex s, bool fullyLit, out uint2 record)
{
    record = 0;
    uint width,height;
    PostColor.GetDimensions(width,height);
    float2 texel = 1/float2(width,height);
    float2 uv = s.Position.xy * texel;
    float4 sample = PostColor.Load(int3(s.Position.xy,0));
    // MSAA resolves and source-over blending give premultiplied linear RGB.
    // Undo coverage before nonlinear tone mapping for a straight-alpha bitmap.
    float coverage = ViewMode.y > .5 ? saturate(sample.a) : 1;
    if (coverage <= 0) return 0;
    float4 maskSample = PostMask.Load(int3(s.Position.xy,0));
    float3 color = max(sample.rgb, 0) / coverage;
    if (CameraTime.w < -5 && ViewMode.x < .5) return float4(toneMap(color * Effects.x), coverage);
    float edge = 0;
    [branch] if (SceneFlags.z > 0) edge = saturate(outline(uv,texel,maskSample.r));
    float3 selectionColor = float3(1,.515,.068);
    [branch] if (ViewMode.x > .5)
    {
        // Base color is linear in the scene buffer. Encoded normal components
        // already represent display values. Preserve the editor outline in both.
        color = saturate(color);
        if (ViewMode.x == 1) color = encodeSRGB(color);
        return float4(lerp(color,selectionColor,edge), coverage);
    }
    if (Lens.z > .5) return float4(lerp(toneMap(color * Effects.x), selectionColor, edge), coverage);
    float exposure = Effects.x;
    [branch] if (PostMeter.w > 0) exposure *= exp2(PostExposure.Load(int3(0,0,0))*PostMeter.w);
    float3 p = reconstruct(s.Position.xy,texel);
    if(Shot.z>.5)
    {
        float delta=dot(CameraTime.xyz-p,EyeAxis.xyz)-Lens.x;
        float3 band=delta<0 ? float3(.1,.4,1) : float3(1,.35,.09);
        return float4(lerp(float3(.1,1,.29),band,smoothstep(.004,.04,abs(delta)/max(.05,Lens.x))),coverage);
    }
    // Gather scene colour before adding in-scattering, contact and
    // reflections. Reading raw neighbours after these erased all three.
    [branch] if (Lens.y > 0) color = lensBlur(color,uv,texel,dot(CameraTime.xyz-p,EyeAxis.xyz));
    float range = length(p-CameraTime.xyz);
    float slope = abs(ddx(range))+abs(ddy(range));
    bool postOcclusion = !fullyLit;
#if SAMPLES == 1
    // A zero roughness denotes a forward result stored in the G-buffer.
    // Its lighting could not sample opaque depth while the DSV was bound.
    [branch] if (!fullyLit && MaterialOptions.z > 1.5)
        postOcclusion = GBase.Load(int3(s.Position.xy,0)).w == 0;
#endif
    bool contact = postOcclusion && QualityOptions.y>0 && PipelineStyle.z<.5 && range<32;
    float3 normal = 0;
    [branch] if (contact)
    {
        normal=surfaceNormal(s.Position.xy,texel,p);
        color*=contactVisibility(PostDepth,texel,p,normal,range);
    }
    [branch] if (!fullyLit && PipelineStyle.z > .5)
        color = celContact(color,s.Position.xy,texel,p,maskSample.ba);
    float reflection = maskSample.g * Grade.w;
    float lum = dot(color, float3(.2126,.7152,.0722));
    float aoRange = lerp(20,84,saturate(SunColor.w));
    bool useAO = postOcclusion && Effects.z > 0 && range < aoRange && lum < 2.0;
    [branch] if (useAO || reflection > .08)
    {
        bool rangeAO = MaterialOptions.z > .5;
        [branch] if (!contact && (!rangeAO || reflection > .08)) normal = surfaceNormal(s.Position.xy,texel,p);
        [branch] if (useAO)
        {
            float ao;
            [branch] if (rangeAO) ao = rangeOcclusion(s.Position.xy,texel,range,slope);
            else ao = filterOcclusion(s.Position.xy,texel,p,normal,range);
#ifdef CG_STUDIO
            ao *= 1-.72*smoothstep(5,11,range);
#endif
            ao *= (1-smoothstep(.65*aoRange,aoRange,range)) * (1-smoothstep(.6,2.0,lum));
#ifdef CG_STILL
            // Use a continuous radius for macro photography, with less dither on petals.
            ao *= lerp(.13,1,smoothstep(1.7,5,range));
#endif
            // Limit obscurance to a diffuse ambient estimate and composite
            // reflections afterwards so glass and bright speculars stay clean.
            color -= min(color,.48*Sky.w) * min(.62,ao*1.27*Effects.z);
        }
        if(Shot.w>.5 && reflection>.08)
            return float4(traceReflection(float3(.8,.15,.04),p,normal,EyeAxis.w>.5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p),texel,reflection,record),coverage);
        [branch] if (reflection > .08)
            color = traceReflection(color,p,normal,EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p),texel,reflection,record);
    }
    // Occluders affect the surface, not the air between it and the lens.
    if(Shot.w>.5) return float4(.025,.035,.065,coverage);
    [branch] if (QualityOptions.z+QualityOptions.w>0) color=composeAtmosphere(color,p,uv);
    [branch] if (Effects.y > 0)
    {
        // Project the emissive centers into the camera's viewing ray. Attenuate
        // foreground halos if the lamp is behind a solid wall or out of view.
        float3 ray = EyeAxis.w > .5 ? -EyeAxis.xyz : normalize(s.Ray);
        float3 origin = EyeAxis.w > .5 ? p-ray*dot(p-CameraTime.xyz,ray) : CameraTime.xyz;
        float3 scatter = 0;
#ifdef CG_STUDIO
        [loop] for (uint m=0; m<(uint)SceneFlags.y; m++)
        {
            LocalLight lamp = LocalLights[m];
            if (lamp.Filter.y==0) continue;
            float3 off = lamp.PositionRange.xyz - origin;
            float z = dot(off,ray);
            float3 diff = off - z*ray;
            float clear = smoothstep(-.4,.24,range-z)*saturate(z);
            float3 hue = lamp.RadianceInner.rgb*abs(lamp.Filter.y);
            if (hue.x>hue.z*2.9 && lamp.PositionRange.z < -3.2) scatter += hue*clear*.023*exp2(-dot(diff,diff)*5);
        }
#endif
        // The host fills the six lamp slots contiguously. Skip the analytic
        // halo calculation for every pixel when the scene only uses bloom.
        [branch] if (Lights[0].w > 0)
        [unroll] for (int i=0; i<6; ++i)
        {
            float3 delta = Lights[i].xyz-origin;
            float along = dot(ray,delta);
            float3 perp = delta-ray*along;
            float radius = Lights[i].w;
            float spread = radius > 1.95 ? 5.7 : 10;
            float clear = smoothstep(-.52,-.17,range-along) * saturate(along);
            float falloff = exp2(-dot(perp,perp)*spread);
            float3 hue = radius > 1.95 ? fromSRGB(float3(.409,.111,.008)) : fromSRGB(float3(.769,.385,.087));
            if (radius > 0) scatter += hue * falloff * clear;
        }
        color += scatter * Effects.y;
        color += PostBloom.SampleLevel(PostSampler,uv,0).rgb * PostGlow.rgb * (.24*Effects.y);
    }
#ifdef CG_STILL
    color = stillHaze(color, normalize(s.Ray), range, s.Position.xy);
#endif
#ifdef CG_STUDIO
    // Short HDR bloom for small moving highlights. Real depth is retained for the focus pass.
    [branch] if (Effects.y > 0)
    {
    float3 glint = 0;
    [unroll] for(int k=0;k<8;++k)
    {
        float2 offset = float2(cos(k*2.39996),sin(k*2.39996))*(1.2+k*1.05);
        float3 g = max(PostColor.SampleLevel(PostSampler,uv+offset*texel,0).rgb, 0);
        float peak = max(g.r, max(g.g, g.b)) * exposure;
        glint += g * smoothstep(.85, 1.6, peak) * min(peak, 8.0) / max(peak, 1e-4);
    }
    color += glint * float3(.22,.08,.024) * Effects.y;
    }
#endif
    // Apply exposure, lens vignette and white balance in linear HDR, then tone map and sRGB-encode.
    [branch] if (PostLocal.x > 0)
    {
        // Limit the low-frequency adjustment to one stop. On sharp boundaries
        // bias towards the actual pixel so a bright window cannot darken its sill.
        float neighbourhood = LocalMeter.SampleLevel(PostSampler,uv,0);
        float sceneLog = log2(max(1e-5,dot(color,float3(.2126,.7152,.0722))));
        float localLog = clamp(neighbourhood,sceneLog-1.5,sceneLog+1.5);
        float offset = clamp(-.38*(localLog+log2(exposure/.18)),-1,1);
        exposure *= exp2(offset*PostLocal.x);
    }
    color *= exposure * PostFilter.rgb;
    float2 center = uv*2-1;
    float vignette = smoothstep(.28,1.93,dot(center,center));
    color *= 1 - vignette * float3(.24,.19,.15)*Effects.w;
    color *= float3(1+Grade.z*.22,1,1-Grade.z*.22);
    color = toneMap(color);
    color = lerp(color, smoothstep(0,1,color),.173);
    color = lerp(dot(color,float3(.2126,.7152,.0722)),color,Grade.x);
    color = (color-.5)*Grade.y+.5;
    float3 beforeLut = color;
    [branch] if (PostFilter.w > 0)
        color += (applyColorLut(ColorLut,beforeLut)-beforeLut)*PostFilter.w;
    [branch] if (PostPreviousLook.x > 0)
        color += (applyColorLut(PreviousColorLut,beforeLut)-beforeLut)*PostPreviousLook.x;
    [branch] if (!fullyLit && PipelineStyle.z > .5)
        color = lerp(color,color*float3(.21,.14,.25)+float3(.022,.014,.04),
                     celOutline(int2(s.Position.xy),int2(width,height),coverage));
    return float4(lerp(saturate(color),selectionColor,edge),coverage);
}

float4 PSPost(SkyVertex s, out uint2 record : SV_TARGET1) : SV_TARGET0
{
    return postScene(s,false,record);
}

// High60 HDRP with no forward overrides. Compile out the G-buffer lookup,
// contact march, ambient occlusion resolve and toon-only paths entirely.
float4 PSPostLit(SkyVertex s, out uint2 record : SV_TARGET1) : SV_TARGET0
{
    return postScene(s,true,record);
}
