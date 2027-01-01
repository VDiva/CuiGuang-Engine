// Match ViewportHud.HudData. Keep clip-space W for near-plane clipping
// and perspective-correct interpolation, even on a tilted canvas.
cbuffer Hud : register(b3)
{
    float4 Rect; // xy: layout size, z: depth test, w: scroll mask count
    float4 Ink;
    float4 Style; // x: plain text (-1), HUD (0), button (1). y: progress. zw: glyph origin.
    float4 Region;
    float4 Params;
    float4 Corners[4]; // TL, TR, BL, BR
    float4 DepthScale; // xy: output pixel to internal scene pixel, z: custom button
    float4 ButtonTint;
};
Texture2D Glyph : register(t2);
Texture2D<float> SceneDepth : register(t3);
SamplerState LinearClamp : register(s2);

struct ScrollMask { float4 x, y, offset; };
cbuffer ScrollViewports : register(b6) { ScrollMask Masks[256]; };

void ClipScrollViews(float2 pixel)
{
    [loop] for (int i = 0; i < (int)Rect.w; i++)
    {
        // UiClipProjection maps this pixel onto the ancestor's own plane.
        // q.xy / q.z is the local UV, q.w is the projected depth.
        float4 q = Masks[i].x*pixel.x + Masks[i].y*pixel.y + Masks[i].offset;
        if (any(q.xy < 0) || any(q.xy >= q.z) || q.w < 0 || q.w > 1) discard;
    }
}

struct HudVertex { float4 position : SV_Position; float2 uv : TEXCOORD0; };

HudVertex VSHud(uint id : SV_VertexID)
{
    static const uint indices[6] = {0, 1, 2, 2, 1, 3};
    uint corner = indices[id];
    HudVertex v;
    v.position = Corners[corner];
    v.uv = float2(corner & 1, corner >> 1);
    return v;
}

float4 PSHud(HudVertex v) : SV_Target
{
    ClipScrollViews(v.position.xy);
    if (Rect.z > 0 && v.position.z > SceneDepth.Load(int3(v.position.xy * DepthScale.xy,0)) + 1e-7) discard;
    float2 size = Rect.xy;
    float2 p = v.uv * size;
    if (Style.x >= 2)
    {
        float2 uv=v.uv;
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
            color*=Glyph.Sample(LinearClamp,float2(address.x,1-address.y));
        }
        return uv.x>Params.y?0:float4(color.rgb,1)*(color.a*Params.x);
    }
    float text = 0;
    if (Style.x != 1.5) // canvas button captions are a separate distance-field pass
    {
        uint tw,th;
        Glyph.GetDimensions(tw,th);
        float2 glyphUV = (p - Style.zw) / max(1,float2(tw,th));
        text = any(glyphUV < 0) || any(glyphUV >= 1) ? 0 : Glyph.SampleLevel(LinearClamp,glyphUV,0).g;
    }
    if (Style.x < 0) return float4(Ink.rgb, 1) * (Ink.a * text * Params.x);
    float2 corner = abs(p - 0.5 * size) - (0.5 * size - 5);
    float coverage = saturate(5.5 - length(max(corner, 0)));
    float4 tint = Style.x > 0.5 ? float4(46,74,96,245)/255.0 : float4(16,28,43,206)/255.0;
    if (DepthScale.z > 0) tint = ButtonTint;
    if (p.x < 3) text = 1;
    if (Style.y >= 0 && p.y > size.y - 9 && p.y < size.y - 5 && p.x >= 15 && p.x < size.x - 12)
        text = p.x - 15 < (size.x - 27) * Style.y ? 1 : 0.2;
    // AlphaBlend expects premultiplied colors. Labels are in display space.
    return lerp(float4(tint.rgb * tint.a, tint.a), float4(Ink.rgb, 1), text * Ink.a) * (coverage * Params.x);
}

// Glyphs share the exact homogeneous canvas projection and scene depth of
// their parent, including the near plane on a perspective world canvas.
struct TextItem { float4 box, region, top, bottom, effect; };
cbuffer TextBatch : register(b5) { TextItem Items[512]; };

struct TextVertex
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float2 texel : TEXCOORD1;
    float4 color : COLOR0;
    nointerpolation float3 effect : TEXCOORD2;
};

TextVertex VSText(uint id : SV_VertexID)
{
    static const uint indices[6] = {0, 1, 2, 2, 1, 3};
    uint corner = indices[id%6];
    float2 q = float2(corner & 1,corner >> 1);
    TextItem item = Items[id/6];
    TextVertex v;
    v.uv = item.box.xy + item.box.zw*q;
    v.position = Corners[0] + v.uv.x*(Corners[1]-Corners[0]) + v.uv.y*(Corners[2]-Corners[0]);
    v.texel = item.region.xy + item.region.zw*q;
    v.color = lerp(item.top,item.bottom,q.y);
    v.effect = item.effect.xyz;
    return v;
}

float4 PSText(TextVertex v) : SV_Target
{
    float footprint = max(length(ddx(v.texel)),length(ddy(v.texel)));
    if (any(v.uv < 0) || any(v.uv >= 1)) discard;
    ClipScrollViews(v.position.xy);
    if (Rect.z > 0 && v.position.z > SceneDepth.Load(int3(v.position.xy * DepthScale.xy,0)) + 1e-7) discard;
    float coverage = 1;
    if (v.effect.x > 0)
    {
        uint w,h;
        Glyph.GetDimensions(w,h);
        float mask = Glyph.SampleLevel(LinearClamp,v.texel/float2(w,h),0).r;
        float distance = (mask*255-128)*(12.0/127.0)*v.effect.x + v.effect.y;
        // At extreme minification the exterior of a glyph stays transparent.
        coverage = mask <= 0 ? 0 : saturate(.5 + distance / max(.0001,max(v.effect.z,footprint*v.effect.x)));
    }
    float4 c = saturate(v.color);
    return float4(c.rgb,1)*(coverage*c.a*Params.x);
}
