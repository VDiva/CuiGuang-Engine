// Depth clears to 1. Every sample in the footprint must be nearer than a
// cluster before the cluster can be rejected, including MSAA edge samples.
#if SAMPLES > 1
Texture2DMS<float, SAMPLES> SceneDepth : register(t0);
#else
Texture2D<float> SceneDepth : register(t0);
#endif
Texture2D<float> PreviousLevel : register(t1);
RWTexture2D<float> NextLevel : register(u0);
groupshared float Tile[64];

[numthreads(8, 8, 1)]
void CSDepthTiles(uint3 pixel : SV_DispatchThreadID, uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    uint width, height;
#if SAMPLES > 1
    uint samples;
    SceneDepth.GetDimensions(width, height, samples);
#else
    SceneDepth.GetDimensions(width, height);
#endif
    // The power-of-two padding lies entirely outside the viewport. Zero is
    // neutral under max, so it cannot hide a clear sample in an edge tile.
    if (any(group.xy * 8 >= uint2(width, height)))
    {
        if (!lane) NextLevel[group.xy] = 0;
        return;
    }

    uint2 p = min(pixel.xy, uint2(width, height) - 1);
#if SAMPLES > 1
    float d = 0;
    [unroll] for (uint i = 0; i < SAMPLES; ++i) d = max(d, SceneDepth.Load(p, i));
#else
    float d = SceneDepth.Load(int3(p, 0));
#endif
    Tile[lane] = d;
    GroupMemoryBarrierWithGroupSync();
    if (lane < 8)
    {
        [unroll] for (uint row = 1; row < 8; ++row) d = max(d, Tile[lane + row * 8]);
        Tile[lane] = d;
    }
    GroupMemoryBarrierWithGroupSync();
    if (!lane)
    {
        [unroll] for (uint column = 1; column < 8; ++column) d = max(d, Tile[column]);
        NextLevel[group.xy] = d;
    }
}

[numthreads(8, 8, 1)]
void CSDepthReduce(uint3 cell : SV_DispatchThreadID)
{
    uint width, height;
    PreviousLevel.GetDimensions(width, height);
    uint2 p = cell.xy * 2;
    if (any(p >= uint2(width, height))) return;
    // One axis may reach 1 before the other.
    uint2 q = min(p + 1, uint2(width, height) - 1);
    NextLevel[cell.xy] = max(
        max(PreviousLevel.Load(int3(p, 0)), PreviousLevel.Load(int3(q.x, p.y, 0))),
        max(PreviousLevel.Load(int3(p.x, q.y, 0)), PreviousLevel.Load(int3(q, 0))));
}
