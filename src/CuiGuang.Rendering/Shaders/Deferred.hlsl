// Three RGBA16F buffers and the regular selection/reflection mask. Keep HDR
// base values and transmission above 1. The depth attachment supplies position.
struct GBuffer
{
    float4 BaseRoughness : SV_TARGET0;
    float4 NormalMaterial : SV_TARGET1;
    float4 TransmissionEmission : SV_TARGET2;
    float4 Mask : SV_TARGET3;
};

GBuffer PSGBuffer(Surface s)
{
    GBuffer result = (GBuffer)0;
    // Unlit sprites and explicitly opaque water need the original interpolants.
    // Zero roughness is reserved for a finished forward color.
    // Per-material palettes and bone weights are not stored in the G-buffer.
    [branch] if (ViewMode.x > .5 || RenderFlags.z > .5 || surfaceIsWater() || BakeOrigin.w > 0 || ProbeAmbient.w > 0 || Toon.x > 0)
    {
        SceneOutput forward = PSMain(s);
        result.BaseRoughness = float4(forward.Color.rgb,0);
        result.Mask = forward.Mask;
        return result;
    }
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz - s.WorldPos);
    float alpha, nl;
    SurfaceMaterial m = readMaterial(s,v,alpha,nl);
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

#if SAMPLES > 1
Texture2DMS<float4,SAMPLES> GBase : register(t21);
Texture2DMS<float4,SAMPLES> GNormal : register(t22);
Texture2DMS<float4,SAMPLES> GTransmission : register(t23);
Texture2DMS<float,SAMPLES> GDepth : register(t24);
#define CG_LOAD_GBUFFER(t) t.Load(pixel,id)
float4 PSDeferred(float4 position : SV_POSITION, uint id : SV_SampleIndex) : SV_TARGET
#else
Texture2D<float4> GBase : register(t21);
Texture2D<float4> GNormal : register(t22);
Texture2D<float4> GTransmission : register(t23);
Texture2D<float> GDepth : register(t24);
#define CG_LOAD_GBUFFER(t) t.Load(int3(pixel,0))
float4 PSDeferred(float4 position : SV_POSITION) : SV_TARGET
#endif
{
    int2 pixel = int2(position.xy);
    float depth = CG_LOAD_GBUFFER(GDepth);
    // Sky will cover empty samples, so the G-buffer needs no per-frame clear.
    if (depth >= 1) discard;
    float4 base = CG_LOAD_GBUFFER(GBase);
    [branch] if (base.w == 0) return float4(base.rgb,1);
    float4 normal = CG_LOAD_GBUFFER(GNormal);
    float4 transmission = CG_LOAD_GBUFFER(GTransmission);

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

    float2 at = pixel + .5;
#if SAMPLES > 1
    at += GDepth.GetSamplePosition(id);
#endif
    float2 xy = at*WaterMirror.zw*float2(2,-2) + float2(-1,1);
    float4 world = mul(float4(xy,depth,1),InverseViewProjection);
    float3 p = world.xyz / world.w;
    float3 v = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float vis = visibility(p,saturate(dot(m.Normal,SunIntensity.xyz)));
    return float4(shadeMaterial(m,p,v,at,vis,0,0),1);
}
#undef CG_LOAD_GBUFFER
