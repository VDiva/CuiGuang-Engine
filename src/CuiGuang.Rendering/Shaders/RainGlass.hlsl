// Fast path for a clear pane. Reuse the same drop field and resolve only
// the transmitted view, dielectric reflection and light caught in the film.
[earlydepthstencil]
SceneOutput PSRainGlass(Surface s)
{
    float2 screen = s.Position.xy*WaterMirror.zw;
    float3 p=s.WorldPos;
    float3 v=EyeAxis.w>.5 ? EyeAxis.xyz : normalize(CameraTime.xyz-p);
    float3 n=normalize(s.Normal);
    if (dot(n,v)<0) n=-n;
    float wet;
    // The surface is less wet under the sash. Vary spacing without
    // perturbing the ray itself, so the distant scene does not swim.
    float2 paneUV=s.UV;
    paneUV.x+=.002*sin(69*paneUV.x+3*paneUV.y)+.0013*sin(183*paneUV.x-1.8*paneUV.y);
    float3 drop=rainNormal(paneUV,p,n,wet);
    float3 behind=p+refract(-v,n,1/DisplayParams.y)*GlassParams.w;
    behind+=(refract(-v,drop,.7502)-refract(-v,n,.7502))*min(1.2,GlassParams.w*18);
    float4 clip=mul(float4(behind,1),ViewProjection);
    float2 uv=clip.xy/max(.001,clip.w)*float2(.5,-.5)+.5;
    if (clip.w<=0 || any(uv<=0) || any(uv>=1) ||
        PostDepth.SampleLevel(PostSampler,uv,0)<s.Position.z) uv=screen;
    float3 transmitted=PostColor.SampleLevel(PostSampler,uv,0).rgb;
    float nv=saturate(dot(n,v));
    float f=.04+.96*pow5(1-nv);
    f=lerp(f,max(f,.02+.98*pow5(1-saturate(dot(drop,v)))),wet);
    transmitted*=exp(-GlassParams.rgb*GlassParams.w/max(.18,nv));
    float3 light=SunIntensity.w*SunColor.rgb*visibility(p,abs(dot(n,SunIntensity.xyz)));
    float3 scattered=s.Color.rgb*Sky.w;
    float3 normalDelta=drop-n;
    float glint=saturate(.32+dot(normalDelta,SunIntensity.xyz));
    // Local backlighting and highlights vary with the lamp's actual
    // position. The visible light is bounded even close to the pane.
    [loop] for(uint j=0;j<(uint)SceneFlags.y;++j)
    {
        LocalLight lamp=LocalLights[j];
        if ((((uint)lamp.Filter.x >> 3u) & receiverChannels())==0) continue;
        float3 off=lamp.PositionRange.xyz-p;
        float d2=dot(off,off);
        float atten=1-d2/(lamp.PositionRange.w*lamp.PositionRange.w);
        if (atten<=0) continue;
        float3 l=off*rsqrt(max(.0001,d2));
        atten=atten*atten/max(.28,d2);
        if (lamp.AxisOuter.w>-1)
            atten*=smoothstep(lamp.AxisOuter.w,lamp.RadianceInner.w,dot(-l,lamp.AxisOuter.xyz));
        [branch] if (lamp.Shadow.z>=8) atten*=fixtureFilter(j,lamp,-l);
        if (atten<=0) continue;
        if (lamp.Shadow.x>0) atten*=localVisibility(lamp,p,off,abs(dot(n,l)));
        [branch] if (((uint)lamp.Shadow.z&7u)!=0) lamp.RadianceInner.rgb*=projectedCookie(j,lamp,off);
        float rim=saturate(.3+dot(l,normalDelta));
        light+=lamp.RadianceInner.rgb*atten*(.13+.5*rim);
    }
    float3 reflection=scattered+light*(.03+.12*CoatParams.x);
    float3 color=lerp(transmitted,reflection,f);
    float exposure=.34+.66*noise(paneUV*float2(36,7));
    color+=wet*exposure*(.08+.68*glint)*min(light,1.8)*(.36+.64*s.Color.rgb);
    SceneOutput o;
    o.Color=float4(color,s.Color.a);
    o.Mask=float4(ObjectFlags.x,0,0,0);
    return o;
}
