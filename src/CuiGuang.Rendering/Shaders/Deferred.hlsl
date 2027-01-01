// Three RGBA16F buffers and the regular selection/reflection mask. Keep HDR
// base values and transmission above 1. The depth attachment supplies position.
struct GBuffer
{
    float4 BaseRoughness : SV_TARGET0;
    float4 NormalMaterial : SV_TARGET1;
    float4 TransmissionEmission : SV_TARGET2;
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
    result.NormalMaterial = float4(oct.z < 0 ? octFold(oct.xy) : oct.xy,m.Metallic,2*m.Kind + m.AO);
    result.TransmissionEmission = float4(m.Transmission,m.Emission);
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
#endif

float4 deferredLight(float2 at, float depth, float4 base, float4 normal, float4 transmission)
{
    SurfaceMaterial m = (SurfaceMaterial)0;
    m.Base = base.rgb;
    m.Selected = base.w < 0;
    m.Roughness = abs(base.w);
    float3 n = float3(normal.xy,1-abs(normal.x)-abs(normal.y));
    if (n.z < 0) n.xy = octFold(n.xy);
    m.Normal = normalize(n);
    m.Metallic = normal.z;
    m.Kind = floor(normal.w*.5);
    m.AO = normal.w-2*m.Kind;
    m.Transmission = transmission.rgb;
    m.Emission = transmission.w;

    float2 xy = at*WaterMirror.zw*float2(2,-2) + float2(-1,1);
    float4 world = mul(float4(xy,depth,1),InverseViewProjection);
    float3 p = world.xyz / world.w;
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float vis = visibility(p,saturate(dot(m.Normal,SunIntensity.xyz)));
    float3 color=shadeMaterial(m,p,v,at,vis,vis*cloudSunVisibility(p),0,0);
    return float4(cloudsToSurface(color,p,v,at,1),1);
}

#if SAMPLES == 4
// A pixel-frequency pass. Identical material outputs alone cannot distinguish
// overlapping instances, so also reject depth discontinuities. The two pairs
// of opposite samples on a planar surface have the same mean device depth.
float4 PSInterior(float4 position : SV_POSITION) : SV_TARGET
{
    int2 pixel = int2(position.xy);
    float4 z = float4(GDepth.Load(pixel,0), GDepth.Load(pixel,1), GDepth.Load(pixel,2), GDepth.Load(pixel,3));
    [branch] if (all(z >= 1)) return float4(0,0,0,1);
    float lo = min(min(z.x,z.y),min(z.z,z.w)), hi = max(max(z.x,z.y),max(z.z,z.w));
    [branch] if (hi >= 1 || abs((z.x + z.w) - (z.y + z.z)) > 3e-7 ||
                 hi-lo > max(3e-7, (1-lo)*.01)) { discard; return 0; }
    float4 base = GBase.Load(pixel,0);
    float4 normal = GNormal.Load(pixel,0);
    float4 transmission = GTransmission.Load(pixel,0);
    bool same = true;
    [unroll] for (int i=1; i<4; i++)
        same = same && all(base == GBase.Load(pixel,i)) && all(normal == GNormal.Load(pixel,i))
                    && all(transmission == GTransmission.Load(pixel,i));
    [branch] if (!same) { discard; return 0; }
    [branch] if (base.w == 0) return float4(base.rgb,1);
    return deferredLight(position.xy,dot(z,.25),base,normal,transmission);
}
#endif

#if SAMPLES > 1
[earlydepthstencil]
float4 PSDeferred(float4 position : SV_POSITION, uint id : SV_SampleIndex) : SV_TARGET
#else
float4 PSDeferred(float4 position : SV_POSITION) : SV_TARGET
#endif
{
    int2 pixel = int2(position.xy);
    float depth = CG_LOAD_GBUFFER(GDepth);
    // Sky will cover empty samples, so the G-buffer needs no per-frame clear.
    if (depth >= 1) discard;
    float4 base = CG_LOAD_GBUFFER(GBase);
    [branch] if (base.w == 0) return float4(base.rgb,1);
    float2 at = pixel + .5;
#if SAMPLES > 1
    at += GDepth.GetSamplePosition(id);
#endif
    return deferredLight(at,depth,base,CG_LOAD_GBUFFER(GNormal),CG_LOAD_GBUFFER(GTransmission));
}
#undef CG_LOAD_GBUFFER
