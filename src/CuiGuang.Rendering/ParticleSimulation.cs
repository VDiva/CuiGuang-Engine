using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    SceneParticles? _particleLights;
    readonly List<GameObject> _particleLightProxies=[];

    bool ParticleVisible(in Particle particle,Vector3 eye)
    {
        if(particle.Output is not {} output)return true;
        if(!SceneParticles.KeepAtQuality(EffectiveParticleQuality,output,particle.Seed))return false;
        if(output.CullDistance<=0 || output.Style==FxStyle.Screen)return true;
        float t=Vector3.Distance(eye,particle.Evaluate().Position)/output.CullDistance;
        if(t>=1)return false;
        if(t>.85f)return (particle.Seed&3)==0;
        return t<=.6f || (particle.Seed&1)==0;
    }

    // Use the normal clustered/local light selection, without mutating the
    // user's scene or adding a shadow pass per particle.
    void QueueParticleLights(RenderFrame frame)
    {
        AdaptParticleQuality();
        LastParticleLights=0;
        if(_particleLights==null || ParticleOverdraw)return;
        int limit=EffectiveParticleQuality switch { FxQuality.Low=>2,FxQuality.Medium=>4,FxQuality.Ultra=>16,_=>8 };
        foreach(var item in _particleLights.DrawItems)
        {
            if(item.Output is not { LightPower:>0 } light || item.Opacity<=.001f ||
                (frame.CullingMask&(1<<item.SourceLayer))==0 || !ParticleVisible(item,frame.CameraPosition))continue;
            if(LastParticleLights>=_particleLightProxies.Count)_particleLightProxies.Add(new GameObject("Particle light"));
            var proxy=_particleLightProxies[LastParticleLights++];
            proxy.Position=item.Evaluate().Position;
            var color=UiRichText.SceneColor(item.Color);
            AddLight(proxy,frame.CameraPosition,FromSrgb(new(color.X,color.Y,color.Z)),
                light.LightPower*item.Opacity,light.LightRange,0,0,false,null,null);
            if(LastParticleLights>=limit)break;
        }
    }

    static ShaderResourceViewDescription ParticleView(uint count)=>new()
    {
        Format=Format.Unknown,ViewDimension=ShaderResourceViewDimension.Buffer,
        Buffer=new BufferShaderResourceView{NumElements=count}
    };

    ID3D11Buffer? particleGrid,particleTargets;
    ID3D11ShaderResourceView? particleGridView,particleTargetsView;
    unsafe void BindField(uint slot,float[] input,int maxCount,ref ID3D11Buffer? buffer,ref ID3D11ShaderResourceView? view)
    {
        buffer??=Own(_device.CreateBuffer(new BufferDescription((uint)maxCount*12,BindFlags.ShaderResource,
            ResourceUsage.Dynamic,CpuAccessFlags.Write,ResourceOptionFlags.BufferStructured,12)));
        view??=Own(_device.CreateShaderResourceView(buffer,ParticleView((uint)maxCount)));
        var map=_context.Map(buffer,0,MapMode.WriteDiscard);
        try{input.CopyTo(new Span<float>(map.DataPointer.ToPointer(),maxCount*3));}
        finally{_context.Unmap(buffer,0);}
        _context.CSSetShaderResource(slot,view);
    }

    // Evaluate the two endpoints once per particle. Every vertex of a mesh
    // or strip then consumes the same result, with no sync or CPU readback.
    ID3D11Buffer? particleOrder;
    ID3D11UnorderedAccessView? orderWrites;
    ID3D11ShaderResourceView? orderView;
    void AdvanceParticles(int count,FxMotion? field,bool sort)
    {
        particleCompute??=Own(_device.CreateComputeShader(ShaderLibrary.Get("Particles","CSAdvance").Span));
        particleSimulated??=Own(_device.CreateBuffer(new BufferDescription(SceneParticles.Capacity*SpriteStride,
            BindFlags.UnorderedAccess|BindFlags.ShaderResource,ResourceUsage.Default,CpuAccessFlags.None,
            ResourceOptionFlags.BufferStructured,SpriteStride)));
        particleRead??=Own(_device.CreateShaderResourceView(particleSimulated,ParticleView(SceneParticles.Capacity)));
        particleWrites??=Own(_device.CreateUnorderedAccessView(particleSimulated,
            new UnorderedAccessViewDescription(particleSimulated,Format.Unknown,0,SceneParticles.Capacity)));
        _context.VSSetShaderResource(4,null!);
        _context.VSSetShaderResource(10,null!);
        _context.CSSetShader(particleCompute);
        _context.CSSetShaderResource(4,particleView!);
        _context.CSSetConstantBuffer(4,particleHeader!);
        _context.CSSetUnorderedAccessView(0,particleWrites,uint.MaxValue);
        try
        {
            if(field is {Field:FxField.Grid, FieldData:{} data})
                BindField(8,data,64*64*64,ref particleGrid,ref particleGridView);
            if(field?.Targets is {} targets)
                BindField(9,targets,16384,ref particleTargets,ref particleTargetsView);
            if(sort)
            {
                particleOrder??=Own(_device.CreateBuffer(new BufferDescription(SceneParticles.Capacity*4,
                    BindFlags.UnorderedAccess|BindFlags.ShaderResource,ResourceUsage.Default,CpuAccessFlags.None,
                    ResourceOptionFlags.BufferStructured,4)));
                orderView??=Own(_device.CreateShaderResourceView(particleOrder,ParticleView(SceneParticles.Capacity)));
                orderWrites??=Own(_device.CreateUnorderedAccessView(particleOrder,
                    new UnorderedAccessViewDescription(particleOrder,Format.Unknown,0,SceneParticles.Capacity)));
                _context.CSSetUnorderedAccessView(1,orderWrites,uint.MaxValue);
                LastGpuSortedParticles+=count;
            }
            _context.Dispatch(sort?1:(uint)(count+63)/64,1,1);
            LastParticleDispatches++;
        }
        finally
        {
            _context.CSSetUnorderedAccessView(0,null!,uint.MaxValue);
            if(sort)_context.CSSetUnorderedAccessView(1,null!,uint.MaxValue);
            _context.CSSetConstantBuffer(4,null!);
            _context.CSSetShaderResource(4,null!);
            _context.CSSetShaderResource(8,null!);
            _context.CSSetShaderResource(9,null!);
            _context.CSSetShader(null!);
        }
        _context.VSSetShaderResource(4,particleRead);
        if(sort)_context.VSSetShaderResource(10,orderView!);
    }

    unsafe int BindParticleMesh(float[] faces)
    {
        const uint limit=2048*3;
        particleMesh??=Own(_device.CreateBuffer(new BufferDescription(limit*16,BindFlags.ShaderResource,
            ResourceUsage.Dynamic,CpuAccessFlags.Write,ResourceOptionFlags.BufferStructured,16)));
        particleMeshView??=Own(_device.CreateShaderResourceView(particleMesh,ParticleView(limit)));
        _context.VSSetShaderResource(7,null!);
        int count=Math.Min(faces.Length/9,2048)*3;
        var map=_context.Map(particleMesh,0,MapMode.WriteDiscard);
        try
        {
            var data=new Span<Vector4>(map.DataPointer.ToPointer(),count);
            for(int i=0,k=0;i<count;i++,k+=3)data[i]=new(faces[k],faces[k+1],faces[k+2],1);
        }
        finally{_context.Unmap(particleMesh,0);}
        _context.VSSetShaderResource(7,particleMeshView);
        return count;
    }
}
