using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly ConditionalWeakTable<GameObject, List<GameObject>> graphicStyles = new();
    readonly List<(int Item, string Address)> graphicRequests = [];
    GameObject? spriteStyle;
    bool _pointSprites;
    readonly AtlasCache _atlasCache = new();

    /// <summary>Soft limit on decoded atlas pixels. The current view and its capture
    /// cameras retain their working set. Unused entries are retired least recently used first.</summary>
    public long AtlasCacheBudgetBytes
    {
        get => _atlasCache.Budget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _atlasCache.Budget = value;
            if (!_drawing && !_captureOnly) TrimAtlases();
        }
    }

    TextureMap? Atlas(string? root, string address) => _atlasCache.Get(address);

    void QueueGraphic2D(GameObject owner, Graphic2DComponent graphic, ref int index, ref GpuMesh? spriteQuad)
    {
        if (graphic is Skeleton2DComponent skeleton)
        {
            var transform = owner.World;
            foreach (var part in skeleton.Parts)
                QueueGraphicMesh(owner, graphic, index++, part.Mesh, part.Local * transform, part.Tint, part.Texture, part.Dynamic);
            return;
        }
        // Keep sprite dimensions in the instance transform. Tilemaps still own mutable streams.
        var sprite = graphic as SpriteRendererComponent;
        var mesh = sprite != null ? SpriteRendererComponent.UnitQuad : graphic.Geometry;
        if (mesh == null) return;
        var world = owner.World;
        var size = sprite?.DrawSize ?? Vector2.One;
        if (size != Vector2.One)
            world = Matrix4x4.CreateScale(size.X, size.Y, 1) * world;
        if (sprite != null)
        {
            // Unit quads have shared bounds and no per-owner vertex streams.
            // Keep singular transforms out of the submitted triangle count.
            index++;
            if (!Matrix4x4.Invert(world, out var inverse)) return;
            spriteQuad ??= PrepareMesh(owner, 0, mesh, stream: false);
            TriangleCount += mesh.Indices.Length / 3;
            graphicRequests.Add((_itemCount, sprite.Texture));
            QueueMesh(owner, 0, spriteQuad, IsSelected(owner), world, Matrix4x4.Transpose(inverse),
                null, 1u, null, SurfaceModel.Standard, sprite, spriteOwner:owner);
            return;
        }
        QueueGraphicMesh(owner, graphic, index++, mesh, world, Vector4.One, graphic.Texture);
    }

    void QueueGraphicMesh(GameObject owner, Graphic2DComponent graphic, int index,
        Mesh mesh, Matrix4x4 world, Vector4 tint, string address, bool dynamicGeometry = false)
    {
        if (!Matrix4x4.Invert(world, out var inverse)) return;
        var styles = graphicStyles.GetValue(owner, _ => []);
        while (styles.Count <= index)
        {
            var style = new GameObject("2D");
            style.MaterialSlots[0] = new() { AlphaMode = MaterialAlphaMode.Blend, DoubleSided = true };
            styles.Add(style);
        }
        var proxy = styles[index];
        proxy.Meshes.Clear();
        proxy.Meshes.Add(mesh);
        var slot = proxy.MaterialSlots[0];
        slot.Tint = owner.Tint * graphic.Tint * tint;
        slot.Albedo = slot.Normal = null;
        var gpu = PrepareMesh(proxy, 0, mesh, stream: dynamicGeometry || graphic is TilemapComponent);
        TriangleCount += mesh.Indices.Length / 3;
        graphicRequests.Add((_itemCount, address));
        QueueMesh(proxy, 0, gpu, IsSelected(owner), world, Matrix4x4.Transpose(inverse),
            null, 1u, slot, SurfaceModel.Standard, graphic, spriteOwner:owner);
    }

    // shadeSprite uses the transformed quad's XY coordinates, not depth.
    // Clamp each light center to a conservative box around all four corners.
    // Treat uncertain/non-finite cases and the radius boundary as lit.
    bool InSpriteLight(in Matrix4x4 world)
    {
        float width = .5f*(MathF.Abs(world.M11)+MathF.Abs(world.M21));
        float height = .5f*(MathF.Abs(world.M12)+MathF.Abs(world.M22));
        for (int i=0; i<_directLights; ++i)
        {
            var light = _spriteLights[i];
            float dx = MathF.Max(0,MathF.Abs(light.X-world.M41)-width);
            float dy = MathF.Max(0,MathF.Abs(light.Y-world.M42)-height);
            float scale = MathF.Abs(world.M41)+MathF.Abs(world.M42)+width+height+light.Z+1;
            float radius = light.Z + .0001f*scale;
            if (!(dx*dx+dy*dy > radius*radius)) return true;
        }
        return false;
    }

    // Per visible item, not per component. Capture cameras may see different
    // lights, and a sprite's transform can change between submissions.
    bool[] _mappedSprites = [];
    string? _sharedSpriteNormal;

    // Each camera requests only its visible parts. Keep prefetch and actual
    // binding on exactly the same transform and lighting decision.
    void BindVisibleGraphics()
    {
        bool whenLit = _spriteNormals == SpriteNormals.WhenLit;
        if (whenLit && _mappedSprites.Length < _itemCount)
            _mappedSprites = new bool[_items.Length];
        bool canShare = false, multipleMaps = false, hasFlatOrUnlit = false;
        string? commonMap = null, receiver = null, otherReceiver = null;
        string? firstAtlas = null, lastAtlas = null;
        foreach (var (i, address) in graphicRequests)
        {
            if ((_masks[i] & 1) == 0) continue;
            var graphic = _items[i].Graphic!;
            // A pending short name has no cache entry until it resolves.
            // Queue it once per view even when thousands of sprites use it.
            if (address != firstAtlas && address != lastAtlas)
            {
                _atlasCache.Start(address);
                if (firstAtlas == null) firstAtlas = address;
                else lastAtlas = address;
            }
            if (graphic is SpriteRendererComponent)
            {
                if (_spriteNormals == SpriteNormals.None) continue;
                if (whenLit)
                {
                    string? normal = graphic.NormalTexture;
                    if (graphic.Unlit || string.IsNullOrWhiteSpace(normal))
                    {
                        _mappedSprites[i] = false;
                        hasFlatOrUnlit = canShare = true;
                        continue;
                    }
                    // A single normal map needs only one positive intersection.
                    // Keep it bound across the light edge, even for sprites that
                    // receive ambient alone. No per-draw fixup is then needed.
                    if (!multipleMaps)
                    {
                        commonMap ??= normal;
                        if (normal == commonMap)
                        {
                            _mappedSprites[i] = true;
                            if (receiver == null && InSpriteLight(_bounds[i].World))
                            {
                                receiver = normal;
                                _atlasCache.Start(normal);
                            }
                            continue;
                        }
                        // A second address can fragment the batch. Restore exact
                        // receiver flags once for the prefix, then test as we go.
                        multipleMaps = true;
                        foreach (var prior in graphicRequests)
                        {
                            int j = prior.Item;
                            if (j == i) break;
                            if ((_masks[j] & 1) == 0 || !_mappedSprites[j] ||
                                _items[j].Graphic is not SpriteRendererComponent) continue;
                            _mappedSprites[j] = receiver != null && InSpriteLight(_bounds[j].World);
                            canShare |= !_mappedSprites[j];
                        }
                    }
                    bool needsMap = InSpriteLight(_bounds[i].World);
                    _mappedSprites[i] = needsMap;
                    canShare |= !needsMap;
                    // Two alternating addresses are common. Avoid a repeated
                    // cache lookup for each receiver of an already queued map.
                    if (!needsMap || normal == receiver || normal == otherReceiver) continue;
                    if (receiver == null) receiver = normal;
                    else otherReceiver = normal;
                }
            }
            _atlasCache.Start(graphic.NormalTexture);
        }
        if (whenLit && receiver == null) _spriteNormals = SpriteNormals.None;
        // Even with multiple authored maps there may be only one in the
        // light. Ambient-only mapped sprites can bind it from the start.
        // Keep per-draw handling for flat, unlit or mixed active receivers.
        _sharedSpriteNormal = multipleMaps && otherReceiver == null && !hasFlatOrUnlit ? receiver : null;
        _mixSpriteNormals = receiver != null && canShare && _sharedSpriteNormal == null;
        foreach (var (i, address) in graphicRequests)
        {
            if ((_masks[i] & 1) == 0 || _items[i].Slot is not { } slot) continue;
            var graphic = _items[i].Graphic!;
            BindGraphicTexture(graphic, address, graphic.NormalTexture, slot);
        }
    }

    void BindGraphicTexture(Graphic2DComponent graphic, string address, string? normal, MaterialSlot slot)
    {
        var texture = _atlasCache.Get(address);
        // Point sampling already isolates adjacent frames. ApplyUV uses this
        // distinction to avoid stretching first/last pixels at integer zoom.
        slot.Albedo = _pointSprites ? null : texture;
        slot.Normal = _atlasCache.Get(normal);
        graphic.ApplyUV(slot);
        slot.Albedo = texture;
    }

    // Only visible quads need material state. MakeDraw copies its inputs to
    // constants and GPU views, so the next sprite can reuse this scratch slot.
    DrawCommand MakeSpriteDraw(int index, in Item item, SpriteRendererComponent sprite, IndexSet geometry,
        ObjectData data, float depth)
    {
        var proxy = spriteStyle ??= new GameObject("2D")
        {
            Meshes = { SpriteRendererComponent.UnitQuad },
            MaterialSlots = { [0] = new() { AlphaMode = MaterialAlphaMode.Blend, DoubleSided = true } }
        };
        var slot = proxy.MaterialSlots[0];
        slot.Tint = item.Owner.Tint * sprite.Tint;
        try
        {
            bool mapped = _spriteNormals == SpriteNormals.Always ||
                (_spriteNormals == SpriteNormals.WhenLit && _mappedSprites[index]);
            BindGraphicTexture(sprite, sprite.Texture, _sharedSpriteNormal ?? (mapped ? sprite.NormalTexture : null), slot);
            return MakeDraw(item with { Owner = proxy, Slot = slot }, geometry, data, depth);
        }
        finally { slot.Albedo = slot.Normal = null; }
    }
}
