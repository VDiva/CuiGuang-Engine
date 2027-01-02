using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Keep this layout and its position in the batch key in sync with ObjectData in Scene.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct LayerData(Vector4 Coat, Vector4 Scatter, Vector4 Detail, Vector4 Glass,
        Vector4 Highlight, Vector4 Display, Vector4 Maps, Vector4 Coating);
    string? _materialRoot;
    static float Bounded(float x, float min, float max, float fallback = 0) =>
        float.IsFinite(x) ? Math.Clamp(x,min,max) : fallback;
    static float Unit(float x) => Bounded(x,0,1);
    static Vector3 Positive(Vector3 x) => float.IsFinite(x.LengthSquared()) ? Vector3.Clamp(x,Vector3.Zero,new(100)) : Vector3.Zero;

    LayerData MaterialLayer(GameObject obj, int index, MaterialSlot? slot, bool transparent,
        out ID3D11ShaderResourceView? relief, out ID3D11ShaderResourceView? normals,
        out ID3D11ShaderResourceView? coatNormal, out ID3D11ShaderResourceView? coatMask)
    {
        relief = normals = coatNormal = coatMask = null;
        var renderer=obj.Get<MeshRendererComponent>();
        Vector4 coating=new(((renderer?.LightingChannels ?? 1)&7)^1,0,0,0);
        Vector4 coat=default, scatter=default, detail=default, glass=default, highlight=default, display=default;
        float rainFilm=0;
        // The per-object layer controls transmission, but has no yarn channel.
        // A curtain may specify both a scattering layer and dyed surface fibres.
        float fiberScatter=Unit(slot?.Finish?.FiberScatter ?? 0);
        if (obj.Get<LayeredMaterialComponent>() is { } m && (m.Slot < 0 || m.Slot == index))
        {
            coat = new(Unit(m.ClearCoat),Math.Clamp(m.CoatRoughness,.06f,1),Unit(m.Sheen),Math.Clamp(m.Anisotropy,-.95f,.95f));
            scatter = new(Positive(m.ScatterColor),Unit(m.Subsurface));
            detail = new(Math.Clamp(m.DetailScale,.1f,64),Unit(m.DetailNormal),Unit(m.Snow),Unit(m.Wetness));
            if (m.DetailNormal>0) normals=MapTexture(Atlas(_materialRoot,m.DetailNormalMap));
            if (coat.X>0 && m.CoatNormalStrength>0)
            {
                coatNormal=MapTexture(Atlas(_materialRoot,m.CoatNormalMap) ?? m.CoatNormalTexture);
                if (coatNormal!=null) coating.Y=Bounded(m.CoatNormalStrength,0,8,1);
            }
            if (coat.X>0 && m.CoatMaskStrength>0)
            {
                coatMask=MapTexture(Atlas(_materialRoot,m.CoatMaskMap) ?? m.CoatMaskTexture);
                if (coatMask!=null) coating.Z=Unit(m.CoatMaskStrength);
            }
            if (m.HeightScale>0)
            {
                relief=MapTexture(Atlas(_materialRoot,m.HeightMap));
                if (relief!=null || (slot?.Orm != null && string.IsNullOrWhiteSpace(m.HeightMap)))
                    display.Z = Math.Clamp(m.HeightScale,0,.1f);
            }
            if (transparent && m.Thickness > 0)
            {
                glass = new(Positive(m.Absorption),Math.Min(m.Thickness,10));
                display.Y = Math.Clamp(m.RefractiveIndex,1,2.5f);
                rainFilm = Unit(m.RainFilm);
            }
        }
        else if(slot?.Finish is {} finish)
        {
            coat=new(Unit(finish.ClearCoat),Math.Clamp(finish.CoatRoughness,.06f,1),Unit(finish.Sheen),Math.Clamp(finish.Anisotropy,-.95f,.95f));
            scatter=new(1,.34f,.12f,Unit(finish.Subsurface));
            detail=new(4,0,Unit(finish.Snow),Unit(finish.Wetness));
            if(finish.HeightScale>0)
            {
                if(finish.Height?.Valid==true)relief=MapTexture(finish.Height);
                if(relief!=null || slot.Orm!=null)display.Z=Math.Clamp(finish.HeightScale,0,.1f);
            }
        }
        if (obj.Get<HighlightComponent>() is { } rim)
        {
            float pulse = rim.PulseHz > 0 ? .65f + .35f*MathF.Cos(_surfaceTime*rim.PulseHz*MathF.Tau) : 1;
            highlight = new(Positive(rim.Color) * (Math.Clamp(rim.Intensity,0,100)*pulse),Math.Clamp(rim.RimPower,.05f,24));
        }
        if (!_captureOnly && obj.Get<CaptureDisplayComponent>() is { } screen && screen.Slot == index)
        {
            int indexInTable = DisplayIndex(screen.Channel);
            if (indexInTable < 0 && screen.Channel?.Trim() is { } trimmed && trimmed != screen.Channel)
                indexInTable = DisplayIndex(trimmed);
            if (indexInTable >= 0)
            {
                // The integer part is the 1-based texture slot. The fractional bit
                // requests sRGB decoding for a typed video surface shared with the HUD.
                display.X = indexInTable+1 + (_displayViews[indexInTable].Video ? .5f : 0);
                display.Y = Math.Clamp(screen.Brightness,0,32);
            }
        }
        // Backlight alone fits the existing transmission channels. Avoid
        // promoting such surfaces to the forward layered-material pass.
        if (!transparent && coat.X == 0 && coat.Z == 0 && coat.W == 0 && scatter.W == 0 &&
            detail.Y == 0 && detail.Z == 0 && detail.W == 0 && fiberScatter == 0 && display.Z == 0)
            coat = default;
        display.W = renderer is { ReceiveShadows:false } ? 1 : 0;
        return new(coat,scatter,detail,glass,highlight,display,new(relief!=null?1:0,normals!=null?1:0,fiberScatter,rainFilm),coating);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FogBox
    {
        public Matrix4x4 Inverse;
        public Vector4 TintDensity, Settings, Transport, WindSteps, ScreenRect, PhaseGrid;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Flare
    {
        public Vector4 Position, Color;
    }
    [InlineArray(8)] struct FogArray { FogBox first; }
    [InlineArray(8)] struct FlareArray { Flare first; }
    [StructLayout(LayoutKind.Sequential)]
    struct QualityData
    {
        public Vector4 Options, Sky, Clouds, CloudLighting, SkyScattering;
        public FogArray Volumes;
        public FlareArray Flares;
        public Vector4 Daylight;
    }

    ID3D11Buffer? _qualityBuffer;
    readonly ID3D11SamplerState?[] _qualitySamplers = new ID3D11SamplerState[4];
    public int ActiveFogVolumes { get; private set; }
    public int ActiveLensFlares { get; private set; }

    void PrepareQuality(Scene scene, RenderFrame input, RenderPipelineAsset pipeline, ref FrameData frame)
    {
        _materialRoot=input.AssetRoot;
        int filter=(int)pipeline.Filtering;
        if ((uint)filter >= _qualitySamplers.Length) filter=0;
        _qualitySamplers[filter] ??= Own(_device.CreateSamplerState(new SamplerDescription(
            filter==0 ? Filter.MinMagMipLinear : Filter.Anisotropic,TextureAddressMode.Wrap)
            {MaxAnisotropy=filter==0 ? 1u : 2u << filter}));
        _context.PSSetSampler(3,_qualitySamplers[filter]!);
        // Recover a fraction of a mip on opaque colour only. Keep normal and
        // roughness filtering intact to avoid reintroducing specular shimmer.
        bool high60 = pipeline.PerformanceMode == RenderPerformance.High60;
        if (pipeline.Preset == RenderPipelinePreset.HDRP && (high60 || pipeline.PerformanceMode == RenderPerformance.Quality) &&
            filter >= (int)MaterialFiltering.Anisotropic8 && input.ViewMode == SceneViewMode.Lit &&
            !input.Wireframe && _stillSample == 0 && !IsScaled)
            frame.MaterialOptions.Y = high60 && !_displayTaa ? -.22f : -.32f;
        var data=new QualityData();
        ActiveFogVolumes = ActiveLensFlares = 0;
        _mistMask = ActiveSmokeVolumes = SmokeSteps = FogHistoryVolumes = 0;
        _fineMist = false;
        if (pipeline.SmoothCutouts && Samples==4 && !input.Wireframe) data.Options.X=1;
        if (pipeline.ContactShadows && frame.Flags.Y>0 && pipeline.PostProcessing) data.Options.Y=1;
        if (pipeline.SpecularAA && input.ViewMode == SceneViewMode.Lit && pipeline.Preset != RenderPipelinePreset.Toon)
            frame.ViewMode.W = 1;
        if (input.ViewMode==SceneViewMode.Lit && !input.Wireframe)
        foreach (var node in _activeWorld.QualityOwners)
        {
            if (!node.ActiveInHierarchy || (input.CullingMask & (1 << node.Layer)) == 0) continue;
            foreach (var component in node.Components)
            {
                if (!component.Enabled) continue;
                switch(component)
                {
                    case LocalFogVolumeComponent fog when pipeline.Weather && pipeline.PostProcessing && ActiveFogVolumes<8 && fog.Density>0:
                        var box = Matrix4x4.CreateScale(Vector3.Max(Vector3.Abs(fog.Size),new(.001f))) * node.World;
                        if (!Matrix4x4.Invert(box,out var inv) || !float.IsFinite(inv.GetDeterminant())) continue;
                        int slot=ActiveFogVolumes++;
                        float local=Bounded(fog.LocalLightScattering,0,8);
                        bool grid=fog.SimulateSmoke || local>0;
                        var wind=Vector3.Clamp(fog.Wind,new(-50),new(50));
                        if (!float.IsFinite(wind.LengthSquared())) wind=default;
                        int steps=fog.SimulateSmoke ? pipeline.PerformanceMode switch
                        {
                            RenderPerformance.Performance => 8,
                            RenderPerformance.Quality => 20,
                            _ => 12
                        } : 8;
                        if (fog.RaySamples>0) steps=Math.Clamp(fog.RaySamples,2,32);
                        int side=grid && fog.FineLighting ? 64 : 32;
                        _fineMist |= side>32;
                        data.Volumes[slot] = new FogBox
                        {
                            PhaseGrid=new(Bounded(fog.Anisotropy,-.8f,.8f),side,1,0),
                            Inverse=inv, TintDensity=new(Positive(fog.Color),Math.Min(10,fog.Density*_fogDensityScale)),
                            Settings=new(Bounded(fog.EdgeFade,.001f,.5f,.2f),Unit(fog.Noise),Bounded(fog.Speed,-100,100),Bounded(fog.LightScattering,0,16)),
                            Transport=new(local,fog.SimulateSmoke ? 1 : 0,Unit(fog.SelfShadow),grid ? slot+1 : 0),
                            WindSteps=new(wind,steps), ScreenRect=MistBounds(box*frame.ViewProjection)
                        };
                        if (grid) PrepareMist(scene,input,slot,node.RenderIdentity,fog,box,inv,wind);
                        break;
                    case LensFlareComponent lamp when pipeline.PostProcessing && ActiveLensFlares<8 && lamp.Intensity>0:
                        if (lamp.UseSun && frame.SunIntensity.W<=0) continue;
                        var sun=new Vector3(frame.SunIntensity.X,frame.SunIntensity.Y,frame.SunIntensity.Z);
                        // Project a direction for a perspective camera, so the
                        // far clip plane cannot hide a flare attached to the sun.
                        var source=!lamp.UseSun ? new Vector4(node.WorldPosition,1) :
                            input.Projection.M44==1 ? new Vector4(input.CameraPosition+sun,1) : new Vector4(sun,0);
                        var p=Vector4.Transform(source,frame.ViewProjection);
                        if (p.W<=0 || (!lamp.UseSun && (p.Z<0 || p.Z>p.W)) ||
                            Math.Abs(p.X)>p.W || Math.Abs(p.Y)>p.W) continue;
                        float power=lamp.Intensity*(lamp.UseSun ? Unit(frame.SunIntensity.W) : 1);
                        data.Flares[ActiveLensFlares++]=new Flare
                        {
                            Position=new(.5f+.5f*p.X/p.W,.5f-.5f*p.Y/p.W,lamp.UseSun ? 1 : p.Z/p.W,Math.Clamp(lamp.Radius,.002f,1)),
                            Color=new(Positive(lamp.Color)*Math.Min(power,100),Unit(lamp.Ghosts))
                        };
                        break;
                    case SkyAtmosphereComponent sky when pipeline.Weather && data.Sky.W==0 &&
                        input.Time >= -5 && frame.Background.W==0 && !input.TransparentBackground:
                        float speed = float.IsFinite(input.Time * sky.CloudSpeed) ? sky.CloudSpeed : 0;
                        data.Sky=new(Unit(sky.Haze),Bounded(sky.SunDisk,0,10),Bounded(sky.CloudHeight,5,5000,110),1);
                        data.Daylight.X = sky.OpenHorizon ? 1 : 0;
                        data.Clouds=new(Unit(sky.CloudCoverage*_cloudScale),Bounded(sky.CloudDensity*_cloudScale,0,5),speed,0);
                        data.CloudLighting=new(Bounded(sky.CloudThickness,.02f,2,.22f),Unit(sky.CloudSelfShadow),
                            Unit(sky.CloudGroundShadow),Unit(sky.CloudMultiScattering));
                        data.SkyScattering=new(Bounded(sky.SunShafts,0,3),Bounded(sky.CloudSilverLining,0,2),
                            Unit(sky.CloudDetail),Bounded(sky.AerialPerspective,0,2));
                        break;
                }
            }
        }
        data.Options.Z=ActiveFogVolumes;
        if (_fineMist)
            for (int i=0; i<ActiveFogVolumes; i++)
                data.Volumes[i].PhaseGrid.Z=data.Volumes[i].PhaseGrid.Y/64;
        // Independent of the serialized enum order. High60 uses the middle
        // cloud budget and half-resolution AO, with its own shading controls.
        data.Clouds.W=high60 ? 1 : (int)pipeline.PerformanceMode;
        frame.MaterialOptions.Z = high60 ? 1 : 0;
        // Share only diffuse irradiance across frames. Wait for a full
        // history cycle after a cut or a lens change before interleaving.
        if (_displayTaa && _post.Controls.W >= .999f && _historyAge >= 8)
            frame.MaterialOptions.W = 1 + (_frameNumber & 1);
        _cloudsEnabled = data.Clouds.X > 0 && data.Clouds.Y > 0;
        _cloudSunEnabled = _cloudsEnabled && frame.SunIntensity.Y > .01f && frame.SunIntensity.W > 0 &&
            (data.SkyScattering.X > 0 || (data.CloudLighting.Z > 0 && frame.Flags.Y > 0));
        if (_cloudSunEnabled) data.Sky.W = CloudSunSize;
        if (_cloudsEnabled) BindCloudNoise();
        data.Options.W=ActiveLensFlares;
        _qualityBuffer ??= Own(_device.CreateBuffer((uint)Unsafe.SizeOf<QualityData>(),BindFlags.ConstantBuffer));
        _context.UpdateSubresource(data,_qualityBuffer);
        _context.PSSetConstantBuffer(9,_qualityBuffer);
    }
}
