// Two RGBA16F buffers, R16F emission (RGBA16F with transmission) and the
// selection/reflection mask. The depth attachment supplies position.
struct GBuffer
{
    float4 BaseRoughness : SV_TARGET0;
    float4 NormalMaterial : SV_TARGET1;
    float4 EmissionTransmission : SV_TARGET2;
    float4 Mask : SV_TARGET3;
};

GBuffer writeGeometry(Surface s, bool materialOnly, out uint mask)
{
    GBuffer result = (GBuffer)0;
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz - s.WorldPos);
    float alpha, nl;
    SurfaceMaterial m = readMaterial(s,v,alpha,nl);
    mask = coverageMask(alpha);
    // Unlit sprites and explicitly opaque water need the original interpolants.
    // Zero roughness is reserved for a finished forward color.
    // Per-material palettes and bone weights are not stored in the G-buffer.
    // A graph may emit a different RGB from its base, just like an emission map.
#ifndef CG_GRAPH_EMISSION
    [branch] if (!materialOnly && (ViewMode.x > .5 || RenderFlags.z > .5 || surfaceIsWater() || BakeOrigin.w > 0 || ProbeAmbient.w > 0 || Toon.x > 0 || SurfaceGlow.w > .5 || layered()))
#endif
    {
        SceneOutput forward = shadeForward(s,m,v,alpha,nl);
        result.BaseRoughness = float4(forward.Color.rgb,0);
        result.Mask = forward.Mask;
        return result;
    }
    float3 oct = m.Normal / max(dot(abs(m.Normal),1.0),1e-12);
    // Roughness is always positive. Its sign lets the light pass apply the
    // selection tint without sampling the mask still needed by transparency.
    result.BaseRoughness = float4(m.Base,m.Selected ? -m.Roughness : m.Roughness);
    // Unit-wide gaps between surface IDs keep AO=1 distinct from the next ID.
    // Negative half values are free. Use their exponent for custom channels
    // and retain nine bits of metalness. Default draws keep the exact old data.
    float metal=m.Channels==1u ? m.Metallic : -(1+.5*m.Metallic)*(1u<<m.Channels);
    result.NormalMaterial = float4(oct.z < 0 ? octFold(oct.xy) : oct.xy,metal,2*m.Kind + m.AO);
    result.EmissionTransmission = float4(m.Emission,m.Transmission);
    result.Mask = float4(m.Selected ? 1 : 0,saturate(surfaceReflection(m.Roughness,m.Metallic)),0,0);
    return result;
}

GBuffer PSGBuffer(Surface s, out uint mask : SV_Coverage)
{
    return writeGeometry(s,false,mask);
}

// Plain materials do not need to carry the full forward lighting and water
// implementations in their shader. Use the identical coverage and packing.
GBuffer PSMaterial(Surface s, out uint mask : SV_Coverage)
{
    return writeGeometry(s,true,mask);
}

// Only used for solid single-sample surfaces without clipping, dissolve
// or custom graphs. Rejected fragments need no material or texture work.
[earlydepthstencil]
GBuffer PSOpaqueMaterial(Surface s)
{
    uint unused;
    return writeGeometry(s,true,unused);
}

#if SAMPLES > 1
Texture2DMS<float4,SAMPLES> GBase : register(t21);
Texture2DMS<float4,SAMPLES> GNormal : register(t22);
Texture2DMS<float4,SAMPLES> GTransmission : register(t23);
Texture2DMS<float,SAMPLES> GDepth : register(t24);
#define CG_LOAD_GBUFFER(t) t.Load(pixel,id)
#else
Texture2D<float4> GBase : register(t21);
Texture2D<float4> GNormal : register(t22);
Texture2D<float4> GTransmission : register(t23);
Texture2D<float> GDepth : register(t24);
#define CG_LOAD_GBUFFER(t) t.Load(int3(pixel,0))

// Trace in the opaque depth buffer, before mixing lamp, sun and emissive
// contributions. Never march farther than the actual emitter.
float lampContact(float3 p,float3 n,float3 l,float distance2)
{
    float4 start=mul(float4(p+n*.009,1),ViewProjection);
    float4 stride=mul(float4(l*min(.045,.21*sqrt(distance2)),0),ViewProjection);
    float block=0;
    [unroll] for(int j=1;j<=4;j++)
    {
        float4 clipPos=start+stride*j;
        float2 ndc=clipPos.xy/max(.0001,clipPos.w);
        float2 uv=ndc*float2(.5,-.5)+.5;
        float z=GDepth.Load(int3(saturate(uv)/WaterMirror.zw,0));
        float gap=clipPos.w-rcp(dot(float4(ndc,z,1),InverseViewProjection._14_24_34_44));
        float hit=smoothstep(.012,.025,gap)*(1-smoothstep(.066,.096,gap));
        block=max(block,all(abs(ndc)<1) && clipPos.w>0 ? hit*(1-j*.16) : 0);
    }
    return 1-.6*block*saturate(dot(n,l))*(1-smoothstep(25,36,distance2));
}
#endif

float3 deferredNormal(float2 oct)
{
    float3 n = float3(oct,1-abs(oct.x)-abs(oct.y));
    if (n.z < 0) n.xy = octFold(n.xy);
    return normalize(n);
}

#if SAMPLES == 1
Texture2D<float4> HalfBounce : register(t46);

// Neighbouring texels use complementary halves of the same 24-point
// disk once TAA has settled. All direct light and specular stay native.
float4 PSHalfBounce(float4 position : SV_POSITION) : SV_TARGET
{
    int2 q = int2(position.xy)*2;
    float depth = GDepth.Load(int3(q,0));
    if (depth >= 1 || GBase.Load(int3(q,0)).w == 0) return 0;
    float2 xy = (q+.5)*WaterMirror.zw*float2(2,-2)+float2(-1,1);
    float4 world = mul(float4(xy,depth,1),InverseViewProjection);
    float3 p = world.xyz/world.w;
    float3 n = deferredNormal(GNormal.Load(int3(q,0)).xy);
    int lane = SHARED_BOUNCE;
    if (MaterialOptions.w > 0)
        lane -= 1 + ((int(position.x)+int(position.y)+int(MaterialOptions.w)) & 1);
    return float4(bouncedSun(p,n,lane),min(length(p-CameraTime.xyz),65504));
}

float4 weightedBounce(int2 q, float4 light, float3 n, float range, float invWidth)
{
    if (light.a <= 0) return 0; // sky has no initialized G-buffer normal
    float3 other = deferredNormal(GNormal.Load(int3(q*2,0)).xy);
    float w = saturate(1-abs(light.a-range)*invWidth)*saturate(3*dot(other,n)-2);
    return float4(light.rgb,1)*(w*w);
}

float3 upsampleBounce(float2 at, float3 p, float3 n)
{
    // PSHalfBounce evaluates the even/even receiver itself. Its depth and
    // normal need no validation against a quantized copy of the same point.
    int2 pixel = int2(at);
    int2 lo = pixel >> 1;
    float4 first = HalfBounce.Load(int3(lo,0));
    [branch] if (all((pixel & 1) == 0)) return first.rgb;

    int2 last = (int2(round(1/WaterMirror.zw))-1) >> 1;
    int2 hi = min((pixel+1) >> 1,last);
    float range = length(p-CameraTime.xyz);
    // Compare approximate distance to the receiver plane rather than
    // rejecting alternating rows of a road viewed at a grazing angle.
    float facing = abs(dot(n,p-CameraTime.xyz))/max(.001,range);
    float invWidth = max(.08,facing)/max(.012,range*WaterMirror.w*5);
    // All nonzero bilinear coefficients are equal on this grid. The
    // opposite corner is the second tap for BOTH axial cases. Only the
    // odd/odd interior needs two more taps. Collapse clamped duplicates
    // at the viewport edge, keeping the original low-confidence fade.
    float4 sum = weightedBounce(lo,first,n,range,invWidth);
    float floorWeight = .05;
    [branch] if (any(hi != lo))
    {
        sum += weightedBounce(hi,HalfBounce.Load(int3(hi,0)),n,range,invWidth);
        floorWeight = .10;
        [branch] if (all(hi != lo))
        {
            int2 x = int2(hi.x,lo.y), y = int2(lo.x,hi.y);
            sum += weightedBounce(x,HalfBounce.Load(int3(x,0)),n,range,invWidth);
            sum += weightedBounce(y,HalfBounce.Load(int3(y,0)),n,range,invWidth);
            floorWeight = .20;
        }
    }
    return sum.rgb/max(floorWeight,sum.w);
}
#endif

float4 deferredLight(float2 at, float depth, float4 base, float4 normal, float4 transmission, int bounceLane)
{
    SurfaceMaterial m = (SurfaceMaterial)0;
    m.Base = base.rgb;
    m.Selected = base.w < 0;
    m.Roughness = abs(base.w);
    m.Normal = deferredNormal(normal.xy);
    m.Metallic = normal.z;
    m.Channels = 1u;
    if (normal.z<0)
    {
        m.Channels=(asuint(-normal.z)>>23u)-127u;
        m.Metallic=2*(asfloat((asuint(normal.z)&0x007fffffu)|0x3f800000u)-1);
    }
    m.Kind = floor(normal.w*.5);
    m.AO = normal.w-2*m.Kind;
    // R16F loads have an implicit alpha of one, not blue transmission.
    m.Transmission = MaterialOptions.x > .5 ? 0 : transmission.gba;
    m.Emission = transmission.r;

    float2 xy = at*WaterMirror.zw*float2(2,-2) + float2(-1,1);
    float4 world = mul(float4(xy,depth,1),InverseViewProjection);
    float3 p = world.xyz / world.w;
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float vis = visibility(p,saturate(dot(m.Normal,SunIntensity.xyz)));
    float sunVis = vis*cloudSunVisibility(p);
    float3 bounce = 0;
#if SAMPLES == 1
    if (bounceLane == SHARED_BOUNCE) bounce = upsampleBounce(at,p,m.Normal);
    [branch] if (MaterialOptions.z > 1.5)
    {
        // Screen occlusion only attenuates environment and bounced light.
        // Estimate depth variation from the receiving plane instead of
        // taking derivatives across discarded pixels at silhouettes.
        float range = length(p-CameraTime.xyz);
        float limit = lerp(20,84,saturate(SunColor.w));
        [branch] if (Effects.z>0 && range<limit && m.AO>0)
        {
            float nv = abs(dot(v,m.Normal));
            float slope = range*WaterMirror.w*(1-nv*nv)/max(nv,.05);
            float ao = rangeOcclusion(at,WaterMirror.zw,range,slope);
            ao *= 1-smoothstep(.65*limit,limit,range);
            m.AO *= 1-min(.62,ao*1.27*Effects.z);
        }
        // Occluding the sun must not dim nearby lamps or self-emission.
        m.LocalContact = QualityOptions.y>0 && range<24 && all(ViewProjection._14_24_34 == -EyeAxis.xyz);
        [branch] if (QualityOptions.y>0 && sunVis>0 && range<32)
            sunVis *= contactVisibility(GDepth,WaterMirror.zw,p,m.Normal,range);
    }
#endif
    float3 color=shadeMaterial(m,p,v,at,vis,sunVis,0,0,bounceLane,bounce);
    return float4(cloudsToSurface(color,p,v,at,1),1);
}

#if SAMPLES == 4
// The two pairs of opposite samples on a planar surface have the same
// mean device depth. Reject partial coverage and steep depth jumps too.
bool continuousDepth(float4 z)
{
    float lo = min(min(z.x,z.y),min(z.z,z.w)), hi = max(max(z.x,z.y),max(z.z,z.w));
    return hi < 1 && abs((z.x + z.w) - (z.y + z.z)) <= 3e-7 &&
           hi-lo <= max(3e-7, (1-lo)*.01);
}

float4 sampleDepths(int2 pixel)
{
    return float4(GDepth.Load(pixel,0),GDepth.Load(pixel,1),GDepth.Load(pixel,2),GDepth.Load(pixel,3));
}

float4 PSInterior(float4 position : SV_POSITION) : SV_TARGET
{
    int2 pixel = int2(position.xy);
    float4 z = sampleDepths(pixel);
    [branch] if (all(z >= 1)) return float4(0,0,0,1);
    [branch] if (!continuousDepth(z)) { discard; return 0; }
    float4 base = GBase.Load(pixel,0);
    float4 normal = GNormal.Load(pixel,0);
    float4 transmission = GTransmission.Load(pixel,0);
    bool same = true;
    [unroll] for (int i=1; i<4; i++)
        same = same && all(base == GBase.Load(pixel,i)) && all(normal == GNormal.Load(pixel,i))
                    && all(transmission == GTransmission.Load(pixel,i));
    [branch] if (!same) { discard; return 0; }
    [branch] if (base.w == 0) return float4(base.rgb,1);
    return deferredLight(position.xy,dot(z,.25),base,normal,transmission,-1);
}
#endif

float4 shadeDeferredSample(int2 pixel, uint id, bool splitBounce)
{
    float depth = CG_LOAD_GBUFFER(GDepth);
    // Sky will cover empty samples, so the G-buffer needs no per-frame clear.
    if (depth >= 1) discard;
    float4 base = CG_LOAD_GBUFFER(GBase);
    [branch] if (base.w == 0) return float4(base.rgb,1);
    float2 at = pixel + .5;
    int bounceLane = -1;
#if SAMPLES > 1
    at += GDepth.GetSamplePosition(id);
#endif
#if SAMPLES == 4
    if (splitBounce && continuousDepth(sampleDepths(pixel))) bounceLane = (int)id;
#endif
    return deferredLight(at,depth,base,CG_LOAD_GBUFFER(GNormal),CG_LOAD_GBUFFER(GTransmission),bounceLane);
}

#if SAMPLES == 4
[earlydepthstencil]
float4 PSDeferredSplit(float4 position : SV_POSITION, uint id : SV_SampleIndex) : SV_TARGET
{
    return shadeDeferredSample(int2(position.xy),id,true);
}
#endif

#if SAMPLES > 1
[earlydepthstencil]
float4 PSDeferred(float4 position : SV_POSITION, uint id : SV_SampleIndex) : SV_TARGET
{
    return shadeDeferredSample(int2(position.xy),id,false);
}
#else
float4 PSDeferredBounce(float4 position : SV_POSITION) : SV_TARGET
{
    int3 q = int3(position.xy,0);
    float depth = GDepth.Load(q);
    if (depth >= 1) discard;
    float4 base = GBase.Load(q);
    [branch] if (base.w == 0) return float4(base.rgb,1);
    return deferredLight(position.xy,depth,base,GNormal.Load(q),GTransmission.Load(q),SHARED_BOUNCE);
}

float4 PSDeferred(float4 position : SV_POSITION) : SV_TARGET
{
    return shadeDeferredSample(int2(position.xy),0,false);
}
#endif
#undef CG_LOAD_GBUFFER
