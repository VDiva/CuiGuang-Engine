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
                stamp = File.GetLastWriteTimeUtc(file.FullName).Ticks;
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
            var data = ImageDecoder.Decode(bytes, out int width, out int height)
                ?? throw new InvalidDataException("请选择有效的 PNG、JPEG 或 BMP 图集，尺寸不超过 4096。");
            texture = new TextureMap(address, width, height, data);
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException
            or UnauthorizedAccessException or InvalidDataException)
        {
            if (entry == null || entry.Map != null) Debug.Log($"2D 图集 {address} · {error.Message}");
            atlasIndex = null;
        }
        atlases[address] = new(texture, stamp, now + 1000);
        return texture;
    }

    void QueueGraphic2D(GameObject owner, Graphic2DComponent graphic, int index, string? root)
    {
        if (graphic.Geometry is not { } mesh || !Matrix4x4.Invert(owner.World, out var inverse)) return;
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
        slot.Tint = owner.Tint * graphic.Tint;
        slot.Albedo = Atlas(root, graphic.Texture);
        graphic.ApplyUV(slot);
        var gpu = PrepareMesh(proxy, 0, mesh, stream: true);
        TriangleCount += mesh.Indices.Length / 3;
        QueueMesh(proxy, 0, gpu, IsSelected(owner), owner.World, Matrix4x4.Transpose(inverse),
            null, 1u, slot, SurfaceModel.Standard, graphic);
    }
}
