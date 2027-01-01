// Photography profile. All positions and scattering distances are in world metres.
Texture2D<float4> PlanarMirror : register(t8);

float3 stillFilm(float3 c)
{
    // Smooth filmic shoulder; blend highlights towards neutral by peak intensity.
    c = max(0,c);
    float peak = max(c.r,max(c.g,c.b));
    c = lerp(c,peak.xxx,.11*smoothstep(1.5,8,peak));
    c = c * (1.83*c + .13) / (c * (1.84*c + .80) + .119);
    return max(0,1.055*pow(saturate(c),.416667)-.055);
}

float3 photoSky(float3 r)
{
    float3 c = sunset(r);
    float3 sun = SunIntensity.xyz;
    float d = length(r-sun);
    float aa = max(.00035, fwidth(d));
    float h = saturate(r.y);
#ifdef CG_MOON
    // Preserve the mountain silhouettes; separate moonlight from the horizon band.
    float lum = dot(c,float3(.25,.61,.14));
    float3 sky = lerp(float3(.015,.042,.112),float3(.276,.46,.58),exp2(-5.5*h));
    float3 finalSky = sky * (.2 + .83*smoothstep(.29,.98,lum));
    [branch] if (AirProfile.w==0)
    {
        float2 st = r.xz/max(.20,h+.2)*float2(1.88,4.45);
        float wisps = fbm(st + .67*noise(st*1.54));
        float weather = smoothstep(.31,.77,wisps);
        float cloudBand = smoothstep(.04,.205,h);
        finalSky = lerp(finalSky,finalSky*float3(.81,.84,.96) + float3(.17,.095,.11)*weather,cloudBand);
    }
    finalSky += float3(.39,.47,.516)*exp2(-d*8.7);
    finalSky += float3(.16,.14,.103)*exp2(-d*36);
    finalSky = lerp(finalSky,float3(.106,.22,.307)+.105*exp2(-d*4),1-smoothstep(-.05,.007,r.y));
    float2 stars = r.xy*255;
    float seed = hash(floor(stars));
    float shine = smoothstep(.977,1,seed) * (1-smoothstep(.0,.19,length(frac(stars)-.5)));
    finalSky += float3(.72,.82,1)*shine*smoothstep(.09,.34,h);
    float moon = 1-smoothstep(.029-aa,.029+aa,d);
    float maria = fbm(r.xy*113+2);
    return lerp(finalSky,float3(1,.965,.825)*(.9+.22*maria),moon);
#else
    c = lerp(c,float3(.095,.245,.352),smoothstep(.2,.84,h)*.35);
    c = lerp(c,c*float3(.93,.86,.905),smoothstep(.09,.72,d));
    float3 gild = float3(1,.57,.24);
    c *= 1-.19*exp2(-3.2*d)*float3(.14,.68,1.25);
    c += (1-c)*gild*exp2(-8*d)*.48;
    c = lerp(c,float3(1,.989,.818),1-smoothstep(.033-aa,.033+aa,d));
    c *= lerp(float3(.78,.89,1),float3(1.07,1.008,.939),saturate(dot(c,float3(.31,.55,.14))));
    return saturate(c);
#endif
}

float3 stillWater(float3 p,float3 v,float vis)
{
    float2 xz = p.xz;
    float2 fp = fwidth(xz);
    float amp = 1 - smoothstep(.06,.45,length(fp));
    float t = CameraTime.w*.125;
    float broad = fbm(xz*float2(2.2,5.4)+float2(t,0))-.5;
    float fine = noise(xz*float2(5.7,29.4)-float2(t,t)*1.2)-.5;
    float grain = noise(xz*float2(38,118)+broad)-.5;
    float2 waves = float2(.028*(noise(xz*4+.14)-.5)+.007*fine, broad*.13+fine*.037*amp + .019*grain*amp);
    float3 n = normalize(float3(waves.x,1,waves.y));
    float3 r = reflect(-v,n);
    float4 clip = mul(float4(p,1),ViewProjection);
    float2 uv = clip.xy/clip.w * float2(.5,-.5)+.5;
    float depth = distance(p,CameraTime.xyz);
    float2 ripple = waves * float2(.61,.54) * smoothstep(0,4,depth);
    float fres = .07+.93*pow(1-saturate(dot(n,v)),3.5);
    uint w, h;
    PlanarMirror.GetDimensions(w,h);
    float3 reflected = w > 0 ? PlanarMirror.SampleLevel(BaseColorSampler,clamp(uv+ripple,.002,.998),.65+1.15*abs(fine)).rgb : fromSRGB(float3(.32,.56,.61));
    float alignment = length(r - SunIntensity.xyz);
    float spark = exp2(-alignment*78) * (1 + amp*.62*grain);
#ifdef CG_MOON
    float3 deep = float3(.002,.021,.045);
    float3 shine = float3(.4,.65,1);
#else
    float3 deep = float3(.006,.151,.183);
    float3 shine = float3(1,.512,.12);
#endif
    float3 color = lerp(deep*(1+1.7*broad+.29*fine),reflected*.84,.22+.66*fres);
    return max(0,color * (.74+vis*.26) + shine * (spark*10+.12*exp2(-alignment*11))*vis);
}

// A derivative-based height field avoids UV seams on the individual paving stones.
void stillSurface(float3 p, float kind, inout float3 n, float3 v, inout float3 base, inout float rough)
{
    float3 dx = ddx(p), dy = ddy(p);
    float2 uv = p.xz + p.y*float2(.427,.81);
    float veins = fbm(uv*4.6+noise(uv*17)*.23);
    float pores = noise(uv*91);
    float patches = fbm(uv*1.53+7.2);
    float damp = smoothstep(.345,.565,patches*.68+.24*veins+.08*pores)*smoothstep(.5,.98,n.y);
    float band = .005*veins+.00083*pores+.00032*noise(uv*277);
    float2 grad = float2(ddx(band),ddy(band));
    float3 a = cross(dy,n), b = cross(n,dx);
    float det = dot(dx,a);
    if (kind == 2 || kind == 5)
    {
        float3 offset = (grad.x*a+grad.y*b)*sign(det)/max(abs(det),1e-10);
        float3 micro = normalize(n - offset * (.62-.45*damp));
        n = normalize(lerp(n,micro, 1-smoothstep(.012,.064,length(dx)+length(dy))));
        base *= lerp(.96,.32,damp)*(.61+.64*veins+.14*(pores-.5));
        rough = lerp(.66,.135,damp);
        if (kind == 5) rough = lerp(.45,.205,damp);
    }
    if (kind == 3)
    {
        base *= .81+.20*veins;
        rough = max(.15,rough-.11);
    }
}

void stillLighting(float3 n, float3 v, float3 p, float rough, float kind, inout float3 ambient, inout float3 sun)
{
#ifdef CG_MOON
    ambient *= float3(.55,.88,1.57);
#else
    ambient *= float3(.72,.889,1.04);
#endif
    if(kind == 2 && n.y > .65 && rough<.54)
    {
        float3 ray = reflect(-v,n);
        float r = length(ray - SunIntensity.xyz);
        float wet = 1-smoothstep(.16,.54,rough);
        ambient += wet*(float3(.17,.24,.29)*exp2(-r*3.2) + .14*sun*exp2(-r*15));
    }
}

// Integrate visibility through the sun's shadow map. Per-pixel dither decorrelates
// samples and the lens accumulation resolves the remaining noise.
float3 stillHaze(float3 color,float3 ray,float range,float2 pixel)
{
    if (Flags.y < .5) return color;
    float depth = min(range,17.5);
    float phase = saturate(dot(ray,SunIntensity.xyz));
    float amp = pow(phase,12);
    float scatter = 0;
    float stepLength = depth/40;
    float jitter = frac(52.982*frac(dot(pixel,float2(.06711056,.00583715))));
    float3 start = CameraTime.xyz + ray*stepLength*jitter;
    float3 delta = ray*stepLength;
    float3 q = mul(float4(start,1),LightViewProjection).xyz;
    float3 dq = mul(float4(delta,0),LightViewProjection).xyz;
    [loop] for (int i=0;i<40;++i)
    {
        float2 uv = q.xy*float2(.5,-.5)+.5;
        float lit = ShadowMap.SampleCmpLevelZero(ShadowSampler,uv,q.z-.00011);
        float density = exp2(-.27*max(0,start.y));
        scatter += lit*density;
        q += dq; start += delta;
    }
    float amount = scatter*stepLength;
#ifdef CG_MOON
    float3 haze = fromSRGB(float3(.245,.355,.492))*(.0027*depth+.013*amount*(.24+amp));
    haze += fromSRGB(float3(.51,.56,.69))*.12*pow(phase,180);
#else
    float3 haze = fromSRGB(float3(.32,.57,.86))*.00185*depth + fromSRGB(float3(1,.5,.134))*amount*(.007+.026*amp);
    haze += fromSRGB(float3(1,.47,.14))*.123*pow(phase,140);
#endif
    return color + haze;
}

#ifdef CG_STUDIO
// Small-scale grain and worn varnish stay in world space on the stationary kitchen.
void workshopSurface(float3 p, float kind, inout float3 n, inout float3 base, inout float rough)
{
    if(kind < 9.5) return;
    float2 wood = float2(p.x+.34*p.z, p.z-.28*p.x + p.y*1.3);
    float2 layer = float2(wood.x*.67,wood.y*14.0);
    float2 waviness = float2(0,1.1*noise(wood*.9)+.23*noise(wood*3.6));
    float g = fbm(layer+waviness);
    float flecks = noise((wood+waviness*.045)*float2(19,172));
    float2 plane = p.xz+p.y*float2(.456,.889);
    float smudge = fbm(plane*8+noise(plane*52)*.15);
    float bead = noise(plane*136);
    float bump = 0;
    if(kind==10)
    {
        float grain = fbm(layer*float2(6,8)+waviness*9.6+g*2);
        float rings = sin(g*27+smudge*.8);
        float value = .27+.55*g+.55*grain+.23*flecks+.072*rings;
        float seam = abs(frac(wood.y*.73+.34)-.5);
        float seamMask = 1-smoothstep(.0006,.0028,seam);
        value *= 1-.28*seamMask;
        base *= value*float3(1.05,.97,.89);
        rough = clamp(rough+.22*(g-.5)+.13*(grain-.5),.24,.69);
        bump = .0011*grain+.00062*flecks+.0005*g-.002*seamMask;
    }
    else if(kind==12)
    {
        float aged = smoothstep(.35,.64,smudge+.08*(bead-.5));
        base *= float3(1,.88,.76)*(.72+.36*aged+.18*(bead-.5));
        rough = clamp(rough+.12*(smudge-.4)+.12*(bead-.5),.13,.49);
        bump = .0027*smudge+.0006*bead;
    }
    else if(kind==13)
    {
        float thread = sin(plane.x*890)*sin(plane.y*843);
        base *= .84+.23*bead+.09*thread;
        bump = .00069*thread;
    }
    else if(kind==15)
    {
        base *= .93+.15*smudge+.075*(bead-.5);
        bump = .00062*bead;
    }
    else
    {
        base *= .93+.14*smudge;
        bump = .00051*smudge;
    }
    float3 dx=ddx(p),dy=ddy(p),a=cross(dy,n),b=cross(n,dx);
    float det=dot(dx,a);
    float3 grad=(ddx(bump)*a+ddy(bump)*b)*sign(det)/max(abs(det),1e-10);
    n = normalize(n - grad*(1-smoothstep(.011,.027,length(dx)+length(dy))));
}

// A compact studio light rig approximates the window, brass pendants and warm bounce cards.
float panel(float3 r, float3 axis, float2 extent, float softness)
{
    axis = normalize(axis);
    float3 u=normalize(cross(axis,float3(0,1,0)));
    float3 v=cross(u,axis);
    float z=dot(r,axis);
    float2 xy=abs(float2(dot(r,u),dot(r,v)))/max(z,.002);
    float2 t=1-smoothstep(extent-softness,extent+softness,xy);
    return t.x*t.y*saturate(10*z);
}
float3 workshopIndirect(float3 p,float3 n,float3 v,float3 diffuse,float3 f0,float rough,float metal,float vis)
{
    float3 r=reflect(-v,n);
    float upper=.5+.5*n.y;
    float3 ambient = lerp(float3(.385,.167,.09),float3(.69,.536,.437),upper);
    ambient += float3(.12,.231,.46)*saturate(dot(n,normalize(float3(-1,.41,-.11))));
    ambient += float3(.25,.129,.053)*saturate(dot(n,normalize(float3(1,.25,.42))));
    float3 reflected = lerp(float3(.37,.191,.089),float3(.78,.52,.31),saturate(.5+r.y*1.8));
    float size = .028+rough*rough*.97;
    reflected += panel(r,float3(-5.3,2.5,-4.5)-p,float2(.485,.443),size)*float3(4.2,5.9,10.8);
    reflected += panel(r,float3(-1.1,3.91,-2)-p,float2(.24,.46),size)*float3(7.7,4.31,1.62);
    reflected += panel(r,float3(3.44,2.51,1.35)-p,float2(.094,.55),size)*float3(7.3,4.7,2.35);
    reflected += panel(r,float3(-2,2.02,4.23)-p,float2(.59,.128),size)*float3(5.3,3.45,2.33);
    reflected += panel(r,float3(-.89,.42,5.32)-p,float2(.22,.23),.09+size)*float3(2.94,1.68,.69);
    float grazing=pow(1-saturate(dot(n,v)),5);
    float3 spec=lerp(f0,max(1-rough,f0),grazing);
    float3 result=ambient*diffuse+spec*reflected*(1-.81*rough);
    float3 key=normalize(float3(-.74,.47,-.86));
    float edgeLight=pow(1-saturate(dot(n,v)),2)*saturate(.43+dot(n,key));
    result += (diffuse+.27)*float3(3.7,1.65,.48)*edgeLight;
    result += metal*f0*float3(1.15,.58,.27)*exp2(-3*abs(r.y+.14));
    return result*(.64+.36*vis);
}
#endif
