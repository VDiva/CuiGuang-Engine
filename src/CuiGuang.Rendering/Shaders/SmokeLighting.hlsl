// Appended to Scene.hlsl so the grid and the surface pass share the
// camera, local light layout, cube-face selection and depth comparisons.
cbuffer MistDispatch : register(b10)
{
    row_major float4x4 MistToWorld;
    float4 MistTick;
    row_major float4x4 PreviousMistInverse;
};
Texture3D<float4> SmokeField : register(t78);
Texture3D<float4> PreviousMistGrid : register(t79);
RWTexture3D<float4> LitGrid : register(u0);

float smokeTransmission(MistBox fog,float3 local,float3 toward,float distanceLimit)
{
    if (fog.transport.y<=0 || fog.transport.z<=0) return 1;
    float3 stepDir=mul(float4(toward,0),fog.inverse).xyz;
    float3 end=(.5-local*sign(stepDir))/max(abs(stepDir),1e-6);
    float ds=min(distanceLimit,min(end.x,min(end.y,end.z)))*.2;
    float tau=0;
    [unroll] for(int i=0;i<5;++i)
    {
        float3 uvw=local+.5+stepDir*((i+.5)*ds);
        tau+=SmokeField.SampleLevel(PostSampler,uvw,0).w;
    }
    return exp(-fog.transport.z*fog.tintDensity.w*ds*tau);
}

[numthreads(4,4,4)]
void CSFogLight(uint3 id:SV_DispatchThreadID)
{
    uint box=(uint)MistTick.x;
    MistBox fog=MistVolumes[box];
    float3 local=(id+.5)/float3(fog.phaseGrid.yy,32)-.5;
    float3 q=mul(float4(local,1),MistToWorld).xyz;
    float3 a=abs(local);
    float density=fog.tintDensity.w*saturate((.5-max(a.x,max(a.y,a.z)))/fog.settings.x);
    if (fog.transport.y>0) density*=SmokeField.SampleLevel(PostSampler,local+.5,0).w;
    uint3 dest=uint3(id.xy,id.z+32*box);
    if (density<1e-5) { LitGrid[dest]=0; return; }
    if (fog.settings.y>0)
    {
        float3 v=q-fog.windSteps.xyz*CameraTime.w;
        float variation=noise(v.xz*.7+v.y*.29+CameraTime.w*fog.settings.z);
        density*=lerp(1,variation*2,fog.settings.y);
    }
    float3 ray=EyeAxis.w>.5 ? -EyeAxis.xyz : (q-CameraTime.xyz)/max(1e-5,distance(q,CameraTime.xyz));
    float3 radiance=.52;
    [branch] if (fog.settings.w>0 && SunIntensity.w>0)
    {
        float lit=1;
        if (Flags.y>.5)
        {
            lit=fogVisibility(q,mul(float4(q,1),LightViewProjection).xyz);
            if (AirProfile.w>1 && q.y<AirProfile.z && CloudLighting.z>0)
            {
                float2 uv=cloudSunUV(q/AirProfile.z);
                if (all(uv>=0) && all(uv<=1))
                    lit*=lerp(1,CloudSun.SampleLevel(PostSampler,uv,0),CloudLighting.z*smoothstep(.01,.1,SunIntensity.y));
            }
        }
        float phase=.16+.32*pow(saturate(dot(ray,SunIntensity.xyz)),8);
        phase*=mistPhase(dot(ray,SunIntensity.xyz),fog.phaseGrid.x);
        lit*=smokeTransmission(fog,local,SunIntensity.xyz,1e5);
        radiance+=fog.settings.w*phase*lit*SunIntensity.w*SunColor.rgb;
    }
    // All lights are tested once per occupied cell instead of at every
    // ray-march step. In particular a light behind the wall is not allowed
    // to illuminate smoke in front of it when its shadow map is present.
    [branch] if (fog.transport.x>0)
    {
        [loop] for(uint i=0;i<(uint)SceneFlags.y;i++)
        {
            LocalLight lamp=LocalLights[i];
            if (lamp.Filter.y==0) continue;
            float3 d=lamp.PositionRange.xyz-q;
            float dist2=dot(d,d), range2=lamp.PositionRange.w*lamp.PositionRange.w;
            if (dist2>=range2) continue;
            float distanceToLight=sqrt(max(1e-7,dist2));
            float3 toward=d/distanceToLight;
            float fade=1-dist2/range2;
            float strength=abs(lamp.Filter.y)*fade*fade/max(.12,dist2);
            if (lamp.AxisOuter.w>-1)
                strength*=smoothstep(lamp.AxisOuter.w,lamp.RadianceInner.w,dot(-toward,lamp.AxisOuter.xyz));
            [branch] if (lamp.Shadow.z>=8) strength*=fixtureFilter(i,lamp,-toward);
            if (strength<=0) continue;
            if (lamp.Shadow.x>0 && lamp.Filter.y>0) strength*=localVisibility(lamp,q,d,1);
            [branch] if (((uint)lamp.Shadow.z&7u)!=0) lamp.RadianceInner.rgb*=projectedCookie(i,lamp,d);
            float phase=.08+.16*pow(saturate(dot(ray,toward)),4);
            phase*=mistPhase(dot(ray,toward),fog.phaseGrid.x);
            strength*=smokeTransmission(fog,local,toward,distanceToLight);
            radiance+=fog.transport.x*lamp.RadianceInner.rgb*(phase*strength);
        }
    }
    float3 light=radiance*fog.tintDensity.rgb;
    [branch] if (MistTick.w<0)
    {
        float3 uvw=mul(float4(q-fog.windSteps.xyz*MistTick.y,1),PreviousMistInverse).xyz+.5;
        float3 margin=.5/float3(fog.phaseGrid.yy,32);
        if (all(uvw>=margin) && all(uvw<=1-margin))
        {
            uvw.xy*=fog.phaseGrid.z;
            uvw.z=(box+uvw.z)/8;
            float4 prev=PreviousMistGrid.SampleLevel(PostSampler,uvw,0);
            // Integrate illumination only. Keep current density and discard sudden
            // light, occupancy and shadow changes before they can form trails.
            float3 history=prev.rgb/max(prev.a,1e-5);
            float change=length(history-light)/max(.04,length(light));
            float confidence=1-smoothstep(.055,.32,change);
            confidence*=1-smoothstep(.1,.45,abs(prev.a-density)/max(density,1e-5));
            light=lerp(light,history,confidence*(-MistTick.w));
        }
    }
    LitGrid[dest]=min(60000,float4(light*density,density));
}
