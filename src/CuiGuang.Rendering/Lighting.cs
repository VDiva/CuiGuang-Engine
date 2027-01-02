using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public const int MaxLocalLights = 64;
    public int ActiveLightCount { get; private set; }
    public int ShadowMapUpdates { get; private set; }

    // Keep in sync with LocalLight and the Frame cbuffer in Scene.hlsl.
    private struct LocalLight
    {
        public Vector4 PositionRange, RadianceInner, AxisOuter, Shadow, Filter;
    }

    [InlineArray(MaxLocalLights)]
    private struct LocalLightArray
    {
        private LocalLight _first;
    }

    private readonly HashSet<GameObject> _selection = new();
    private readonly EnvironmentComponent _defaults = new();
    private readonly EnvironmentComponent _universal = EnvironmentComponent.ForPreset(RenderPipelinePreset.URP);
    private readonly EnvironmentComponent _highDefinition = EnvironmentComponent.ForPreset(RenderPipelinePreset.HDRP);
    private readonly EnvironmentComponent _toon = EnvironmentComponent.ForPreset(RenderPipelinePreset.Toon);
    private readonly List<(float Cost, int Order, GameObject Owner, LocalLight Light, bool Cast,
        Vector4 Right, Vector4 Up, TextureMap? Cookie, LocalLightComponent? Fixture)> _pendingLights = new();
    private readonly HashSet<GameObject> _shadowOwners = new();
    private readonly ID3D11ShaderResourceView?[] _cookieViews = new ID3D11ShaderResourceView?[4];
    private readonly TextureMap?[] _cookieMaps = new TextureMap?[4];
    private ID3D11ShaderResourceView? _panorama;
    private sealed class UploadedMap(ID3D11ShaderResourceView view)
    {
        public ID3D11ShaderResourceView View = view;
        public int Resident, Wanted, RequestedFrame=-1, SmallSince, UploadFrame=-1;
        public long Bytes, Uploaded;
        public string ObjectName="";
        public bool Stream;
        public Task<byte[]>? Pending;
        public int Preparing;
        public int LastUsed;
    }

    private sealed class MapKeyComparer : IEqualityComparer<(TextureMap Texture, bool Srgb)>
    {
        public static readonly MapKeyComparer Instance = new();
        public bool Equals((TextureMap Texture, bool Srgb) x, (TextureMap Texture, bool Srgb) y) =>
            ReferenceEquals(x.Texture, y.Texture) && x.Srgb == y.Srgb;
        public int GetHashCode((TextureMap Texture, bool Srgb) obj) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Texture), obj.Srgb);
    }

    private readonly Dictionary<(TextureMap Texture, bool Srgb), UploadedMap> _maps = new(MapKeyComparer.Instance);
    private readonly List<(TextureMap Texture, bool Srgb)> _unusedMaps = new();

    private ID3D11ShaderResourceView? MapTexture(TextureMap? texture, bool srgb = false, bool material=false)
    {
        if (texture is not { Valid: true }) return null;
        bool useSrgb = srgb && !texture.Radiance;
        var key = (texture, useSrgb);
        if (!_maps.TryGetValue(key, out var gpu))
        {
            gpu = FirstMap(texture,useSrgb,material);
            _maps.Add(key, gpu);
        }
        gpu.LastUsed = _frameNumber;
        return gpu.View;
    }

    // D3D11 cannot generate mips into BC textures. The authored chain includes
    // every level through 1×1, with full 4×4 blocks even for the smallest levels.
    private unsafe ID3D11ShaderResourceView UploadBlocks(TextureMap map, bool srgb,int skip=0)
    {
        Format format = map.Compression == TextureCompression.BC1
            ? srgb ? Format.BC1_UNorm_SRgb : Format.BC1_UNorm
            : srgb ? Format.BC3_UNorm_SRgb : Format.BC3_UNorm;
        int width = map.Width, height = map.Height;
        int offset=0;
        for(int i=0;i<skip;i++){
            offset+=BlockTexture.Pitch(width,map.Compression)*((height+3)/4);
            width=Math.Max(1,width/2);height=Math.Max(1,height/2);
        }
        uint levels = 1 + (uint)BitOperations.Log2((uint)Math.Max(width, height));
        using var texture = _device.CreateTexture2D(new Texture2DDescription(format, (uint)width, (uint)height,
            mipLevels: levels, bindFlags: BindFlags.ShaderResource));
        fixed (byte* start = map.Blocks)
        {
            for (uint mip = 0; mip < levels; mip++)
            {
                int pitch = BlockTexture.Pitch(width, map.Compression);
                _context.UpdateSubresource(texture, mip, null, (nint)(start + offset), (uint)pitch, 0);
                offset += pitch * ((height + 3) / 4);
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
        }
        return _device.CreateShaderResourceView(texture);
    }

    // Decode RGBE before linear filtering and GPU mip generation. The scene file retains 4 bytes per pixel.
    private ID3D11ShaderResourceView UploadRadiance(TextureMap image)
    {
        var bytes = image.Bgra;
        var linear = new Half[bytes.Length];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            float scale = bytes[i + 3] == 0 ? 0 : MathF.ScaleB(1, bytes[i + 3] - 136);
            linear[i] = (Half)Math.Min(65504, bytes[i + 2] * scale);
            linear[i + 1] = (Half)Math.Min(65504, bytes[i + 1] * scale);
            linear[i + 2] = (Half)Math.Min(65504, bytes[i] * scale);
            linear[i + 3] = (Half)1;
        }
        using var texture = _device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float,
            (uint)image.Width, (uint)image.Height, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget,
            miscFlags: ResourceOptionFlags.GenerateMips));
        _context.UpdateSubresource(linear, texture, rowPitch: (uint)image.Width * 8);
        var view = _device.CreateShaderResourceView(texture);
        _context.GenerateMips(view);
        return view;
    }

    private void EvictMaps()
    {
        foreach (var (key, gpu) in _maps)
        {
            // Keep recently culled maps warm briefly to avoid reupload at the viewport edge.
            if (_frameNumber - gpu.LastUsed <= ResourceEvictionFrames) continue;
            gpu.View.Dispose();
            _unusedMaps.Add(key);
        }
        foreach (var key in _unusedMaps) _maps.Remove(key);
        _unusedMaps.Clear();
    }

    private bool IsSelected(GameObject obj)
    {
        if (_selection.Count == 0) return false;
        for (GameObject? p = obj; p != null; p = p.Parent)
            if (_selection.Contains(p)) return true;
        return false;
    }

    private static Vector3 FromSrgb(Vector3 c)
    {
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One);
        return c * (c * (c * 0.305306f + new Vector3(0.682171f)) + new Vector3(0.012523f));
    }

    private Vector3 ComputeSunColor(Vector3 sunDir, EnvironmentComponent env, GameObject? lightObject, bool preview)
    {
        if ((SunColor ?? env.SunRadiance) is { } explicitColor) return Vector3.Max(explicitColor, Vector3.Zero);
        if (preview) return new Vector3(2.87f, 2.74f, 2.57f);
        Vector3 color;
        if (profile == RenderProfile.Moonlight)
            color = new Vector3(1.11f, 2.14f, 4.77f);
        else if (profile == RenderProfile.Studio)
            color = new Vector3(6.4f, 4.8f, 3.2f);
        else if (profile == RenderProfile.GoldenHour)
            color = new Vector3(5.79f * 1.29f, 3.34f * 0.986f, 1.47f * 0.713f);
        else if (env.Panorama != null)
            color = new Vector3(3.8f, 3.7f, 3.55f);
        else
        {
            float t = Math.Clamp((Math.Clamp(sunDir.Y, 0f, 1f) - 0.12f) / 0.45f, 0f, 1f);
            t = t * t * (3f - 2f * t);
            color = Vector3.Lerp(new Vector3(5.79f, 3.34f, 1.47f), new Vector3(4.3f, 4.15f, 3.95f), t);
        }
        if (lightObject != null &&
            (lightObject.Tint.X != 1f || lightObject.Tint.Y != 1f || lightObject.Tint.Z != 1f))
        {
            color *= FromSrgb(new Vector3(lightObject.Tint.X, lightObject.Tint.Y, lightObject.Tint.Z));
        }
        return color;
    }

    private void BeginLighting(Scene scene, RenderFrame input, RenderPipelinePreset preset, ref FrameData frame)
    {
        ActiveLightCount = ShadowMapUpdates = PartialShadowUpdates = 0;
        if (_frameCamera?.Get<CameraComponent>() is { SolidBackground: true } camera)
        {
            var c = camera.ClearColor;
            frame.Background = new(FromSrgb(new(c.X, c.Y, c.Z)), 1);
        }
        _pendingLights.Clear();
        _lightRegions.Clear();
        _lightAssetRoot=input.AssetRoot;
        _selection.Clear();
        if (input.Selected != null) _selection.Add(input.Selected);
        if (input.Selection != null) _selection.UnionWith(input.Selection);

        // An explicit scene environment takes priority, including deliberately zero effects.
        // Keep the shader style independent of these defaults and of the selected draw path.
        var (env, style) = preset switch
        {
            RenderPipelinePreset.URP => (_universal, Vector4.UnitX),
            RenderPipelinePreset.HDRP => (_highDefinition, Vector4.UnitY),
            RenderPipelinePreset.Toon => (_toon, Vector4.UnitZ),
            _ => (_defaults, Vector4.Zero)
        };
        frame.PipelineStyle = style;
        var lightObject = World.FindPrimaryLight(scene);
        if (lightObject != null)
        {
            foreach (var component in lightObject.Components)
                if (component is EnvironmentComponent { Enabled: true } settings) env = settings;
        }
        _panorama = MapTexture(env.Panorama, srgb: true);
        _skySource = _panorama == null || preset is RenderPipelinePreset.URP or RenderPipelinePreset.Toon ? null : env.Panorama;
        float level = _panorama == null ? 0 : 1 + MathF.Floor(MathF.Log2(Math.Max(env.Panorama!.Width, env.Panorama.Height)));
        var sunDir = new Vector3(frame.SunIntensity.X, frame.SunIntensity.Y, frame.SunIntensity.Z);
        var directional = lightObject?.GetComponent<LightComponent>();
        if (directional != null)
        {
            // Scene intensity also controls procedural sky, fog and ambient
            // lighting. A local sun multiplier only scales its direct radiance.
            if (!directional.Enabled || directional.Kind != LightKind.Directional ||
                !lightObject!.ActiveInHierarchy || directional.Intensity <= 0) frame.SunIntensity.W = 0;
            if (!directional.CastShadows || frame.SunIntensity.W <= 0) frame.Flags.Y = 0;
        }
        bool cascades = frame.Flags.Y != 0 && env.Cascades;
        float bounce = frame.Flags.Y != 0 && !input.Wireframe && input.Time >= -5 && frame.SunIntensity.W > 0
            ? env.GlobalIllumination : 0;
        // At the original 16 cm per texel the distant cascade loses narrow
        // ledges entirely. Only allocate the finer cascade when it is used.
        var far = cascades && bounce > 0 && FarShadowSize < 2048
            ? _farReflective ??= new ShadowCascade(this, 2048) : _farDepth;
        if (_far != far) _far.Begin(false);
        _far = far;
        if (cascades)
            frame.FarLightViewProjection = SunViewProjection(sunDir, input, true);
        _instancing = env.Instancing;
        _bounceRayBudget=Math.Max(0,env.BounceRayBudget);
        BounceRaysTraced=0;
        frame.EyeAxis = new(input.View.M13, input.View.M23, input.View.M33, input.Projection.M44 == 1 ? 1 : 0);
        frame.SceneFlags = new(level, 0, 0, cascades ? 1f / _far.Size : 0);
        float rotation = env.SkyRotation * GameObject.Rad;
        frame.Sky = new(MathF.Sin(rotation), MathF.Cos(rotation), env.SkyBrightness, env.Ambient);
        frame.Fog = new(env.FogTint, env.FogDensity);
        frame.Effects = new(MathF.Pow(2, Math.Clamp(env.Exposure, -10, 10)), env.Bloom, env.AmbientOcclusion, env.Vignette);
        frame.Grade = new(env.Saturation, env.Contrast, env.Temperature, env.Reflections);
        frame.Lens = new(env.FocusDistance, env.Aperture, input.Wireframe ? 1 : 0, env.Panorama?.Radiance == true ? 1 : 0);
        BlendPostVolumes(ref frame);
        frame.SunColor = new Vector4(ComputeSunColor(sunDir, env, lightObject, input.Time < -5) *
            Vector3.Max(directional?.Color ?? Vector3.One, Vector3.Zero) * (directional?.Intensity ?? 1), bounce);
    }

    private void AddLight(GameObject owner, Vector3 cameraPosition, Vector3 color,
        float intensity, float range, float innerAngle, float outerAngle, bool cast, RectLightComponent? rect, TextureMap? cookie,
        LocalLightComponent? fixture=null, LightComponent? legacy=null)
    {
        var world = owner.World;
        if (rect != null) (innerAngle,outerAngle) = (150,170);
        if (!(range > 0 && intensity > 0) || !float.IsFinite(range + intensity + innerAngle + outerAngle)) return;
        Vector3 forward = default;
        Vector4 right = default, up = default;
        float inner = 0, outer = -2;
        if (outerAngle > 0 || !string.IsNullOrWhiteSpace(fixture?.IesPath))
        {
            forward = Vector3.TransformNormal(-Vector3.UnitZ, world);
            if (forward.LengthSquared() < 1e-12f) return;
            forward = Vector3.Normalize(forward);
            if (outerAngle>0)
            {
                float angle = Math.Clamp(outerAngle, 1, 179);
                outer = MathF.Cos(angle * .5f * GameObject.Rad);
                inner = MathF.Cos(Math.Clamp(innerAngle, 0, angle - .1f) * .5f * GameObject.Rad);
            }
            var side = Vector3.Cross(forward,Vector3.TransformNormal(Vector3.UnitY,world));
            if (side.LengthSquared() < 1e-12f) return;
            side = Vector3.Normalize(side);
            right = new(side,rect == null ? 0 : .5f*Math.Clamp(rect.Width,.01f,1000));
            up = new(Vector3.Cross(side,forward),rect == null ? 0 : .5f*Math.Clamp(rect.Height,.01f,1000));
        }
        float distanceSq = Vector3.DistanceSquared(world.Translation, cameraPosition);
        // A previously shadowed light keeps its slice through small camera movements.
        float cost = (.25f + distanceSq) / (range * MathF.Sqrt(Math.Max(.01f,intensity*color.Length())));
        if (cast && _shadowOwners.Contains(owner)) cost *= .80f;
        int mask=(fixture?.LightingChannels ?? legacy?.LightingChannels ?? 1)&7;
        bool transparent=fixture?.AffectTranslucent ?? legacy?.AffectTranslucent ?? true;
        float fog=Bounded(fixture?.VolumetricScattering ?? legacy?.VolumetricScattering ?? 1,0,32,1);
        if (!(fixture?.CastVolumetricShadow ?? legacy?.CastVolumetricShadow ?? true)) fog=-fog;
        float x=1, y=0;
        if (cookie is { Valid:true })
        {
            var spot=fixture as SpotLightComponent;
            float speed=Bounded(spot?.CookieRotationSpeed ?? legacy?.CookieRotationSpeed ?? 0,-3600,3600);
            float scale=Bounded(spot?.CookieScale ?? legacy?.CookieScale ?? 1,.01f,64,1);
            (y,x)=MathF.SinCos(speed*GameObject.Rad*_surfaceTime);
            x/=scale;
            y/=scale;
        }
        if (mask==0 && fog==0) return;
        _pendingLights.Add((cost, _pendingLights.Count, owner, new LocalLight
        {
            Filter = new(mask | (transparent ? mask<<3 : 0),fog,x,y),
            PositionRange = new(world.Translation, range),
            RadianceInner = new(color * intensity, inner),
            AxisOuter = new(forward, outer)
        }, cast, right, up, outerAngle > 0 ? cookie : null, fixture));
    }

    private void FinalizeLights(ref FrameData frame, bool shadows)
    {
        if (_pendingLights.Count > 1)
            _pendingLights.Sort(static (a, b) => a.Cost == b.Cost
                ? a.Order.CompareTo(b.Order) : a.Cost.CompareTo(b.Cost));
        int count = Math.Min(_pendingLights.Count, MaxLocalLights);
        LocalShadowFaces = ShadowedLightCount = LocalShadowUpdates = RejectedShadowLights = 0;
        LocalShadowColdUpdates=LocalShadowProjectionUpdates=LocalShadowCasterUpdates=0;
        _shadowOwners.Clear();
        int cookies = 0;
        ActiveIesProfiles=MissingIesProfiles=0;
        bool anyPriority=false;
        for(int i=0;i<count;i++)
        {
            var pending=_pendingLights[i];
            frame.LocalLights[i]=pending.Light;
            anyPriority|=pending.Cast && pending.Fixture is { ShadowPriority:not 0 };
        }
        // Keep light order (contact filtering and cookie budget) independent of shadow allocation.
        if(shadows) AllocateShadowFaces(ref frame,count,anyPriority);
        bool extended = false;
        for (int i = 0; i < count; i++)
        {
            var pending = _pendingLights[i];
            ref var light = ref frame.LocalLights[i];
            // Shared projection images consume a single slot. Rotation and
            // scale are per light, so the four slots need only be per image.
            if (pending.Cookie is { Valid:true } map)
            {
                int slot=0;
                while (slot<cookies && !ReferenceEquals(_cookieMaps[slot],map)) slot++;
                if (slot<cookies) light.Shadow.Z=slot+1;
                else if (cookies<_cookieViews.Length && MapTexture(map,true) is { } cookie)
                {
                    _cookieMaps[slot]=map;
                    _cookieViews[slot]=cookie;
                    _context.PSSetShaderResource((uint)(42+slot),cookie);
                    light.Shadow.Z=++cookies;
                }
            }
            light.Shadow.W = pending.Right.W>0 ? pending.Right.W : -Bounded(pending.Fixture?.SourceRadius??0,0,100);
            var doors=Photometry.Doors(pending.Fixture as RectLightComponent);
            int distribution=UploadDistribution(pending.Fixture);
            if (distribution!=0 || doors.Z>0)
            {
                // Low 3 bits are cookie+1. Upper bits select the optional filter.
                light.Shadow.Z+=8*(1+distribution);
                _lightQuality.Doors[i]=doors;
            }
            if (light.Shadow.Z > 0 || light.Shadow.W > 0)
            {
                extended = true;
                _lightQuality.Axes[2*i] = pending.Right;
                _lightQuality.Axes[2*i+1] = pending.Up;
            }
        }
        for (int i=cookies;i<_boundCookies;i++)
        {
            _cookieMaps[i]=null;
            _cookieViews[i]=null;
            _context.PSSetShaderResource((uint)(42+i),null!);
        }
        _boundCookies=cookies;
        frame.SceneFlags.Y = count;
        UploadLightQuality(extended,frame);
        for (int i = LocalShadowFaces; i < _localFaces.Length; i++) _localFaces[i]?.Begin(false);
        ActiveLightCount = count;
    }

    private static SurfaceModel ResolveSurface(Material material, MaterialSlot? slot) =>
        slot?.Surface is { Model: not SurfaceModel.Inherit } surface ? surface.Model : (SurfaceModel)material.Kind;

    private static bool Blended(MaterialSlot? slot, float alpha, SurfaceModel model) => slot?.AlphaMode switch
    {
        MaterialAlphaMode.Blend => true,
        MaterialAlphaMode.Opaque or MaterialAlphaMode.Mask => false,
        _ => alpha < .999f || model == SurfaceModel.Water
    };

    // WorldBuilder stores each cross section left to right with U in [0,1].
    // Measure one interval in XZ so a sloping bank does not stretch the waves.
    private static float RiverWidth(Mesh mesh)
    {
        var vertices = mesh.FrameVertices;
        if (vertices.Length < 2) return 1;
        var d = vertices[1].Position - vertices[0].Position;
        float u = vertices[1].UV.X - vertices[0].UV.X;
        return u > 0 ? Math.Max(.001f, new Vector2(d.X, d.Z).Length() / u) : 1;
    }

    private BakedProbesComponent? _probes;
    private Vector3 _bakedSun;
    float _surfaceTime;

    // Use the same transform in the scene and shadow passes. Include the time-dependent
    // values in the caster key so animated cutouts cannot reuse a stale shadow map.
    Vector4 SurfaceTransform(MaterialSlot? slot, out Vector4 motion)
    {
        motion = default;
        if (slot == null) return new(1, 1, 0, 0);
        Vector2 offset = slot.Offset;
        if (slot.Animation is { } anim)
        {
            Vector2 shift = anim.Scroll * _surfaceTime;
            offset += new Vector2(shift.X % 1, shift.Y % 1);
            var (sin, cos) = MathF.SinCos(MathF.Tau * ((anim.Rotation * _surfaceTime) % 1));
            motion = new(sin, cos - 1, anim.WorldXZ ? 1 : 0, anim.Dissolve);
        }
        return new(slot.Tiling.X, slot.Tiling.Y, offset.X, offset.Y);
    }

    private static bool IsDoubleSided(in Item item, in Matrix4x4 world) =>
        world.GetDeterminant() < 0f || (item.Slot?.DoubleSided ??
            (item.Model is SurfaceModel.Water or SurfaceModel.Foliage || (int)item.Model == 17 ||
                item.Mesh.Extents.X < 1e-4f || item.Mesh.Extents.Y < 1e-4f || item.Mesh.Extents.Z < 1e-4f));

    private DrawCommand MakeDraw(in Item item, IndexSet geometry, ObjectData data, float depth)
    {
        var obj = item.Owner;
        var material = obj.Meshes[item.Index].Material;
        var slot = item.Slot;
        var gpu = item.Mesh;
        var model = item.Model;
        var albedo = MapTexture(slot?.Albedo, srgb: true) ?? gpu.BaseColor;
        var normal = MapTexture(slot?.Normal, srgb: false);
        var orm = MapTexture(slot?.Orm, srgb: false);
        data.Tint = slot?.Tint ?? obj.Tint;
        bool transparent = Blended(slot, data.Tint.W, model);
        data.ObjectFlags.Y = albedo != null ? 1 : 0;
        data.ObjectFlags.Z = normal != null ? slot!.NormalStrength : 0;
        data.ObjectFlags.W = orm != null ? 1 : 0;
        data.Uv = SurfaceTransform(slot, out data.Motion);
        var emissionMap = MapTexture(slot?.EmissionMap, srgb: false);
        var fx = slot?.Animation;
        float pulse = fx is { PulseHz: > 0 } ? .5f + .5f * MathF.Cos(MathF.Tau * _surfaceTime * fx.PulseHz) : 1;
        data.Glow = new(fx?.Fresnel ?? 0, fx?.FresnelPower ?? 4, pulse, emissionMap == null ? 0 : 1);
        data.Material = new Vector4(
            slot is { Roughness: >= 0 } ? slot.Roughness : obj.Roughness < 0 ? material.Roughness : obj.Roughness,
            MetalFactor(obj, item.Index, slot),
            slot is { Emission: >= 0 } ? slot.Emission : material.Emission, (float)model);
        var surface = slot?.Surface;
        ID3D11ShaderResourceView? heightMap=null, detailMap=null, coatNormal=null, coatMask=null;
        if (item.Graphic == null && model != SurfaceModel.Water)
            data.Layer = MaterialLayer(obj,item.Index,slot,transparent,out heightMap,out detailMap,out coatNormal,out coatMask);
        else if (obj.Get<MeshRendererComponent>() is { } receiver)
            data.Layer = default(LayerData) with { Coating = new((receiver.LightingChannels & 7)^1,0,0,0) };
        if (_maskFormat == ToonMaskFormat && model != SurfaceModel.Water && item.Graphic == null)
        {
            var settings = slot?.Toon is { } custom && custom.IsValid() ? custom : ToonSettings.Default;
            var kind = settings.Resolve(material.Name);
            if (kind != ToonMaterialKind.Generic || settings != ToonSettings.Default)
            {
                data.Toon = new((float)kind, settings.Step, settings.Feather, settings.Highlight);
                data.Shade = ToonSettings.Color(settings.ShadeColor);
                data.DeepShade = ToonSettings.Color(settings.DeepShadeColor);
                if (kind == ToonMaterialKind.Skin && obj.Meshes[item.Index].ToonHeadWeights is { } weights)
                    gpu.PrepareHeadWeights(weights);
            }
        }
        // Water bypasses surfaceDetail. Its flow parameters share the same
        // constant and batch key, so different currents never instance together.
        float breaking = 0;
        if (model == SurfaceModel.Water)
        {
            if (obj.Get<WaterFlowComponent>() is { } flow)
            {
                data.Grain = new(flow.Speed, flow.Ripples, flow.Foam,
                    flow.FollowRiver ? RiverWidth(obj.Meshes[item.Index]) : -1);
                if (item.Swell > 0)
                {
                    data.Swell = new(WaterFlow.WaveDirection(data.World,flow.WaveDirection),
                        item.Swell,flow.WaveLength);
                    breaking = flow.Breaking;
                }
            }
        }
        else
        {
            float strength = surface?.GrainStrength ?? SurfaceSettings.DefaultGrain(model);
            var scale = surface?.GrainScale ?? SurfaceSettings.DefaultScale(model);
            data.Grain = new Vector4(scale, strength, Math.Min(.148f, strength * .4f));
            if (surface?.WetLine is float height && float.IsFinite(height))
                data.Swell = new(height, 1, 0, 0);
        }
        var transmission = surface?.Transmission ?? SurfaceSettings.DefaultTransmission(model);
        if (model != SurfaceModel.Water && obj.Get<LayeredMaterialComponent>() is { Backlight: > 0 } thin &&
            (thin.Slot < 0 || thin.Slot == item.Index))
        {
            var extinction = Positive(thin.Absorption) * Bounded(thin.Thickness, 0, 100);
            transmission = Unit(thin.Backlight) * Positive(thin.ScatterColor) *
                new Vector3(MathF.Exp(-extinction.X),MathF.Exp(-extinction.Y),MathF.Exp(-extinction.Z));
        }
        // Both regular and clustered draws pass through here. Opaque water
        // shades forward and uses these channels for wave parameters instead.
        if (!transparent && model != SurfaceModel.Water && transmission != Vector3.Zero)
            _needsTransmission = true;
        data.Transmission = new Vector4(transmission, surface?.Reflection ?? (model == SurfaceModel.Water ? .83f : -1));
        // Water has a dedicated absorption model and only needs transmission.w.
        // Include its mean height in the key so distinct sea levels can batch safely.
        if (item.Swell > 0)
        {
            data.Transmission.X = data.World.M42;
            data.Transmission.Y = 2f / MathF.Sqrt(geometry.Count / 6f);
            data.Transmission.Z = 0;
        }
        float cutoff = transparent || slot?.AlphaMode == MaterialAlphaMode.Opaque ? 0 : slot?.AlphaCutoff ?? .5f;
        data.RenderFlags = new Vector4(transparent ? 1f : 0f, cutoff, 0f, breaking);
        if (item.Graphic != null)
        {
            data.RenderFlags.Z = 1;
            if (item.Graphic is TilemapComponent map && slot?.Albedo is { } atlas)
            {
                data.RenderFlags.Z = 2;
                data.Grain = new(1f / map.Columns, 1f / map.Rows, .5f / atlas.Width, .5f / atlas.Height);
            }
        }
        bool doubleSided = IsDoubleSided(item, data.World);
        ID3D11ShaderResourceView? lightmap = null;
        if (model != SurfaceModel.Water && item.Graphic == null)
        {
            if (!transparent && obj.Get<BakedSurfaceComponent>() is { Lightmap: { Valid: true } map } bake &&
                obj.Get<MeshRendererComponent>()?.BakeMode is not (LightBakeMode.Movable or LightBakeMode.Stationary) &&
                bake.Transform == data.World && bake.Span.X > 0 && bake.Span.Y > 0 && bake.Span.Z > 0)
            {
                lightmap = MapTexture(map);
                data.BakeOrigin = new(bake.Minimum, map.Width / 3f);
                data.BakeScale = new(Vector3.One/bake.Span, Vector3.Dot(bake.Direction, _bakedSun) > .9999f ? 1 : 0);
            }
            // Cel shading only needs an ambient tint. Keep the per-mesh path for
            // that palette without sampling the specular atlas per fragment.
            else if (_maskFormat==ToonMaskFormat && _probes is { Strength:>0, Probes.Length:>0 } set)
            {
                var center=Vector3.Transform(gpu.Center,data.World);
                Vector3 ambient=default;
                float total=0;
                foreach (var sample in set.Probes.AsSpan(0,Math.Min(16,set.Probes.Length)))
                {
                    if (sample?.Reflection is not { Valid:true }) continue;
                    float w=1/(.04f+Vector3.DistanceSquared(center,sample.Position));
                    ambient+=sample.Ambient*(w*w);
                    total+=w*w;
                }
                if (total>0) data.ProbeAmbient=new(ambient/total,Math.Min(1,set.Strength));
            }
        }
        Vector2[]? uv2=null;
        if (slot?.SecondaryUV is { Length: > 0 } coordinates && coordinates.Length==gpu.Source.VertexCount)
        {
            uv2=coordinates;
            int f=(int)slot.UseSecondaryUV;
            data.UvFlags=new(f&1,(f>>1)&1,(f>>2)&1,(f>>3)&1);
        }
        if (MaterialHeatmap && item.Graphic == null)
        {
            // A relative authoring aid. No timing or GPU-instruction claims per pixel.
            int reads = (albedo!=null?1:0)+(normal!=null?1:0)+(orm!=null?1:0)+(emissionMap!=null?1:0)+
                (heightMap!=null?4:0)+(detailMap!=null?1:0)+(slot?.Shader?.Textures.Length??0);
            float cost=Math.Clamp((reads*6+(slot?.Shader?.OperationCount??0)+(transparent?12:0))/48f,0,1);
            data.Tint=cost<.5f ? Vector4.Lerp(new(.12f,.46f,.95f,1),new(.33f,.93f,.55f,1),cost*2)
                : Vector4.Lerp(new(1,.84f,.2f,1),new(.98f,.14f,.08f,1),2*cost-1);
            data.ObjectFlags.Y=0; data.Motion=default; data.RenderFlags=default;
            return new DrawCommand(gpu,geometry,data,null,null,null,Depth:depth,DoubleSided:doubleSided);
        }
        return new DrawCommand(gpu, geometry, data, albedo, normal, orm, Depth: depth, DoubleSided: doubleSided,
            SortingOrder: item.Graphic?.SortingOrder ?? 0, Lightmap:lightmap, EmissionMap:emissionMap, SecondaryUV:uv2,
            HeightMap:heightMap, DetailMap:detailMap, Graph:slot?.Shader, CoatNormal:coatNormal, CoatMask:coatMask);
    }

    private static float MetalFactor(GameObject obj, int index, MaterialSlot? slot) =>
        slot is { Metallic: >= 0 } ? slot.Metallic :
        obj.Metallic < 0 ? obj.Meshes[index].Material.Metallic : obj.Metallic;

    // Only explicit fibrous blends cast partial shadows. Ordinary glass,
    // water films, sprites and overlay meshes must leave the depth map alone.
    private static bool WovenShadow(MaterialSlot? slot) =>
        slot is { AlphaMode: MaterialAlphaMode.Blend, Finish.FiberScatter: > 0 };

    private readonly record struct ShadowMask(float Cutoff, Vector4 Tint, Vector4 UV,
        ID3D11ShaderResourceView? Texture, float Metal, ID3D11ShaderResourceView? Orm, Vector4 Motion = default,
        bool Woven = false);

    private ShadowMask CasterMask(GameObject obj, int index, GpuMesh mesh, bool reflective = false)
    {
        var slot = obj.MaterialSlots.GetValueOrDefault(index);
        bool woven = WovenShadow(slot);
        bool opaque = !woven && (slot?.AlphaMode == MaterialAlphaMode.Opaque || slot?.AlphaCutoff == 0);
        bool dissolve = slot?.Animation is { Dissolve: > 0 };
        if (!reflective && opaque && !dissolve) return default;
        var tint = slot?.Tint ?? obj.Tint;
        var map = MapTexture(slot?.Albedo, srgb:true) ?? mesh.BaseColor;
        if (!reflective && !dissolve && !woven && map == null && !mesh.HasVertexAlpha && tint.W >= 1) return default;
        Vector4 uv = SurfaceTransform(slot, out var motion);
        if (woven && obj.Get<LayeredMaterialComponent>() is { Backlight: > 0 } thin &&
            (thin.Slot < 0 || thin.Slot == index))
            tint.W *= 1 - .55f * Unit(thin.Backlight);
        // The smallest ordered threshold also keeps the depth-only pixel
        // shader enabled when artists have turned off the regular alpha test.
        float cutoff = woven ? 1f/32 : opaque ? 0 : slot?.AlphaCutoff ?? .5f;
        if (!reflective) return new(cutoff, new(0,0,0,tint.W), uv, map, 0, null, motion, woven);
        float metal = MetalFactor(obj, index, slot);
        var orm = metal > 0 ? MapTexture(slot?.Orm, srgb:false) : null;
        return new(cutoff, tint, uv, map, metal, orm, motion, woven);
    }

    // Most depth-only casters need no material information. Keep their hot
    // state together; construct a full command only for a submitted batch.
    private readonly record struct ShadowCaster(GpuMesh Mesh, IndexSet Geometry, Matrix4x4 World,
        int Kind, int Revision, int MaskIndex);

    // Each cascade caches its own depth map and caster list. Camera-only movement often reuses both.
    private enum ShadowChange { None, Cold, Projection, Casters }
    private sealed partial class ShadowCascade
    {
        public readonly uint Size;
        public readonly ID3D11DepthStencilView Depth;
        public readonly ID3D11ShaderResourceView Resource;
        public bool Reflective { get; private set; }
        public ID3D11RenderTargetView? ReflectorTarget { get; private set; }
        public ID3D11ShaderResourceView? Reflectors { get; private set; }
        public long TargetBytes => (Reflectors == null ? 4L : 8L) * Size * Size;
        public readonly List<ShadowCaster> Draws = new();
        private readonly List<ShadowMask> _masks = new();
        // Only the two sun cascades retain these integer links. A change to a
        // pose or light projection redraws the map but preserves the grouping.
        public (int Next, int Count)[] Links = [];
        public bool LinksValid;
        private int _count, _maskCount;
        private bool _dirty;
        private Matrix4x4 _previous;
        private readonly bool _local;

        public ShadowCascade(Renderer owner, uint size)
        {
            Size = size;
            using var texture = owner._device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless,
                size, size, mipLevels: 1, bindFlags: BindFlags.DepthStencil | BindFlags.ShaderResource));
            Depth = owner.Own(owner._device.CreateDepthStencilView(texture,
                new DepthStencilViewDescription(DepthStencilViewDimension.Texture2D, DepthFormat)));
            Resource = owner.Own(owner._device.CreateShaderResourceView(texture,
                new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.R32_Float, mipLevels: 1)));
        }

        // A local shadow uses one slice of a shared D3D11 depth texture array.
        public ShadowCascade(uint size, ID3D11DepthStencilView depth, ID3D11ShaderResourceView array)
            => (Size, Depth, Resource,_local) = (size, depth, array,true);

        public void PrepareReflectors(Renderer owner)
        {
            if (ReflectorTarget != null) return;
            using var texture = owner._device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm,
                Size, Size, mipLevels: 1, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource));
            ReflectorTarget = owner.Own(owner._device.CreateRenderTargetView(texture));
            Reflectors = owner.Own(owner._device.CreateShaderResourceView(texture));
        }

        public void Begin(bool enabled = true, bool reflective = false, bool trackMotion = false)
        {
            _count = _maskCount = 0;
            if (Reflective != reflective) _dirty = true;
            _trackRegion = trackMotion && enabled && !_dirty && Draws.Count > 0;
            _region = default;
            Reflective = reflective;
            if (enabled || Draws.Count == 0) return;
            Draws.Clear();
            _masks.Clear();
            LinksValid = false;
            _dirty = true;
        }

        // A slot override can change the vertex program without changing the mesh.
        public void Add(GpuMesh mesh, IndexSet geometry, in Matrix4x4 world, int kind, in ShadowMask mask)
        {
            int index = _maskCount++;
            bool same = index < _masks.Count && _masks[index] == mask;
            if (index == _masks.Count) _masks.Add(mask);
            else if (!same) _masks[index] = mask;
            AddDepth(mesh, geometry, world, kind, index, same);
        }

        public void AddDepth(GpuMesh mesh, in IndexSet geometry, in Matrix4x4 world, int kind,
            int maskIndex = -1, bool sameMask = true)
        {
            int i = _count++;
            if (i < Draws.Count)
            {
                ref readonly var old = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Draws)[i];
                if (sameMask && old.MaskIndex == maskIndex && old.Mesh == mesh && old.Kind == kind && old.Geometry == geometry)
                {
                    if (old.World == world && old.Revision == mesh.Revision) return;
                    if (_trackRegion) TrackMove(old,world);
                }
                else _trackRegion = LinksValid = false;
            }
            else _trackRegion = LinksValid = false;
            var caster = new ShadowCaster(mesh, geometry, world, kind, mesh.Revision, maskIndex);
            if (i < Draws.Count) Draws[i] = caster;
            else Draws.Add(caster);
            _dirty = true;
        }

        public ShadowMask Mask(in ShadowCaster caster) => caster.MaskIndex < 0 ? default : _masks[caster.MaskIndex];

        public DrawCommand Command(in ShadowCaster caster)
        {
            var mask = Mask(caster);
            var data = new ObjectData { World = caster.World };
            data.Material.W = caster.Kind;
            data.RenderFlags.X = mask.Woven ? 1 : 0;
            data.RenderFlags.Y = mask.Cutoff;
            data.Tint = mask.Tint;
            data.Material.Y = mask.Metal;
            data.Uv = mask.UV;
            data.Motion = mask.Motion;
            data.ObjectFlags.Y = mask.Texture == null ? 0 : 1;
            data.ObjectFlags.W = mask.Orm == null ? 0 : 1;
            return new DrawCommand(caster.Mesh, caster.Geometry, data, mask.Texture, null, mask.Orm, caster.Revision);
        }

        public bool Changed(Matrix4x4 projection) => Changed(projection,out _);

        public bool Reduced { get; private set; }
        public bool Changed(Matrix4x4 projection,out ShadowChange reason,bool reduced=false)
        {
            reason=ShadowChange.None;
            bool resized=Reduced!=reduced;
            Reduced=reduced;
            if (!resized && !_dirty && _count == Draws.Count)
            {
                if (_previous == projection) return false;
                // An initialized all-far depth slice is projection independent.
                if (_count==0 && _previous!=default && _local)
                {
                    _previous=projection;
                    return false;
                }
            }
            reason=_previous==default ? ShadowChange.Cold :
                resized || _previous!=projection ? ShadowChange.Projection : ShadowChange.Casters;
            if (!_trackRegion || _previous != projection || _count != Draws.Count || _region.Large(Size))
                _region = default;
            if (_maskCount < _masks.Count) _masks.RemoveRange(_maskCount, _masks.Count - _maskCount);
            if (_count < Draws.Count)
            {
                Draws.RemoveRange(_count, Draws.Count - _count);
                LinksValid = false;
            }
            _dirty = false;
            _previous = projection;
            return true;
        }
    }
}
