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

    // Sprites use blended rendering and cast no shadows. Each camera requests its
    // own visible parts, preserving the exact native/managed culling decision.
    void BindVisibleGraphics()
    {
        foreach (var (i, address) in graphicRequests)
        {
            if ((_masks[i] & 1) == 0) continue;
            _atlasCache.Start(address);
            _atlasCache.Start(_items[i].Graphic!.NormalTexture);
        }
        foreach (var (i, address) in graphicRequests)
        {
            if ((_masks[i] & 1) == 0 || _items[i].Slot is not { } slot) continue;
            BindGraphicTexture(_items[i].Graphic!, address, slot);
        }
    }

    void BindGraphicTexture(Graphic2DComponent graphic, string address, MaterialSlot slot)
    {
        var texture = _atlasCache.Get(address);
        // Point sampling already isolates adjacent frames. ApplyUV uses this
        // distinction to avoid stretching first/last pixels at integer zoom.
        slot.Albedo = _pointSprites ? null : texture;
        slot.Normal = _atlasCache.Get(graphic.NormalTexture);
        graphic.ApplyUV(slot);
        slot.Albedo = texture;
    }

    // Only visible quads need material state. MakeDraw copies its inputs to
    // constants and GPU views, so the next sprite can reuse this scratch slot.
    DrawCommand MakeSpriteDraw(in Item item, SpriteRendererComponent sprite, IndexSet geometry,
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
            BindGraphicTexture(sprite, sprite.Texture, slot);
            return MakeDraw(item with { Owner = proxy, Slot = slot }, geometry, data, depth);
        }
        finally { slot.Albedo = slot.Normal = null; }
    }
}
