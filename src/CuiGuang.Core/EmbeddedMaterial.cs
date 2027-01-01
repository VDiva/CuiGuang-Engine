using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;
using GltfMaterial = SharpGLTF.Schema2.Material;

namespace CuiGuang.Core;

// The ordinary glTF channels remain usable by other tools. A named buffer
// view holds one complete .cgmat, including the editable graph and its maps.
internal static class EmbeddedMaterial
{
    const string Key = "cuiguangMaterial";
    const int MaxPacked = 128 << 20;
    const int MaxExpanded = 512 << 20;

    static void CheckSlot(MaterialAsset asset)
    {
        if (asset.Slots is not { Count: 1 } || asset.Slots.GetValueOrDefault(0) is not { } slot ||
            asset.Graphs == null || asset.Graphs.Keys.Any(i => i != 0) ||
            asset.OriginalAlbedo == null || asset.OriginalAlbedo.Keys.Any(i => i != 0) ||
            !Enum.IsDefined(slot.AlphaMode) || slot.Toon?.IsValid() == false)
            throw new InvalidDataException("模型内嵌材质需要有效的单个材质槽。");
    }

    public static byte[] Encode(MaterialAsset asset)
    {
        CheckSlot(asset);
        using var file = new MemoryStream();
        asset.WriteTo(file);
        CheckSize(file.GetBuffer().AsSpan(0, (int)file.Length));
        return file.ToArray();
    }

    // The gzip trailer is a quick rejection test only. Bound actual reads
    // as well, so an incorrect trailer cannot bypass the decompression limit.
    static int CheckSize(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 18 or > MaxPacked)
            throw new InvalidDataException("模型内嵌材质数据无效或超过 128 MiB。");
        int size = BinaryPrimitives.ReadInt32LittleEndian(data[^4..]);
        if (size is < 1 or > MaxExpanded)
            throw new InvalidDataException("模型内嵌材质解压大小无效或超过 512 MiB。");
        return size;
    }

    public static MaterialAsset Decode(byte[] data)
    {
        int remaining = MaxExpanded;
        return Decode(new ArraySegment<byte>(data), ref remaining);
    }

    static MaterialAsset Decode(ArraySegment<byte> data, ref int remaining)
    {
        int size = CheckSize(data.AsSpan());
        if ((remaining -= size) < 0) throw new InvalidDataException("模型内嵌材质解压总量超过 512 MiB。");
        using var file = new MemoryStream(data.Array!, data.Offset, data.Count, writable: false);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var json = new LimitedInput(gzip, size);
        var asset = MaterialAsset.ReadJson(json);
        if (json.Remaining != 0) throw new InvalidDataException("模型内嵌材质数据不完整。");
        CheckSlot(asset);
        return asset;
    }

    public static void Write(GltfMaterial target, byte[] data)
    {
        long expanded = CheckSize(data);
        var root = target.LogicalParent;
        string name = Key + "-" + Convert.ToHexString(SHA256.HashData(data));
        var view = root.LogicalBufferViews.FirstOrDefault(v => v.Name == name);
        if (view == null)
        {
            foreach (var existing in root.LogicalBufferViews)
                if (existing.Name?.StartsWith(Key + "-", StringComparison.Ordinal) == true)
                    expanded += CheckSize(existing.Content.AsSpan());
            if (expanded > MaxExpanded) throw new InvalidDataException("模型内嵌材质解压总量超过 512 MiB。");
            view = root.UseBufferView(new ArraySegment<byte>(data));
            view.Name = name;
        }
        target.Extras ??= new JsonObject();
        target.Extras[Key] = new JsonObject { ["bufferView"] = view.LogicalIndex, ["name"] = name };
    }

    // The source is an editor convenience only. It never directs the loader
    // to a filesystem path and is not required for rendering the model.
    public static void WriteSource(GltfMaterial target, Guid id, int slot)
    {
        target.Extras ??= new JsonObject();
        target.Extras["cuiguangSourceId"] = id.ToString("N");
        target.Extras["cuiguangSourceSlot"] = slot;
    }

    public static (Guid Id, int Slot)? ReadSource(GltfMaterial? source) =>
        source?.Extras is JsonObject extras && extras["cuiguangSourceId"] is JsonValue guid &&
        guid.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && id != Guid.Empty &&
        extras["cuiguangSourceSlot"] is JsonValue slot && slot.TryGetValue<int>(out int i) && i >= 0
            ? (id, i) : null;

    static BufferView? View(GltfMaterial? source)
    {
        if (source?.Extras is not JsonObject extras || extras[Key] is not JsonObject link ||
            link["name"] is not JsonValue label || !label.TryGetValue<string>(out var name) ||
            !name.StartsWith(Key + "-", StringComparison.Ordinal)) return null;
        var views = source.LogicalParent.LogicalBufferViews;
        if (link["bufferView"] is JsonValue index && index.TryGetValue<int>(out int i) &&
            (uint)i < views.Count && views[i].Name == name) return views[i];
        // Merging models can renumber views without rewriting custom extras.
        return views.FirstOrDefault(v => v.Name == name);
    }

    public static byte[]? Read(GltfMaterial? source)
    {
        if (View(source) is not { } view) return null;
        CheckSize(view.Content.AsSpan());
        return view.Content.ToArray();
    }

    // Decode once per shared view, even for instanced or multi-part meshes.
    internal sealed class Reader
    {
        readonly Dictionary<ArraySegment<byte>, MaterialAsset> materials = [];
        readonly Dictionary<string, MaterialAsset> snapshots = [];
        int remaining = MaxExpanded;

        public MaterialAsset? Get(GltfMaterial? source) => View(source) is { } view ? Decode(view.Content) : null;
        // JSON snapshots have distinct byte arrays even when several slots
        // use the same asset. Do not retain these temporary input buffers.
        public MaterialAsset Decode(byte[] data)
        {
            CheckSize(data);
            string hash = Convert.ToHexString(SHA256.HashData(data));
            if (!snapshots.TryGetValue(hash, out var asset))
                snapshots.Add(hash, asset = EmbeddedMaterial.Decode(new(data), ref remaining));
            return asset;
        }
        MaterialAsset Decode(ArraySegment<byte> data)
        {
            if (!materials.TryGetValue(data, out var asset))
                materials.Add(data, asset = EmbeddedMaterial.Decode(data, ref remaining));
            return asset;
        }
    }

    sealed class LimitedInput(Stream stream, int size) : Stream
    {
        public int Remaining { get; private set; } = size;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int read = stream.Read(buffer[..Math.Min(buffer.Length, Remaining + 1)]);
            if ((Remaining -= read) < 0) throw new InvalidDataException("模型内嵌材质解压大小与声明不符。");
            return read;
        }
    }
}
