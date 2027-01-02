cbuffer DisplayMesh : register(b1)
{
    row_major float4x4 World;
    row_major float4x4 Padding;
    float4 Tint;
    float4 UVTransform;
};
Texture2D<float4> Image : register(t1);
SamplerState ClampLinear : register(s2);
struct Varyings { float4 position : SV_Position; float4 color : COLOR; float2 uv : TEXCOORD; };
Varyings VS(float3 position : POSITION, float3 normal : NORMAL, float4 color : COLOR, float2 uv : TEXCOORD)
{
    Varyings v;
    float2 xy = mul(float4(position,1),World).xy;
    v.position = float4(xy * float2(2,-2) + float2(-1,1),0,1);
    v.color = color * Tint;
    v.uv = uv * UVTransform.xy + UVTransform.zw;
    return v;
}
float4 PS(Varyings v) : SV_Target
{
    return Image.Sample(ClampLinear,v.uv) * v.color;
}
