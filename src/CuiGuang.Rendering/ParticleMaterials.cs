using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    ID3D11Buffer? particleControls;
    public int LiveMaterialBatches {get;private set;}
    static string ParticleSource(SurfaceShaderProgram graph)=>"""
        #define CG_PARTICLE_GRAPH 1
        Texture2D<float4> CgTextures[8] : register(t80);
        cbuffer CgParticleControls : register(b11)
        {
            float4 cgCamera; // camera xyz + linear target
            float4 cgChannels; // custom data + time scale
            float4 cgAlphaMode;
        };
        static float3 cgParticleTint, cgVelocityWS, cgCustomData;
        static float cgAge, cgRandom, cgRadius, cgDistance, cgSceneZ, cgGap;
        float CgDepthFade() {return cgGap;}
        float4 CgSample(int index,float2 uv) { return CgTextures[index].SampleLevel(ClampLinear,frac(uv),0); }
        """+"\n"+graph.Hlsl+"\n"+"""
        float4 CgShadeParticle(V i,float2 uv,float sceneDepth,float particleDepth)
        {
            float3 toCamera=cgCamera.xyz-i.cgHead.xyz;
            cgAge=saturate(i.life.y);
            cgRandom=hash(float2(i.life.w,.712));
            cgRadius=i.cgHead.w;
            cgVelocityWS=i.cgVelocity;
            cgCustomData=cgChannels.xyz;
            cgParticleTint=i.color.rgb;
            cgDistance=length(toCamera);
            cgSceneZ=viewZ(sceneDepth);
            cgGap=sceneDepth>=.999999 ? 1 : saturate(abs(cgSceneZ-viewZ(particleDepth)));
            float3 facing=cgUnit(toCamera);
            float3 n=Material.x==DECAL || Material.x==SHOCKWAVE ? cgUnit(cross(PlaneZ.xyz,PlaneX.xyz)) : facing;
            float3 c,em,tn,ofs; float m,r,ao,alpha;
            CgSurface(uv,i.cgHead.xyz,n,facing,Clock.x*cgChannels.w,c,m,r,em,tn,ao,alpha,ofs);
            if(cgAlphaMode.x==0) alpha=1;
            else if(cgAlphaMode.x==1) alpha=step(cgAlphaMode.y,alpha);
            float3 rgb=(c+em)/max(1,1+cgAlphaMode.z);
            if(cgCamera.w>.5)rgb=pow(max(0,rgb),2.2);
            return float4(rgb,alpha);
        }
        """;
    unsafe void SetParticleMaterial(FxOutput? output,Vector3 eye,bool linear)
    {
        if(output is not {BakedOnly:false,ParticleProgram:{} program,ParticleGraph:{} graph} ||
            BindGraph(program,false,false,true)==null)
        {
            _context.PSSetShader(particlePixels!);
            return;
        }
        particleControls??=Own(_device.CreateBuffer(48,BindFlags.ConstantBuffer,ResourceUsage.Dynamic,CpuAccessFlags.Write));
        var m=_context.Map(particleControls,0,MapMode.WriteDiscard);
        try
        {
            var settings=new Span<Vector4>(m.DataPointer.ToPointer(),3);
            settings[0]=new(eye,linear?1:0);
            settings[1]=new(output.MaterialX,output.MaterialY,output.MaterialZ,output.MaterialTimeScale);
            settings[2]=new(graph.AlphaMode switch {MaterialAlphaMode.Mask=>1,MaterialAlphaMode.Blend=>2,_=>0},
                graph.AlphaCutoff??.5f,output.Emission,0);
        }
        finally {_context.Unmap(particleControls,0);}
        _context.PSSetConstantBuffer(11,particleControls);
        LiveMaterialBatches++;
    }
}
