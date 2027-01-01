using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Only the owner thread changes this cache. A worker receives the immutable
    // index and old pixels, never the scene, a component or the D3D11 context.
    sealed class AtlasCache
    {
        const int MaxReads = 4;
        sealed class Entry(string address)
        {
            public readonly LinkedListNode<string> Node = new(address);
            public TextureMap? Map;
            public long Stamp, NextCheck, LastFrame;
        }

        readonly record struct Result(TextureMap? Map, long Stamp, string? Error = null);
        readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Task<Result>> reads = new(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> recency = new();
        Lazy<AssetIndex>? index;
        string? root;
        long version, frame, now, retryIndexAt;
        bool background;
        int replacements;
        public long Bytes { get; private set; }
        public long Budget = 256L * 1024 * 1024;

        public void Clear()
        {
            entries.Clear();
            reads.Clear();
            recency.Clear();
            index = null;
            Bytes = retryIndexAt = 0;
        }

        public void Begin(string? project, bool backgroundReload)
        {
            frame++;
            now = Environment.TickCount64;
            background = backgroundReload;
            replacements = 0;
            long current = Resources.IndexVersion;
            if (project == root && version == current) return;
            Clear();
            root = project;
            version = current;
        }

        Lazy<AssetIndex>? Index()
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            if (index == null)
            {
                string folder = root;
                var shared = Resources.CurrentIndex;
                index = new(() => shared != null && string.Equals(folder, shared.Root, StringComparison.OrdinalIgnoreCase)
                    ? shared : new AssetIndex(folder));
            }
            return index;
        }

        // Overlap a small number of cold decodes with scene synchronization.
        // Even blocking thumbnails join the same read and never show a placeholder.
        public void Prefetch(Component component)
        {
            if (reads.Count >= MaxReads || string.IsNullOrWhiteSpace(root)) return;
            switch (component)
            {
                case Graphic2DComponent g: Start(g.Texture); Start(g.NormalTexture); break;
                case TerrainRendererComponent t: Start(t.HeightMap); Start(t.Texture); Start(t.NormalTexture); break;
                case DecalProjectorComponent d: Start(d.Texture); Start(d.NormalTexture); break;
                case SpriteMaskComponent m: Start(m.Texture); break;
                case SpotLightComponent s: Start(s.CookiePath); break;
            }
        }

        void Start(string? address)
        {
            if (string.IsNullOrWhiteSpace(address) || reads.Count >= MaxReads ||
                entries.ContainsKey(address) || reads.ContainsKey(address)) return;
            var source = Index();
            reads.Add(address, Task.Run(() => Read(source, address, null, 0)));
        }

        public TextureMap? Get(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return null;
            if (entries.TryGetValue(address, out var entry))
            {
                if (entry.LastFrame == frame) return entry.Map;
                entry.LastFrame = frame;
                recency.Remove(entry.Node);
                recency.AddLast(entry.Node);
                if (now < entry.NextCheck) return entry.Map;
            }

            var old = entry?.Map;
            long stamp = entry?.Stamp ?? 0;
            var source = Index();
            bool defer = background && old != null && source != null;
            if (!reads.TryGetValue(address, out var pending) && defer)
            {
                // Keep drawing the old image until the replacement has decoded.
                if (reads.Count < MaxReads)
                    reads.Add(address, Task.Run(() => Read(source, address, old, stamp)));
                return old;
            }
            if (defer && (!pending!.IsCompleted || replacements >= 2)) return old;

            var result = pending == null ? Read(source, address, old, stamp) : pending.GetAwaiter().GetResult();
            reads.Remove(address);
            if (result.Error != null)
            {
                if (entry == null || old != null) Debug.Log($"贴图 {address} · {result.Error}");
                // A missing file may appear after import. Multiple bad addresses
                // must not each cause another full project scan on the same frame.
                if (source != null && now >= retryIndexAt)
                {
                    string folder = root!;
                    index = new(() => new AssetIndex(folder));
                    retryIndexAt = now + 1000;
                }
            }
            if (entry == null)
            {
                entry = new(address) { LastFrame = frame };
                recency.AddLast(entry.Node);
                entries.Add(address, entry);
            }
            if (defer && !ReferenceEquals(result.Map, old)) replacements++;
            Bytes += (result.Map?.StoredByteCount ?? 0) - (old?.StoredByteCount ?? 0);
            entry.Map = result.Map;
            entry.Stamp = result.Stamp;
            entry.NextCheck = source == null ? long.MaxValue : now + 1000;
            return entry.Map;
        }

        public void Trim()
        {
            while ((Bytes > Budget || entries.Count > 4096) && recency.First is { } head)
            {
                var entry = entries[head.Value];
                if (entry.LastFrame == frame) break;
                Bytes -= entry.Map?.StoredByteCount ?? 0;
                recency.RemoveFirst();
                entries.Remove(head.Value);
            }
            // A culled or removed receiver should not pin decoded pixels through a Task.
            if (reads.Count == 0) return;
            foreach (var (key, task) in reads)
                if (task.IsCompleted && (!entries.TryGetValue(key, out var e) || e.LastFrame != frame))
                    reads.Remove(key);
        }

        static Result Read(Lazy<AssetIndex>? source, string address, TextureMap? old, long stamp)
        {
            try
            {
                byte[] bytes;
                if (source == null)
                {
                    bytes = Resources.Load<byte[]>(address) ?? throw new FileNotFoundException("找不到图集。");
                }
                else
                {
                    var assets = source.Value;
                    var file = assets.Find(typeof(byte[]), address, true)!;
                    long modified = GameFiles.IsPacked(file.FullName) ? 0 : File.GetLastWriteTimeUtc(file.FullName).Ticks;
                    if (old != null && modified == stamp) return new(old, stamp);
                    stamp = modified;
                    using var stream = RuntimeAssets.OpenStream(assets.Root!, file.Relative);
                    if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("图集文件超过 32 MiB。");
                    bytes = new byte[checked((int)stream.Length)];
                    stream.ReadExactly(bytes);
                }

                if (bytes.AsSpan().StartsWith("#?RADIANCE"u8) || bytes.AsSpan().StartsWith("#?RGBE"u8))
                {
                    using var hdr = new MemoryStream(bytes, writable:false);
                    return new(RadiancePanorama.Read(hdr,address), stamp);
                }
                var data = ImageDecoder.Decode(bytes, out int width, out int height)
                    ?? throw new InvalidDataException("请选择有效的 PNG、JPEG、BMP 或 HDR 贴图，尺寸不超过 4096。");
                return new(new TextureMap(address, width, height, data), stamp);
            }
            catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException
                or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
            {
                return new(null, 0, error.Message);
            }
        }
    }
}
