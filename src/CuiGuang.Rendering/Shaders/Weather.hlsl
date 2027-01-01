// Atmosphere is evaluated in world space, for the main view and the water mirror.
float3 hazeRadiance()
{
    float3 sky = lerp(float3(.47,.565,.66),float3(.14,.204,.286),Weather.x);
    sky = lerp(sky,float3(.072,.10,.158),Weather.z);
    return sky * (.065+.935*Atmosphere.w) + float3(.115,.174,.31)*Atmosphere.y;
}

float3 weatherHaze(float3 color, float3 world)
{
    [branch] if (!any(Weather)) return color;
    float d = length(world-CameraTime.xyz);
    float density = dot(Weather,float4(.0065,.015,.004,.041));
    // A low bank of sea fog breaks up as it drifts above the roofs.
    float3 mid = (world+CameraTime.xyz)*.5;
    float low = exp2(-max(0,mid.y-2)*.09);
    float patch = .7 + .55*noise(mid.xz*.063 - CameraTime.w*Atmosphere.x*.014);
    float f = density*max(0,d-1.8)*lerp(1,.32 + .72*low*patch,Weather.w);
    color += color*float3(.16,.26,.44)*Atmosphere.y;
    return lerp(color,hazeRadiance(),1-exp2(-f));
}

float lightningPath(float y,float seed)
{
    float2 p = float2(y*17,seed);
    return (noise(p)-.5)*.071 + (noise(p*3.86)-.5)*.025 +
           (noise(p*12.4)-.5)*.012 + (noise(p*34.7)-.5)*.004;
}

float3 lightningSky(float3 ray)
{
    float seed = floor(CameraTime.w/7.7);
    // Distribute strikes by azimuth rather than anchoring them to the screen.
    float az = atan2(ray.x,-ray.z);
    float x = frac((az-seed*.81-.612)*.63661977+.5)*1.5707963-.785398;
    float y = ray.y;
    float bloom = exp2(-34*x*x-13*(y-.24)*(y-.24));
    [branch] if (abs(x) > .28 || y < -.025 || y > .67) return float3(.24,.42,.78)*bloom;
    float main = x - .19*(y-.2) - lightningPath(y,seed+3);
    float fork = .5;
    [unroll] for (int i=0; i<4; ++i)
    {
        float top = .123 + .067*i;
        float branchX = lightningPath(top,seed+3)+.19*(top-.2);
        float bend = lightningPath(y-top,seed+11+i)-lightningPath(0,seed+11+i);
        float dist = abs(x-branchX-bend*.66-(top-y)*((i%2==0)?.64:-.60));
        fork = min(fork,dist+max(0,max(y-top,top-y-.092))*.4);
    }
    float core = 6.5*exp2(-abs(main)*970) + 1.04*exp2(-fork*1260);
    float halo = 1.55*exp2(-abs(main)*94) + .23*exp2(-fork*210);
    return float3(.12,.23,.45)*bloom + (float3(.68,.83,1)*core +
           float3(.32,.52,1)*halo)*(1-smoothstep(.39,.66,y))*smoothstep(-.023,.02,y);
}

float3 weatherSky(float3 sky,float3 ray)
{
    // The atmosphere component supplies its own 3D layer. Keep precipitation,
    // mist and lightning, without painting the older flat layer behind it.
    float cover = AirProfile.w>0 ? 0 : Atmosphere.z;
    [branch] if (!any(Weather) && cover <= 0) return sky;
    float3 mist = hazeRadiance();
    float h = saturate(ray.y);
    float wet = Weather.x + Weather.y + Weather.w;
    float2 layer = ray.xz / max(.12,h+.14);
    layer.x -= CameraTime.w * Atmosphere.x*.014;
    float billow = fbm(layer*1.25+19.7);
    float cloud = fbm(layer*3.6+billow*1.7);
    float opacity = smoothstep(.30,.74,billow*.66+cloud*.34)*cover;
    float3 light = (.09+.91*Atmosphere.w)*float3(.72,.82,.97);
    float3 cloudLight = lerp(light,mist,wet)*(.61+.56*cloud);
    cloudLight *= 1-.56*Weather.z*billow;
    sky = lerp(sky,cloudLight,opacity);
    sky = lerp(sky,mist*(.42+.92*billow+.24*cloud),wet*.46);
    float horizon = exp2(-h*lerp(18,3.4,Weather.w));
    sky = lerp(sky,mist,saturate(wet*(.27*Weather.w+.88*horizon)));
    [branch] if (Atmosphere.y > .001) sky += Atmosphere.y * lightningSky(ray);
    return sky;
}

void weatherSurface(float3 p, float3 n, inout float3 base, inout float rough, inout float metal)
{
    [branch] if (Weather.y > 0)
    {
        // Snow catches the upward faces of roofs, rock shelves and sills.
        float patches = noise(p.xz*1.04+p.y*.8)*.52 + noise(p.xz*5.6)*.48;
        float coverage = smoothstep(.49,.88,n.y+(patches-.5)*.58+(Weather.y-.7)*.45)*Weather.y;
        base = lerp(base,float3(.82,.90,.99)*(.89+.14*patches),coverage);
        rough = lerp(rough,.86,coverage);
        metal *= 1-coverage;
    }
    [branch] if (Weather.x > 0)
    {
        float wet = Weather.x*(.32+.68*saturate(n.y*1.6));
        rough = lerp(rough,min(rough,.32),wet*.82);
        base *= 1-.37*wet;
    }
}

struct Drop
{
    float4 Position : SV_POSITION;
    float2 Offset : TEXCOORD0;
    float Alpha : TEXCOORD1;
};

// Stateless world-space particles. Fold a periodic volume about the eye so
// walking into a rain shower changes parallax without regenerating a mesh.
Drop VSWeather(uint id : SV_VertexID)
{
    Drop o;
    uint index = id/6, corner = id%6;
    float2 seed = float2(index%128,index/128);
    float3 rnd = float3(hash(seed+16.5),hash(seed+3.9),hash(seed+29.6));
    float size = hash(seed+81.7);
    float2 uv = float2(corner==0 || corner==3 || corner==5 ? -1 : 1,
                        corner==0 || corner==1 || corner==3 ? -1 : 1);
    bool snow = Weather.y>0;
    float t = CameraTime.w;
    float3 volume = float3(23,16,23);
    float fall = (snow?1.37:13.7)*(.7+.60*size);
    float3 velocity = float3(Atmosphere.x*(snow?.25:.83),-fall,.04);
    float3 world = rnd*volume + t*velocity;
    if (snow) world.xz += .255*sin(float2(1.8,1.4)*t+26*rnd.xz);
    float3 delta = (frac((world-CameraTime.xyz)/volume+.5)-.5)*volume;
    float distanceToEye = length(delta);
    float fade = smoothstep(.6,1.65,distanceToEye)*(1-smoothstep(8,11.5,distanceToEye));
    fade *= 1-smoothstep(6.8,8,abs(delta.y));
    float4 clipPos = mul(float4(CameraTime.xyz+delta,1),ViewProjection);
    float4 tail = mul(float4(velocity,0),ViewProjection);
    float2 stretch = (tail.xy-clipPos.xy*(tail.w/max(.01,clipPos.w)))*float2(Flags.w,1);
    float2 axis = stretch*rsqrt(max(1e-8,dot(stretch,stretch)));
    float width = max(.0024+.0013*size,1.54*clipPos.w*WaterMirror.w);
    float2 offset = snow ? uv*(.015+.032*size*size) :
        float2(-axis.y,axis.x)*(width*uv.x) + stretch*(uv.y*.0078);
    clipPos.xy += offset*float2(1/Flags.w,1);
    o.Position = clipPos;
    o.Offset = uv;
    o.Alpha = fade * (snow ? .47+.50*size : .10+.16*size);
    return o;
}

SceneOutput PSWeather(Drop d)
{
    SceneOutput o;
    float r2 = dot(d.Offset,d.Offset);
    float coverage = Weather.y>0 ? 1-smoothstep(.11,1,r2) :
        (1-abs(d.Offset.x))*(1-smoothstep(.1,1,abs(d.Offset.y)));
    float3 hue = Weather.y > 0 ? float3(1.09,1.13,1.22) : float3(.63,.76,.96);
    o.Color = float4(hue*(.13+.87*Atmosphere.w+1.4*Atmosphere.y),saturate(coverage*d.Alpha));
    o.Mask = 0;
    return o;
}
