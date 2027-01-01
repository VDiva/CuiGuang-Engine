// Upsample only the scene. Native-resolution overlays follow this pass.
// Use the five central taps of a separable cubic filter, with the two
// positive weights on each axis combined into a single bilinear sample.
Texture2D<float4> Source : register(t31);
SamplerState LinearClamp : register(s2);
cbuffer ScaleSettings : register(b11)
{
    float4 Scale; // inverse output dimensions, source dimensions
};
float4 PSScale(float4 pixel : SV_POSITION) : SV_Target
{
    float2 pos = pixel.xy * Scale.xy * Scale.zw;
    float2 center = floor(pos - .5) + .5;
    float2 f = pos - center;
    float2 a = -.5 * f * (1-f) * (1-f);
    float2 d = -.5 * f * f * (1-f);
    float2 mid = 1-a-d;
    float2 t = f * (.5 + f * (2-1.5*f));
    float2 uv = (center+t/mid)/Scale.zw;
    float2 low = (center-1)/Scale.zw, high = (center+2)/Scale.zw;
    float3 c = Source.SampleLevel(LinearClamp,uv,0).rgb;
    float3 l = Source.SampleLevel(LinearClamp,float2(low.x,uv.y),0).rgb;
    float3 r = Source.SampleLevel(LinearClamp,float2(high.x,uv.y),0).rgb;
    float3 u = Source.SampleLevel(LinearClamp,float2(uv.x,low.y),0).rgb;
    float3 b = Source.SampleLevel(LinearClamp,float2(uv.x,high.y),0).rgb;
    float3 correction = mid.y*(a.x*(l-c)+d.x*(r-c)) + mid.x*(a.y*(u-c)+d.y*(b-c));
    return float4(saturate(c+clamp(correction,-.055,.055)),1);
}
