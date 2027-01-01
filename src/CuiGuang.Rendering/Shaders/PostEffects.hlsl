cbuffer PostSettings : register(b8)
{
    float4 PostMeter;    // min EV, max EV, adaptation fraction, automatic weight
    float4 PostFilter;   // linear tint, display LUT strength
    float4 PostGlow;     // bloom tint, linear threshold
    float4 PostControls; // scatter, FXAA, sharpness, temporal history weight
    float4 PostScreen;   // inverse viewport, manual exposure, previous meter valid
    row_major float4x4 PostReprojection;
    float4 PostPreviousLook; // lower LUT weight, velocity samples, motion jitter correction.xy
    float4 PostLensFX, PostShadowsTint, PostMidtonesTint, PostHighlightsTint;
    row_major float4x4 PostCameraMotion;
    float4 PostShutter; // sample pairs, distance between samples as a fraction of shutter
};
Texture2D<float> PostExposure : register(t30);
Texture2D<float4> Source : register(t31);
Texture2D<float4> Previous : register(t32);
Texture2D<float4> RigidVelocity : register(t37);
Texture2DMS<float4,4> RigidVelocityMS : register(t38);
Texture2D<float> Depth : register(t3);
SamplerState ClampSampler : register(s2);

float luminance(float3 c) { return dot(c,float3(.2126,.7152,.0722)); }
float3 readTap(float2 uv) { return Source.SampleLevel(ClampSampler,uv,0).rgb; }

float4 rigidMotion(int2 pixel, float z)
{
    float4 motion = 0;
    [branch] if (PostPreviousLook.y > 1) motion = RigidVelocityMS.Load(pixel,0);
    else if (PostPreviousLook.y > 0) motion = RigidVelocity.Load(int3(pixel,0));
    // The post depth can include a crest in front of an opaque mesh.
    if (abs(motion.w-(1-z)) > max(1e-5,.025*motion.w)) return 0;
    return motion;
}

float PSMeter(float4 p : SV_POSITION) : SV_TARGET
{
    // A single pixel meters the geometric mean, with bounded highlight and
    // shadow contributions. Keep history in stops for symmetric adaptation.
    float logMean = 0;
    [loop] for(int i=0;i<256;i++)
    {
        float2 uv = (float2(i%16,i/16)+.5)/16;
        logMean += clamp(log2(max(1e-5,luminance(readTap(uv)))),-10,6);
    }
    float ev = clamp(log2(.18)-logMean/256,PostMeter.x,PostMeter.y);
    if(PostScreen.w > .5) ev = lerp(Previous.Load(int3(0,0,0)).x,ev,PostMeter.z);
    return clamp(ev,PostMeter.x,PostMeter.y);
}

// Repeated bilinear resampling softens brickwork and foliage even with a still
// camera. Reconstruct the history with a separable Catmull-Rom kernel, combining
// its two positive central weights into a single bilinear tap per axis.
float3 historyColor(float2 uv)
{
    float2 pos=uv/PostScreen.xy;
    float2 center=floor(pos-.5)+.5;
    float2 t=pos-center, t2=t*t, t3=t2*t;
    float2 left=t2-.5*(t+t3);
    float2 right=.5*(t3-t2);
    float2 second=.5*t+2*t2-1.5*t3;
    float2 main=1-left-right;
    float2 a=(center-1)*PostScreen.xy;
    float2 b=(center+second/main)*PostScreen.xy;
    float2 c=(center+2)*PostScreen.xy;
    float3 x=float3(a.x,b.x,c.x), y=float3(a.y,b.y,c.y);
    float3 wx=float3(left.x,main.x,right.x), wy=float3(left.y,main.y,right.y);
    float3 sum=0;
    [unroll] for(int i=0;i<3;i++)
    [unroll] for(int j=0;j<3;j++)
        sum+=Previous.SampleLevel(ClampSampler,float2(x[i],y[j]),0).rgb*(wx[i]*wy[j]);
    return sum;
}

float4 PSTemporal(float4 p : SV_POSITION) : SV_TARGET
{
    float2 uv = p.xy * PostScreen.xy;
    float3 color = readTap(uv);
    float z = Depth.Load(int3(p.xy,0));
    // Scene depth is retained with history to reject disocclusions.
    float4 current = float4(color,1-z);
    if (PostControls.w <= 0 || z >= 1) return current;
    float4 motion = rigidMotion(int2(p.xy),z);
    float2 priorUV;
    float expected;
    if (motion.w > 0)
    {
        if (motion.z < 0) return current;
        priorUV = uv+motion.xy;
        expected = motion.z;
    }
    else
    {
        float4 q = mul(float4(uv*float2(2,-2)+float2(-1,1),z,1),PostReprojection);
        if(q.w <= 0 || q.z < 0 || q.z > q.w) return current;
        priorUV = q.xy/q.w * float2(.5,-.5)+.5;
        expected = 1-q.z/q.w;
    }
    if(any(priorUV < 0) || any(priorUV > 1)) return current;
    float4 prior = Previous.SampleLevel(ClampSampler,priorUV,0);
    if (abs(prior.w-expected) > max(expected*.035,1e-5)) return current;
    float3 lo = color, hi = color;
    [unroll] for(int i=-1;i<=1;i++)
    [unroll] for(int j=-1;j<=1;j++)
    {
        float3 v = readTap(uv+float2(i,j)*PostScreen.xy);
        lo = min(lo,v);
        hi = max(hi,v);
    }
    float3 history = clamp(historyColor(priorUV),lo,hi);
    float change = abs(luminance(history-color))/(.05+luminance(history+color));
    float confidence = .80 * (1-smoothstep(.10,.65,change));
    return float4(lerp(color,history,confidence*PostControls.w),1-z);
}

float3 downsample(float2 pixel)
{
    uint w,h;
    Source.GetDimensions(w,h);
    float2 uv = pixel/ceil(float2(w,h)*.5);
    float2 d = .72/float2(w,h);
    return readTap(uv)*.5 + .125*(readTap(uv+d)+readTap(uv-d)+readTap(uv+float2(d.x,-d.y))+readTap(uv+float2(-d.x,d.y)));
}

float4 PSBloom(float4 p : SV_POSITION) : SV_TARGET
{
    // Integrate each source pixel once before thresholding. Integer loads
    // avoid sub-texel drift and keep single-pixel emitters equally bright
    // anywhere within the 2x2 footprint, including odd-sized viewports.
    uint w,h;
    Source.GetDimensions(w,h);
    int2 at=int2(p.xy)*2;
    int2 end=min(at+1,int2(w,h)-1);
    float3 c = max(0,.25*(Source.Load(int3(at,0)).rgb+Source.Load(int3(end,0)).rgb+
        Source.Load(int3(at.x,end.y,0)).rgb+Source.Load(int3(end.x,at.y,0)).rgb));
    float exposure = PostScreen.z;
    if (PostMeter.w > 0) exposure *= exp2(PostExposure.Load(int3(0,0,0))*PostMeter.w);
    float peak = max(c.r,max(c.g,c.b))*exposure;
    float mask = smoothstep(PostGlow.w*.65,PostGlow.w*1.35+.001,peak);
    return float4(c*mask*min(1,16/max(peak,.001)),1);
}

float4 PSReduce(float4 p : SV_POSITION) : SV_TARGET { return float4(downsample(p.xy),1); }

float4 PSUpsample(float4 p : SV_POSITION) : SV_TARGET
{
    uint w,h;
    Source.GetDimensions(w,h);
    float2 uv = p.xy/float2(w,h);
    Previous.GetDimensions(w,h);
    float2 d = .5/float2(w,h);
    float2 b = float2(d.x,-d.y);
    float3 wide = (Previous.SampleLevel(ClampSampler,uv+d,0).rgb+
                   Previous.SampleLevel(ClampSampler,uv-d,0).rgb+
                   Previous.SampleLevel(ClampSampler,uv+b,0).rgb+
                   Previous.SampleLevel(ClampSampler,uv-b,0).rgb)*.25;
    return float4(lerp(readTap(uv),wide,PostControls.x),1);
}

float3 motionBlur(float3 center, float2 uv, float z)
{
    float4 motion = rigidMotion(int2(uv/PostScreen.xy),z);
    float2 delta;
    if (motion.w > 0)
    {
        if (motion.z < 0) return center;
        delta = motion.xy+PostPreviousLook.zw;
    }
    else
    {
        float4 q = mul(float4(uv*float2(2,-2)+float2(-1,1),z,1),PostCameraMotion);
        if (q.w <= 0 || q.z < 0) return center;
        delta = q.xy/q.w * float2(.5,-.5)+.5-uv;
    }
    delta *= PostLensFX.x;
    float pixels = length(delta/PostScreen.xy);
    if (pixels < .5) return center;
    // A symmetric shutter avoids a drifting silhouette. The depth gate keeps
    // the background out of a foreground object's trail.
    delta *= min(1,24/pixels);
    float3 sum = center;
    float total = 1;
    float tolerance = max(.00001,abs(1-z)*.08);
    // Fewer samples on faster profiles, with the same endpoints and depth gate.
    int pairs = (int)PostShutter.x;
    [loop] for (int k=-pairs;k<=pairs;k++)
    {
        if (k == 0) continue;
        float2 tap = uv+delta*(k*PostShutter.y);
        if(any(tap<0) || any(tap>1)) continue;
        float sampleDepth = Depth.Load(int3(min(tap,1-PostScreen.xy*.5)/PostScreen.xy,0));
        float4 color = Source.SampleLevel(ClampSampler,tap,0);
        float weight = saturate(1-abs(z-sampleDepth)/tolerance)*color.a;
        sum += color.rgb*weight;
        total += weight;
    }
    return sum/total;
}

float3 edgeFilter(float4 center, float2 uv, float2 stepUV)
{
    float3 c = center.rgb;
    float3 n = readTap(uv-float2(0,stepUV.y)), s = readTap(uv+float2(0,stepUV.y));
    float3 e = readTap(uv+float2(stepUV.x,0)), w = readTap(uv-float2(stepUV.x,0));
    float3 lo = min(center.rgb,min(min(n,s),min(e,w)));
    float3 hi = max(center.rgb,max(max(n,s),max(e,w)));
    if (PostControls.y > 0 && luminance(hi-lo) > max(.025,luminance(hi)*.1))
    {
        float nw = luminance(readTap(uv-stepUV)), se = luminance(readTap(uv+stepUV));
        float ne = luminance(readTap(uv+float2(stepUV.x,-stepUV.y)));
        float sw = luminance(readTap(uv+float2(-stepUV.x,stepUV.y)));
        float2 dir = float2(sw+se-nw-ne,nw+sw-ne-se);
        float reduce = max((nw+ne+sw+se)*.03125,.0078125);
        dir = clamp(dir/(min(abs(dir.x),abs(dir.y))+reduce),-8,8)*stepUV;
        float3 a = .5*(readTap(uv-dir/6)+readTap(uv+dir/6));
        float3 b = a*.5+.25*(readTap(uv-dir*.5)+readTap(uv+dir*.5));
        c = lerp(c,luminance(b)<luminance(lo) || luminance(b)>luminance(hi) ? a : b,PostControls.y);
    }
    return clamp(c + (center.rgb-(n+s+e+w)*.25)*PostControls.z,lo,hi);
}

float4 PSFinish(float4 p : SV_POSITION) : SV_TARGET
{
    float2 stepUV = PostScreen.xy, uv = p.xy*stepUV;
    float4 center = Source.Load(int3(p.xy,0));
    if (center.a <= 0) return center;
    float3 c = center.rgb;
    [branch] if (center.a >= .999 && (PostControls.y > 0 || PostControls.z > 0))
        c = edgeFilter(center,uv,stepUV);
    [branch] if (PostLensFX.x > 0 && center.a >= .999)
        c = motionBlur(c,uv,Depth.Load(int3(p.xy,0)));
    [branch] if (PostLensFX.z > 0 && center.a >= .999)
    {
        float2 radial = uv*2-1;
        float2 shift = radial*dot(radial,radial)*stepUV*(PostLensFX.z*1.5);
        float4 red = Source.SampleLevel(ClampSampler,uv+shift,0);
        float4 blue = Source.SampleLevel(ClampSampler,uv-shift,0);
        c.rb += float2(red.r-center.r,blue.b-center.b)*float2(red.a,blue.a);
    }
    float luma = saturate(luminance(c));
    float shadows = 1-smoothstep(.12,.52,luma);
    float highlights = smoothstep(.52,.9,luma);
    c *= PostShadowsTint.rgb*shadows + PostHighlightsTint.rgb*highlights +
         PostMidtonesTint.rgb*(1-shadows-highlights);
    [branch] if (PostLensFX.y > 0)
    {
        float2 seed = p.xy+float2(4.67,5.23)*PostLensFX.w;
        float noise = frac(52.982*frac(dot(seed,float2(.06711056,.00583715))))-.5;
        c += noise*.12*PostLensFX.y*(4*luma*(1-luma));
    }
    return float4(c,center.a);
}
