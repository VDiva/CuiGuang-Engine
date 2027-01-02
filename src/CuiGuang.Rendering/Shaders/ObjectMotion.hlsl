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
    nointerpolation float ThinLayer : TEXCOORD2;
};

MotionVertex motionPair(float3 vertex, float3 previous, uint id)
{
    MotionInstance instance = Poses[id];
    MotionVertex v;
    // Keep this pair of multiplications identical to vertexSurface in Scene.hlsl.
    // Precombining the matrices on CPU can break the exact raster depth test.
    float4 world = mul(float4(vertex,1),instance.World);
    v.Position = mul(world,CurrentVP);
    v.Current = v.Position;
    v.ThinLayer = instance.HasHistory.y<0 ? -1 : 1;
    v.Previous = mul(mul(float4(previous,1),instance.PreviousWorld),LastVP)*instance.HasHistory.x;
    return v;
}

MotionVertex VSMotion(float3 vertex : POSITION, uint id : SV_InstanceID)
{
    return motionPair(vertex,vertex,id);
}

MotionVertex VSMotionDeformed(float3 vertex : POSITION, float3 previous : TEXCOORD0, uint id : SV_InstanceID)
{
    return motionPair(vertex,previous,id);
}

struct Influence { uint4 joints; float4 weights; };
struct Bone { row_major float4x4 transform; };
StructuredBuffer<Influence> Influences : register(t12);
StructuredBuffer<Bone> Palette : register(t13);
StructuredBuffer<Bone> PreviousBones : register(t14);

MotionVertex VSMotionSkin(float3 vertex : POSITION, uint index : SV_VertexID, uint id : SV_InstanceID)
{
    // Preserve the same multiplication order as skinVertex for depth equality.
    Influence inf = Influences[index];
    uint first = inf.joints.x & 0x7fffffffu;
    float4x4 now = Palette[first].transform * inf.weights.x;
    float4x4 old = PreviousBones[first].transform * inf.weights.x;
    [unroll] for (int i=1;i<4;i++) if (inf.weights[i]>0)
    {
        now += Palette[inf.joints[i]].transform * inf.weights[i];
        old += PreviousBones[inf.joints[i]].transform * inf.weights[i];
    }
    [branch] if ((inf.joints.x & 0x80000000u) != 0)
    {
        uint count,stride;
        Influences.GetDimensions(count,stride);
        Influence extra=Influences[index+count/2];
        [unroll] for(int j=0;j<4;j++) if(extra.weights[j]>0)
        {
            now += Palette[extra.joints[j]].transform * extra.weights[j];
            old += PreviousBones[extra.joints[j]].transform * extra.weights[j];
        }
    }
    return motionPair(mul(float4(vertex,1),now).xyz,mul(float4(vertex,1),old).xyz,id);
}

float4 PSMotion(MotionVertex v) : SV_TARGET
{
    // Store inverse device depths to keep precision near the far plane. Zero
    // alpha means the camera-only projection applies. A negative B rejects
    // history for newly visible objects and large screen-space discontinuities.
    float depth = max(1-v.Position.z,1e-7)*v.ThinLayer;
    if (v.Previous.w <= 0 || v.Previous.z < 0 || v.Previous.z > v.Previous.w)
        return float4(0,0,-1,depth);
    float3 previous = v.Previous.xyz/v.Previous.w;
    float2 delta = (previous.xy-v.Current.xy/v.Current.w)*float2(.5,-.5);
    if (any(abs(delta) > .5)) return float4(0,0,-1,depth);
    return float4(delta,1-previous.z,depth);
}
