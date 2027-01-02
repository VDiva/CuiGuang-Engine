cbuffer SeaOptics : register(b12)
{
    float4 SeaOptical;    // attenuation distance, caustic strength, transport blend, has coordinates
    float4 SeaDomain;     // LiveFlow centre XZ, 1/width, 1/resolution
    float4 SeaLight;      // light direction, time in focus pass
};

// Periodic short wind waves. Filter by the world-space pixel footprint at grazing angles.
void seaBand(float2 p, float seconds, float span, float4 kx, float4 kz, float4 amp, float4 phase,
             inout float2 slope)
{
    float4 k = sqrt(kx*kx+kz*kz)*.78539816;
    float4 a = (p.x*kx+p.y*kz)*.78539816 + phase - sqrt(9.81*k)*seconds;
    float4 w = amp * cos(a) * (1-smoothstep(1.3,3.6,k*span)) / k;
    slope += float2(dot(w,kx),dot(w,kz))*.78539816;
}

float2 seaSlope(float2 p, float seconds, float span)
{
    float2 grad = 0;
    seaBand(p,seconds,span,float4(2,-5,7,-8),float4(7,4,9,1),
        float4(.049,.036,.04,.036),float4(0,1.31,3.74,2.4),grad);
    seaBand(p,seconds,span,float4(-4,11,2,15),float4(13,4,16,-4),
        float4(.044,.033,.04,.025),float4(2.1,3.43,5.28,-1.2),grad);
    seaBand(p,seconds,span,float4(16,-21,9,-7),float4(12,10,-19,22),
        float4(.021,.024,.021,.022),float4(4.2,.77,-1.6,3.25),grad);
    return grad;
}
