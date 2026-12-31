// Match ViewportHud.HudData. Coordinates are swapchain pixels.
cbuffer Hud : register(b3)
{
    float4 Rect;
    float4 Ink;
    float4 Style; // x: plain text (-1), HUD (0), button (1). y: progress. zw: glyph origin.
    float4 Region;
    float4 Params;
};
Texture2D Glyph : register(t2);

float4 PSHud(float4 position : SV_Position) : SV_Target
{
    float2 p = position.xy - Rect.xy;
    float2 size = Rect.zw;
    if (Style.x >= 2)
    {
        float2 uv=p/size;
        if (Style.x == 4)
        {
            float d = Params.w == 1 ? 1-uv.x : Params.w == 2 ? 1-uv.y : Params.w == 3 ? uv.y : uv.x;
            float crossAxis = Params.w >= 2 ? uv.x : uv.y;
            if(abs(crossAxis-0.5)>0.22 && abs(d-Style.y)>0.025) return 0;
            return float4(lerp(float3(.1,.16,.21),Ink.rgb,step(d,Style.y)),1) * Params.x;
        }
        float4 color=Ink;
        if(Style.x==3)
        {
            uint w,h;
            Glyph.GetDimensions(w,h);
            float2 extent=float2(w,h);
            if(Params.z>0)
            {
                float2 aspect=size/extent;
                uv=(uv-0.5)*aspect/min(aspect.x,aspect.y)+0.5;
                if(any(uv<0) || any(uv>=1))return 0;
            }
            float2 address=Region.xy+float2(uv.x,1-uv.y)*Region.zw;
            color*=Glyph.Load(int3(floor(float2(address.x,1-address.y)*extent),0));
        }
        return uv.x>Params.y?0:float4(color.rgb,1)*(color.a*Params.x);
    }
    float text = Glyph.Load(int3(floor(p - Style.zw), 0)).g;
    if (Style.x < 0) return float4(Ink.rgb, 1) * (Ink.a * text * Params.x);
    float2 corner = abs(p - 0.5 * size) - (0.5 * size - 5);
    float coverage = saturate(5.5 - length(max(corner, 0)));
    float4 tint = Style.x > 0.5 ? float4(46,74,96,245)/255.0 : float4(16,28,43,206)/255.0;
    if (p.x < 3) text = 1;
    if (Style.y >= 0 && p.y > size.y - 9 && p.y < size.y - 5 && p.x >= 15 && p.x < size.x - 12)
        text = p.x - 15 < (size.x - 27) * Style.y ? 1 : 0.2;
    // AlphaBlend expects premultiplied colors. Labels are in display space.
    return lerp(float4(tint.rgb * tint.a, tint.a), float4(Ink.rgb, 1), text * Ink.a) * (coverage * Params.x);
}
