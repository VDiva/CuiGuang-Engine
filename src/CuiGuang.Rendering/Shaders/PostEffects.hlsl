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
    float4 PostPercentile; // lower and upper quantiles, centre weight, dimming fraction
    float4 PostLocal; // local exposure strength, inverse metering dimensions
    float4 PostShutter; // sample pairs, shutter fraction, native HDRP detail, short directional AA
    float4 PostTemporal; // jitter delta in UV, accumulated weight, display resolve (1 moving, 2 still)
    float4 PostMotionBounds; // conservative pixel bounds of velocity draws
    float4 PostRasterOffset; // XY jitter in pixels, Z enables reactive transparency
    float4 PostResponse; // X current particle coverage, Y previous, Z scale change
};
Texture2D<float> PostExposure : register(t30);
Texture2D<float4> Source : register(t31);
Texture2D<float4> Previous : register(t32);
Texture2D<float4> RigidVelocity : register(t37);
Texture2DMS<float4,4> RigidVelocityMS : register(t38);
Texture2D<float> Depth : register(t3);
Texture2D<float> ParticleCoverage : register(t79);
Texture2D<float> LastCoverage : register(t80);
SamplerState ClampSampler : register(s2);

float luminance(float3 c) { return dot(c,float3(.2126,.7152,.0722)); }
float3 readTap(float2 uv) { return Source.SampleLevel(ClampSampler,uv,0).rgb; }

float4 rigidMotion(int2 pixel, float z)
{
    float4 motion = 0;
    [branch] if (PostPreviousLook.y > 1) motion = RigidVelocityMS.Load(pixel,0);
    else if (PostPreviousLook.y > 0)
    {
        [branch] if (any(pixel < PostMotionBounds.xy) || any(pixel >= PostMotionBounds.zw)) return 0;
        motion = RigidVelocity.Load(int3(pixel,0));
    }
    // Thin cloth is depth-tested but doesn't write the opaque depth. Keep
    // its signed coverage separate from the velocity of the surface behind it.
    if (motion.w<0) return motion;
    // The post depth can include a crest in front of an opaque mesh.
    if (abs(motion.w-(1-z)) > max(1e-5,.025*motion.w)) return 0;
    return motion;
}

float adaptExposure(float logMean)
{
    float ev = clamp(log2(.18)-logMean,PostMeter.x,PostMeter.y);
    if(PostScreen.w > .5)
    {
        float previous = Previous.Load(int3(0,0,0)).x;
        ev = lerp(previous,ev,ev<previous ? PostPercentile.w : PostMeter.z);
    }
    return clamp(ev,PostMeter.x,PostMeter.y);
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
    return adaptExposure(logMean/256);
}

float PSMeterHistogram(float4 p : SV_POSITION) : SV_TARGET
{
    // One invocation. Store both the weighted count and the log sum so a
    // flat field retains its exact luminance even at a histogram boundary.
    float2 bins[32];
    [unroll] for(int j=0;j<32;j++) bins[j]=0;
    float total=0;
    [loop] for(int i=0;i<256;i++)
    {
        float2 uv = (float2(i%16,i/16)+.5)/16;
        float2 off = uv*2-1;
        float weight = lerp(1,exp2(-4*dot(off,off)),PostPercentile.z);
        float value = clamp(log2(max(1e-5,luminance(readTap(uv)))),-10,6);
        int bin = min(31,(int)(2*(value+10)));
        bins[bin] += float2(weight,value*weight);
        total += weight;
    }
    float2 interval = total*PostPercentile.xy;
    float prefix = 0, kept = 0, sum = 0;
    [loop] for(int b=0;b<32;b++)
    {
        float2 data = bins[b];
        float used = max(0,min(prefix+data.x,interval.y)-max(prefix,interval.x));
        sum += data.y*(used/max(data.x,1e-6));
        kept += used;
        prefix += data.x;
    }
    return adaptExposure(sum/max(kept,1e-6));
}

float PSLocalExposure(float4 p : SV_POSITION) : SV_TARGET
{
    // One sixteenth of the input extent in each dimension, in log luminance.
    float sum = 0;
    [unroll] for(int i=0;i<16;i++)
    {
        float2 uv = (p.xy+(float2(i%4,i/4)-1.5)*.25)*PostLocal.yz;
        sum += clamp(log2(max(1e-5,luminance(readTap(uv)))),-10,6);
    }
    return sum/16;
}

// Repeated bilinear resampling softens brickwork and foliage even with a still
// camera. Reconstruct the history with a separable cubic kernel, combining
// its two positive central weights into a single bilinear tap per axis.
float3 historyColor(float2 uv, bool compact, float2 stepUV)
{
    float tension=compact ? .63 : .5;
    float2 pos=uv/stepUV;
    float2 center=floor(pos-.5)+.5;
    float2 t=pos-center, t2=t*t, t3=t2*t;
    float2 left=tension*(2*t2-t-t3);
    float2 right=tension*(t3-t2);
    float2 second=tension*t+(3-2*tension)*t2-(2-tension)*t3;
    float2 main=1-left-right;
    float2 a=(center-1)*stepUV;
    float2 b=(center+second/main)*stepUV;
    float2 c=(center+2)*stepUV;
    if (compact)
    {
        // Skip the four products of small negative lobes. Renormalize
        // the remaining five taps so a uniform wall stays uniform.
        float3 middle = Previous.SampleLevel(ClampSampler,b,0).rgb;
        float3 across = left.x*Previous.SampleLevel(ClampSampler,float2(a.x,b.y),0).rgb +
                       right.x*Previous.SampleLevel(ClampSampler,float2(c.x,b.y),0).rgb;
        float3 down = left.y*Previous.SampleLevel(ClampSampler,float2(b.x,a.y),0).rgb +
                     right.y*Previous.SampleLevel(ClampSampler,float2(b.x,c.y),0).rgb;
        return (main.y*(main.x*middle+across)+main.x*down)/(main.x+main.y-main.x*main.y);
    }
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
    float3 history = clamp(historyColor(priorUV,false,PostScreen.xy),lo,hi);
    float change = abs(luminance(history-color))/(.05+luminance(history+color));
    float confidence = .80 * (1-smoothstep(.10,.65,change));
    return float4(lerp(color,history,confidence*PostControls.w),1-z);
}

// High60 integrates the actual coverage of thin silhouettes on a fixed
// output grid. Depth follows the jittered raster, unlike resolved RGB.
float responsiveLayer(float2 uv, float2 oldUV, float4 motion, float change)
{
    float cover = 0;
    [branch] if (PostResponse.x>0) cover = ParticleCoverage.SampleLevel(ClampSampler,uv,0);
    [branch] if (PostResponse.y>0) cover = max(cover,LastCoverage.SampleLevel(ClampSampler,oldUV,0));
    // Old coverage also rejects the fading trail behind a moving drop.
    float layer = smoothstep(.008,.26,cover);
    if (motion.w<0)
        layer=max(layer,.72*smoothstep(.08,1.5,length((motion.xy+PostTemporal.xy)/PostScreen.xy)));
    return layer*smoothstep(.008,.105,change);
}

float4 resolveDisplayTemporal(float4 p, out float3 detail, out float3 response)
{
    response = float3(0,1,0);
    int2 pixel = int2(p.xy);
    float2 uv = p.xy*PostScreen.xy;
    float3 color = Source.Load(int3(pixel,0)).rgb;
    float z = Depth.Load(int3(pixel,0));
    float4 current = float4(color,1-z);
    detail = 0;
    if (PostControls.w <= 0) return current;
    float4 motion = rigidMotion(pixel,z);
    float2 priorUV;
    float expected;
    if (motion.w > 0)
    {
        if (motion.z < 0) return current;
        priorUV = uv+motion.xy;
        expected = motion.z;
    }
    else if (PostTemporal.w > 1)
    {
        // Exact for a fixed camera even far from the world origin.
        priorUV = uv-PostTemporal.xy;
        expected = 1-z;
    }
    else
    {
        float4 q = mul(float4(uv*float2(2,-2)+float2(-1,1),z,1),PostReprojection);
        if (q.w <= 0 || q.z < 0 || (z < 1 && q.z > q.w)) return current;
        priorUV = q.xy/q.w * float2(.5,-.5)+.5;
        expected = z >= 1 ? 0 : 1-q.z/q.w;
    }
    float2 historyUV = priorUV+PostTemporal.xy;
    detail.xy = historyUV;
    if (any(historyUV < 0) || any(historyUV > 1)) return current;
    float2 delta = abs(historyUV-uv)/PostScreen.xy;
    float speed = max(delta.x,delta.y);
    float tolerance = max(1e-5,expected*.035);
    // Compare real depths: a filtered value between cable and sky
    // describes neither surface. Trust mixed footprints less in motion.
    float4 d = abs(Previous.GatherAlpha(ClampSampler,priorUV)-expected);
    if (all(d > tolerance)) return current;
    bool mixed = any(d > tolerance);
    float3 w = Source.SampleLevel(ClampSampler,uv,0,int2(-1,0)).rgb;
    float3 e = Source.SampleLevel(ClampSampler,uv,0,int2(1,0)).rgb;
    float3 n = Source.SampleLevel(ClampSampler,uv,0,int2(0,-1)).rgb;
    float3 s = Source.SampleLevel(ClampSampler,uv,0,int2(0,1)).rgb;
    float3 lo = min(color,min(min(w,e),min(n,s)));
    float3 hi = max(color,max(max(w,e),max(n,s)));
    float3 nw = Source.SampleLevel(ClampSampler,uv,0,int2(-1,-1)).rgb;
    float3 ne = Source.SampleLevel(ClampSampler,uv,0,int2(1,-1)).rgb;
    float3 sw = Source.SampleLevel(ClampSampler,uv,0,int2(-1,1)).rgb;
    float3 se = Source.SampleLevel(ClampSampler,uv,0,int2(1,1)).rgb;
    lo = min(lo,min(min(nw,ne),min(sw,se)));
    hi = max(hi,max(max(nw,ne),max(sw,se)));
    float3 history;
    [branch] if (speed < .005) history = Previous.Load(int3(pixel,0)).rgb;
    else history = historyColor(historyUV,true,PostScreen.xy);
    history = clamp(history,lo,hi);
    // Shift a fraction of this sample back to the display grid in
    // approximate linear light. The two offsets sum to at most 7/8
    // in magnitude, so these weights cannot introduce ringing.
    float2 offset = PostRasterOffset.xy;
    float2 f = abs(offset);
    float3 tx = offset.x<0 ? w : e;
    float3 ty = offset.y<0 ? n : s;
    float drift = smoothstep(0,.32,speed);
    float3 energy = color*color;
    float3 correction = f.x*(tx*tx-energy)+f.y*(ty*ty-energy);
    energy += correction*lerp(.035,.48,drift);
    float span = luminance(hi-lo);
    float change = abs(luminance(history-color));
    float reactive = smoothstep(.25,.9,change/(.035+span));
    float moving = smoothstep(.15,2.0,speed);
    // A fractional pan repeatedly interpolates the history. Even a
    // 1/64 pixel step needs a shorter history to follow distant bars.
    float weight = min(PostTemporal.z,.964-.056*saturate(speed*64)-.048*drift-.11*moving);
    weight *= 1-lerp(.01,.63,moving)*reactive;
    if (mixed) weight *= 1-.65*smoothstep(1,5,speed)*reactive;
    // With no geometric velocity a moving ripple or smoke wisp can linger
    // for dozens of frames. Reject coherent shifts on smooth surfaces.
    // Preserve the long history of alternating high-contrast thin silhouettes.
    if (PostRasterOffset.z > 0 && !mixed)
    {
        float centre = luminance(.25*(w+e+n+s));
        float shift = abs(centre-luminance(history));
        float coherent = smoothstep(.012,.085,min(change,shift))*(1-smoothstep(.095,.34,span));
        weight *= 1-.62*coherent;
        reactive = max(reactive,coherent);
    }
    float layer = responsiveLayer(uv,priorUV,motion,change);
    weight *= 1-.86*layer;
    response = float3(reactive,mixed ? .5+.5*moving : moving,layer);
    detail.z = weight*PostControls.w;
    // Blend in approximate linear display light to avoid a dark fringe
    // where a subpixel foreground covers only part of a bright background.
    return float4(sqrt(lerp(energy,history*history,weight*PostControls.w)),1-z);
}

float4 PSDisplayTemporal(float4 p : SV_POSITION) : SV_TARGET
{
    float3 detail;
    float3 reactive;
    return resolveDisplayTemporal(p,detail,reactive);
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
        float weight = saturate(1-abs(z-sampleDepth)/tolerance)*(PostTemporal.w > 0 ? 1 : color.a);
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
    [branch] if (PostShutter.w > .5)
    {
        // Contrast must come from actual pixels, not a mix of channel extrema.
        // Opposing gradients cancel on narrow wires and repeated texture detail.
        float l = luminance(c);
        float4 around = float4(luminance(e),luminance(w),luminance(s),luminance(n));
        float brightest = max(l,max(max(around.x,around.y),max(around.z,around.w)));
        float darkest = min(l,min(min(around.x,around.y),min(around.z,around.w)));
        float span = brightest-darkest;
        float threshold = max(.052,.14*brightest);
        float edge = smoothstep(threshold,2*threshold,span);
        [branch] if (edge > 0)
        {
            float3 nw = readTap(uv-stepUV), se = readTap(uv+stepUV);
            float3 ne = readTap(uv+float2(stepUV.x,-stepUV.y));
            float3 sw = readTap(uv+float2(-stepUV.x,stepUV.y));
            float2 diagonal = float2(luminance(se-nw),luminance(ne-sw));
            float2 grad = 2*(around.xz-around.yw) +
                float2(diagonal.x+diagonal.y,diagonal.x-diagonal.y);
            // Interpolate the two nearest directions along the Sobel
            // tangent. All samples already belong to the 3x3 footprint.
            float2 g = abs(grad);
            float major = max(g.x,g.y);
            float3 axial = g.x>g.y ? n+s : e+w;
            float3 oblique = grad.x*grad.y>0 ? ne+sw : nw+se;
            float3 along = .5*lerp(axial,oblique,min(g.x,g.y)/max(.0001,major));
            // A narrow stroke can have zero gradient at its centre.
            // Prefer the pair that continues it, preserving straight lines.
            float4 d = abs(around-l);
            float3 stroke = d.x+d.y<d.z+d.w ? e+w : n+s;
            float2 diagError = float2(abs(luminance(nw)-l)+abs(luminance(se)-l),
                                      abs(luminance(ne)-l)+abs(luminance(sw)-l));
            if (min(diagError.x,diagError.y)<min(d.x+d.y,d.z+d.w))
                stroke = diagError.x<diagError.y ? nw+se : ne+sw;
            float confidence = smoothstep(.45,2.6,major/span);
            float3 correction = lerp(.25*(.5*stroke-c),.60*(along-c),confidence);
            c = lerp(c,clamp(c+correction,lo,hi),edge);
        }
        // Apply only the authored amount of sharpening, away from silhouettes.
        float gain = smoothstep(.008,.045,span)*(1-smoothstep(.16,.38,span))*(1-edge);
        float limit = min(.022,.13*span);
        float detail = (l-dot(around,.25))*PostControls.z*gain*1.45;
        return saturate(c+clamp(detail,-limit,limit));
    }
    [branch] if (PostShutter.z > 0 && PostControls.z > 0 && PostControls.y == 0)
    {
        // Two scales of luminance detail. A small amount of headroom lets
        // mortar and other local extrema survive without outlining silhouettes.
        float span = luminance(hi-lo);
        float gain = smoothstep(.008,.045,span)*(1-smoothstep(.17,.44,span));
        [branch] if (gain == 0) return saturate(c);
        float2 d = stepUV*1.5, b = float2(d.x,-d.y);
        float3 broad = .25*(readTap(uv+d)+readTap(uv-d)+readTap(uv+b)+readTap(uv-b));
        float3 nearMean = (n+s+e+w)*.25;
        float detail = luminance((c-nearMean)*1.45+(c-broad)*.65);
        if (PostTemporal.w > 0) detail *= 1.18;
        float headroom = min(.018,span*.12);
        float delta = clamp(detail*gain*PostControls.z,-.035,.035);
        return saturate(clamp(c+delta,lo-headroom,hi+headroom));
    }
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

float3 finishColor(float3 c, float2 pixel)
{
    float luma = saturate(luminance(c));
    float shadows = 1-smoothstep(.12,.52,luma);
    float highlights = smoothstep(.52,.9,luma);
    c *= PostShadowsTint.rgb*shadows + PostHighlightsTint.rgb*highlights +
         PostMidtonesTint.rgb*(1-shadows-highlights);
    [branch] if (PostLensFX.y > 0)
    {
        float2 seed = pixel+float2(4.67,5.23)*PostLensFX.w;
        float noise = frac(52.982*frac(dot(seed,float2(.06711056,.00583715))))-.5;
        c += noise*.12*PostLensFX.y*(4*luma*(1-luma));
    }
    return c;
}

float3 temporalDisplay(float3 c, float2 pixel, float2 stepUV, float3 detail, float3 response)
{
    if (PostRasterOffset.w>.5)
    {
        if (PostRasterOffset.w>2.5) return response;
        if (PostRasterOffset.w>1.5) return float3(1-detail.z,detail.z,0);
        float2 velocity = detail.xy/stepUV-pixel;
        return all(detail.xy==0) ? 0 : saturate(float3(.5+velocity*.0625,length(velocity)/8));
    }
    // Estimate local contrast on the stable history grid. Using the
    // jittered neighbourhood for sharpening makes static detail flicker.
    [branch] if (PostControls.z > 0 && detail.z > 0)
    {
        float2 x = float2(stepUV.x*1.22,0), y = float2(0,stepUV.y*1.22);
        float3 a = Previous.SampleLevel(ClampSampler,detail.xy+x,0).rgb;
        float3 b = Previous.SampleLevel(ClampSampler,detail.xy-x,0).rgb;
        float3 d = Previous.SampleLevel(ClampSampler,detail.xy+y,0).rgb;
        float3 e = Previous.SampleLevel(ClampSampler,detail.xy-y,0).rgb;
        float3 lo = min(c,min(min(a,b),min(d,e))), hi = max(c,max(max(a,b),max(d,e)));
        float span = luminance(hi-lo);
        float gain = smoothstep(.008,.045,span)*(1-smoothstep(.17,.44,span));
        float delta = luminance(c-.25*(a+b+d+e))*2.65*PostControls.z*gain*saturate(detail.z*1.55);
        float headroom = min(.018,span*.12);
        c = saturate(clamp(c+clamp(delta,-.035,.035),lo-headroom,hi+headroom));
    }
    return finishColor(c,pixel);
}

// Keep the accumulated colour and raster depth free of detail enhancement
// and grain. Only the second target goes to the display.
void PSDisplayFinish(float4 p : SV_POSITION, out float4 history : SV_TARGET0, out float4 display : SV_TARGET1)
{
    float3 detail;
    float3 reactive;
    history = resolveDisplayTemporal(p,detail,reactive);
    display = float4(temporalDisplay(history.rgb,p.xy,PostScreen.xy,detail,reactive),1);
}

cbuffer UpscaleSettings : register(b11)
{
    float4 Scale; // inverse output size, input size
};

// Current taps are taken from a jittered, lower-resolution raster. Retain
// accumulated RGB and the most recent depth on the unjittered display grid.
void PSTemporalScale(float4 p : SV_POSITION, out float4 history : SV_TARGET0, out float4 display : SV_TARGET1)
{
    float2 uv = p.xy*Scale.xy;
    float2 raster = uv*Scale.zw+PostRasterOffset.xy;
    int2 pixel = clamp((int2)floor(raster),0,(int2)Scale.zw-1);
    float2 center = (pixel+.5)*PostScreen.xy;
    float2 residual = raster-(pixel+.5);
    // Reproject the closest surface touched by this output sample. Otherwise
    // a cable crossing a distant wall borrows the wall's camera velocity.
    float4 dz=Depth.GatherRed(ClampSampler,raster*PostScreen.xy);
    float z=min(min(dz.x,dz.y),min(dz.z,dz.w));
    float3 c = Source.Load(int3(pixel,0)).rgb;
    float3 spatial = readTap(raster*PostScreen.xy);
    // Always write both targets on a camera cut or disocclusion.
    history = float4(spatial,1-z);
    display = float4(temporalDisplay(spatial,p.xy,Scale.xy,0,float3(0,1,0)),1);
    if (PostControls.w<=0) return;
    int2 velocityPixel=pixel;
    [branch] if (PostPreviousLook.y>0 && max(max(dz.x,dz.y),max(dz.z,dz.w))-z>max(1e-5,.035*(1-z)))
    {
        // GatherRed order is lower-left, lower-right, upper-right, upper-left.
        // Fetch motion from the sample that actually provided foreground Z.
        int2 corner=int2(floor(raster-.5));
        int2 closest=dz.w==z ? int2(0,0) : dz.z==z ? int2(1,0) : dz.x==z ? int2(0,1) : int2(1,1);
        velocityPixel=clamp(corner+closest,0,(int2)Scale.zw-1);
    }
    float4 motion = rigidMotion(velocityPixel,z);
    float2 previousUV=uv;
    float expected=1-z;
    if (motion.w>0)
    {
        if (motion.z<0) return;
        previousUV += motion.xy+PostTemporal.xy;
        expected=motion.z;
    }
    else if (PostTemporal.w<1.5)
    {
        float4 q = mul(float4(center*float2(2,-2)+float2(-1,1),z,1),PostReprojection);
        if (q.w<=0 || q.z<0 || (z<1 && q.z>q.w)) return;
        previousUV += q.xy/q.w*float2(.5,-.5)+.5-center+PostTemporal.xy;
        expected=z>=1 ? 0 : 1-q.z/q.w;
    }
    if (any(previousUV<0) || any(previousUV>1)) return;
    float2 delta=abs(previousUV-uv)/Scale.xy;
    float speed=max(delta.x,delta.y);
    float moving=smoothstep(.04,1.6,speed);
    float4 distanceZ=abs(Previous.GatherAlpha(ClampSampler,previousUV)-expected);
    float tolerance=max(.00001,expected*.035);
    bool mixed=any(distanceZ>tolerance);
    // Reject a moving surface when all four depth samples belong to other
    // geometry. A static subpixel wire may have no coverage the frame before.
    if (all(distanceZ>tolerance) && speed>.45) return;
    float3 w = Source.SampleLevel(ClampSampler,center,0,int2(-1,0)).rgb;
    float3 e = Source.SampleLevel(ClampSampler,center,0,int2(1,0)).rgb;
    float3 n = Source.SampleLevel(ClampSampler,center,0,int2(0,-1)).rgb;
    float3 s = Source.SampleLevel(ClampSampler,center,0,int2(0,1)).rgb;
    float3 lo = min(min(c,spatial),min(min(w,e),min(n,s)));
    float3 hi = max(max(c,spatial),max(max(w,e),max(n,s)));
    float3 nw=Source.SampleLevel(ClampSampler,center,0,int2(-1,-1)).rgb;
    float3 ne=Source.SampleLevel(ClampSampler,center,0,int2(1,-1)).rgb;
    float3 sw=Source.SampleLevel(ClampSampler,center,0,int2(-1,1)).rgb;
    float3 se=Source.SampleLevel(ClampSampler,center,0,int2(1,1)).rgb;
    lo=min(lo,min(min(nw,ne),min(sw,se)));
    hi=max(hi,max(max(nw,ne),max(sw,se)));
    float span = luminance(hi-lo);
    float3 previous;
    [branch] if (speed<.005) previous=Previous.Load(int3(p.xy,0)).rgb;
    else previous=historyColor(previousUV,true,Scale.xy);
    float change=abs(luminance(previous-spatial));
    float reactive=smoothstep(.24,.92,change/(.035+span));
    float weight=min(PostTemporal.z,.965-.084*saturate(speed*40)-.15*moving);
    // Extend accumulation only after the same pixel has settled for two cycles.
    weight=min(.987,weight+max(0,weight-.932)*.48*(1-saturate(speed*64)));
    weight *= 1-reactive*lerp(.01,.66,moving);
    if (mixed) weight *= 1-.72*smoothstep(.65,4,speed);
    if (PostRasterOffset.z>0 && !mixed)
    {
        // Detect a local light, glass or fog change not explained by camera
        // motion, without discarding the alternating samples along narrow lines.
        float shift=abs(luminance(.25*(w+e+n+s)-previous));
        float coherent=smoothstep(.014,.095,min(change,shift))*(1-smoothstep(.10,.36,span));
        weight*=1-.70*coherent;
        reactive=max(reactive,coherent);
    }
    // Prefer current samples near the display-pixel centre. Normalize the
    // contribution instead of feeding a bilinear enlargement back each frame.
    float coverage=max(.15,1-1.4*dot(residual,residual));
    weight=weight/(weight+(1-weight)*lerp(coverage,1,moving));
    float layer=responsiveLayer(raster*PostScreen.xy,previousUV,motion,change);
    weight*=PostControls.w*(1-.86*layer);
    if (PostResponse.z>0) weight=min(weight,mixed ? .54 : .82);
    // Use strict clipping around moving meshes and the areas they just uncovered.
    // Elsewhere retain some history of wires narrower than a single raster sample.
    bool animated=PostPreviousLook.y>0 && all(raster>=PostMotionBounds.xy) && all(raster<PostMotionBounds.zw);
    float margin=animated ? 0 : (speed<.005 ? .19 : .10);
    previous=clamp(previous,lo-margin,hi+margin);
    float3 energy=lerp(c*c,spatial*spatial,.06+.55*moving);
    history.rgb=sqrt(lerp(energy,previous*previous,weight));
    float3 response=float3(reactive,mixed ? .5+.5*moving : moving,layer);
    display.rgb=temporalDisplay(history.rgb,p.xy,Scale.xy,float3(previousUV,weight),response);
}

float4 PSFinish(float4 p : SV_POSITION) : SV_TARGET
{
    float2 stepUV = PostScreen.xy, uv = p.xy*stepUV;
    float4 center = Source.Load(int3(p.xy,0));
    if (PostTemporal.w > 0) center.a = 1;
    if (center.a <= 0) return center;
    float3 c = center.rgb;
    [branch] if (center.a >= .999 && (PostShutter.w > .5 || PostControls.y > 0 || PostControls.z > 0))
        c = edgeFilter(center,uv,stepUV);
    [branch] if (PostLensFX.x > 0 && center.a >= .999)
        c = motionBlur(c,uv,Depth.Load(int3(p.xy,0)));
    [branch] if (PostLensFX.z > 0 && center.a >= .999)
    {
        float2 radial = uv*2-1;
        float2 shift = radial*dot(radial,radial)*stepUV*(PostLensFX.z*1.5);
        float4 red = Source.SampleLevel(ClampSampler,uv+shift,0);
        float4 blue = Source.SampleLevel(ClampSampler,uv-shift,0);
        c.rb += float2(red.r-center.r,blue.b-center.b)*(PostTemporal.w > 0 ? 1 : float2(red.a,blue.a));
    }
    return float4(finishColor(c,p.xy),center.a);
}
