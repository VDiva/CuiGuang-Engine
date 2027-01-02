using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Slot 0 holds the global sky, 1–16 the legacy baked grid, and 17–24 local boxes.
    const int ProbeLayers = 25;
    [InlineArray(9)] struct SkySH { Vector4 first; }
    [InlineArray(128)] struct LightAxes { Vector4 first; }
    [InlineArray(16*2)] struct GridData { Vector4 first; }
    [InlineArray(8*3)] struct BoxData { Vector4 first; }
    [InlineArray(4*3)] struct VolumeData { Vector4 first; }
    [InlineArray(4*125*3)] struct VolumeSH { Vector4 first; }
    [InlineArray(4*125*2)] struct ProbeClearance { Vector4 first; }
    [InlineArray(64)] struct BarnDoors { Vector4 first; }
    [InlineArray(4*16*8)] struct IesTables { Vector4 first; }
    // Mirrored by LightQuality in Scene.hlsl. No per-object state or extra draw calls.
    struct LightQualityData
    {
        public Vector4 Counts;
        public SkySH Sky;
        public LightAxes Axes;
        public GridData Grid;
        public BoxData Boxes;
        public VolumeData Volumes;
        public VolumeSH Samples;
        public ProbeClearance Clearance;
        public BarnDoors Doors;
        public IesTables Ies;
    }
    LightQualityData _lightQuality;
    int _boundCookies;
    readonly List<(Vector3 Position, LightVolumeComponent Region, int Order,GameObject Owner)> _lightRegions = new();
    TextureMap? _skySource;
    string? _lightAssetRoot;
    readonly (TextureMap? Texture,bool Captured)[] _probeLayers = new (TextureMap?,bool)[ProbeLayers];
    ID3D11Buffer? _lightQualityBuffer;
    ID3D11Texture2D? _probeAtlas;
    ID3D11ShaderResourceView? _probeView, _brdfView;
    ID3D11SamplerState? _probeSampler;
    readonly Dictionary<(string Root,string Path),IesDistribution?> _distributions=new();
    readonly IesDistribution?[] _boundIes=new IesDistribution?[4];
    public int ActiveIesProfiles { get; private set; }
    public int MissingIesProfiles { get; private set; }
    public void InvalidateIesProfiles() => _distributions.Clear();

    IesDistribution? Distribution(LocalLightComponent? fixture)
    {
        if(string.IsNullOrWhiteSpace(fixture?.IesPath) || string.IsNullOrWhiteSpace(_lightAssetRoot)) return null;
        var key=(_lightAssetRoot,fixture.IesPath);
        if (_distributions.TryGetValue(key,out var profile)) return profile;
        try { profile=IesDistribution.Load(key.Item1,key.Item2); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        { profile=null; }
        if(_distributions.Count>=128) _distributions.Clear();
        return _distributions[key]=profile;
    }
    int UploadDistribution(LocalLightComponent? fixture)
    {
        if(string.IsNullOrWhiteSpace(fixture?.IesPath)) return 0;
        var profile=Distribution(fixture);
        if(profile!=null)
        {
            for(int i=0;i<ActiveIesProfiles;i++) if(ReferenceEquals(profile,_boundIes[i])) return i+1;
            if(ActiveIesProfiles<_boundIes.Length)
            {
                int index=ActiveIesProfiles++;
                if(!ReferenceEquals(_boundIes[index],profile))
                {
                    _boundIes[index]=profile;
                    var table=System.Runtime.InteropServices.MemoryMarshal.Cast<float,Vector4>(profile.Gains.AsSpan());
                    table.CopyTo(((Span<Vector4>)_lightQuality.Ies).Slice(index*table.Length,table.Length));
                }
                return index+1;
            }
        }
        MissingIesProfiles++;
        return 0;
    }

    void CreateProbeAtlas()
    {
        if (_probeAtlas != null) return;
        using var lut = _device.CreateTexture2D(new Texture2DDescription(Format.R16G16_Float,
            ImageLighting.LutSize,ImageLighting.LutSize,mipLevels:1,bindFlags:BindFlags.ShaderResource));
        _context.UpdateSubresource(ImageLighting.Brdf.Value,lut,rowPitch:ImageLighting.LutSize*4);
        _brdfView = Own(_device.CreateShaderResourceView(lut));
        _probeSampler = Own(_device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear,
            TextureAddressMode.Wrap,TextureAddressMode.Clamp,TextureAddressMode.Clamp)));
        _probeAtlas = Own(_device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float,
            ImageLighting.Width,ImageLighting.Height,arraySize:ProbeLayers,mipLevels:ImageLighting.Levels,
            bindFlags:BindFlags.ShaderResource)));
        _probeView = Own(_device.CreateShaderResourceView(_probeAtlas));
    }

    unsafe void UploadProbe(int layer, TextureMap texture, bool captured)
    {
        ref var old = ref _probeLayers[layer];
        if (ReferenceEquals(old.Texture,texture) && old.Captured == captured) return;
        CreateProbeAtlas();
        var lighting = ImageLighting.Get(texture,captured);
        if (layer==0)
            for (int i=0;i<9;i++) _lightQuality.Sky[i]=new(lighting.Diffuse[i],0);
        for (int i=0;i<ImageLighting.Levels;i++)
        {
            fixed (Half* ptr = lighting.Mips[i])
                _context.UpdateSubresource(_probeAtlas!, (uint)(layer*ImageLighting.Levels+i), null,
                    (nint)ptr, (uint)(ImageLighting.Width>>i)*8, 0);
        }
        old=(texture,captured);
    }

    void UploadLightQuality(bool extended,in FrameData frame)
    {
        DynamicProbeRays=DynamicProbeUpdates=DynamicProbeShadowRays=0;
        int grid=0, boxes=0, volumes=0;
        if (_skySource != null) UploadProbe(0,_skySource,false);
        else _probeLayers[0]=default;
        if (_probes is { Strength: > 0, Probes.Length: > 0 } baked)
        {
            foreach (var sample in baked.Probes)
            {
                if (sample?.Reflection is not { Valid:true } image) continue;
                UploadProbe(1+grid,image,true);
                _lightQuality.Grid[grid*2]=new(sample.Position,Math.Min(1,baked.Strength));
                _lightQuality.Grid[grid*2+1]=new(sample.Ambient,0);
                if (++grid==16) break;
            }
        }
        if (_lightRegions.Count>1)
            _lightRegions.Sort(static (a,b) => a.Region.Priority==b.Region.Priority ?
                a.Order.CompareTo(b.Order) : b.Region.Priority.CompareTo(a.Region.Priority));
        int limit=_captureOnly || _stillSample>1 ? 0 : Math.Clamp(DynamicProbeRayBudget,0,2048);
        int budget=limit;
        int live=0;
        foreach (var r in _lightRegions)
            if (r.Region.DynamicRaysPerFrame>0) live++;
        foreach (var (position,region,_,owner) in _lightRegions)
        {
            int rays=0;
            if (region.DynamicRaysPerFrame>0)
            {
                rays=Math.Min(region.DynamicRaysPerFrame,(budget+live-1)/live);
                live--;
            }
            Vector4 center = new(position,Math.Clamp(region.Strength,0,1));
            Vector4 extents = new(.5f*region.Size,Math.Max(.0001f,region.BlendDistance));
            if (region is ReflectionProbeComponent probe && boxes<8)
            {
                var capture = probe.Capture;
                var panorama=Atlas(_lightAssetRoot,probe.PanoramaPath) ?? probe.Panorama;
                TextureMap? current=null;
                if (panorama==null && region.DynamicRaysPerFrame>0)
                    current=RefreshReflection(frame,owner,probe,position,rays);
                budget=limit-DynamicProbeRays;
                if ((panorama ?? current ?? (capture?.Position==position ? capture.Reflection : null)) is not {Valid:true} map)
                    continue;
                UploadProbe(17+boxes,map,panorama==null);
                _lightQuality.Boxes[3*boxes]=center;
                _lightQuality.Boxes[3*boxes+1]=extents;
                _lightQuality.Boxes[3*boxes+2]=new(probe.BoxProjection ? 1 : 0,region.Priority,0,0);
                boxes++;
            }
            else if (region is LightProbeVolumeComponent volume && volumes<4)
            {
                var data=volume.Capture;
                if (region.DynamicRaysPerFrame>0)
                    data=RefreshVolume(frame,owner,volume,position,rays) ?? data;
                budget=limit-DynamicProbeRays;
                if (data?.Samples==null || data.Grid!=volume.Grid || data.Size!=region.Size || data.Center!=position ||
                    data.Samples.Length!=data.Grid*data.Grid*data.Grid) continue;
                _lightQuality.Volumes[3*volumes]=center;
                _lightQuality.Volumes[3*volumes+1]=extents;
                float bias=data.Clearance?.Length==2*data.Samples.Length ? Bounded(volume.VisibilityBias,0,2) : 0;
                _lightQuality.Volumes[3*volumes+2]=new(data.Grid,region.Priority,bias,0);
                for (int k=0;k<data.Samples.Length;k++)
                {
                    if (bias>0)
                    {
                        _lightQuality.Clearance[2*(125*volumes+k)]=new(data.Clearance![2*k],0);
                        _lightQuality.Clearance[2*(125*volumes+k)+1]=new(data.Clearance[2*k+1],0);
                    }
                    var sample=data.Samples[k];
                    for (int c=0;c<3;c++)
                        _lightQuality.Samples[3*(125*volumes+k)+c]=new(sample.X[c],sample.Y[c],sample.Z[c],sample.Average[c]);
                }
                volumes++;
            }
        }
        for (int i=1+grid;i<17;i++) _probeLayers[i]=default;
        for (int i=17+boxes;i<ProbeLayers;i++) _probeLayers[i]=default;
        bool hasReflections = grid>0 || boxes>0 || _skySource!=null;
        if (_probeView!=null)
        {
            _context.PSSetShaderResource(40,hasReflections ? _probeView : null!);
            _context.PSSetShaderResource(41,hasReflections ? _brdfView! : null!);
            _context.PSSetSampler(5,_probeSampler!);
        }
        if (!hasReflections && !extended && volumes==0)
        {
            if (_lightQualityBuffer!=null) _context.PSSetConstantBuffer(5,null!);
            return;
        }
        _lightQuality.Counts = new(_skySource==null?0:1,grid,boxes,volumes);
        _lightQualityBuffer ??= Own(_device.CreateBuffer((uint)Unsafe.SizeOf<LightQualityData>(),BindFlags.ConstantBuffer));
        _context.UpdateSubresource(_lightQuality,_lightQualityBuffer);
        _context.PSSetConstantBuffer(5,_lightQualityBuffer);
    }
}
