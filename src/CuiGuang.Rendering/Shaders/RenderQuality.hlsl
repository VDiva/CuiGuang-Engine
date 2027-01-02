// Additional material and atmosphere controls. Shared by forward and deferred.
struct MistBox
{
    row_major float4x4 inverse;
    float4 tintDensity;
    float4 settings;
    float4 transport; // local intensity, simulation, self absorption, atlas slice + 1
    float4 windSteps; // ambient velocity, samples
    float4 screenRect;
    float4 phaseGrid; // anisotropy, XY resolution, active fraction of lighting atlas, reserved
};

float mistPhase(float cosine, float g)
{
    // Henyey-Greenstein, relative to isotropic scattering.
    float inv = rsqrt(max(.04, 1+g*g-2*g*cosine));
    return (1-g*g)*inv*inv*inv;
}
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
    float4 Daylight; // x selects an open sky
};
SamplerState MaterialSampler : register(s3);
Texture2D<float4> CaptureImage : register(t70);
Texture2D<float4> HeightTexture : register(t72);
Texture2D<float4> DetailTexture : register(t73);
Texture2D<float4> CoatNormalTexture : register(t88);
Texture2D<float4> CoatMaskTexture : register(t89);
// Each enhanced volume has 32 slices. RGB is in-scattering per metre,
// alpha is extinction per metre, both evaluated in world space.
Texture3D<float4> MistLighting : register(t77);

// CG_CLOUDS

// The same directional radiance drives the sky, the horizon haze and wave reflections.
float3 openSky(float3 ray)
{
    float mu = dot(ray,SunIntensity.xyz);
    float h = saturate(ray.y);
    float air = exp2(-h * lerp(27,10,AirProfile.x));
    float beam = pow(saturate(.56+.69*mu),1.78);
    float3 horizon = float3(.072,.146,.272)+float3(.48,.56,.62)*beam;
    float3 zenith = float3(.019,.086,.239)*(.76+.4*mu*mu);
    float mie = pow(saturate(.5+.5*mu),18)*(.4+AirProfile.x);
    float day = smoothstep(-.09,.22,SunIntensity.y)*saturate(SunIntensity.w);
    return (lerp(zenith,horizon,air)+mie*SunColor.rgb)*day*Sky.z;
}

float3 qualitySky(float3 sky,float3 ray,SkyVertex input)
{
    float elevation=max(.025,ray.y);
    float trans=exp(-AirProfile.x*.105/elevation);
    float mu=saturate(dot(ray,SunIntensity.xyz));
    float3 haze=lerp(float3(.45,.67,.93),float3(1,.66,.32),pow(mu,8));
    float day=saturate(SunIntensity.w*max(.1,SunIntensity.y*3+.2));
    sky=Daylight.x>.5 && SceneFlags.x<=0 ? openSky(ray) : lerp(haze*day,sky,trans);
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

float3 composeMist(float3 color, float3 p, float2 uv, bool mirror)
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
    if (mirror && start.y<WaterMirror.x)
    {
        if (p.y<=WaterMirror.x) return color;
        range*=saturate((p.y-WaterMirror.x)/max(1e-6,p.y-start.y));
        start=p-ray*range;
    }
    [loop] for (int i=0;i<(int)QualityOptions.z;i++)
    {
        MistBox fog=MistVolumes[i];
        if (!mirror && (any(uv<fog.screenRect.xy) || any(uv>fog.screenRect.zw))) continue;
        float3 org=mul(float4(start,1),fog.inverse).xyz;
        float3 dir=mul(float4(ray,0),fog.inverse).xyz;
        float3 invDir=1/(lerp(-1,1,step(0,dir))*max(abs(dir),1e-7));
        float3 a=(-.5-org)*invDir, b=(.5-org)*invDir;
        float3 mn=min(a,b),mx=max(a,b);
        float entry=max(0,max(mn.x,max(mn.y,mn.z)));
        float exitDepth=min(range,min(mx.x,min(mx.y,mx.z)));
        if (exitDepth<=entry) continue;
        [branch] if (fog.transport.w>0)
        {
            // The two ends of each slab are clamped to texel centres to
            // avoid sampling the next box in the packed 3D atlas.
            float ds=(exitDepth-entry)/fog.windSteps.w;
            float3 halfCell=.5/float3(fog.phaseGrid.yy,32);
            float3 stepUV=dir*ds;
            float3 first=org+dir*(entry+.5*ds)+.5;
            float4 integral=float4(0,0,0,1);
            [loop] for (int n=0;n<(int)fog.windSteps.w;++n)
            {
                float3 where=clamp(first+n*stepUV,halfCell,1-halfCell);
                where.xy*=fog.phaseGrid.z;
                where.z=(where.z+fog.transport.w-1)*.125;
                float4 field=MistLighting.SampleLevel(PostSampler,where,0);
                float transmission=exp(-ds*field.a);
                integral.rgb+=integral.a*(1-transmission)*field.rgb/max(field.a,1e-6);
                integral.a*=transmission;
                if (integral.a<.005) break;
            }
            color=color*integral.a+integral.rgb;
            continue;
        }
        float stepLen=(exitDepth-entry)/8;
        float phase=.16+.32*pow(saturate(dot(ray,SunIntensity.xyz)),8);
        phase*=mistPhase(dot(ray,SunIntensity.xyz),fog.phaseGrid.x);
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
            float3 drift=q-fog.windSteps.xyz*CameraTime.w;
            float variation=fog.settings.y>0 ? noise(drift.xz*.7+drift.y*.29+CameraTime.w*fog.settings.z) : .5;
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
    return color;
}

float3 composeMirrorMist(float3 color,float3 p)
{
    return composeMist(color,p,0,true);
}

float3 composeAtmosphere(float3 color,float3 p,float2 uv)
{
    color=composeMist(color,p,uv,false);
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
float fiberLobe(float nv,float nl,float nh)
{
    float sin2=saturate(1-nh*nh);
    const float invRoughness=2.6;
    float distribution=(2+invRoughness)*pow(sin2,.5*invRoughness)/(2*3.141593);
    float visibility=.25/max(.05,nl+nv-nl*nv);
    return nl*distribution*visibility;
}

float3 fiberLighting(float3 color,float3 base,float nv,float nl,float nh,float3 sunlight,float coverage)
{
    float3 dye=lerp(base,sqrt(saturate(base)),.72);
    float edge=(1-nv)*(1-nv);
    float3 scattered=dye*sunlight*fiberLobe(nv,nl,nh);
    float3 bounce=sqrt(max(0,color))*dye*(.48*edge);
    return color*(1-coverage*(.055+.12*edge))+coverage*(scattered+bounce);
}

// The coat's long axis follows the warp of the actual UV chart. Fall
// back to a local frame for procedurally coloured and degenerate faces.
float3 finishTangent(float3 n,float3 p,float2 uv)
{
    float3 t=ddx(p)*ddy(uv.y)-ddy(p)*ddx(uv.y);
    t-=n*dot(n,t);
    if(dot(t,t)<1e-20) t=cross(abs(n.y)<.96 ? float3(0,1,0) : float3(0,0,1),n);
    return normalize(t);
}

float coatDistribution(float3 n,float3 h,float3 t,float rough,float stretch)
{
    float r=max(.025,rough*rough);
    float2 axes=r*float2(1+stretch,1-stretch);
    float2 ht=float2(dot(h,t),dot(h,cross(n,t)))/axes;
    float a=dot(ht,ht)+dot(n,h)*dot(n,h);
    return 1/max(.0002,3.14159*axes.x*axes.y*a*a);
}

// A continuous film in pane UVs (+V is down). xy is the cap slope, z its
// coverage and w the cleared wake. Two tributaries run together where the
// lateral separation approaches zero. No per-frame noise or history buffer.
float4 rainStream(float2 q,float time)
{
    float lane=floor(q.x/12);
    float seed=hash(float2(lane,31));
    float stride=86+116*seed;
    float speed=22+69*hash(float2(7,lane));
    float travel=time*speed+seed*401+5*sin(3*time+lane);
    float phase=frac((travel-q.y)/stride+.5)-.5;
    float age=phase*stride;
    float x=q.x-12*(lane+.5)+2.2*(seed-.5)+.48*sin(q.y*.15+lane);
    float fork=smoothstep(-.7,.94,sin(q.y*.048+lane))*2.05;
    float tailX=x-sign(x)*fork;
    float width=.8+.36*seed+.36*(1-saturate(fork));
    float2 d=float2(tailX,-age*.62)/width;
    float head=saturate(1-.63*dot(d,d));
    float trail=smoothstep(-.8,2,age)*(1-smoothstep(.03,.49,phase));
    float streak=trail*saturate(1-1.1*tailX*tailX);
    float clear=trail*saturate(1-.13*tailX*tailX);
    return float4(d*head*1.65+float2(tailX*streak,0),saturate(head+.55*streak),clear);
}

float3 rainNormal(float2 uv,float3 p,float3 n,out float coverage)
{
    float2 q=uv*720;
    float time=CameraTime.w;
    float4 rivulet=rainStream(q,time);
    float4 fine=rainStream(q*1.58+41,time*.53);
    // Condensation stays attached to the pane. Beads collect slowly, then
    // are swept into passing streams and regrow in the wake.
    float2 cell=floor(q/5);
    float seed=hash(cell);
    float2 d=q-5*(cell+.5)-2.75*(float2(seed,hash(cell+61))-.5);
    float pulse=frac(time*(.09+.09*seed)+hash(cell-19));
    float bead=smoothstep(0,.54,pulse)*(1-smoothstep(.91,1,pulse));
    bead*=saturate(1-rivulet.w-fine.w)*saturate(1-dot(d,d)*.86);
    float fade=saturate(LayerMaps.w*Shot.x)*(1-smoothstep(1.2,3.5,max(fwidth(q).x,fwidth(q).y)));
    float2 slope=(rivulet.xy+.79*fine.xy+1.32*bead*d)*fade;
    coverage=saturate(rivulet.z+.8*fine.z+bead)*fade;
    float3 x=ddx(p),y=ddy(p);
    float2 u=ddx(uv),v=ddy(uv);
    float3 t=x*v.y-y*u.y, b=y*u.x-x*v.x;
    float len=max(dot(t,t),dot(b,b));
    float scale=sign(u.x*v.y-u.y*v.x)*rsqrt(max(1e-20,len));
    return normalize(n+scale*(t*slope.x+b*slope.y));
}

float3 layerLighting(float3 color, float3 base,float3 n,float3 v,float3 p,float2 uv,float2 screen,float vis,float3 tangent,
                     float2 yarn,float3 coatN,float coverage,out float4 refraction)
{
    refraction=0;
    if(DisplayParams.x>0)
    {
        float3 rgb=CaptureImage.Sample(PostSampler,uv).rgb;
        // Video shares a display-encoded UNORM view with the HUD. Camera views are already linear.
        if(frac(DisplayParams.x)>0) rgb=fromSRGB(rgb);
        return rgb*DisplayParams.y;
    }
    float nv=saturate(dot(n,v));
    float3 l=SunIntensity.xyz;
    float3 h=(l+v)*rsqrt(max(1e-8,dot(l+v,l+v)));
    float nl=saturate(dot(n,l));
    float3 sunlight=SunColor.rgb*SunIntensity.w*vis;
    if(CoatParams.y>0)
    {
        [branch] if(yarn.x>0)
            color=fiberLighting(color,base,nv,nl,saturate(dot(n,h)),sunlight,yarn.x);
        float f=.04+.96*pow(1-nv,5);
        [branch] if (coverage>0)
        {
            float distribution=coatDistribution(coatN,h,tangent,CoatParams.y,CoatParams.w);
            float3 refl=reflect(-v,coatN);
            float3 coat=SceneFlags.x>0 ? environment(refl,CoatParams.y)*Sky.z : lerp(.04,.68,saturate(refl.y));
            float coatF=.04+.96*pow(1-saturate(dot(coatN,v)),5);
            color=lerp(color,coat+sunlight*saturate(dot(coatN,l))*distribution*.25,coatF*coverage);
        }
        color+=yarn.y*sqrt(max(base,0))*pow(1-saturate(dot(h,v)),4)*sunlight*nl;
        float back=saturate((dot(-n,l)+.35)/1.35);
        color+=ScatterParams.rgb*ScatterParams.a*base*back*SunColor.rgb*SunIntensity.w*(.08+.17*vis);
        if(GlassParams.w>0 && Lens.z<.5 && CameraTime.w>=-5)
        {
            float eta=1/max(1,DisplayParams.y);
            float3 behind=p+refract(-v,n,eta)*GlassParams.w;
            float wet=0;
            [branch] if (LayerMaps.w>0)
            {
                // Difference between a curved water/air interface and the
                // flat film. Limit travel to avoid magnifying offscreen data.
                float3 drop=rainNormal(uv,p,n,wet);
                behind+=(refract(-v,drop,.7502)-refract(-v,n,.7502))*min(1.2,GlassParams.w*18);
                float fresnel=.02+.98*pow(1-saturate(dot(drop,v)),5);
                f=lerp(f,max(f,fresnel),wet);
                float glint=saturate(dot(drop-n,float3(.34,-.91,.22))+.28);
                color+=wet*glint*(.48*sunlight+base*Sky.w+color)*4.8;
            }
            float4 projected=mul(float4(behind,1),ViewProjection);
            float2 tap=projected.xy/max(.001,projected.w)*float2(.5,-.5)+.5;
            if (projected.w<=0 || any(tap<0) || any(tap>1)) tap=screen;
            float sceneDepth=PostDepth.SampleLevel(PostSampler,tap,0);
            if (LayerMaps.w>0)
            {
                // Never pull an opaque foreground mullion or silhouette
                // through the pane, even for a distant window.
                float4 pane=mul(float4(p,1),ViewProjection);
                if (sceneDepth*pane.w<pane.z) tap=screen;
            }
            else if (sceneDepth<PostDepth.SampleLevel(PostSampler,screen,0)-.002) tap=screen;
            float3 bed=PostColor.SampleLevel(PostSampler,tap,0).rgb;
            refraction=float4(bed*exp(-GlassParams.rgb*GlassParams.w/max(.18,nv))*(1-f),1-f);
            color*=f;
        }
    }
    if (RimParams.w>0) color+=RimParams.rgb*pow(1-nv,RimParams.w);
    return color;
}
