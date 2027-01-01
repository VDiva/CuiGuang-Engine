using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    readonly ConditionalWeakTable<GameObject, List<GameObject>> graphicStyles = new();
    readonly Dictionary<string, AtlasEntry> atlases = new(StringComparer.OrdinalIgnoreCase);
    sealed record AtlasEntry(TextureMap? Map, long Timestamp, long CheckAt);
    AssetIndex? atlasIndex;
    string? atlasRoot;
    long atlasVersion;
    bool _pointSprites;

    TextureMap? Atlas(string? root, string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        if (root != atlasRoot || atlasVersion != Resources.IndexVersion)
        {
            atlases.Clear();
            atlasIndex = null;
            atlasRoot = root;
            atlasVersion = Resources.IndexVersion;
        }
        long now = Environment.TickCount64;
        if (atlases.TryGetValue(address, out var entry) && now < entry.CheckAt) return entry.Map;
        long stamp = 0;
        TextureMap? texture = null;
        try
        {
            byte[] bytes;
            if (string.IsNullOrWhiteSpace(root))
            {
                if (entry != null) return entry.Map;
                bytes = Resources.Load<byte[]>(address) ?? throw new FileNotFoundException("找不到图集。");
            }
            else
            {
                atlasIndex ??= new AssetIndex(root);
                var file = atlasIndex.Find(typeof(byte[]), address, true)!;
                if (!GameFiles.IsPacked(file.FullName)) stamp = File.GetLastWriteTimeUtc(file.FullName).Ticks;
                if (entry != null && stamp == entry.Timestamp)
                {
                    atlases[address] = entry with { CheckAt = now + 1000 };
                    return entry.Map;
                }
                using var stream = atlasIndex.OpenStream(address);
                if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("图集文件超过 32 MiB。");
                bytes = new byte[checked((int)stream.Length)];
                stream.ReadExactly(bytes);
            }
            // Light cookies and probe panoramas share the asset index, hot reload and archive cache.
            if (bytes.AsSpan().StartsWith("#?RADIANCE"u8) || bytes.AsSpan().StartsWith("#?RGBE"u8))
            {
                using var hdr = new MemoryStream(bytes,writable:false);
                texture = RadiancePanorama.Read(hdr,address);
            }
            else
            {
                var data = ImageDecoder.Decode(bytes, out int width, out int height)
                    ?? throw new InvalidDataException("请选择有效的 PNG、JPEG、BMP 或 HDR 贴图，尺寸不超过 4096。");
                texture = new TextureMap(address, width, height, data);
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException
            or UnauthorizedAccessException or InvalidDataException)
        {
            if (entry == null || entry.Map != null) Debug.Log($"贴图 {address} · {error.Message}");
            atlasIndex = null;
        }
        atlases[address] = new(texture, stamp, now + 1000);
        return texture;
    }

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
