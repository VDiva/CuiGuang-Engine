// CuiGuang • D3D11 forward and deferred passes. Positions are right handed, Y-up.
// CPU colors are sRGB. Light accumulation and BRDF evaluation are linear.
struct LocalLight
{
    float4 PositionRange;
    float4 RadianceInner;
    float4 AxisOuter;
    float4 Shadow;       // one-based first slice, shadow texel size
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
    float4 WaterMirror;  // plane Y, pass (-1 mirror, 0 off, 1 main), inverse viewport size
    float4 Weather;      // rain, snow, thunderstorm, fog
    float4 Atmosphere;   // signed wind, lightning flash, cloud cover, daylight
    float4 TileScale;
    uint4 TileLights[72];
    float4 PipelineStyle; // x: lightweight shadows, y: filmic, z: cel shading, w: cel wave depth
    float4 ViewMode;      // x: SceneViewMode (0 lit, 1 unlit, 2 world normals), y: external background, z: ink radius in pixels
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
};
// Mirrors ToonMaterialKind. Zero selects the unmodified generic path.
static const float TOON_SKIN = 2, TOON_FACE = 3, TOON_HAIR = 4, TOON_CLOTH = 5, TOON_METAL = 6;
Buffer<float> HeadWeights : register(t27);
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
Texture2D<float4> ReflectionProbe : register(t26);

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
    [branch] if (y > .02)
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
        // Soften the toe without raising black or changing the shoulder. The
        // linear segment of sRGB keeps low radiance from clipping to black.
        float3 toe = lerp(.09,.03,smoothstep(0,.12,x));
        float3 linearColor = saturate((x*(2.51*x+toe))/(x*(2.43*x+.59)+.14));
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
ShadowVertex shadowVertex(Vertex v, float4x4 world, float4x4 light)
{
    ShadowVertex o;
    float4 p = mul(float4(framePosition(v),1), world);
    o.WorldPos = p.xyz;
    o.Position = mul(p, light);
    o.UV = v.UV * UVTransform.xy + UVTransform.zw;
    o.Color = saturate(v.Color);
    o.Color.a = saturate(v.Color.a * Tint.a);
    return o;
}

void PSShadowMask(ShadowVertex s)
{
    float alpha = ObjectFlags.y > .5 ? BaseColorTexture.Sample(BaseColorSampler,s.UV).a : 1;
    clip(s.Color.a * alpha - RenderFlags.y);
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
    clip(s.Color.a * tex.a - RenderFlags.y);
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
    return shadowVertex(v,Instances[id].World,LightViewProjection);
}

ShadowVertex VSFarShadowBatch(Vertex v, uint id : SV_InstanceID)
{
    return shadowVertex(v,Instances[id].World,FarLightViewProjection);
}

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
    o.UV = v.UV * UVTransform.xy + UVTransform.zw;
    return o;
}

Surface VSMain(Vertex v, uint vertexId : SV_VertexID) { return vertexSurface(v,World,NormalMatrix,Tint,vertexId); }
Surface VSBatch(Vertex v, uint id : SV_InstanceID, uint vertexId : SV_VertexID)
{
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
    float4x4 m = Palette[inf.joints.x].transform * inf.weights.x;
    [unroll] for (int i=1; i<4; i++)
        if (inf.weights[i] > 0) m += Palette[inf.joints[i]].transform * inf.weights[i];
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
    [branch] if (PipelineStyle.x > .5)
    {
        // One hardware-filtered comparison instead of the five-tap shadow kernel.
        float nearVis = ShadowMap.SampleCmpLevelZero(ShadowSampler,uv,depth);
        if (split > 0) return lerp(nearVis,distantVisibility(p,nl),split);
        return nearVis;
    }
    float2 o = Flags.x * float2(.38, 1.12);
    float vis = ShadowMap.SampleCmpLevelZero(ShadowSampler, uv, depth) * 2;
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + o, depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv - o, depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(o.y,-o.x), depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(-o.y,o.x), depth);
    [branch] if (split > 0) return lerp(vis / 6,distantVisibility(p,nl),split);
    return vis / 6;
}

// Gather one diffuse bounce in the sun's orthographic projection. Each
// sample represents a disk sector of *projected* area, which already
// includes the incident cosine. Off-camera surfaces contribute as well.
float3 gatherSun(float3 q, float3 n, float4x4 light, float texel,
                 Texture2D<float> depths, Texture2D<float4> reflectors)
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
    const int count = 24;
    const float radius = 5;
    float2 dir = float2(.8,.6);
    [loop] for (int i = 0; i < count; ++i)
    {
        float r = (i+.5)*(radius/count);
        float2 uv = center + dir * r * scale;
        dir = float2(-.737369*dir.x-.675490*dir.y,.675490*dir.x-.737369*dir.y);
        if (any(uv < 0) || any(uv >= 1)) continue;
        int3 at = int3(uv/texel,0);
        float depth = depths.Load(at);
        if (depth >= 1) continue;
        float2 d = (at.xy+.5)*texel-center;
        float3 delta = x*d.x+y*d.y+z*(depth-q.z);
        float dist2 = max(dot(delta,delta),1e-5);
        float3 wi = delta*rsqrt(dist2);
        float4 data = reflectors.Load(at);
        float2 oct = data.zw*2-1;
        float3 source = float3(oct,1-abs(oct.x)-abs(oct.y));
        if (source.z < 0) source.xy = octFold(source.xy);
        float cosine = saturate(dot(n,wi)-.025)*saturate(-dot(normalize(source),wi)-.025);
        uint bits = (uint)round(data.x*255) | ((uint)round(data.y*255) << 8);
        float3 albedo = float3(bits >> 11,(bits >> 5) & 63,bits & 31)/float3(31,63,31);
        // Sector area divided by pi. A finite footprint bounds near-field energy.
        float area = 2*r*radius/count;
        float weight = cosine * area/(dist2+area*.65) * saturate(1-dist2/49);
        irradiance += albedo*albedo*weight;
    }
    return irradiance;
}

float3 bouncedSun(float3 p, float3 n)
{
    float3 q = mul(float4(p,1),LightViewProjection).xyz;
    float edge = max(max(abs(q.x),abs(q.y)),abs(q.z*2-1));
    float blend = smoothstep(.72,.98,edge);
    if (SceneFlags.w > 0) blend = max(blend,smoothstep(15,21,dot(CameraTime.xyz-p,EyeAxis.xyz)));
    float3 result = 0;
    [branch] if (blend < 1)
        result += (1-blend)*gatherSun(q,n,LightViewProjection,Flags.x,ShadowMap,NearReflectors);
    [branch] if (blend > 0 && SceneFlags.w > 0)
    {
        q = mul(float4(p,1),FarLightViewProjection).xyz;
        float fade = 1-smoothstep(.92,1,max(max(abs(q.x),abs(q.y)),abs(q.z*2-1)));
        if (fade > 0) result += blend*fade*gatherSun(q,n,FarLightViewProjection,SceneFlags.w,FarShadowMap,FarReflectors);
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
float3 mappedNormal(Surface s, float3 n)
{
    float3 dx = ddx(s.WorldPos), dy = ddy(s.WorldPos);
    float2 du = ddx(s.UV), dv = ddy(s.UV);
    float det = du.x * dv.y - dv.x * du.y;
    float3 map = NormalMap.Sample(BaseColorSampler,s.UV).xyz*2-1;
    float3 t = (dx * dv.y - dy * du.y) * sign(det);
    t -= n * dot(t,n);
    if (dot(t,t) < 1e-22) return n;
    t = normalize(t);
    float3 b = cross(n,t);
    b *= sign(dot(b,(dy * du.x - dx * dv.x) * sign(det)));
    return normalize((t*map.x + b*map.y) * ObjectFlags.z + n*max(map.z,.001));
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
    float4 LocalReflection;
    float3 Base;
    float3 Normal;
    float Roughness;
    float Metallic;
    float AO;
    float3 Transmission;
    float Emission;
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

float3 localLighting(SurfaceMaterial m, float3 p, float3 v, float2 pixel)
{
    float3 n = m.Normal;
    float3 diffuse = m.Base*(1-m.Metallic), f0 = lerp(.04,m.Base,m.Metallic);
    bool cel = PipelineStyle.z > .5 && m.Kind != MODEL_WATER;
    float3 sum = 0;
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
        float3 d = source.PositionRange.xyz - p;
        float d2 = dot(d,d);
        float range2 = source.PositionRange.w * source.PositionRange.w;
        if (d2 < range2 && d2 > .000001 && dot(d,n) > 0)
        {
            float3 l = d * rsqrt(d2);
            float fade = saturate(1 - d2/range2);
            float att = fade*fade / max(.05,d2);
            if (source.AxisOuter.w > -1)
                att *= smoothstep(source.AxisOuter.w,source.RadianceInner.w,dot(-l,source.AxisOuter.xyz));
            [branch] if (source.Shadow.x > 0 && att > 0)
                att *= localVisibility(source,p,d,dot(l,n));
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
                sum += directBRDF(diffuse,f0,m.Roughness,n,v,l) * source.RadianceInner.rgb * att;
        }
    }
    return sum;
}

SurfaceMaterial readMaterial(Surface s, float3 v, out float alpha, out float nl)
{
    SurfaceMaterial result = (SurfaceMaterial)0;
    nl = 0;
    float4 texSample;
    if (RenderFlags.z > 1.5)
    {
        // Keep bilinear filtering inside each cell. Lower mip levels of
        // tightly packed atlases also contain colours from adjacent tiles.
        float2 cell = floor(s.UV / Grain.xy) * Grain.xy;
        float2 inset = min(Grain.zw, .5 * Grain.xy);
        float2 uv = clamp(s.UV, cell + inset, cell + Grain.xy - inset);
        texSample = BaseColorTexture.SampleLevel(BaseColorSampler, uv, 0);
    }
    else
        texSample = ObjectFlags.y > .5 ? BaseColorTexture.Sample(BaseColorSampler, s.UV) : float4(1, 1, 1, 1);
    float3 base = s.Color.rgb * texSample.rgb;
    alpha = s.Color.a * texSample.a;
    bool transparent = RenderFlags.x > .5;
    if (transparent)
    {
        if (alpha <= .001) discard;
    }
    else
    {
        clip(alpha - RenderFlags.y);
    }
    if (RenderFlags.z > .5 || ViewMode.x == 1)
    {
        result.Base = base;
        result.Normal = normalize(s.Normal);
        return result;
    }
    float3 p = s.WorldPos;
    float3 n = normalize(s.Normal);
    if (dot(n,v) < 0) n = -n;
    [branch] if (ObjectFlags.z > 0) n = mappedNormal(s,n);
    nl = saturate(dot(n,SunIntensity.xyz));
    float rough = clamp(Material.x,.095,1), metal = saturate(Material.y);
    float materialAO = 1;
    [branch] if (ObjectFlags.w > 0)
    {
        float3 orm = PackedORM.Sample(BaseColorSampler,s.UV).rgb;
        materialAO = orm.r;
        rough = max(.095,rough * orm.g);
        metal *= orm.b;
    }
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
        weatherSurface(p,n,base,rough,metal);
    }
    result.Base = base;
    result.Normal = n;
    result.Roughness = rough;
    result.Metallic = metal;
    result.AO = materialAO;
    result.Transmission = Transmission.rgb;
    result.Emission = Material.z;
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

float3 shadeMaterial(SurfaceMaterial m, float3 p, float3 v, float2 pixel, float vis,
                     float3 waterColor, float flow)
{
    float3 base = m.Base, n = m.Normal, l = SunIntensity.xyz;
    float rough = m.Roughness, metal = m.Metallic, materialAO = m.AO;
    float3 color = waterColor;
    [branch] if (PipelineStyle.z > .5 && m.Kind != MODEL_WATER)
        color = celLighting(m,v,vis);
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
        [branch] if (SceneFlags.x > 0)
        {
            ambient = environment(n,.89)*Sky.z;
            env = environment(refl,rough)*Sky.z;
        }
        ambient = lerp(ambient,m.StaticAmbient.rgb,m.StaticAmbient.a);
        env = lerp(env,m.LocalReflection.rgb,m.LocalReflection.a);
        float edge = pow5(1 - saturate(dot(n,v)));
        float3 fresnel = f0 + (max(1-rough,f0) - f0) * edge;
        float3 IBL = diffuse * ambient + fresnel * env * (1 - .85*rough);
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
        color = IBL * (.30 + .70*SunIntensity.w) + sun * direct * vis;
        [branch] if (SunColor.w > 0)
            color += diffuse * sun * bouncedSun(p,n) * (materialAO * SunColor.w);
        color = surfaceLighting(color,base,n,v,l,p,rough,vis,m.Kind,m.Transmission) + base * m.Emission;
    }
    [branch] if (SceneFlags.y > 0)
        color += localLighting(m,p,v,pixel);
    color = surfaceAtmosphere(color,base,p,v,l,m.Kind,m.Emission,flow);
    color = weatherHaze(color,p);
    if (m.Selected)
        color = lerp(color, fromSRGB(float3(1,.72,.32)), .048);
    if (Flags.z > .5 && n.y > .625)
        color = grid(color, p.xz);
    return max(color,0);
}

SceneOutput PSMain(Surface s)
{
    float3 p = s.WorldPos;
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float alpha, nl;
    SurfaceMaterial m = readMaterial(s,v,alpha,nl);
    SceneOutput output;
    [branch] if (ViewMode.x > .5 || RenderFlags.z > .5)
    {
        float3 rgb = ViewMode.x > 1.5 ? .5 + .5*m.Normal : m.Base;
        if (Flags.z > .5 && RenderFlags.z < .5 && m.Normal.y > .625)
            rgb = grid(rgb, p.xz);
        output.Color = float4(rgb, RenderFlags.x > .5 || RenderFlags.z > .5 ? alpha : 1);
        output.Mask = float4(ObjectFlags.x,0,0,0);
        return output;
    }
    float vis = visibility(p,nl);
    [branch] if (ProbeAmbient.w > 0)
    {
        float3 r = reflect(-v,m.Normal);
        float2 at = float2(.5+atan2(r.z,r.x)/6.2831853, .5-asin(clamp(r.y,-1,1))/3.14159265);
        at.y = clamp(at.y,.001,.999);
        m.LocalReflection = float4(ReflectionProbe.SampleLevel(BaseColorSampler,at,m.Roughness*4).rgb,ProbeAmbient.w);
        m.StaticAmbient = ProbeAmbient;
    }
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
        if (BakeScale.w > 0) vis = min(vis,baked.a);
    }
    float3 water = 0;
    [branch] if (surfaceIsWater())
        water = surfaceWater(p,v,vis,m.Base,s.LocalPos,s.Position.xy,s.Compression,m.Normal);
    float3 color = shadeMaterial(m,p,v,s.Position.xy,vis,water,Grain.w);
    output.Color = float4(color, RenderFlags.x > .5 ? alpha : 1.0);
    float cover = RenderFlags.x > .5 ? alpha : 1;
    output.Mask = float4(m.Selected ? 1.0 : 0.0, saturate(surfaceReflection(m.Roughness,m.Metallic)),
                         m.Cel.x == TOON_HAIR ? cover : 0, m.Face*cover);
    return output;
}

#ifndef SAMPLES
#define SAMPLES 1
#endif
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

float3 traceReflection(float3 color, float3 p, float3 normal, float3 view, float2 texel, float amount)
{
    float3 dir = reflect(-view,normal);
    float3 pointOnRay = p + normal*.055;
    float stride = .09;
    [loop] for (int i=0; i<24; ++i)
    {
        pointOnRay += dir*stride;
        stride *= 1.19;
        float4 clip = mul(float4(pointOnRay,1),ViewProjection);
        if (clip.w <= 0 || clip.z < 0 || clip.z > clip.w) break;
        float2 uv = clip.xy / clip.w * float2(.5,-.5) + .5;
        float2 border = min(uv,1-uv);
        if (min(border.x,border.y) <= 0) break;
        float3 hit = reconstruct(uv/texel,texel);
        float gap = dot(hit-pointOnRay,EyeAxis.xyz);
        if (gap > .012 && gap < .07 + stride*.88)
        {
            float fade = smoothstep(0,.14,min(border.x,border.y)) * (1-i/24.0);
            float fresnel = .26+.74*pow5(1-saturate(dot(view,normal)));
            float3 reflection = PostColor.SampleLevel(PostSampler,uv,0).rgb;
            return lerp(color,reflection,saturate(amount*fade*fresnel));
        }
    }
    return color;
}

float3 lensBlur(float3 color, float2 uv, float2 texel, float depth)
{
    float radius = saturate(abs(depth-Lens.x)/max(depth,.01)) * Lens.y;
#ifdef CG_STUDIO
    radius = min(12, radius*radius / max(Lens.y*.45, .1));
#endif
    if (radius < .55) return color;
    float2 dir = float2(1,0);
    float3 sum = color;
    float weight = 1;
    [unroll] for (int i=0; i<12; ++i)
    {
        float2 tap = uv + dir*texel*radius*sqrt((i+.5)/12);
        float3 neighbor = reconstruct(tap/texel,texel);
        float z = dot(CameraTime.xyz-neighbor,EyeAxis.xyz);
        // Do not let the sharp foreground bleed into defocused background pixels.
        float w = smoothstep(-.4,0,z-depth);
        sum += w * PostColor.SampleLevel(PostSampler,tap,0).rgb;
        weight += w;
        dir = float2(-.73737*dir.x-.67549*dir.y,.67549*dir.x-.73737*dir.y);
    }
    return sum/weight;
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

float4 PSPost(SkyVertex s) : SV_TARGET
{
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
    float3 p = reconstruct(s.Position.xy,texel);
    [branch] if (PipelineStyle.z > .5)
        color = celContact(color,s.Position.xy,texel,p,maskSample.ba);
    float range = length(p-CameraTime.xyz);
    [branch] if (Lens.y > 0) color = lensBlur(color,uv,texel,dot(CameraTime.xyz-p,EyeAxis.xyz));
    float reflection = maskSample.g * Grade.w;
    float lum = dot(color, float3(.2126,.7152,.0722));
    float aoRange = lerp(20,84,saturate(SunColor.w));
    bool useAO = Effects.z > 0 && range < aoRange && lum < 2.0;
    [branch] if (useAO || reflection > .08)
    {
        float3 normal = surfaceNormal(s.Position.xy,texel,p);
        [branch] if (reflection > .08)
            color = traceReflection(color,p,normal,EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p),texel,reflection);
        [branch] if (useAO)
        {
            float ao = occlusion(s.Position.xy,texel,p,range,normal);
#ifdef CG_STUDIO
            ao *= 1-.72*smoothstep(5,11,range);
#endif
            ao *= (1-smoothstep(.65*aoRange,aoRange,range)) * (1-smoothstep(.6,2.0,lum));
#ifdef CG_STILL
            // Use a continuous radius for macro photography, with less dither on petals.
            ao *= lerp(.13,1,smoothstep(1.7,5,range));
#endif
            color *= 1 - min(.62,ao*1.27*Effects.z) * float3(1,.936,.853);
        }
    }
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
            float3 off = lamp.PositionRange.xyz - origin;
            float z = dot(off,ray);
            float3 diff = off - z*ray;
            float clear = smoothstep(-.4,.24,range-z)*saturate(z);
            float3 hue = lamp.RadianceInner.rgb;
            if (hue.x>hue.z*2.9 && lamp.PositionRange.z < -3.2) scatter += hue*clear*.023*exp2(-dot(diff,diff)*5);
        }
#endif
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
        // Linear HDR highlight bloom (threshold evaluated in exposed linear space).
        float2 dir = float2(1,0);
        float3 glow = 0;
        [unroll] for (int j=0;j<15;j++)
        {
            float2 offset = dir*(.0034+.00114*j) * float2(1/Flags.w,1);
            float3 source = max(PostColor.SampleLevel(PostSampler,uv+offset,0).rgb, 0);
            float3 exposed = source * Effects.x;
            float peak = max(exposed.r, max(exposed.g, exposed.b));
            float mask = smoothstep(.75, 1.45, peak) * min(peak, 8.0) / max(peak, 1e-4);
            glow += source * mask;
            dir = float2(-.73737*dir.x-.67549*dir.y,.67549*dir.x-.73737*dir.y);
        }
        color += (glow / 15.0) * float3(.36,.24,.14) * Effects.y;
    }
#ifdef CG_STILL
    color = stillHaze(color, normalize(s.Ray), range, s.Position.xy);
#endif
#ifdef CG_STUDIO
    // Short HDR bloom for small moving highlights. Real depth is retained for the focus pass.
    float3 glint = 0;
    [unroll] for(int k=0;k<8;++k)
    {
        float2 offset = float2(cos(k*2.39996),sin(k*2.39996))*(1.2+k*1.05);
        float3 g = max(PostColor.SampleLevel(PostSampler,uv+offset*texel,0).rgb, 0);
        float peak = max(g.r, max(g.g, g.b)) * Effects.x;
        glint += g * smoothstep(.85, 1.6, peak) * min(peak, 8.0) / max(peak, 1e-4);
    }
    color += glint * float3(.22,.08,.024) * Effects.y;
#endif
    // Apply exposure, lens vignette and white balance in linear HDR, then tone map and sRGB-encode.
    color *= Effects.x;
    float2 center = uv*2-1;
    float vignette = smoothstep(.28,1.93,dot(center,center));
    color *= 1 - vignette * float3(.24,.19,.15)*Effects.w;
    color *= float3(1+Grade.z*.22,1,1-Grade.z*.22);
    color = toneMap(color);
    color = lerp(color, smoothstep(0,1,color),.173);
    color = lerp(dot(color,float3(.2126,.7152,.0722)),color,Grade.x);
    color = (color-.5)*Grade.y+.5;
    [branch] if (PipelineStyle.z > .5)
        color = lerp(color,color*float3(.21,.14,.25)+float3(.022,.014,.04),
                     celOutline(int2(s.Position.xy),int2(width,height),coverage));
    return float4(lerp(saturate(color),selectionColor,edge),coverage);
}
