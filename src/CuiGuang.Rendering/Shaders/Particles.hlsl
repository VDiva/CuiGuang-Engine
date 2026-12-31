// Three float4s per sprite, packed identically in WindowOutput.DrawParticles.
struct Sprite
{
    float4 head;  // NDC xyz and diameter/line width in pixels
    float4 tint;
    float4 tail;  // NDC xyz, w=1 for a trail, w=0 for a circular particle
};
cbuffer Sprites : register(b4)
{
    float4 ViewInfo; // xy: 1/width, 1/height; z: scene depth test flag
    Sprite particles[1024];
};
Texture2D<float> SceneDepth : register(t3);
struct V
{
    float4 pos : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
    nointerpolation float4 segment : TEXCOORD1; // pixel length and radius, tail and head depths
};
V VS(uint id : SV_VertexID)
{
    static const float2 corners[6] = {
        float2(-1,-1), float2(1,-1), float2(-1,1),
        float2(1,-1), float2(1,1), float2(-1,1)
    };
    Sprite sprite = particles[id / 6];
    float2 corner = corners[id % 6];
    V v;
    v.color = sprite.tint;
    if (sprite.tail.w > 0)
    {
        // Build an oriented quad in pixels so the thickness is independent of aspect ratio.
        float2 pixel = 2 * ViewInfo.xy;
        float2 delta = (sprite.head.xy - sprite.tail.xy) / pixel;
        float span = length(delta);
        float2 axis = span > 1e-4 ? delta / span : float2(1, 0);
        float radius = 0.5 * sprite.head.w;
        v.uv = corner * (radius + 0.5);
        v.uv.x += corner.x > 0 ? span : 0;
        float2 offset = axis * v.uv.x + float2(-axis.y, axis.x) * v.uv.y;
        v.pos = float4(sprite.tail.xy + offset * pixel, sprite.head.z, 1);
        v.segment = float4(span, radius, sprite.tail.z, sprite.head.z);
    }
    else
    {
        v.uv = corner;
        v.pos = float4(sprite.head.xy + corner * (sprite.head.w * ViewInfo.xy), sprite.head.z, 1);
        v.segment = 0;
    }
    return v;
}
float4 PS(V i) : SV_Target
{
    float depth = i.pos.z;
    float coverage;
    if (i.segment.y > 0)
    {
        // Round caps also join adjacent ribbon segments and cover stationary streaks.
        float along = clamp(i.uv.x, 0, i.segment.x);
        float d = length(i.uv - float2(along, 0));
        coverage = saturate(i.segment.y + 0.5 - d);
        depth = i.segment.x > 1e-4 ? lerp(i.segment.z, i.segment.w, along / i.segment.x)
                                  : min(i.segment.z, i.segment.w);
    }
    else
    {
        float d = length(i.uv);
        coverage = saturate((1 - d) / max(fwidth(d), 0.001));
    }
    if (ViewInfo.z > 0.5 && depth > SceneDepth.Load(int3(i.pos.xy, 0)) + 1e-5) discard;
    float alpha = i.color.a * coverage;
    return float4(i.color.rgb * alpha, alpha);
}
