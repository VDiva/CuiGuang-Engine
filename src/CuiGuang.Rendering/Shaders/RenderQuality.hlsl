// Additional material and atmosphere controls. Shared by forward and deferred.
struct MistBox
{
    row_major float4x4 inverse;
    float4 tintDensity;
    float4 settings;
};
struct CameraFlare { float4 position; float4 color; };
cbuffer QualitySettings : register(b9)
{
    float4 QualityOptions; // coverage, contact shadows, local volumes, flares
    float4 AirProfile; // haze, sun disk, cloud base, 0 off / 1 sky / sun map size
    float4 CloudProfile; // coverage, density, speed, RenderPerformance
    float4 CloudLighting; // thickness / base height, self-shadow, ground shadow, multiple scattering
    float4 SkyScattering; // shafts, silver lining, cumulus detail, aerial perspective
    MistBox MistVolumes[8];
    CameraFlare CameraFlares[8];
};
SamplerState MaterialSampler : register(s3);
Texture2D<float4> CaptureImage : register(t70);
Texture2D<float4> HeightTexture : register(t72);
Texture2D<float4> DetailTexture : register(t73);

// CG_CLOUDS

float3 qualitySky(float3 sky,float3 ray,SkyVertex input)
{
    float elevation=max(.025,ray.y);
    float trans=exp(-AirProfile.x*.105/elevation);
    float mu=saturate(dot(ray,SunIntensity.xyz));
    float3 haze=lerp(float3(.45,.67,.93),float3(1,.66,.32),pow(mu,8));
    float day=saturate(SunIntensity.w*max(.1,SunIntensity.y*3+.2));
    sky=lerp(haze*day,sky,trans);
    sky+=SunColor.rgb*SunIntensity.w*AirProfile.y*(exp2(-44000*(1-mu))+.07*exp2(-280*(1-mu)));
    float4 cloud=0;
    [branch] if (CloudProfile.x>0 && CloudProfile.y>0)
    {
        float2 uv=input.Position.xy*WaterMirror.zw;
        cloud=CloudLayer.SampleLevel(PostSampler,uv,0);
        // Resolve the narrow sun-facing fringe at display resolution, using
        // the change in optical coverage towards the projected sun.
        [branch] if (SkyScattering.y>0 && mu>.35 && SunIntensity.y>0)
        {
            float3 tangent=SunIntensity.xyz-ray*mu;
            float2 towards=mul(float4(tangent,0),ViewProjection).xy*float2(.5,-.5);
            float2 stepUV=towards*rsqrt(max(1e-6,dot(towards,towards)))*WaterMirror.zw;
            float thinner=CloudLayer.SampleLevel(PostSampler,uv+stepUV*3,0).a;
            float rim=saturate(cloud.a-thinner)*pow(mu,5)*SkyScattering.y;
            cloud.rgb+=SunColor.rgb*(SunIntensity.w*rim*.54);
        }
    }
    return scatterAir(sky,cloud,skyRayOrigin(input.Ray,ray),ray,1e20,1);
}

// Sample the same directional cascades as the surfaces behind the mist.
// A border sample on the near map alone would illuminate distant fog.
float fogVisibility(float3 q, float3 nearClip)
{
    float edge=max(max(abs(nearClip.x),abs(nearClip.y)),abs(nearClip.z*2-1));
    float blend=SceneFlags.w>0 ? max(smoothstep(.81,.99,edge),
        smoothstep(15,21,dot(CameraTime.xyz-q,EyeAxis.xyz))) : 0;
    float nearLight=1, farLight=1;
    [branch] if (blend<1 && edge<1)
        nearLight=ShadowMap.SampleCmpLevelZero(ShadowSampler,nearClip.xy*float2(.5,-.5)+.5,nearClip.z-.00015);
    [branch] if (blend>0)
    {
        float3 f=mul(float4(q,1),FarLightViewProjection).xyz;
        if (max(abs(f.x),abs(f.y))<1 && f.z>0 && f.z<1)
            farLight=FarShadowMap.SampleCmpLevelZero(ShadowSampler,f.xy*float2(.5,-.5)+.5,f.z-.00015);
    }
    return lerp(nearLight,farLight,blend);
}

float3 composeAtmosphere(float3 color, float3 p, float2 uv)
{
    float3 start=CameraTime.xyz;
    float range=distance(start,p);
    float3 ray=(p-start)/max(.0001,range);
    if (EyeAxis.w > .5)
    {
        ray=-EyeAxis.xyz;
        range=max(0,dot(p-start,ray));
        start=p-ray*range;
    }
    [loop] for (int i=0;i<(int)QualityOptions.z;i++)
    {
        MistBox fog=MistVolumes[i];
        float3 org=mul(float4(start,1),fog.inverse).xyz;
        float3 dir=mul(float4(ray,0),fog.inverse).xyz;
        float3 invDir=1/(lerp(-1,1,step(0,dir))*max(abs(dir),1e-7));
        float3 a=(-.5-org)*invDir, b=(.5-org)*invDir;
        float3 mn=min(a,b),mx=max(a,b);
        float entry=max(0,max(mn.x,max(mn.y,mn.z)));
        float exitDepth=min(range,min(mx.x,min(mx.y,mx.z)));
        if (exitDepth<=entry) continue;
        float stepLen=(exitDepth-entry)/8;
        float phase=.16+.32*pow(saturate(dot(ray,SunIntensity.xyz)),8);
        float3 nearStart=mul(float4(start,1),LightViewProjection).xyz;
        float3 nearStep=mul(float4(ray,0),LightViewProjection).xyz;
        float3 scatter=0;
        float trans=1;
        [loop] for (int j=0;j<8;++j)
        {
            float t=entry+(j+.5)*stepLen;
            float3 local=abs(org+dir*t);
            float fade=saturate((.5-max(local.x,max(local.y,local.z)))/fog.settings.x);
            float3 q=start+ray*t;
            float variation=fog.settings.y>0 ? noise(q.xz*.7+q.y*.29+CameraTime.w*fog.settings.z) : .5;
            float density=fog.tintDensity.w*fade*lerp(1,variation*2,fog.settings.y);
            float lit=1;
            if (Flags.y>.5 && fog.settings.w>0)
            {
                lit=fogVisibility(q,nearStart+nearStep*t);
            }
            float aFog=1-exp(-stepLen*density);
            if (Flags.y>.5 && fog.settings.w>0 && AirProfile.w>1 && q.y<AirProfile.z && CloudLighting.z>0)
            {
                float2 sunUV=cloudSunUV(q/AirProfile.z);
                if (all(sunUV>=0) && all(sunUV<=1))
                    lit*=lerp(1,CloudSun.SampleLevel(PostSampler,sunUV,0),CloudLighting.z*smoothstep(.01,.1,SunIntensity.y));
            }
            scatter+=trans*aFog*fog.tintDensity.rgb*(.52+fog.settings.w*phase*lit*SunIntensity.w*SunColor.rgb);
            trans*=1-aFog;
        }
        color=color*trans+scatter;
    }
    [loop] for(int k=0;k<(int)QualityOptions.w;k++)
    {
        CameraFlare f=CameraFlares[k];
        float z=PostDepth.SampleLevel(PostSampler,f.position.xy,0);
        if (z+1e-5<f.position.z) continue;
        float2 aspect=float2(Flags.w,1);
        float dist=length((uv-f.position.xy)*aspect)/f.position.w;
        float d=length((uv-(.5+(.5-f.position.xy)*.58))*aspect)/f.position.w;
        float edgeFade=saturate(min(.5-abs(f.position.x-.5),.5-abs(f.position.y-.5))*12);
        color+=edgeFade*f.color.rgb*(exp2(-dist*3.5)+f.color.w*.18*exp2(-18*abs(d-.63)));
    }
    return color;
}

bool useCoverage()
{
    return QualityOptions.x>0 && RenderFlags.x<.5 && RenderFlags.y>0 &&
        RenderFlags.z<.5 && WaterMirror.y>=0 && ObjectFlags.y>.5;
}

uint coverageMask(float alpha)
{
    if (!useCoverage()) return 0xffffffff;
    float amount=saturate((alpha-RenderFlags.y)/max(.18,fwidth(alpha))+.5);
    return amount<.125 ? 0 : amount<.375 ? 1 : amount<.625 ? 9 : amount<.875 ? 13 : 15;
}

bool layered()
{
    return CoatParams.y>0 || RimParams.w>0 || DisplayParams.x>0 || DisplayParams.w>0;
}

float2 reliefUV(Surface s,float3 view)
{
    float2 uv=s.UV;
    float3 n=normalize(s.Normal);
    float3 dpdx=ddx(s.WorldPos),dpdy=ddy(s.WorldPos);
    float2 dx=ddx(uv),dy=ddy(uv);
    float3 t=dpdx*dy.y-dpdy*dx.y;
    if(dot(t,t)<1e-16) return uv;
    t=normalize(t)*sign(dx.x*dy.y-dx.y*dy.x);
    float3 b=cross(n,t);
    float2 ray=float2(dot(view,t),dot(view,b))*DisplayParams.z/max(.24,abs(dot(n,view)));
    // Linear height with white at the surface. ORM red is an optional fallback.
    float delta=0;
    [loop] for (int i=0;i<=12;i++)
    {
        float h=1-(LayerMaps.x>0 ? HeightTexture.SampleGrad(MaterialSampler,uv,dx,dy).r
                                 : PackedORM.SampleGrad(MaterialSampler,uv,dx,dy).r);
        float d=h-i/12.0;
        if (d<=0) return uv+(i>0 ? ray/12*saturate(-d/max(delta-d,1e-6)) : 0);
        delta=d;
        uv-=ray/12;
    }
    return uv;
}

// Charlie distribution for soft cloth fibres, with Neubelt visibility.
// Tint the broad grazing lobe by the yarn dye. Use the already lit surface
// for the grazing response to indirect light so the pile stays dark in shadow.
float3 fiberLighting(float3 color,float3 base,float nv,float nl,float nh,float3 sunlight,float coverage)
{
    float sin2=saturate(1-nh*nh);
    const float invRoughness=2.6;
    float distribution=(2+invRoughness)*pow(sin2,.5*invRoughness)/(2*3.141593);
    float visibility=.25/max(.05,nl+nv-nl*nv);
    float3 dye=lerp(base,sqrt(saturate(base)),.72);
    float edge=(1-nv)*(1-nv);
    float3 scattered=dye*sunlight*(nl*distribution*visibility);
    float3 bounce=sqrt(max(0,color))*dye*(.48*edge);
    return color*(1-coverage*(.055+.12*edge))+coverage*(scattered+bounce);
}

float3 layerLighting(float3 color, float3 base,float3 n,float3 v,float3 p,float2 uv,float2 screen,float vis,
                     out float4 refraction)
{
    refraction=0;
    if(DisplayParams.x>0) return CaptureImage.Sample(PostSampler,uv).rgb*DisplayParams.y;
    float nv=saturate(dot(n,v));
    float3 l=SunIntensity.xyz;
    float3 h=(l+v)*rsqrt(max(1e-8,dot(l+v,l+v)));
    float nl=saturate(dot(n,l));
    float3 sunlight=SunColor.rgb*SunIntensity.w*vis;
    if(CoatParams.y>0)
    {
        [branch] if(LayerMaps.z>0)
            color=fiberLighting(color,base,nv,nl,saturate(dot(n,h)),sunlight,LayerMaps.z);
        float f=.04+.96*pow(1-nv,5);
        float3 t=normalize(cross(abs(n.y)<.96 ? float3(0,1,0) : float3(0,0,1),n));
        float r=max(.025,CoatParams.y*CoatParams.y);
        float2 axes=r*float2(1+CoatParams.w,1-CoatParams.w);
        float2 ht=float2(dot(h,t),dot(h,cross(n,t)))/axes;
        float a=dot(ht,ht)+dot(n,h)*dot(n,h);
        float distribution=1/max(.0002,3.14159*axes.x*axes.y*a*a);
        float3 refl=reflect(-v,n);
        float3 coat=SceneFlags.x>0 ? environment(refl,CoatParams.y)*Sky.z : lerp(.04,.68,saturate(refl.y));
        color=lerp(color,coat+sunlight*nl*distribution*.25,f*CoatParams.x);
        color+=CoatParams.z*sqrt(max(base,0))*pow(1-saturate(dot(h,v)),4)*sunlight*nl;
        float back=saturate((dot(-n,l)+.35)/1.35);
        color+=ScatterParams.rgb*ScatterParams.a*base*back*SunColor.rgb*SunIntensity.w*(.08+.17*vis);
        if(GlassParams.w>0 && Lens.z<.5 && CameraTime.w>=-5)
        {
            float eta=1/max(1,DisplayParams.y);
            float3 behind=p+refract(-v,n,eta)*GlassParams.w;
            float4 projected=mul(float4(behind,1),ViewProjection);
            float2 tap=projected.xy/max(.001,projected.w)*float2(.5,-.5)+.5;
            if (projected.w<=0 || any(tap<0) || any(tap>1)) tap=screen;
            if (PostDepth.SampleLevel(PostSampler,tap,0)<PostDepth.SampleLevel(PostSampler,screen,0)-.002) tap=screen;
            float3 bed=PostColor.SampleLevel(PostSampler,tap,0).rgb;
            refraction=float4(bed*exp(-GlassParams.rgb*GlassParams.w/max(.18,nv))*(1-f),1-f);
            color*=f;
        }
    }
    if (RimParams.w>0) color+=RimParams.rgb*pow(1-nv,RimParams.w);
    return color;
}
