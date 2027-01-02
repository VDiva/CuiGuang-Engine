// Mirrors VisualFrame. All transforms map world positions to a unit box centred on the origin.
struct Projector
{
    row_major float4x4 ToBox;
    float4 Tint;
    float4 Surface; // colour weight, normal scale, roughness, edge feather
    float4 Axis;    // direction toward the projector, minimum facing cosine
};
struct SpriteLight
{
    float4 Position; // XY, height, radius
    float4 Power;    // RGB, casts shadows
};
struct SpriteBox
{
    float4 U, V;    // xyz maps (x,y,1) to local coordinates
    float4 Shape;   // blocker opacity or mask settings
};
cbuffer Visuals : register(b6)
{
    float4 VisualCount; // decals, lights, occluders, masks
    float4 SpriteAmbient;
    Projector Decals[8];
    SpriteLight SpriteLights[16];
    SpriteBox Blockers[24];
    SpriteBox SpriteMasks[4];
};
Texture2D<float4> DecalColor[8] : register(t50);
Texture2D<float4> DecalNormal[8] : register(t58);
Texture2D<float4> MaskImage[4] : register(t66);
SamplerState SpritePoint : register(s6);

// Shader model 5.0 needs literal texture indices. Keep the loop over projectors dynamic.
float4 readProjector(int id, float2 uv, float2 dx, float2 dy, bool normal)
{
#define READ_DECAL(k) [branch] if (id == k) { [branch] if (normal) return DecalNormal[k].SampleGrad(PostSampler,uv,dx,dy); return DecalColor[k].SampleGrad(PostSampler,uv,dx,dy); }
    READ_DECAL(0)
    READ_DECAL(1)
    READ_DECAL(2)
    READ_DECAL(3)
    READ_DECAL(4)
    READ_DECAL(5)
    READ_DECAL(6)
    READ_DECAL(7)
#undef READ_DECAL
    return 1;
}

void projectDecals(float3 p, inout float3 n, inout float3 base, inout float rough)
{
    float3 dx = ddx(p), dy = ddy(p);
    float3 original = n;
    [loop] for (int i = 0; i < (int)VisualCount.x; ++i)
    {
        Projector d = Decals[i];
        float3 q = mul(float4(p,1),d.ToBox).xyz;
        float facing = dot(d.Axis.xyz,original) - d.Axis.w;
        float edge = .5 - max(max(abs(q.x),abs(q.z)),abs(q.y));
        [branch] if (edge < 0 || facing <= 0) continue;
        float2 uv = q.xz + .5;
        float2 sx = mul(float4(dx,0),d.ToBox).xz;
        float2 sy = mul(float4(dy,0),d.ToBox).xz;
        float4 paint = readProjector(i,uv,sx,sy,false);
        float weight = paint.a * d.Tint.a * saturate(facing * 10) * saturate(edge / max(.00001,d.Surface.w));
        base = lerp(base, paint.rgb * d.Tint.rgb, weight * d.Surface.x);
        if (d.Surface.z >= 0) rough = lerp(rough, max(.095,d.Surface.z), weight);
        [branch] if (d.Surface.y > 0)
        {
            float3 tile = readProjector(i,uv,sx,sy,true).xyz * 2 - 1;
            float3 x = normalize(float3(d.ToBox[0].x,d.ToBox[1].x,d.ToBox[2].x));
            float3 y = normalize(float3(d.ToBox[0].z,d.ToBox[1].z,d.ToBox[2].z));
            float3 offset = tile.x*x + tile.y*y;
            n = normalize(n * max(.01,tile.z) + (offset - n*dot(n,offset)) * weight * d.Surface.y);
        }
    }
}

float2 boxPosition(SpriteBox box, float2 p)
{
    return float2(dot(box.U.xyz,float3(p,1)), dot(box.V.xyz,float3(p,1)));
}

float spriteVisibility(float2 p, float2 source)
{
    float vis = 1;
    [loop] for (int j = 0; j < (int)VisualCount.z; ++j)
    {
        SpriteBox box = Blockers[j];
        float2 a = boxPosition(box,p), b = boxPosition(box,source);
        if (all(abs(a) <= .5) || all(abs(b) <= .5)) continue;
        // Segment/slab intersection in oriented box space, including axis-aligned rays.
        float2 delta = b-a;
        float2 inv = (step(0,delta)*2-1) / max(abs(delta),1e-7);
        float2 lo = (-.5-a)*inv, hi = (.5-a)*inv;
        float2 entry = min(lo,hi), exitAt = max(lo,hi);
        if (max(max(entry.x,entry.y),0) < min(min(exitAt.x,exitAt.y),1)) vis *= 1-box.Shape.x;
    }
    return vis;
}

void shadeSprite(Surface s, inout float3 base, inout float alpha, inout float3 normal)
{
    // Swell.z is reserved for unlit world-space billboards and ribbons.
    if (Swell.z > 0) { base *= Material.z; return; }
    float2 p = s.WorldPos.xy;
    [loop] for (int j = 0; j < (int)VisualCount.w; ++j)
    {
        SpriteBox box = SpriteMasks[j];
        if (Swell.x < box.U.w || Swell.x > box.V.w) continue;
        float2 q = boxPosition(box,p);
        float d = .5 - (box.Shape.x > 0 ? length(q) : max(abs(q.x),abs(q.y)));
        float a = saturate(d / max(box.Shape.z,1e-5));
        if (box.Shape.w > 0)
        {
            if (j == 0) a *= MaskImage[0].SampleLevel(PostSampler,q+.5,0).a;
            if (j == 1) a *= MaskImage[1].SampleLevel(PostSampler,q+.5,0).a;
            if (j == 2) a *= MaskImage[2].SampleLevel(PostSampler,q+.5,0).a;
            if (j == 3) a *= MaskImage[3].SampleLevel(PostSampler,q+.5,0).a;
        }
        alpha *= box.Shape.y > 0 ? 1-a : a;
    }
    if (alpha <= .001) discard;
    // -1 keeps a flat normal despite the shared texture, 0 uses the draw's
    // normal, 1 is unlit. Direct draws have zero delta, even after a page split.
    float lightingMode = Swell.y + s.Compression;
    if (ObjectFlags.z > 0 && lightingMode > -.5) normal = mappedNormal(s,normal,0);
    if (VisualCount.y <= 0 || lightingMode > .5 || ViewMode.x > .5) return;
    float3 light = SpriteAmbient.rgb;
    [loop] for (int i = 0; i < (int)VisualCount.y; ++i)
    {
        SpriteLight source = SpriteLights[i];
        float2 delta = source.Position.xy-p;
        float radius = source.Position.w;
        float falloff = saturate(1 - dot(delta,delta)/(radius*radius));
        if (falloff == 0) continue;
        float vis = source.Power.w > 0 ? spriteVisibility(p,source.Position.xy) : 1;
        float facing = saturate(dot(normal,normalize(float3(delta,source.Position.z))));
        light += source.Power.rgb * vis * (falloff * falloff * facing);
    }
    base *= light;
}
