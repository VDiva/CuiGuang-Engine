// Same stride as Renderer.Pose. The lighting pass is finished, so its normal
// matrix and tint slots are available for the previous transform and validity.
struct MotionInstance
{
    row_major float4x4 World;
    row_major float4x4 PreviousWorld;
    float4 HasHistory;
};
StructuredBuffer<MotionInstance> Poses : register(t11);
cbuffer MotionViews : register(b10)
{
    row_major float4x4 CurrentVP;
    row_major float4x4 LastVP;
};

struct MotionVertex
{
    float4 Position : SV_POSITION;
    float4 Current : TEXCOORD0;
    float4 Previous : TEXCOORD1;
};

MotionVertex VSMotion(float3 vertex : POSITION, uint id : SV_InstanceID)
{
    MotionInstance instance = Poses[id];
    MotionVertex v;
    // Keep this pair of multiplications identical to vertexSurface in Scene.hlsl.
    // Precombining the matrices on CPU can break the exact raster depth test.
    float4 world = mul(float4(vertex,1),instance.World);
    v.Position = mul(world,CurrentVP);
    v.Current = v.Position;
    v.Previous = mul(mul(float4(vertex,1),instance.PreviousWorld),LastVP)*instance.HasHistory.x;
    return v;
}

float4 PSMotion(MotionVertex v) : SV_TARGET
{
    // Store inverse device depths to keep precision near the far plane. Zero
    // alpha means the camera-only projection applies. A negative B rejects
    // history for newly visible objects and large screen-space discontinuities.
    float depth = max(1-v.Position.z,1e-7);
    if (v.Previous.w <= 0 || v.Previous.z < 0 || v.Previous.z > v.Previous.w)
        return float4(0,0,-1,depth);
    float3 previous = v.Previous.xyz/v.Previous.w;
    float2 delta = (previous.xy-v.Current.xy/v.Current.w)*float2(.5,-.5);
    if (any(abs(delta) > .5)) return float4(0,0,-1,depth);
    return float4(delta,1-previous.z,depth);
}
