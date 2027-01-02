using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public int LastParticleBatches { get; private set; }
    public int LastSubmittedParticles { get; private set; }
    /// <summary>Analytic shader motion for dense outputs without custom update modules.</summary>
    public bool EnableGpuParticleMotion { get; set; } = true;
    public int LastGpuSimulatedParticles { get; private set; }
    public bool ParticleOverdraw { get; set; }
    public FxQuality ParticleQuality { get; set; } = FxQuality.High;
    public int LastLodCulled { get; private set; }
    public int LastParticleDispatches { get; private set; }
    public int LastParticleLights { get; private set; }

    public sealed partial class WindowOutput
    {
        void DrawParticles(ID3D11Texture2D target, RenderFrame frame, SceneParticles particles)
            => owner.DrawParticleLayer(target, frame, particles);
    }

    /// <summary>Render through the same particle pass as WindowOutput. BGRA data is borrowed until the next frame.</summary>
    public byte[] RenderParticles(Scene scene, RenderFrame frame, SceneParticles particles)
        => ReadPixels(DrawWithParticles(scene, frame, particles));

    ID3D11Texture2D DrawWithParticles(Scene scene, RenderFrame frame, SceneParticles? particles)
    {
        LiveMaterialBatches=0;
        if (particles is not { Items.Count: > 0 })
        {
            ClearParticleCounts();
            LastParticleBatches = LastSubmittedParticles = LastGpuSimulatedParticles = LastParticleDispatches = 0;
            LastLodCulled = particles?.LodCulled ?? 0;
            var empty=DrawScene(scene, frame);
            if(ParticleOverdraw)ClearParticleOverdraw(empty);
            return empty;
        }
        if (!ParticleOverdraw && (frame.Pipeline ?? Pipeline.Asset).HdrParticles && frame.ViewMode == SceneViewMode.Lit)
            return DrawScene(scene, frame, uiDepth: true, particles:particles);
        var target = DrawScene(scene, frame, uiDepth: true, overlay: true, particles:particles);
        try
        {
            if (!IsScaled && (_meshOverlays.Count == 0 || ParticleOverdraw)) DrawParticleLayer(target, frame, particles);
        }
        finally { EndGpuFrame(); }
        return target;
    }

    void ClearParticleOverdraw(ID3D11Texture2D target)
    {
        var view=AcquireRenderTargetView(target,out bool owned);
        using var temporary=owned ? view : null;
        _context.ClearRenderTargetView(view,new(0,0,0,1));
    }

    // One structured upload per frame. The VS expands each record to a sprite,
    // clipped trail, oriented ground quad, or a triangle mesh.
    const uint SpriteStride = 5 * 16;
    const int HeaderVectors = 38;
    ID3D11VertexShader? particleVertices;
    ID3D11PixelShader? particlePixels;
    ID3D11Buffer? particleData, particleHeader;
    ID3D11ShaderResourceView? particleView;
    ID3D11ComputeShader? particleCompute;
    ID3D11Buffer? particleSimulated,particleMesh;
    ID3D11UnorderedAccessView? particleWrites;
    ID3D11ShaderResourceView? particleRead,particleMeshView;
    ID3D11BlendState? particleAlpha, particleAdd, particleMultiply;
    readonly ConditionalWeakTable<FxImage, TextureMap> particleMaps = new();
    ParticleBackground? particleBackground;

    sealed class ParticleBackground : IDisposable
    {
        public ID3D11Texture2D? Texture;
        public ID3D11ShaderResourceView? View;
        int width, height;
        Format format;
        public long Bytes => Texture==null?0:(long)width*height*(format==Format.R16G16B16A16_Float?8:4);
        public ID3D11ShaderResourceView Copy(Renderer owner, ID3D11Texture2D target)
        {
            var sourceFormat = target.Description.Format;
            // A capture's typeless target is written by a display-space UNorm RTV.
            if (sourceFormat == Format.B8G8R8A8_Typeless) sourceFormat = ColorFormat;
            if (Texture == null || width != owner._width || height != owner._height || format != sourceFormat)
            {
                Dispose();
                width = owner._width;
                height = owner._height;
                format = sourceFormat;
                Texture = owner._device.CreateTexture2D(new Texture2DDescription(format,
                    (uint)width, (uint)height, mipLevels: 1, bindFlags: BindFlags.ShaderResource));
            }
            View ??= owner._device.CreateShaderResourceView(Texture);
            owner._context.CopyResource(Texture, target);
            return View;
        }

        public void Dispose()
        {
            View?.Dispose(); View = null;
            Texture?.Dispose(); Texture = null;
        }
    }

    void PrepareParticlePass()
    {
        particleVertices ??= Own(_device.CreateVertexShader(ShaderLibrary.Get("Particles","VS").Span));
        particlePixels ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Particles","PS").Span));
        particleHeader ??= Own(_device.CreateBuffer(HeaderVectors * 16, BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic, CpuAccessFlags.Write));
        particleData ??= Own(_device.CreateBuffer(new BufferDescription(SceneParticles.Capacity * SpriteStride,
            BindFlags.ShaderResource, ResourceUsage.Dynamic, CpuAccessFlags.Write,
            ResourceOptionFlags.BufferStructured, SpriteStride)));
        particleView ??= Own(_device.CreateShaderResourceView(particleData, new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { NumElements = SceneParticles.Capacity }
        }));
        particleAlpha ??= Own(_device.CreateBlendState(BlendDescription.AlphaBlend));
        particleAdd ??= Own(_device.CreateBlendState(new BlendDescription(
            Blend.One, Blend.One, Blend.One, Blend.InverseSourceAlpha)));
        particleMultiply ??= Own(_device.CreateBlendState(new BlendDescription(
            Blend.DestinationColor, Blend.InverseSourceAlpha, Blend.One, Blend.InverseSourceAlpha)));
    }

    int _particleLayerMask = -1;
    readonly List<Particle> _visibleParticles = [];
    unsafe void DrawParticleLayer(ID3D11Texture2D target, RenderFrame frame, SceneParticles particles,
        bool linear = false, Matrix4x4? jitteredViewProjection = null)
    {
        var items = EnableGpuParticleMotion ? particles.DrawItems : particles.Items;
        ClearParticleCounts();
        _visibleParticles.Clear();
        LiveMaterialBatches=0;
        LastLodCulled=particles.LodCulled;
        LastParticleDispatches=0;
        bool fallback=false,cpuSort=false,refract=false;
        ParticleBuffers reserved=ParticleBuffers.None;
        ParticleTrajectory? checkedMotion=null;
        for (int i=0;i<items.Count;i++)
        {
            var p=items[i];
            if ((_particleLayerMask & (1<<p.SourceLayer)) == 0) continue;
            if (!ParticleVisible(p,frame.CameraPosition)) {LastLodCulled++;continue;}
            if(p.Trajectory is {} motion)
            {
                if(!ReferenceEquals(checkedMotion,motion))
                {
                    checkedMotion=motion;
                    fallback=!CanCompute(motion,p.Output,ref reserved);
                }
                if(fallback){LastParticleFallbacks++;p=p.Evaluate();}
            }
            cpuSort|=p.Trajectory==null && p.Output?.SortBackToFront==true;
            refract|=p.Output?.Style==FxStyle.Distortion;
            if(p.Trajectory?.Emission!=null)LastGpuEmittedParticles++;
            _visibleParticles.Add(p);
        }
        items = _visibleParticles;
        LastParticleBatches=0;
        LastGpuSimulatedParticles=LastGpuEmittedParticles;
        LastSubmittedParticles = items.Count;
        if (items.Count == 0)
        {
            if(ParticleOverdraw)ClearParticleOverdraw(target);
            return;
        }
        if(cpuSort)SortCpuParticles(jitteredViewProjection??frame.View*frame.Projection);
        PrepareParticlePass();
        BeginParticleTiming();
        float scale = Math.Clamp(_width / 1500f, .4f, 1.8f);
        // Fully procedural frames upload descriptors only. Mixed frames leave
        // holes in the CPU buffer for records generated by the compute pass.
        int uploadCount=items.Count==LastGpuEmittedParticles?0:items.Count;
        var mapping = uploadCount==0 ? default : _context.Map(particleData!, 0, MapMode.WriteDiscard);
        try
        {
            var data = new Span<Vector4>(mapping.DataPointer.ToPointer(), uploadCount * 5);
            for (int i = 0; i < uploadCount; i++)
            {
                var p = items[i];
                if(p.Trajectory?.Emission!=null)continue;
                var tint = UiRichText.SceneColor(p.Color);
                if (linear)
                {
                    tint.X = MathF.Pow(tint.X, 2.2f);
                    tint.Y = MathF.Pow(tint.Y, 2.2f);
                    tint.Z = MathF.Pow(tint.Z, 2.2f);
                }
                tint.X *= p.EmissionGain;
                tint.Y *= p.EmissionGain;
                tint.Z *= p.EmissionGain;
                tint.W *= p.Opacity;
                var output = p.Output;
                data[i * 5] = new(p.Position, p.Size * .1f);
                data[i * 5 + 1] = tint;
                if (p.Trajectory != null)
                {
                    data[i * 5 + 2] = new(p.Speed, p.Life);
                    LastGpuSimulatedParticles++;
                }
                else data[i * 5 + 2] = new(p.Tail ?? p.Position, p.Tail.HasValue ? 1 : 0);
                data[i * 5 + 3] = new(p.Age, p.Age / p.Life, p.FrameIndex, p.Seed);
                data[i * 5 + 4] = new(p.Speed,0);
                if (output == null) data[i * 5].W = p.DisplaySize;
            }
        }
        finally { if(uploadCount!=0)_context.Unmap(particleData!, 0); }

        var view = AcquireRenderTargetView(target, out bool owned);
        using var temporary = owned ? view : null;
        try
        {
            if (refract)
            {
                particleBackground ??= Own(new ParticleBackground());
                _context.PSSetShaderResource(5, particleBackground.Copy(this, target));
            }
            _context.OMSetRenderTargets(view);
            if(ParticleOverdraw)_context.ClearRenderTargetView(view,new(0,0,0,1));
            _context.RSSetViewport(0, 0, _width, _height);
            _context.RSSetState(_doubleSided);
            _context.VSSetShader(particleVertices!);
            _context.PSSetShader(particlePixels!);
            _context.VSSetConstantBuffer(4, particleHeader!);
            _context.PSSetConstantBuffer(4, particleHeader!);
            _context.VSSetShaderResource(4, particleView!);
            _context.PSSetShaderResource(3, _postDepthView);
            var projection = frame.Projection;
            var vp = jitteredViewProjection ?? frame.View * projection;
            int first = 0;
            while (first < items.Count)
            {
                var p = items[first];
                var output = p.Output;
                var style = output?.Style;
                bool planar = style is FxStyle.Shockwave or FxStyle.Decal;
                int next = first + 1;
                // Never sort transparent outputs. Reordering would break alpha compositing.
                while (next < items.Count)
                {
                    var q = items[next];
                    if (q.Output != output || !ReferenceEquals(q.Trajectory, p.Trajectory) ||
                        planar && (q.PlaneX != p.PlaneX || q.PlaneZ != p.PlaneZ)) break;
                    next++;
                }
                var texture = output?.Texture;
                int sortExtent=p.Trajectory!=null && output?.SortBackToFront==true && next-first is >1 and <=1024
                    ? (int)BitOperations.RoundUpToPowerOf2((uint)(next-first)):0;
                var map = texture == null ? null : particleMaps.GetValue(texture,
                    static t => new TextureMap("粒子图集", t.Width, t.Height, t.Bgra));
                var atlas = MapTexture(map, linear);
                _context.PSSetShaderResource(6, atlas ?? _white);
                SetParticleMaterial(output,frame.CameraPosition,linear);
                _context.OMSetBlendState(ParticleOverdraw ? particleAdd : output?.Blend switch
                {
                    FxBlend.Additive => particleAdd,
                    FxBlend.Multiply => particleMultiply,
                    _ => particleAlpha
                });
                int meshCount=style==FxStyle.Mesh && output?.MeshFaces is {} faces ? BindParticleMesh(faces) : 0;
                mapping = _context.Map(particleHeader!, 0, MapMode.WriteDiscard);
                try
                {
                    var data = new Span<Vector4>(mapping.DataPointer.ToPointer(), HeaderVectors);
                    *(Matrix4x4*)mapping.DataPointer.ToPointer() = vp;
                    data[4] = new(1f / _width, 1f / _height, scale, Math.Abs(projection.M22));
                    data[5] = new(projection.M33, projection.M34, projection.M43, projection.M44);
                    data[6] = new(style.HasValue ? (int)style.Value : -1, output?.Softness ?? 0,
                        first, atlas != null ? 1 : 0);
                    data[7] = new(output?.Columns ?? 1, output?.Rows ?? 1,
                        .5f / (texture?.Width ?? 1), .5f / (texture?.Height ?? 1));
                    data[8] = new(p.PlaneX, 0);
                    data[9] = new(p.PlaneZ, 0);
                    var motion = p.Trajectory;
                    data[10] = motion == null ? default : new(motion.Force, motion.Drag);
                    data[11] = motion?.Speed ?? default;
                    data[12] = motion == null ? default : new(motion.LastSpeed, motion.Curl, motion.Tail, next-first);
                    data[13] = new(output?.TailWidth??1,output?.Tiling??1,output?.Flow??0,output?.Density??1);
                    data[14] = new(ParticleOverdraw?1:0,(int)EffectiveParticleQuality,meshCount,MathF.Tau*(output?.Spin??0));
                    data[15] = new(frame.Time,0,0,0);
                    if(motion?.Field is {} field)
                    {
                        var grid=field.FieldGrid;
                        data[16]=new((int)field.Field,field.FieldStrength,field.FieldScale,field.Targets?.Length/3??0);
                        data[17]=grid==null ? default : new(grid[0],grid[1],grid[2],0);
                        data[18]=new(field.GatherTime,field.TargetScale,0,0);
                        *(Matrix4x4*)((Vector4*)mapping.DataPointer+19)=motion.Inverse;
                    }
                    else data[16]=default;
                    if(motion!=null)*(Matrix4x4*)((Vector4*)mapping.DataPointer+23)=motion.World;
                    int stride=next-first>1?Math.Max(1,items[first+1].Seed-p.Seed):1;
                    ParticleConstants(data,p,stride,sortExtent,linear);
                }
                finally { _context.Unmap(particleHeader!, 0); }
                if(p.Trajectory!=null) AdvanceParticles(next-first,p.Trajectory.Field,sortExtent>0);
                else _context.VSSetShaderResource(4,particleView!);
                uint verts = style == FxStyle.Mesh ? meshCount>0 ? (uint)meshCount : 24u : 6u;
                // No vertex buffer is bound. Supply the structured-buffer offset
                // explicitly instead of relying on an input-assembler base vertex.
                _context.Draw((uint)(next - first) * verts, 0);
                LastParticleBatches++;
                first = next;
            }
        }
        finally
        {
            _context.VSSetConstantBuffer(4, null!);
            _visibleParticles.Clear();
            _context.PSSetConstantBuffer(4, null!);
            _context.VSSetShaderResource(4, null!);
            _context.VSSetShaderResource(7, null!);
            _context.VSSetShaderResource(10, null!);
            _context.PSSetShaderResource(3, null!);
            _context.PSSetShaderResource(6, null!);
            if(LiveMaterialBatches>0)
            {
                _context.PSSetConstantBuffer(11,null!);
                for(uint i=80;i<88;i++) _context.PSSetShaderResource(i,null!);
            }
            if (refract) _context.PSSetShaderResource(5, null!);
            _context.OMSetBlendState(null!);
            _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            EndParticleTiming();
        }
    }
}
