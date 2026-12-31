// One group per selected cluster. The CPU dispatches this shader only when
// current-frame opaque depth is available. A single clear sample keeps the box.
cbuffer ClusterView : register(b0)
{
    row_major float4x4 LocalToClip;
    float2 Screen;
    float2 Padding;
};

struct Candidate
{
    float3 Center;
    uint First;
    float3 Extents;
    uint Count;
};

StructuredBuffer<Candidate> Candidates : register(t0);
Buffer<uint> Source : register(t1);
Texture2D<float> DepthPyramid : register(t2);
RWBuffer<uint> Compacted : register(u0);
RWBuffer<uint> Arguments : register(u1);

bool Hidden(Candidate c)
{
    float2 lo = 1, hi = -1;
    float nearest = 1;
    [unroll] for (uint i = 0; i < 8; ++i)
    {
        float3 sign = float3(i & 1, (i >> 1) & 1, (i >> 2) & 1) * 2 - 1;
        float4 p = mul(float4(c.Center + c.Extents * sign, 1), LocalToClip);
        // Projection across the near plane is not bounded by the eight corners.
        if (p.w <= 0.00001 || p.z <= 0) return false;
        float3 ndc = p.xyz / p.w;
        lo = min(lo, ndc.xy);
        hi = max(hi, ndc.xy);
        nearest = min(nearest, ndc.z);
    }
    float2 scale = float2(.5, -.5);
    uint2 a = (uint2)clamp((float2(lo.x, hi.y) * scale + .5) * Screen - 1, 0, Screen - 1);
    uint2 b = (uint2)clamp((float2(hi.x, lo.y) * scale + .5) * Screen + 1, 0, Screen - 1);
    a >>= 3;
    b >>= 3;
    // Pick a level where the rectangle touches at most 2x2 texels.
    uint span = max(b.x - a.x, b.y - a.y);
    uint mip = span <= 1 ? 0 : firstbithigh(span - 1) + 1;
    a >>= mip;
    b >>= mip;
    float z0 = max(DepthPyramid.Load(int3(a, mip)), DepthPyramid.Load(int3(b, mip)));
    float z1 = max(DepthPyramid.Load(int3(a.x, b.y, mip)), DepthPyramid.Load(int3(b.x, a.y, mip)));
    return nearest > max(z0, z1) + .00002;
}

groupshared uint Start;

[numthreads(64, 1, 1)]
void CSCompact(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    Candidate c = Candidates[group.x];
    if (lane == 0)
    {
        uint offset = 0xffffffff;
        if (!Hidden(c))
            InterlockedAdd(Arguments[0], c.Count, offset);
        Start = offset;
    }
    GroupMemoryBarrierWithGroupSync();
    if (Start != 0xffffffff)
        for (uint i = lane; i < c.Count; i += 64)
            Compacted[Start + i] = Source[c.First + i];
}
