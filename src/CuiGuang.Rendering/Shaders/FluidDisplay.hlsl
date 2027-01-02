// Single world-space sheet. State is never copied to the CPU for drawing.
cbuffer Surface : register(b11)
{
    row_major float4x4 ViewProjection;
    float4 CenterSize;
    float4 Shape;   // grid width, subdivisions, XY, display mode
    float4 Tint;    // linear RGB, opacity
    float4 Accent;  // linear RGB, displacement (metres)
    float4 EyeTime;
    float4 Sun;
    float4 FlowBlend;
};
Texture2D<float4> Field : register(t48);
Texture2D<float4> Coordinates : register(t49);
Texture3D<float2> Volume : register(t74);
SamplerState Smooth : register(s10);
SamplerState Repeat : register(s11);
struct V
{
    float4 pos : SV_Position;
    float2 uv : TEXCOORD0;
    float3 world : TEXCOORD1;
};

float4 SampleField(float2 uv) { return Field.SampleLevel(Smooth, uv, 0); }
float Height(float4 c)
{
    return c.w < 0 ? 0 : .42*c.z+.36*c.w+.2*saturate(length(c.xy)*.45);
}

V VSFluid(uint id : SV_VertexID)
{
    uint tri = id / 6, n = uint(Shape.y), k = id % 6;
    float2 corner = float2(k==1 || k==4 || k==5, k==2 || k==3 || k==5);
    float2 uv = (float2(tri%n, tri/n) + corner) / n;
    float2 p = (uv-.5)*CenterSize.w;
    float h = 0;
    if (Shape.w == 0 && Accent.w > 0) h = Height(SampleField(uv))*Accent.w;
    V o;
    o.uv = uv;
    o.world = CenterSize.xyz + (Shape.z > 0 ? float3(p,h) : float3(p.x,h,p.y));
    o.pos = mul(float4(o.world,1), ViewProjection);
    return o;
}

// Filter detail across the projected footprint. The seed is the engine's
// periodic cloud volume. Its coordinates are transported by the fluid field.
float3 TextureFlow(float2 p)
{
    float3 q = float3(p*.41, EyeTime.w*.071);
    float2 broad = Volume.Sample(Repeat,q)-.5;
    float2 mid = Volume.Sample(Repeat,2.67*q+float3(.26,.11,.39)+.14*broad.xyx)-.5;
    float2 fine = Volume.Sample(Repeat,6.18*q+float3(.33,.54,.1)+.18*mid.yxx)-.5;
    return float3(broad.x+.56*mid.x+.29*fine.x, broad.y+.48*mid.y+.24*fine.y, fine.x-.63*mid.x);
}

float3 Water(V i, float4 s, float4 l, float4 r, float4 b, float4 t, float3 grain)
{
    float2 dh = float2(Height(r)-Height(l), Height(t)-Height(b)) * (.5*Shape.x/CenterSize.w);
    float2 ripples = grain.xy + .35*grain.zz;
    float2 slope = -Accent.w*(dh + ripples*(.42+1.7*saturate(length(s.xy))));
    float3 n = normalize(Shape.z > 0 ? float3(slope,1) : float3(slope.x,1,slope.y));
    float3 eye = normalize(EyeTime.xyz-i.world);
    n *= dot(eye,n)<0 ? -1 : 1;
    float3 refl = reflect(-eye,n);
    float fresnel = .035+.965*pow(1-saturate(dot(eye,n)),5);
    float sharp = pow(saturate(dot(Sun.xyz,refl)),220);
    float3 deep = Tint.rgb*(.28+.38*saturate(dot(n,Sun.xyz))+.48*s.z+.41*grain.x);
    float3 sky = lerp(float3(.06,.19,.33),float3(.84,1.07,1.22),saturate(.4+refl.y*.75));
    float3 color = lerp(deep,sky,fresnel) + sharp*float3(1,.93,.78)*min(8,Sun.w)*1.7;
    float bubbles = s.w*(.89+.87*grain.y-.51*grain.x+.41*grain.z);
    float foam = smoothstep(.43,.89,bubbles);
    return lerp(color,Accent.rgb,foam*(.83+.16*grain.y)) + s.w*Tint.rgb*.58;
}

float4 PSFluid(V i, out float4 coverage : SV_Target1) : SV_Target0
{
    float2 uv = i.uv;
    float4 s = SampleField(uv);
    float2 dx = float2(1/Shape.x,0), dy = dx.yx;
    float4 l = SampleField(uv-dx), r = SampleField(uv+dx);
    float4 b = SampleField(uv-dy), t = SampleField(uv+dy);
    int mode = (int)Shape.w;
    float ink = saturate(s.z), foam = saturate(s.w);
    float2 grad = float2(r.z-l.z,t.z-b.z);
    float edge = saturate(length(grad)*2.7);
    float speed = length(s.xy);
    float3 base = max(0,Tint.rgb), hot = max(0,Accent.rgb);
    float alpha = 1;
    float3 color;
    float3 grain = 0;
    if (mode <= 3)
    {
        float4 offset = Coordinates.SampleLevel(Smooth,uv,0);
        float2 worldPlane = Shape.z > 0 ? i.world.xy : i.world.xz;
        float2 scale = mode == 0 ? float2(1.2,1.35) : (mode == 3 ? float2(1.55,.71) : 1);
        grain = lerp(TextureFlow((worldPlane+offset.zw)*scale),TextureFlow((worldPlane+offset.xy)*scale),FlowBlend.x);
    }
    if (mode == 0)
    {
        color = Water(i,s,l,r,b,t,grain);
    }
    else if (mode == 1)
    {
        float tone = .64*ink + .12*foam + .025*speed + grain.x*.46 + grain.z*.09;
        float fold = .5+.5*sin(27*tone+1.65*grain.y);
        float strand = pow(fold,6)*saturate(edge+.56*foam);
        float rim = saturate(dot(grad,float2(-2,2))+.67*edge);
        float pigment = smoothstep(.18,.99,tone+.25*strand);
        color = lerp(base*(.14+.69*ink),hot,pigment*pigment) + hot*(rim*.58+.29*strand);
        alpha = saturate(1-exp(-5.4*ink*max(.1,1+grain.x))+.055*foam);
    }
    else if (mode == 2)
    {
        float shadow = SampleField(uv + (dx+dy)*4).z;
        float lit = saturate(.16+.62*ink-.45*shadow+dot(grad,float2(-1.2,1.1))+.61*grain.x+.17*grain.z);
        color = lerp(base,hot,lit);
        alpha = 1-exp(-3.3*ink*max(0,.88+1.68*grain.x-.52*grain.y));
    }
    else if (mode == 3)
    {
        float heat = saturate(ink*(.85+.17*foam+1.31*grain.x-.32*grain.y)+.18*edge);
        color = base*(.39+3*heat)+hot*(heat*heat*heat*5.8);
        alpha = smoothstep(.025,.32,heat);
    }
    else if (mode == 4)
    {
        color = lerp(base,hot,smoothstep(.1,.95,ink));
        alpha = saturate(ink*1.6);
    }
    else if (mode == 5)
    {
        float2 v = s.xy/max(speed,.001);
        float3 hue = .5+.5*float3(v.x,-.5*v.x+.866*v.y,-.5*v.x-.866*v.y);
        color = .012+hue*(1-exp(-speed))+.25*foam;
    }
    else color = ink.xxx;
    if (s.w < 0)
    {
        color = .12;
        alpha = mode >= 5 ? 1 : 0;
    }
    if (mode >= 1 && mode <= 3)
    {
        float2 border = min(uv,1-uv);
        alpha *= smoothstep(0,.045,min(border.x,border.y));
    }
    alpha *= Tint.w;
    coverage = alpha.xxxx;
    return float4(max(color,0),alpha);
}
