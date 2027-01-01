using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public readonly record struct AtlasStats(string Address, int Width, int Height, long Bytes,
        int LastUsedFrame, bool Visible, bool Pending, string? Error);

    /// <summary>Render-thread snapshot, most recently used first. Visibility includes
    /// requests by secondary views that share the same decoded image.</summary>
    public AtlasStats[] GetAtlasStats() => _atlasCache.Snapshot();

    // The general-purpose texture cache keys hold strong references to decoded
    // maps. A replaced/evicted atlas can no longer be requested by identity.
    // Retire its views in all cameras *after* submitting the frame that used it.
    void TrimAtlases()
    {
        _atlasCache.Trim();
        foreach (var old in _atlasCache.Retired)
        {
            ReleaseAtlas(old);
            foreach (var capture in _captureTargets) capture.Camera?.ReleaseAtlas(old);
        }
        _atlasCache.Retired.Clear();
    }

    void ReleaseAtlas(TextureMap map)
    {
        if (_maps.Remove((map, true), out var color)) color.View.Dispose();
        if (_maps.Remove((map, false), out var linear)) linear.View.Dispose();
    }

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
            public string? Error;
            public int Failures;
        }

        readonly record struct Result(TextureMap? Map, long Stamp, string? Error = null, bool Missing = false);
        readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Task<Result>> reads = new(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> queue = new();
        readonly HashSet<string> queued = new(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> recency = new();
        public readonly List<TextureMap> Retired = [];
        Lazy<AssetIndex>? index;
        string? root;
        long version, frame, now, retryIndexAt;
        bool background;
        int replacements;
        public long Bytes { get; private set; }
        public long Budget = 256L * 1024 * 1024;

        public AtlasStats[] Snapshot()
        {
            var result = new AtlasStats[entries.Count];
            int index = 0;
            for (var node = recency.Last; node != null; node = node.Previous)
            {
                var e = entries[node.Value];
                result[index++] = new(node.Value, e.Map?.Width ?? 0, e.Map?.Height ?? 0, e.Map?.StoredByteCount ?? 0,
                    (int)e.LastFrame, e.LastFrame == frame, reads.ContainsKey(node.Value), e.Error);
            }
            return result;
        }

        public void Clear(bool retire = false)
        {
            if (retire)
            {
                foreach (var entry in entries.Values)
                    if (entry.Map != null) Retired.Add(entry.Map);
            }
            else Retired.Clear();
            entries.Clear();
            reads.Clear();
            queue.Clear();
            queued.Clear();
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
            Clear(retire: true);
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
            if (string.IsNullOrWhiteSpace(root)) return;
            switch (component)
            {
                case TerrainRendererComponent t: Start(t.HeightMap); Start(t.Texture); Start(t.NormalTexture); break;
                case DecalProjectorComponent d: Start(d.Texture); Start(d.NormalTexture); break;
                case SpriteMaskComponent m: Start(m.Texture); break;
                case SpotLightComponent s: Start(s.CookiePath); break;
            }
        }

        public void Start(string? address)
        {
            if (string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(root) ||
                entries.ContainsKey(address) || reads.ContainsKey(address) || !queued.Add(address)) return;
            queue.Enqueue(address);
            Pump();
        }

        void Pump()
        {
            while (reads.Count < MaxReads && queue.TryDequeue(out var address))
            {
                queued.Remove(address);
                if (entries.ContainsKey(address)) continue;
                var source = Index();
                reads.Add(address, ReadAsync(source, address, null, 0));
            }
        }

        // Isolate the worker closure. Creating it in Get allocates even for
        // an empty address or the same cached atlas on the very next sprite.
        static Task<Result> ReadAsync(Lazy<AssetIndex>? source, string address, TextureMap? old, long stamp)
            => Task.Run(() => Read(source, address, old, stamp));

        public TextureMap? Get(string? address)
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
            long stamp = entry is { Error: not null } ? long.MinValue : entry?.Stamp ?? 0;
            var source = Index();
            bool defer = background && old != null && source != null;
            if (!reads.TryGetValue(address, out var pending) && defer)
            {
                // Keep drawing the old image until the replacement has decoded.
                if (reads.Count < MaxReads)
                    reads.Add(address, ReadAsync(source, address, old, stamp));
                return old;
            }
            if (defer && (!pending!.IsCompleted || replacements >= 2)) return old;

            var result = pending == null ? Read(source, address, old, stamp) : pending.GetAwaiter().GetResult();
            reads.Remove(address);
            if (queue.Count > 0) Pump();
            if (result.Error != null)
            {
                if (entry?.Error != result.Error) Debug.Log($"贴图 {address} · {result.Error}");
                // An importer may replace a file over several writes. Keep the last
                // valid pixels through sharing/decoder errors, but honor deletion.
                if (!result.Missing && old != null) result = result with { Map = old, Stamp = entry!.Stamp };
                // A missing file may appear after import. Multiple bad addresses
                // must not each cause another full project scan on the same frame.
                if (source != null && result.Missing && now >= retryIndexAt)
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
            if (old != null && !ReferenceEquals(result.Map, old)) Retired.Add(old);
            Bytes += (result.Map?.StoredByteCount ?? 0) - (old?.StoredByteCount ?? 0);
            entry.Map = result.Map;
            entry.Stamp = result.Stamp;
            entry.Error = result.Error;
            entry.Failures = result.Error == null ? 0 : Math.Min(4, entry.Failures + 1);
            entry.NextCheck = source == null && result.Error == null ? long.MaxValue :
                now + (1000 << Math.Max(0, entry.Failures - 1));
            return entry.Map;
        }

        public void Trim()
        {
            queue.Clear();
            queued.Clear();
            while ((Bytes > Budget || entries.Count > 4096) && recency.First is { } head)
            {
                var entry = entries[head.Value];
                if (entry.LastFrame == frame) break;
                if (entry.Map != null) Retired.Add(entry.Map);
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
                return new(null, 0, error.Message, error is FileNotFoundException or DirectoryNotFoundException);
            }
        }
    }
}
