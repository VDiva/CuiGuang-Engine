using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly ConditionalWeakTable<GameObject, List<GameObject>> graphicStyles = new();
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
            _atlasCache.Trim();
        }
    }

    TextureMap? Atlas(string? root, string address) => _atlasCache.Get(address);

    void QueueGraphic2D(GameObject owner, Graphic2DComponent graphic, ref int index, string? root)
    {
        if (graphic is Skeleton2DComponent skeleton)
        {
            var transform = owner.World;
            foreach (var part in skeleton.Parts)
                QueueGraphicMesh(owner, graphic, index++, root, part.Mesh, part.Local * transform, part.Tint, part.Texture, part.Dynamic);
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
        QueueGraphicMesh(owner, graphic, index++, root, mesh, world, Vector4.One, graphic.Texture);
    }

    void QueueGraphicMesh(GameObject owner, Graphic2DComponent graphic, int index, string? root,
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
        // Point sampling already isolates adjacent frames. Bilinear's half-texel
        // padding would stretch the first and last pixels at integer zoom.
        var texture = Atlas(root, address);
        slot.Albedo = _pointSprites ? null : texture;
        slot.Normal = string.IsNullOrWhiteSpace(graphic.NormalTexture) ? null : Atlas(root, graphic.NormalTexture);
        graphic.ApplyUV(slot);
        slot.Albedo = texture;
        var gpu = PrepareMesh(proxy, 0, mesh, stream: dynamicGeometry || graphic is TilemapComponent);
        TriangleCount += mesh.Indices.Length / 3;
        QueueMesh(proxy, 0, gpu, IsSelected(owner), world, Matrix4x4.Transpose(inverse),
            null, 1u, slot, SurfaceModel.Standard, graphic, spriteOwner:owner);
    }
}
