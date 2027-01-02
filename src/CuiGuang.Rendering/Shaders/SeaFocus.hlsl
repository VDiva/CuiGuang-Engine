// Project refracted sunlight onto a reference plane 1.5 m below the wave sheet.
// Overscan covers displaced triangles on the periodic boundary. Overlapping
// folds add light; the area ratio is the irradiance of one such contribution.
struct FocusVertex { float4 pos : SV_Position; float2 source : TEXCOORD0; };

FocusVertex VSFocus(uint id:SV_VertexID)
{
    uint tile = id/6, i = id%6;
    float2 corner = float2(i==1 || i==4 || i==5, i==2 || i==3 || i==5);
    float2 uv = (float2(tile%192,tile/192)+corner)/160-.1;
    float2 slope = seaSlope(uv*8,SeaLight.w,0);
    float3 normal = normalize(float3(-slope.x,1,-slope.y));
    float3 ray = refract(-SeaLight.xyz,normal,.7502);
    float3 flatRay = refract(-SeaLight.xyz,float3(0,1,0),.7502);
    float2 shift = ray.xz/max(.35,-ray.y)-flatRay.xz/max(.35,-flatRay.y);
    FocusVertex v;
    v.pos = float4((uv+shift*(1.5/8))*float2(2,-2)+float2(-1,1),.5,1);
    v.source = uv*512;
    return v;
}

float PSFocus(FocusVertex v):SV_Target
{
    float2 a = ddx(v.source), b = ddy(v.source);
    return min(6,abs(a.x*b.y-a.y*b.x));
}
