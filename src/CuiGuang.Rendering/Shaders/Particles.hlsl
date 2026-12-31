// Each sprite uses a projected center, two screen radii and one tint.
cbuffer Sprites : register(b4) { float4 particles[2048]; }
struct V { float4 pos : SV_Position; float4 color : COLOR0; float2 uv : TEXCOORD0; };
V VS(uint id : SV_VertexID)
{
    static const float2 corners[6] = {
        float2(-1,-1), float2(1,-1), float2(-1,1),
        float2(1,-1), float2(1,1), float2(-1,1)
    };
    uint offset = 2 * (id / 6);
    float4 bounds = particles[offset];
    V v;
    v.uv = corners[id % 6];
    v.pos = float4(bounds.xy + v.uv * bounds.zw, 0, 1);
    v.color = particles[offset+1];
    return v;
}
float4 PS(V i) : SV_Target
{
    float d = length(i.uv);
    float alpha = i.color.a * saturate((1 - d) / max(fwidth(d), 0.001));
    return float4(i.color.rgb * alpha, alpha);
}
