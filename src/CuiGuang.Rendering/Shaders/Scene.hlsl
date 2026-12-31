// CuiGuang • D3D11 forward pass. Positions are right handed, Y-up.
// CPU colors are sRGB. Light accumulation and BRDF evaluation are linear.
struct LocalLight
{
    float4 PositionRange;
    float4 RadianceInner;
    float4 AxisOuter;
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
    LocalLight LocalLights[16];
};
cbuffer ObjectData : register(b1)
{
    row_major float4x4 World;
    row_major float4x4 NormalMatrix;
    float4 Tint;
    float4 Material;    // roughness, metallic, emission, surface type
    float4 ObjectFlags; // selected, base color texture, normal strength, ORM texture
    float4 UVTransform;
};
struct Pose
{
    row_major float4x4 World;
    row_major float4x4 Normal;
};
cbuffer InstanceData : register(b2) { Pose Instances[128]; };
Texture2D<float> ShadowMap : register(t0);
SamplerComparisonState ShadowSampler : register(s0);
Texture2D<float4> BaseColorTexture : register(t1);
SamplerState BaseColorSampler : register(s1);
Texture2D<float4> NormalMap : register(t4);
Texture2D<float4> PackedORM : register(t5);
Texture2D<float4> Panorama : register(t6);
Texture2D<float> FarShadowMap : register(t7);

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
    float3 Albedo : COLOR;
    float3 LocalPos : TEXCOORD2;
    float2 UV : TEXCOORD3;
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
    float3 sample = Panorama.SampleLevel(BaseColorSampler,uv,roughness * max(0,SceneFlags.x-2)).rgb;
    return Lens.w > .5 ? sample : fromSRGB(sample);
}

float3 display(float3 c)
{
    // Soft highlight shoulder with a long linear interval for saturated pigments.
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
    return lerp(c, ink, mask * .45);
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

// CG_STILL_FUNCTIONS
float4 PSSky(SkyVertex input) : SV_TARGET
{
    if (CameraTime.w < -5) return float4(48,52,58,255) / 255;
    float3 r = EyeAxis.w > .5 ? -EyeAxis.xyz : normalize(input.Ray);
    float3 sky;
    [branch] if (SceneFlags.x > 0) sky = display(environment(r,0)*Sky.z*Effects.x);
    else
    {
#ifdef CG_STILL
        sky = photoSky(r);
#else
        sky = sunset(r);
        sky = lerp(sky, float3(.07,.148,.21),smoothstep(.05,.45,-r.y));
        sky *= sqrt(saturate(.20 + .80*SunIntensity.w)*Sky.z*Effects.x);
#endif
    }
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
    return float4(sky, 1);
}

float3 framePosition(Vertex v)
{
#ifdef CG_STUDIO
    if(Material.w==17)
    {
        float t=frac(v.UV.x+CameraTime.w*1.58);
        v.Position.y+=4*t*(1-t)*v.UV.y;
        v.Position.x-=t*.41;
        v.Position.z+=sign(v.Position.z)*t*.12;
    }
#endif
    return v.Position;
}
float4 VSShadow(Vertex v) : SV_POSITION
{
    return mul(mul(float4(framePosition(v),1), World), LightViewProjection);
}

float4 VSFarShadow(Vertex v) : SV_POSITION
{
    return mul(mul(float4(framePosition(v),1), World), FarLightViewProjection);
}

float4 VSShadowBatch(Vertex v, uint id : SV_InstanceID) : SV_POSITION
{
    return mul(mul(float4(framePosition(v),1), Instances[id].World), LightViewProjection);
}

float4 VSFarShadowBatch(Vertex v, uint id : SV_InstanceID) : SV_POSITION
{
    return mul(mul(float4(framePosition(v),1), Instances[id].World), FarLightViewProjection);
}

Surface vertexSurface(Vertex v, float4x4 world, float4x4 normal)
{
    Surface o;
    float4 p = mul(float4(framePosition(v),1), world);
    o.Position = mul(p, ViewProjection);
    o.WorldPos = p.xyz;
    o.Normal = mul(float4(v.Normal,0), normal).xyz;
    o.Albedo = saturate(v.Color.rgb * Tint.rgb);
    o.LocalPos = v.Position;
    o.UV = v.UV * UVTransform.xy + UVTransform.zw;
    return o;
}

Surface VSMain(Vertex v) { return vertexSurface(v,World,NormalMatrix); }
Surface VSBatch(Vertex v, uint id : SV_InstanceID)
{
    return vertexSurface(v,Instances[id].World,Instances[id].Normal);
}

float distantVisibility(float3 p, float nl)
{
    float3 q = mul(float4(p,1),FarLightViewProjection).xyz;
    float2 uv = q.xy * float2(.5,-.5) + .5;
    if (any(uv < 0) || any(uv > 1) || q.z < 0 || q.z > 1) return 1;
    float z = q.z - max(.00015,(1-nl)*.00045);
    float2 d = SceneFlags.w * float2(.58,.34);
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
    float2 o = Flags.x * float2(.38, 1.12);
    float vis = ShadowMap.SampleCmpLevelZero(ShadowSampler, uv, depth) * 2;
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + o, depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv - o, depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(o.y,-o.x), depth);
    vis += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(-o.y,o.x), depth);
    [branch] if (split > 0) return lerp(vis / 6,distantVisibility(p,nl),split);
    return vis / 6;
}

float pow5(float x) { float s=x*x; return s*s*x; }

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
    float3 base = lerp(float3(.008,.227,.282), color*.57,.38);
    float separation = length(r.xz-SunIntensity.xz);
    float3 reflection = lerp(float3(.116,.37,.419),float3(1,.61,.24),exp2(-4.8*separation));
    float bright = exp2(-21*separation);
    float glint = exp2(-49*length(r-SunIntensity.xyz));
    float3 col = lerp(base, reflection, fres * .87 + .12);
    col *= (.91 + vis*.09) * (1 + ripple*4.8);
    col = lerp(col,float3(.081,.34,.376), saturate(v.y)*.17);
    col += float3(1,.565,.146) * (glint*6+bright*fres*.52) * vis;
    [branch] if (SceneFlags.x > 0)
        col = lerp(col, environment(r,.13)*Sky.z, .18+.73*fres);
    return col * (.34+.66*SunIntensity.w);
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

float3 localLighting(float3 p, float3 n, float3 v, float3 diffuse, float3 f0, float rough)
{
    float3 sum = 0;
    [loop] for (uint i=0; i<(uint)SceneFlags.y; ++i)
    {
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
            sum += directBRDF(diffuse,f0,rough,n,v,l) * source.RadianceInner.rgb * att;
        }
    }
    return sum;
}

float4 PSMain(Surface s) : SV_TARGET
{
    float3 p = s.WorldPos;
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float3 n = normalize(s.Normal);
    if (dot(n,v) < 0) n = -n;
    [branch] if (ObjectFlags.z > 0) n = mappedNormal(s,n);
    float3 l = SunIntensity.xyz;
    float nl = saturate(dot(n,l));
    float vis = visibility(p,nl);
    float3 base = s.Albedo;
    if (ObjectFlags.y > .5) base *= BaseColorTexture.Sample(BaseColorSampler, s.UV).rgb;
    base = fromSRGB(base);
    float rough = clamp(Material.x,.095,1), metal = saturate(Material.y);
    float materialAO = 1;
    [branch] if (ObjectFlags.w > 0)
    {
        float3 orm = PackedORM.Sample(BaseColorSampler,s.UV).rgb;
        materialAO = orm.r;
        rough = max(.095,rough * orm.g);
        metal *= orm.b;
    }
    float kind = Material.w;
    float3 color;
    [branch] if (kind == 1)
    {
#ifdef CG_STILL
        color = stillWater(p,v,vis);
#else
        color = lake(p,v,vis,base);
#endif
    }
    else
    {
        // Surface detail in model space, so grain stays locked during editing.
        float3 q = s.LocalPos;
        float2 uv = q.xz + q.y * float2(.658,-.713);
        [branch] if (kind == 2 || kind == 3 || kind == 5)
        {
            float2 scale = kind == 3 ? float2(13,1.4) : float2(1.7,1.7);
            float variation = fbm(uv*scale) - .5;
            float fleck = noise(uv*45.8) - .5;
            base *= 1 + variation * (kind == 2 ? .55 : .37) + fleck * .148;
            rough = clamp(rough + variation*.19, .11, 1);
        }
#ifdef CG_STILL
        stillSurface(p,kind,n,v,base,rough);
#endif
#ifdef CG_STUDIO
        workshopSurface(p,kind,n,base,rough);
#endif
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
        float edge = pow5(1 - saturate(dot(n,v)));
        float3 fresnel = f0 + (max(1-rough,f0) - f0) * edge;
        float3 IBL = diffuse * ambient + fresnel * env * (1 - .85*rough);
        IBL *= (.74 + .26 * vis) * materialAO * Sky.w;
        float3 direct = directBRDF(diffuse,f0,rough,n,v,l);
        float3 sun = float3(5.79,3.34,1.47) * SunIntensity.w;
#ifdef CG_STILL
        stillLighting(n, v, p, rough, kind, IBL, sun);
#endif
#ifdef CG_STUDIO
        IBL = workshopIndirect(p,n,v,diffuse,f0,rough,metal,vis)*materialAO*Sky.w;
        sun = float3(6.4,4.8,3.2)*SunIntensity.w;
#endif
        if(CameraTime.w < -5)
        {
            sun = float3(2.87,2.74,2.57);
            IBL = diffuse*.405 + fresnel*env*(1-.65*rough);
        }
        color = IBL * (.30 + .70*SunIntensity.w) + sun * direct * vis;
        if (kind == 4)
        {
            // Thin foliage transmits warm backlight at sunset.
            float forward = saturate(dot(-v,l));
            float canopy = smoothstep(1.5,5.5,p.y);
            color += base * float3(2.24,1.25,.42) * (forward*forward + .13) *
                     (.17 + .83*vis) * SunIntensity.w * (.34+.94*canopy);
            color += pow5(1 - saturate(dot(n,v))) * vis * float3(.225,.097,.013);
        }
#ifdef CG_MOON
        if (kind == 4) color *= float3(.25,.58,1.04);
#endif
        if (kind != 6) color += lanterns(p,n,v,rough,base);
        else color += base * base * float3(1,.38,.06) * .7;
        color += base * Material.z;
    }
    [branch] if (SceneFlags.y > 0)
        color += localLighting(p,n,v,base*(1-metal),lerp(.04,base,metal),rough);
    float distanceToEye = length(CameraTime.xyz-p);
    float fog = 1 - exp2(-max(0, distanceToEye-6) * (kind == 1 ? .014 : .0045) * Fog.w);
    float towardSun = saturate(dot(-v,l));
    float3 air = lerp(float3(.25,.523,.61),float3(1.25,.74,.34),pow5(towardSun));
    bool preview = CameraTime.w < -5;
    if (!preview)
        color = lerp(color, air * Fog.rgb * (.19+.81*SunIntensity.w), kind == 1 ? saturate(.028*Fog.w) : fog);
#ifdef CG_MOON
    if (kind == 0 && Material.z > .3 && Material.z < .5) color += base*float3(.13,.32,.53);
#endif
#ifdef CG_STUDIO
    color += float3(.0035,.0016,.0008);
#else
    color += float3(.001,.003,.007);
#endif
#if defined(CG_STILL) || defined(CG_STUDIO)
    float3 outputColor = stillFilm(color*Effects.x);
#else
    float3 outputColor = display(color*Effects.x);
#endif
    if (kind == 7 && !preview)
    {
        float3 slate = lerp(float3(.136,.318,.377), float3(.545,.567,.538),
                            saturate(.76 - p.y*.16));
        outputColor = lerp(outputColor,lerp(slate,horizonTint(-v),.27)*sqrt(Effects.x),.76);
        outputColor *= sqrt(saturate(.20+.80*SunIntensity.w));
    }
    if (kind == 1 && !preview)
        outputColor = lerp(outputColor, horizonTint(-v) * sqrt(saturate(.20+.80*SunIntensity.w)*Effects.x),
                           smoothstep(21,70,distanceToEye));
#ifdef CG_MOON
    if (kind == 7) outputColor = lerp(outputColor*float3(.32,.57,.97),float3(.08,.18,.26),.24);
    if (kind == 1) outputColor = lerp(outputColor,float3(.055,.139,.20),smoothstep(26,70,distanceToEye));
#endif
    if (ObjectFlags.x > .5)
        outputColor = lerp(outputColor, float3(1,.72,.32),.048);
    if (Flags.z > .5 && n.y > .625)
        outputColor = grid(outputColor, p.xz);
    // Resolved alpha carries the visible selection mask plus a reflection weight in separate ranges.
    float reflection = Grade.w > 0 && Lens.z < .5 ? (kind == 1 ? .83 : (1-rough)*(.12+.88*metal)) : 0;
#ifdef CG_STILL
    if (kind == 1) reflection = 0; // Planar pass already includes the near and off-screen scenery.
#endif
    return float4(outputColor, ObjectFlags.x > .5 ? .25*reflection : 1-.25*reflection);
}

// Optional screen-space pass. The first sample represents depth in MSAA mode;
// color has already been resolved. Reconstruct neighbors without an extra G-buffer.
#ifndef SAMPLES
#define SAMPLES 1
#endif
Texture2D<float4> PostColor : register(t2);
SamplerState PostSampler : register(s2);
#if SAMPLES > 1
// Reuse sample zero at full resolution. Averaging would create false
// surfaces at edges and change the SSR/SSAO hit tests.
Texture2DMS<float,SAMPLES> MultisampleDepth : register(t9);
float PSDepth(SkyVertex s) : SV_TARGET
{
    return MultisampleDepth.Load(int2(s.Position.xy),0);
}
#endif
Texture2D<float> PostDepth : register(t3);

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
    float radius = min(38,.39/(range*texel.y));
    float sum = 0;
    float theta = frac(52.982 * frac(dot(pixel,float2(.06711056,.00583715)))) * 2.1;
    float2 dir = float2(cos(theta),sin(theta));
    [unroll] for (int i=0;i<14;i++)
    {
        float2 offset = round(dir*(1+radius * (i+.5)/14));
        float3 delta = reconstruct(pixel+offset,texel)-p;
        float d2 = max(dot(delta,delta),.000001);
        float occ = saturate(dot(delta,normal)*rsqrt(d2)-.092);
        sum += occ * saturate(1 - d2*4.4);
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

float outline(float2 uv, float2 texel, float opacity)
{
    float2 d = texel*1.65;
    float4 neighbors = float4(
        PostColor.SampleLevel(PostSampler,uv+float2(d.x,0),0).a,
        PostColor.SampleLevel(PostSampler,uv-float2(d.x,0),0).a,
        PostColor.SampleLevel(PostSampler,uv+float2(0,d.y),0).a,
        PostColor.SampleLevel(PostSampler,uv-float2(0,d.y),0).a);
    float lo = min(min(neighbors.x,neighbors.y),min(neighbors.z,neighbors.w));
    float hi = max(max(neighbors.x,neighbors.y),max(neighbors.z,neighbors.w));
    return smoothstep(.18,.59,opacity-lo) + .48*smoothstep(.28,.78,hi-opacity);
}

float4 PSPost(SkyVertex s) : SV_TARGET
{
    uint width,height;
    PostColor.GetDimensions(width,height);
    float2 texel = 1/float2(width,height);
    float2 uv = s.Position.xy * texel;
    float4 sample = PostColor.Load(int3(s.Position.xy,0));
    float3 color = sample.rgb;
    if (CameraTime.w < -5) return float4(color,1);
    float edge = 0;
    [branch] if (SceneFlags.z > 0) edge = saturate(outline(uv,texel,sample.a));
    float3 selectionColor = float3(1,.515,.068);
    if (Lens.z > .5) return float4(lerp(color,selectionColor,edge),1);
    float3 p = reconstruct(s.Position.xy,texel);
    float range = length(p-CameraTime.xyz);
    [branch] if (Lens.y > 0) color = lensBlur(color,uv,texel,dot(CameraTime.xyz-p,EyeAxis.xyz));
    float reflection = 4*min(sample.a,1-sample.a)*Grade.w;
    bool useAO = Effects.z > 0 && range < 20 && color.r < .95;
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
            ao *= (1-smoothstep(13,20,range)) * (1-smoothstep(.65,.95,color.r));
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
            float3 hue = radius > 1.95 ? float3(.409,.111,.008) : float3(.769,.385,.087);
            if (radius > 0) scatter += hue * falloff * clear;
        }
        color += scatter * (1-color)*Effects.y;
        // Small warm halo from the brightest highlights, no blur on the base image.
        float2 dir = float2(1,0);
        float3 glow = 0;
        [unroll] for (int j=0;j<15;j++)
        {
            float2 offset = dir*(.0034+.00114*j) * float2(1/Flags.w,1);
            float3 source = PostColor.SampleLevel(PostSampler,uv+offset,0).rgb;
            float mask = smoothstep(.74,.965,dot(source,float3(.49,.44,.07)));
            glow += source*mask;
            dir = float2(-.73737*dir.x-.67549*dir.y,.67549*dir.x-.73737*dir.y);
        }
        color += glow / 15 * float3(.279,.164,.072) * (1-color)*Effects.y;
    }
#ifdef CG_STILL
    color = stillHaze(color, normalize(s.Ray), range, s.Position.xy);
#endif
#ifdef CG_STUDIO
    // Short bloom for small moving highlights. Real depth is retained for the focus pass.
    float3 glint = 0;
    [unroll] for(int k=0;k<8;++k)
    {
        float2 offset = float2(cos(k*2.39996),sin(k*2.39996))*(1.2+k*1.05);
        float3 g = PostColor.SampleLevel(PostSampler,uv+offset*texel,0).rgb;
        glint += g*smoothstep(.78,.96,g.r*.51+g.g*.46+g.b*.03);
    }
    color += glint*(1-color)*float3(.26,.092,.024)*Effects.y;
#endif
    float2 center = uv*2-1;
    float vignette = smoothstep(.28,1.93,dot(center,center));
    color *= 1 - vignette * float3(.179,.14,.112)*Effects.w;
    color = lerp(color, smoothstep(0,1,color),.173);
    color *= float3(1+Grade.z*.22,1,1-Grade.z*.22);
    color = lerp(dot(color,float3(.2126,.7152,.0722)),color,Grade.x);
    color = (color-.5)*Grade.y+.5;
    return float4(lerp(saturate(color),selectionColor,edge),1);
}
