Texture3D<float2> CloudNoise : register(t74);
Texture2D<float4> CloudLayer : register(t75);
Texture2D<float> CloudSun : register(t76);

// Work in units of cloud base height, with y=0 at the base. Wind translates
// the whole field, including light rays, instead of moving a camera-space mask.
float3 cloudPosition(float3 p)
{
    p.xz += CameraTime.w*CloudProfile.z*float2(1,.31);
    return p/AirProfile.z - float3(0,1,0);
}

float cloudDensity(float3 p, float lod, bool fine)
{
    float h=saturate(p.y/CloudLighting.x);
    float detail=SkyScattering.z;
    float profile=smoothstep(0,.1,h)*(1-smoothstep(.62,1,h));
    float3 uv=p*lerp(float3(.31,.43,.31),float3(.19,.23,.19),detail)+float3(.13,.42,.73);
    float2 mass=CloudNoise.SampleLevel(BaseColorSampler,uv,lod);
    // F1 distance gives each cell a rounded centre. Blend successively
    // smaller lobes on the flanks, keeping the broad shape in the light march.
    float3 q=float3(.8*p.x+.6*p.z,p.y,.8*p.z-.6*p.x);
    float2 billows=CloudNoise.SampleLevel(BaseColorSampler,q*lerp(1.13,.55,detail),lod);
    float field=lerp(mass.r,billows.r,.31-.13*detail);
    float d=field-.5+(CloudProfile.x-.5)*.92+.007-.145*h*h;
    d+=detail*(.135*(.52-mass.g)+.19*(.52-billows.g)+.018);
    // Coarse mips average the noise before thresholding. Compensate for
    // missing occupied cells in the distant part of a grazing ray.
    d+=.018*max(0,lod-1);
    [branch] if (fine && d>-.10 && d<.23)
    {
        float2 turrets=CloudNoise.SampleLevel(BaseColorSampler,p.zxy*1.85,lod+.25);
        float2 wisps=CloudNoise.SampleLevel(BaseColorSampler,q.yzx*6.1,lod+1);
        float turbulence=.20*(.52-turrets.g)+.14*(.52-wisps.g)+.12*(turrets.r-.5);
        d+=lerp(.23*(wisps.r-.5),turbulence,detail)*smoothstep(-.10,-.02,d);
    }
    return profile*saturate((6.5+5*detail)*d);
}

// Integrate toward the sun from a sample inside the layer. Surface shadows
// use the same field, starting exactly where the sunlight enters the layer.
float cloudLightDepth(float3 p, int count)
{
    float path=min((CloudLighting.x-p.y)/max(.035,SunIntensity.y),4*CloudLighting.x);
    float3 stepVector=SunIntensity.xyz*(path/count);
    float density=0;
    [loop] for (int i=0;i<count;++i)
        density+=cloudDensity(p+(i+.5)*stepVector,.75,false);
    return density*(24*CloudProfile.y*path/count);
}

// The map covers the sun-facing projection of the air around this camera.
// Snap it to world texels to avoid shimmer from sub-texel camera movement.
float2 cloudSunCentre()
{
    float3 eye=CameraTime.xyz/AirProfile.z;
    float2 centre=eye.xz+max(0,1-eye.y)*SunIntensity.xz/max(.01,SunIntensity.y);
    return round(centre*(AirProfile.w/8))*(8/AirProfile.w);
}

float PSCloudSun(SkyVertex input) : SV_TARGET
{
    float2 base=cloudSunCentre()+(input.Position.xy/AirProfile.w-.5)*8;
    float3 p=cloudPosition(float3(base.x,1,base.y)*AirProfile.z);
    int steps=CloudProfile.w>1.5 ? 4 : (CloudProfile.w>.5 ? 6 : 10);
    return exp(-cloudLightDepth(p,steps));
}

float2 cloudSunUV(float3 relative)
{
    float2 base=relative.xz+(1-relative.y)*SunIntensity.xz/max(.01,SunIntensity.y);
    return (base-cloudSunCentre())*.125+.5;
}

float cloudSunVisibility(float3 world)
{
    [branch] if (CloudLighting.z<=0 || CloudProfile.x<=0 || CloudProfile.y<=0 ||
        SunIntensity.y<=.01 || SunIntensity.w<=0 || Flags.y<.5) return 1;
    float3 p=cloudPosition(world);
    if (p.y>=CloudLighting.x) return 1;
    float strength=CloudLighting.z*smoothstep(.01,.1,SunIntensity.y);
    // Receivers below the deck share the same light field as the shafts.
    // Fall back to a direct integration outside the map and inside clouds.
    [branch] if (AirProfile.w>1 && p.y<=0 && WaterMirror.y>=0)
    {
        float2 uv=cloudSunUV(world/AirProfile.z);
        if (all(uv>=0) && all(uv<=1))
            return lerp(1,CloudSun.SampleLevel(PostSampler,uv,0),strength);
    }
    p+=SunIntensity.xyz*(max(0,-p.y)/SunIntensity.y);
    int count=CloudProfile.w>1.5 ? 2 : (CloudProfile.w>.5 ? 3 : 5);
    float opticalDepth=cloudLightDepth(p,count);
    return lerp(1,exp(-opticalDepth),strength);
}

// Integrate sunlight along the segment below the cloud deck. Projecting
// each sample onto the base keeps shafts aligned with gaps even off screen.
float shaftRadiance(float3 start,float3 ray,float span)
{
    float2 uv=cloudSunUV(start);
    float2 delta=(ray.xz-ray.y*SunIntensity.xz/max(.01,SunIntensity.y))*(span*.125);
    int count=CloudProfile.w>1.5 ? 12 : (CloudProfile.w>.5 ? 24 : 40);
    float coarse=log2(AirProfile.w*.046875);
    // A long step crosses several texels. Match the filter to its projected
    // length to suppress stripes, retaining contrast against the local mean.
    float stride=length(delta)*(AirProfile.w/count);
    float lightMip=min(coarse-1,log2(max(1,.85*stride)));
    float energy=0;
    [loop] for(int i=0;i<count;++i)
    {
        float t=(i+.5)/count;
        float2 at=uv+t*delta;
        float light=CloudSun.SampleLevel(PostSampler,at,lightMip);
        // Broad illumination is already present in the sky and aerial haze.
        // Isolate the excess transmitted through holes in otherwise dense cloud.
        float localMean=CloudSun.SampleLevel(PostSampler,at,coarse);
        float2 border=saturate(12*min(at,1-at));
        float height=saturate(start.y+ray.y*(span*t));
        // Humid air is brightest just below the cloud base. Suppress the
        // far end and soften the map boundary instead of stretching its edge.
        float mist=(.15+1.85*height*height)*exp(-.42*span*t);
        energy+=max(0,light-.96*localMean)*border.x*border.y*mist;
    }
    return energy*(span/count);
}

// Compose the atmosphere in front of the clouds for ground views and
// behind them for overhead views. Distances below are in cloud-base units.
float3 scatterAir(float3 color,float4 cloud,float3 origin,float3 ray,float range,float weight)
{
    float3 eye=origin/AirProfile.z;
    bool below=eye.y<1;
    if (below) color=color*(1-cloud.a)+cloud.rgb*weight;
    float first=0, last=range/AirProfile.z;
    if (ray.y>1e-5) last=min(last,(1-eye.y)/ray.y);
    else if (ray.y< -1e-5) first=max(0,(1-eye.y)/ray.y);
    else if (!below) last=0;
    float span=min(4,last-first);
    bool shafts=AirProfile.w>1 && SkyScattering.x>0 && WaterMirror.y>=0;
    [branch] if (span>0 && (SkyScattering.w>0 || shafts))
    {
        float3 start=eye+ray*first;
        float mu=saturate(dot(ray,SunIntensity.xyz));
        float3 sun=SunColor.rgb*(SunIntensity.w*smoothstep(.01,.10,SunIntensity.y));
        float forward=pow(mu,6);
        // Integrate a height-dependent exponential falloff. Short rays
        // approach the local density continuously at a horizontal view.
        float a=saturate(start.y), b=saturate(start.y+ray.y*span);
        float column=abs(b-a)<.001 ? exp(-1.5*a) :
            abs(exp(-1.5*a)-exp(-1.5*b))/(1.5*max(.001,abs(b-a)));
        float distanceFog=span*column*SkyScattering.w;
        float3 extinction=exp(-distanceFog*float3(.34,.49,.77));
        float3 diffuse=float3(.37,.57,.9)*Sky.w*saturate(SunIntensity.w)*(.7+.3*mu*mu);
        float3 haze=diffuse+sun*(.035+.13*forward);
        color=color*extinction+haze*(1-extinction)*weight;
        [branch] if (shafts)
        {
            float power=SkyScattering.x*smoothstep(0,.35,CloudProfile.x)*saturate(CloudProfile.y*4);
            float light=shaftRadiance(start,ray,span);
            float belowSun=1-smoothstep(SunIntensity.y-.1,SunIntensity.y+.23,ray.y);
            color+=weight*sun*(power*(.045+.31*forward)*light*(.22+.78*belowSun));
        }
    }
    if (!below) color=color*(1-cloud.a)+cloud.rgb*weight;
    return color;
}

// Clip the ray against both planes and the nearest shaded surface. For a
// horizontal ray inside the layer the finite integration distance is essential.
float4 marchClouds(float3 origin, float3 ray, float range, bool reflection,float jitter)
{
    float3 start=cloudPosition(origin);
    float thickness=CloudLighting.x;
    float entry=0, end=range/AirProfile.z;
    if (abs(ray.y)<1e-6)
    {
        if (start.y<=0 || start.y>=thickness) return 0;
    }
    else
    {
        float2 t=(float2(0,thickness)-start.y)/ray.y;
        entry=max(0,min(t.x,t.y));
        end=min(end,max(t.x,t.y));
    }
    float span=min(end-entry,max(4,thickness*5));
    [branch] if (span<=0) return 0;
    // Suppress unresolved horizontal bands in the distance, without fading
    // the layer out below a high-altitude camera looking straight down.
    float fade=1-smoothstep(2.5,9,entry)*(1-smoothstep(.05,.45,abs(ray.y)));
    if (fade<=0) return 0;
    bool fast=reflection || CloudProfile.w>1.5;
    float steps=fast ? 8 : (CloudProfile.w>.5 ? 14 : 22);
    int lightSteps=fast ? 1 : (CloudProfile.w>.5 ? 2 : 4);
    float stretch=saturate((span-.45)*.85);
    steps*=1+stretch;
    float footprint=WaterMirror.w*83/max(.18,abs(ray.y));
    float mu=dot(ray,SunIntensity.xyz);
    float phase=.48+.105*pow(max(.1,1.36-1.2*mu),-1.5);
    float daylight=saturate(SunIntensity.w*max(.1,SunIntensity.y*3+.2));
    float3 sun=SunColor.rgb*(.18*SunIntensity.w*smoothstep(0,.09,SunIntensity.y));
    float3 ambient=float3(.48,.68,1)*daylight*Sky.w;
    float3 sum=0;
    float through=1, previous=0, rim=0;
    [loop] for (int i=0;i<steps;++i)
    {
        // Shorter steps near the camera keep detail during horizontal flight.
        // Add fractional steps continuously instead of shifting the whole grid.
        float u=min(1,(i+1.0)/steps);
        float next=span*lerp(u,u*u,stretch*.84);
        float ds=next-previous;
        // Stagger long intervals across neighbouring rays. The noise is
        // fixed in screen space, so a still frame never needs history.
        float offset=(frac(jitter+i*.618034)-.5)*.62*smoothstep(.012,.08,ds);
        float distanceAlongRay=entry+.5*(previous+next)+offset*ds;
        previous=next;
        float3 p=start+ray*distanceAlongRay;
        float lod=clamp(log2(max(.01,max(distanceAlongRay*footprint,ds*13))),0,3);
        float density=cloudDensity(p,lod,!fast);
        [branch] if (density<=0) continue;
        float a=1-exp(-24*CloudProfile.y*density*ds);
        float depth=0;
        [branch] if (CloudLighting.y>0 && SunIntensity.y>0 && SunIntensity.w>0)
            depth=cloudLightDepth(p,lightSteps)*CloudLighting.y;
        // Approximate successive scattering orders with shorter optical
        // paths and broader phase functions. This is not a second view march.
        float scatter=phase*exp(-depth);
        scatter+=CloudLighting.w*(.55*exp(-.45*depth)+.25*exp(-.2*depth));
        float3 light=ambient*(.23+.4*saturate(p.y/thickness))*(1.1-.25*density)+sun*scatter;
        // A backlit, optically thin edge has both a clear path to the sun
        // and a clear path to the eye. Opaque cores get no extra glow.
        rim+=through*a*exp(-1.7*depth);
        sum+=through*a*light;
        through*=1-a;
        if (through<.01) break;
    }
    float lining=SkyScattering.y*(.12+2.4*pow(saturate(mu),8))*rim*4*through;
    sum+=sun*lining;
    return float4(sum,1-through)*fade;
}

float3 skyRayOrigin(float3 offset,float3 ray)
{
    // Orthographic input.Ray points to the middle of the clip range.
    // Only its lateral offset belongs in the ray's origin.
    return CameraTime.xyz+(EyeAxis.w>.5 ? offset-ray*dot(offset,ray) : 0);
}

float4 PSCloudLayer(SkyVertex input) : SV_TARGET
{
    float3 ray=EyeAxis.w>.5 ? -EyeAxis.xyz : normalize(input.Ray);
    float jitter=frac(52.982*frac(dot(input.Position.xy,float2(.06711056,.00583715))));
    return marchClouds(skyRayOrigin(input.Ray,ray),ray,1e20,false,jitter);
}

float3 cloudReflection(float3 color,float3 p,float3 ray)
{
    [branch] if (AirProfile.w==0) return color;
    float4 cloud=0;
    [branch] if (CloudProfile.x>0 && CloudProfile.y>0)
        cloud=marchClouds(p,ray,1e20,true,.5);
    return scatterAir(color,cloud,p,ray,1e20,1);
}

float3 cloudsToSurface(float3 color,float3 p,float3 v,float2 pixel,float weight)
{
    [branch] if (AirProfile.w==0) return color;
    float range=dot(CameraTime.xyz-p,v);
    float3 origin=EyeAxis.w>.5 ? p+v*range : CameraTime.xyz;
    // The main pass already scatters light between the eye and the water.
    // The reflected segment starts at the plane, not at the virtual eye.
    if (WaterMirror.y<0 && origin.y<WaterMirror.x)
    {
        range*=saturate((p.y-WaterMirror.x)/max(1e-6,p.y-origin.y));
        origin=p+v*range;
    }
    float top=AirProfile.z*(1+CloudLighting.x);
    float4 cloud=0;
    [branch] if (CloudProfile.x>0 && CloudProfile.y>0 &&
        max(p.y,origin.y)>AirProfile.z && min(p.y,origin.y)<top)
    {
        // Inside the layer we need the exact depth of this surface. A mirrored
        // view also needs its own ray, independent of the main camera's buffer.
        [branch] if (WaterMirror.y>=0 && (p.y<=AirProfile.z || p.y>=top))
            cloud=CloudLayer.SampleLevel(PostSampler,pixel*WaterMirror.zw,0);
        else cloud=marchClouds(origin,-v,range,WaterMirror.y<0,.5);
    }
    return scatterAir(color,cloud,origin,-v,range,weight);
}
