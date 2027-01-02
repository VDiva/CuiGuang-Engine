// Clear coastal water, sharing the displaced ocean grid and its depth prepass.
Texture2D<float2> SeaRipples : register(t47);
Texture2D<float4> SeaFlow : register(t48);
Texture2D<float> SeaFocusMap : register(t49);
Texture2D<float4> SeaSlopes : register(t90);
Texture2D<float4> SeaCoordinates : register(t91);
Texture2D<float4> FoamPattern : register(t92);

// Filter a phase before blending it with its staggered neighbour. Blending
// the coordinates instead would slide and stretch the bubbles at each reset.
float foamCoverage(float2 plane, float2 dx, float2 dy, float density, float fresh)
{
    float2 uv = plane*.215;
    float4 patch = FoamPattern.SampleGrad(BaseColorSampler,uv,.215*dx,.215*dy);
    float4 pores = FoamPattern.SampleGrad(BaseColorSampler,uv.yx*1.83+.31,.394*dx.yx,.394*dy.yx);
    float clumps = patch.r*.38+pores.r*.37+patch.b*.25;
    float openWater = smoothstep(.11,.78,patch.g+.45*pores.g);
    float froth = smoothstep(.60,.98,clumps+density*.49);
    float beads = smoothstep(.15,.78,patch.b*.78+patch.a+.45*pores.b);
    float sheet = froth*(1-.92*openWater)*(.1+.54*beads+.56*pores.a);
    float flecks = beads*beads*smoothstep(.17,.71,clumps+.35*density);
    return saturate((sheet+.67*flecks)*(.79+.51*fresh));
}

float3 seaPosition(float2 uv,float z)
{
    float4 q = mul(float4(uv*float2(2,-2)+float2(-1,1),z,1),InverseViewProjection);
    return q.xyz/max(q.w,1e-7);
}

float4 seaCurrent(float2 uv)
{
    float4 c = SeaFlow.SampleLevel(PostSampler,uv,0);
    return c.a < 0 ? 0 : c;
}

SceneOutput PSClearSea(Surface i)
{
    float3 p = i.WorldPos;
    float seconds = CameraTime.w;
    float2 screen = i.Position.xy*WaterMirror.zw;
    float3 eye = EyeAxis.w > .5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float dist = length(CameraTime.xyz-p);
    float2 texel = fwidth(p.xz);
    float span = length(texel);
    float resolved = 1-smoothstep(.06,.56,span);
    float2 uv = p.xz-float2(.028,Grain.x)*seconds;
    float2 grad = seaSlope(uv,seconds,span);
    float4 flow = 0;
    float2 disturbance = 0;
    float waveEdge = 0, compression = 0;
    float4 hit = 0;
    [branch] if (SeaDomain.z > 0)
    {
        float2 f = (p.xz-SeaDomain.xy)*SeaDomain.z+.5;
        float2 dx = float2(SeaDomain.w,0);
        float weight = 1-smoothstep(.40,.496,max(abs(f.x-.5),abs(f.y-.5)));
        flow = seaCurrent(f)*weight;
        float2 slope = float2(seaCurrent(f-dx).z-seaCurrent(f+dx).z,
                              seaCurrent(f-dx.yx).z-seaCurrent(f+dx.yx).z);
        float2 dh = float2(SeaRipples.SampleLevel(PostSampler,f-dx,0).x-SeaRipples.SampleLevel(PostSampler,f+dx,0).x,
                           SeaRipples.SampleLevel(PostSampler,f-dx.yx,0).x-SeaRipples.SampleLevel(PostSampler,f+dx.yx,0).x);
        float2 wave = dh*(.5*weight*SeaDomain.z/SeaDomain.w);
        disturbance += wave + .11*weight*slope+.015*flow.xy;
        waveEdge = saturate(length(wave)*7.5);
        compression = clamp(SeaRipples.SampleLevel(PostSampler,f,0).y*weight,-1,1);
    }
    [branch] if (Contact.w > 0)
    {
        hit = contactAt(p.xz);
        float2 d = float2(Contact.z,0);
        float2 n = float2(contactAt(p.xz-d).x-contactAt(p.xz+d).x,
                          contactAt(p.xz-d.yx).x-contactAt(p.xz+d.yx).x);
        disturbance += n*(.42*Contact.w/Contact.z);
    }
    float agitation = saturate(flow.z*.32+flow.w*.68+hit.y*Contact.w);
    float3 noiseUV = float3((uv-flow.xy*.043+grad*.22)*float2(.41,.94), seconds*.124);
    float2 chop = CloudNoise.Sample(BaseColorSampler,noiseUV)-.5;
    float2 fine = CloudNoise.Sample(BaseColorSampler,noiseUV*2.9+.16*chop.xyx)-.5;
    float2 shortWind = CloudNoise.Sample(BaseColorSampler,float3(uv*float2(2.31,4.3)+.42*chop,seconds*.28))-.5;
    float2 slope = -grad*.88 + (chop*.25+fine*.28+shortWind*.21)*resolved;
    float2 ripple = CloudNoise.Sample(BaseColorSampler,float3(uv*float2(.103,.317),seconds*.055)).xy-.5;
    slope += ripple*float2(.095,.224)*(1-smoothstep(.35,1.58,span));
    // Keep coherent long, wind-aligned bands beyond the grid's geometric
    // wave cutoff. Mip the distant normal field, rather than flattening it.
    float2 axis = Swell.z>0 ? Swell.xy : float2(0,1);
    float2 crossWind = float2(axis.y,-axis.x);
    float2 lane = float2(dot(p.xz,crossWind),dot(p.xz,axis)-seconds*1.05);
    float2 windUV = lane + float2(0,seconds*1.05);
    float2 low = SeaSlopes.Sample(BaseColorSampler,windUV/13+float2(.017,-.104)*seconds).xy-.502;
    float2 mid = SeaSlopes.Sample(BaseColorSampler,windUV/3.7+float2(-.034,-.176)*seconds).zw-.502;
    float2 high = SeaSlopes.Sample(BaseColorSampler,windUV/.96+float2(.095,-.31)*seconds).xy-.502;
    float2 capillary = low*.61+mid*.86+high*.67;
    float2 broad = CloudNoise.Sample(BaseColorSampler,float3(lane*float2(.163,.112),seconds*.044))-.5;
    float2 caps = CloudNoise.Sample(BaseColorSampler,float3(lane*float2(.56,.58)+broad*.19,seconds*.103))-.5;
    float seaRange = smoothstep(.025,.23,span);
    slope += (axis*(broad.x*.31+caps.y*.47)+crossWind*(broad.y*.3+caps.x*.28))*seaRange;
    float2 cap = (axis*capillary.y+crossWind*capillary.x)*Grain.y;
    slope = slope*Grain.y*(.65+agitation*1.25)+cap*(.89+agitation);
    slope += disturbance*rsqrt(1+dot(disturbance,disturbance)*12);
    float3 n = normalize(i.Normal+float3(slope.x,0,slope.y));
    float3 reflected = reflect(-eye,n);
    float facing = saturate(dot(n,eye));
    float sun = max(0,SunIntensity.w);

    // Reconstruct both ends of the water column. Reject displaced colour reads
    // whose footprint overlaps an above-water silhouette.
    float raw = PostDepth.Load(int3(i.Position.xy,0));
    float gap = max(.0,waterColumn(screen,raw,p.y));
    // Resolve short capillary waves in reflection, but transmit the bottom
    // through the smoother geometric normal. This limits temporal smearing.
    float2 bend = i.Normal.xz+(.17*chop-grad*.59)*Grain.y+disturbance*.8+cap*.22;
    float2 warp = mul(float4(bend.x,0,bend.y,0),ViewProjection).xy*float2(-.5,.5);
    float2 shifted = saturate(screen+warp*min(.087,(.24+.52*agitation+.28*waveEdge)*gap/max(1,dist)));
    float4 taps = PostDepth.GatherRed(PostSampler,shifted);
    float nearest = min(min(taps.x,taps.y),min(taps.z,taps.w));
    float2 bedUV = waterColumn(shifted,nearest,p.y) > .001 ? shifted : screen;
    float bedZ = PostDepth.SampleLevel(PostSampler,bedUV,0);
    float3 bed = seaPosition(bedUV,bedZ);
    float3 sand = PostColor.SampleLevel(PostSampler,bedUV,0).rgb;
    float h = bedZ >= .999999 ? 90 : clamp(p.y-bed.y,0,90);
    float path = h/max(.135,eye.y);
    float nearBed = 1-smoothstep(1.9,4.1,h);
    float vis = visibility(lerp(p,bed+float3(0,.035,0),nearBed),saturate(SunIntensity.y));
    float3 transmission = exp(-float3(2.58,1.12,1.04)*path/max(.01,SeaOptical.x));
    float3 sunRay = refract(-SunIntensity.xyz,float3(0,1,0),.7502);
    float2 foot = bed.xz-sunRay.xz*h/max(.42,-sunRay.y);
    float focus = SeaFocusMap.SampleBias(BaseColorSampler,foot/8,-.36);
    float rays = (smoothstep(1,3.25,focus)*2.22-.17)*SeaOptical.y*vis*saturate(sun*.8)*saturate(SunIntensity.y*3);
    rays *= smoothstep(.07,.55,h)*exp(-.17*h);
    sand *= max(.36,1+rays*float3(.7,1,1.05));
    float3 deep = float3(.007,.079,.135)+i.Color.rgb*float3(.03,.083,.113);
    float3 shelf = float3(.001,.197,.17)+i.Color.rgb*.12;
    float3 scatter = lerp(shelf,deep,1-exp(-.093*path));
    float ridge = saturate(.5+.48*(p.y-Transmission.x)/max(.01,Swell.z));
    scatter *= (.23*Sky.w+.53*sun*vis)*(.84+.46*ridge*ridge);
    float lens = saturate(1.8*compression + .34*waveEdge);
    sand += sand*float3(.78,1,.92)*lens*vis*SeaOptical.y*saturate(h*3);
    float3 water = lerp(scatter,sand,transmission);
    water += float3(.004,.016,.031)*(1-nearBed)*(.52+.48*vis)*Sky.z;

    // Fresnel reflection plus local planar reflections of above-water geometry.
    float skyMix = pow(1-saturate(reflected.y),3);
    float3 sky = lerp(float3(.048,.204,.44),float3(.34,.57,.84),skyMix)*Sky.z;
    if (Background.w>.5) sky=Background.rgb;
    else if (SceneFlags.x>0) sky=environment(reflected,.10)*Sky.z;
    else if (Daylight.x>.5) sky=openSky(reflected);
    else sky=weatherSky(sky,reflected);
    float4 mirror = 0;
    if (WaterMirror.y > 0 && abs(Transmission.x-WaterMirror.x)<.4)
    {
        float4 turn = mul(float4(reflected-float3(-eye.x,eye.y,-eye.z),0),ViewProjection);
        float2 delta = (turn.xy - (screen*float2(2,-2)+float2(-1,1))*turn.w)*float2(.060,-.057);
        mirror = FlowReflection.SampleLevel(PostSampler,screen+delta*rsqrt(1+dot(delta,delta)*92),0);
    }
    float3 mirrorLight = sky*(1-mirror.a)+mirror.rgb;
    float fresnel = .022+.978*pow5(1-facing);
    float blocked = lerp(smoothstep(-.25,.11,reflected.y),.69,smoothstep(.08,.72,span));
    float rolloff = smoothstep(.66,.94,fresnel);
    fresnel = lerp(fresnel,.72,rolloff*.69);
    float reflectance = (fresnel*(.12+.88*blocked)+.17*mirror.a)*Transmission.w;
    float3 color = lerp(water,mirrorLight,saturate(reflectance));
    // Shallow submerged surfaces tint the underside of the capillary waves.
    float nearSurface = saturate(1-h*2.9)*saturate(1-gap*1.3);
    color = lerp(color,scatter,saturate(.76*nearSurface*(.67+chop.x+.61*waveEdge)+.36*agitation));
    color += float3(.015,.046,.068)*agitation*(.31+waveEdge);
    float spec = saturate(dot(SunIntensity.xyz,reflected));
    color += (pow(spec,125)*.125+pow(spec,1050)*1.56)*vis*SunColor.rgb*sun;
    float rim = saturate(.43 - 3*dot(n.xz,axis));
    color += float3(.007,.034,.040)*resolved*rim*rim*rim*Sky.z;
    // Scattering off rough, sun-facing wavelets, including the skirts of a wake.
    float peak = saturate(.20 + dot(n.xz,SunIntensity.xz)*3.5 + .26*waveEdge);
    float skin = saturate(.62+fine.x*1.2+chop.y);
    color += float3(.046,.068,.078)*peak*peak*peak*skin*(.12+.52*sun*vis)*resolved;

    // Only the transported air fraction, contact tank and breaking crests
    // produce white water. Dye alone cannot leave a painted trail.
    float shoal = smoothstep(.17,.45,gap)*(1-smoothstep(.48,.68,gap));
    float2 dx = ddx(p.xz), dy = ddy(p.xz);
    float crest = smoothstep(.21,.76,i.Compression+.12*chop.x)*RenderFlags.w;
    float fresh = saturate(.53*length(flow.xy)+.31*waveEdge+max(0,compression));
    float contact = (1-smoothstep(.015,.085,gap))*smoothstep(.06,.58,flow.w);
    float air = saturate(max(flow.w,hit.y*Contact.w)+crest*(1+.54*shoal)+.48*contact);
    float density = smoothstep(.095,.79,air);
    [branch] if (density>.001 && Grain.z>0 && resolved>0)
    {
        float2 f = (p.xz-SeaDomain.xy)*SeaDomain.z+.5;
        float4 offset = 0;
        if (SeaOptical.w>0 && all(f>0) && all(f<1))
            offset = SeaCoordinates.SampleLevel(PostSampler,f,0);
        float2 base = p.xz - hit.zw*.04 + .026*chop + .009*fine;
        float a = foamCoverage(base+.62*offset.xy,dx,dy,density,fresh);
        float b = foamCoverage(base+.62*offset.zw,dx,dy,density,fresh);
        float patch = lerp(b,a,SeaOptical.z);
        float mass = density*(.51+.49*fresh);
        // Short-lived flecks at the edge have had less time to stretch.
        float4 beadsA = FoamPattern.SampleGrad(BaseColorSampler,(base+.19*offset.xy)*.168,.168*dx,.168*dy);
        float4 beadsB = FoamPattern.SampleGrad(BaseColorSampler,(base+.19*offset.zw)*.168,.168*dx,.168*dy);
        float4 beads = lerp(beadsB,beadsA,SeaOptical.z);
        float scatterBubbles = smoothstep(.28,.73,beads.b+.56*beads.a);
        float flakes = patch*(.27+.79*scatterBubbles+.48*beads.r)+.28*scatterBubbles;
        float coverage = saturate(Grain.z*mass*(.057+2.04*flakes+contact*(.12+.29*scatterBubbles)))*resolved;
        float3 white = float3(.74,.86,.88)*(.28*Sky.z+.28*sun*vis);
        color = lerp(color,white,coverage);
    }
    float2 micro = shortWind + .42*fine;
    float glitter = saturate(.19+(.42-facing)*.29+.38*waveEdge + .48*agitation + .12*shoal
                             + .98*micro.x + .52*micro.y+.64*chop.y);
    float visibilityRange = (1-smoothstep(.12,.52,span));
    float facets = saturate(.28 + 1.3*dot(cap,SunIntensity.xz)+high.y*1.34+glitter*.37);
    color += (.33+.67*vis)*sun*pow(facets,5)*float3(.069,.109,.148)*visibilityRange*Grain.y;
    // Long-period normals retain highlight breakup at grazing angles where the
    // capillary spectrum is smaller than a pixel. Keep the haze band smooth.
    float2 swell = SeaSlopes.Sample(BaseColorSampler,lane*float2(.048,.072)).zw-.502;
    float lights = saturate(.24+1.53*swell.y+1.68*low.x+.62*mid.y);
    float rangeWeight = smoothstep(5,18,dist)*(1-smoothstep(42,126,dist));
    color += rangeWeight*Grain.y*sun*lights*lights*lights*float3(.061,.099,.135);
    color *= 1+.33*(high.x+mid.y*.47)*Grain.y;
    color += float3(.008,.024,.052)*skyMix*(.46+.47*dot(-eye.xz,SunIntensity.xz))*(1-saturate(eye.y))*smoothstep(8,29,dist)*Sky.z;
    color = lerp(color,sky,.51*smoothstep(37,395,dist));
    SceneOutput o;
    o.Color = float4(max(0,color),i.Color.a);
    o.Mask = float4(ObjectFlags.x,0,0,0);
    return o;
}
