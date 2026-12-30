using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public const int MaxLocalLights = 16;
    public int ActiveLightCount { get; private set; }
    public int ShadowMapUpdates { get; private set; }

    // Keep in sync with LocalLight and the Frame cbuffer in Scene.hlsl.
    private struct LocalLight
    {
        public Vector4 PositionRange, RadianceInner, AxisOuter;
    }

    [InlineArray(MaxLocalLights)]
    private struct LocalLightArray
    {
        private LocalLight _first;
    }

    private readonly HashSet<GameObject> _selection = new();
    private readonly EnvironmentComponent _defaults = new();
    private ID3D11ShaderResourceView? _panorama;
    private sealed class UploadedMap(ID3D11ShaderResourceView view)
    {
        public readonly ID3D11ShaderResourceView View = view;
        public int LastUsed;
    }

    private readonly Dictionary<TextureMap, UploadedMap> _maps = new(ReferenceEqualityComparer.Instance);
    private readonly List<TextureMap> _unusedMaps = new();

    private ID3D11ShaderResourceView? MapTexture(TextureMap? texture)
    {
        if (texture is not { Valid: true }) return null;
        if (!_maps.TryGetValue(texture, out var gpu))
        {
            gpu = new(UploadTexture(_device, _context, texture.Bgra, texture.Width, texture.Height));
            _maps.Add(texture, gpu);
        }
        gpu.LastUsed = _frameNumber;
        return gpu.View;
    }

    private void EvictMaps()
    {
        foreach (var (texture, gpu) in _maps)
        {
            // Keep recently culled maps warm briefly to avoid reupload at the viewport edge.
            if (_frameNumber - gpu.LastUsed <= 90) continue;
            gpu.View.Dispose();
            _unusedMaps.Add(texture);
        }
        foreach (var texture in _unusedMaps) _maps.Remove(texture);
        _unusedMaps.Clear();
    }

    private bool IsSelected(GameObject obj)
    {
        if (_selection.Count == 0) return false;
        for (GameObject? p = obj; p != null; p = p.Parent)
            if (_selection.Contains(p)) return true;
        return false;
    }

    private void BeginLighting(Scene scene, RenderFrame input, ref FrameData frame)
    {
        ActiveLightCount = ShadowMapUpdates = 0;
        _selection.Clear();
        if (input.Selected != null) _selection.Add(input.Selected);
        if (input.Selection != null) _selection.UnionWith(input.Selection);

        var env = _defaults;
        foreach (var item in scene.Objects)
        {
            if (item.Source != World.Light) continue;
            foreach (var component in item.Components)
                if (component is EnvironmentComponent { Enabled: true } settings) env = settings;
            break;
        }
        _panorama = MapTexture(env.Panorama);
        float level = _panorama == null ? 0 : 1 + MathF.Floor(MathF.Log2(Math.Max(env.Panorama!.Width, env.Panorama.Height)));
        bool cascades = input.Shadows && env.Cascades;
        if (cascades)
            frame.FarLightViewProjection = SunViewProjection(new(frame.SunIntensity.X, frame.SunIntensity.Y, frame.SunIntensity.Z), input, true);
        _instancing = env.Instancing;
        frame.EyeAxis = new(input.View.M13, input.View.M23, input.View.M33, input.Projection.M44 == 1 ? 1 : 0);
        frame.SceneFlags = new(level, 0, 0, cascades ? 1f / FarShadowSize : 0);
        float rotation = env.SkyRotation * GameObject.Rad;
        frame.Sky = new(MathF.Sin(rotation), MathF.Cos(rotation), env.SkyBrightness, env.Ambient);
        frame.Fog = new(env.FogTint, env.FogDensity);
        frame.Effects = new(MathF.Pow(2, Math.Clamp(env.Exposure, -10, 10)), env.Bloom, env.AmbientOcclusion, env.Vignette);
        frame.Grade = new(env.Saturation, env.Contrast, env.Temperature, env.Reflections);
        frame.Lens = new(env.FocusDistance, env.Aperture, input.Wireframe ? 1 : 0, 0);
    }

    private void AddLight(in Matrix4x4 world, LocalLightComponent source, ref FrameData frame)
    {
        if (ActiveLightCount >= MaxLocalLights || source.Range <= 0 || source.Intensity <= 0) return;
        Vector3 forward = default;
        float inner = 0, outer = -2;
        if (source is SpotLightComponent spot)
        {
            forward = Vector3.TransformNormal(-Vector3.UnitZ, world);
            if (forward.LengthSquared() < 1e-12f) return;
            forward = Vector3.Normalize(forward);
            float angle = Math.Clamp(spot.OuterAngle, 1, 179);
            outer = MathF.Cos(angle * .5f * GameObject.Rad);
            inner = MathF.Cos(Math.Clamp(spot.InnerAngle, 0, angle - .1f) * .5f * GameObject.Rad);
        }
        frame.LocalLights[ActiveLightCount++] = new()
        {
            PositionRange = new(world.Translation, source.Range),
            RadianceInner = new(source.Color * source.Intensity, inner),
            AxisOuter = new(forward, outer)
        };
        frame.SceneFlags.Y = ActiveLightCount;
    }

    private DrawCommand MakeDraw(GameObject obj, int index, GpuMesh gpu, IndexSet geometry, ObjectData data)
    {
        var material = obj.Meshes[index].Material;
        var slot = obj.MaterialSlots.GetValueOrDefault(index);
        var albedo = MapTexture(slot?.Albedo) ?? gpu.BaseColor;
        var normal = MapTexture(slot?.Normal);
        var orm = MapTexture(slot?.Orm);
        data.Tint = slot?.Tint ?? obj.Tint;
        data.ObjectFlags.Y = albedo != null ? 1 : 0;
        data.ObjectFlags.Z = normal != null ? slot!.NormalStrength : 0;
        data.ObjectFlags.W = orm != null ? 1 : 0;
        data.Uv = slot == null ? new(1, 1, 0, 0) : new(slot.Tiling.X, slot.Tiling.Y, slot.Offset.X, slot.Offset.Y);
        data.Material = new Vector4(
            slot is { Roughness: >= 0 } ? slot.Roughness : obj.Roughness < 0 ? material.Roughness : obj.Roughness,
            slot is { Metallic: >= 0 } ? slot.Metallic : obj.Metallic < 0 ? material.Metallic : obj.Metallic,
            slot is { Emission: >= 0 } ? slot.Emission : material.Emission, material.Kind);
        return new DrawCommand(gpu, geometry, data, albedo, normal, orm);
    }

    // Each cascade caches its own depth map and caster list. Camera-only movement often reuses both.
    private sealed class ShadowCascade
    {
        public readonly uint Size;
        public readonly ID3D11DepthStencilView Depth;
        public readonly ID3D11ShaderResourceView Resource;
        public readonly List<DrawCommand> Draws = new();
        private readonly List<(GpuMesh Mesh, IndexSet Geometry, Matrix4x4 Transform)> _casters = new();
        private Matrix4x4 _previous;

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

        public bool Changed(Matrix4x4 projection)
        {
            bool changed = projection != _previous || _casters.Count != Draws.Count;
            for (int i = 0; i < Draws.Count && !changed; ++i)
            {
                var draw = Draws[i];
                var old = _casters[i];
                changed = old.Mesh != draw.Mesh || old.Geometry != draw.Geometry || old.Transform != draw.Data.World;
            }
            if (!changed) return false;
            _previous = projection;
            _casters.Clear();
            foreach (var draw in Draws) _casters.Add((draw.Mesh, draw.Geometry, draw.Data.World));
            return true;
        }
    }
}
