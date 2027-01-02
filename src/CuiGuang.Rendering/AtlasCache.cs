using System.Runtime.InteropServices;
using System.Runtime.Loader;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public readonly record struct AtlasStats(string Address, int Width, int Height, long Bytes,
        int LastUsedFrame, bool Visible, bool Pending, string? Error)
    {
        public string[]? Aliases { get; init; }
    }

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
        // Share a single decoder token across cameras and short-lived thumbnail
        // caches. Closing a cache still releases all pixels, queues and watchers.
        // Each decode has its own token, including a read in flight at unload.
        sealed class DecoderSession : SafeHandle
        {
            public static readonly Lazy<DecoderSession> Shared = new(() => new());

            [StructLayout(LayoutKind.Sequential)]
            struct Startup { public uint Version; public nint Callback; public int Background, External; }

            [DllImport("gdiplus.dll", ExactSpelling=true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int GdiplusStartup(out nint token, ref Startup options, nint output);

            [DllImport("gdiplus.dll", ExactSpelling=true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern void GdiplusShutdown(nint token);

            DecoderSession() : base(0,true)
            {
                Startup options = new() { Version=1, External=1 };
                try
                {
                    if (GdiplusStartup(out var token,ref options,0)==0)
                    {
                        SetHandle(token);
                        AssemblyLoadContext.GetLoadContext(typeof(DecoderSession).Assembly)!.Unloading += _ => Dispose();
                    }
                }
                catch (DllNotFoundException) { } // HDR-only hosts can still use the managed decoder.
            }

            public override bool IsInvalid => handle == 0;
            protected override bool ReleaseHandle()
            {
                GdiplusShutdown(handle);
                return true;
            }
        }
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
        readonly Dictionary<string,string> aliases = new(StringComparer.OrdinalIgnoreCase);
        // Two spellings of each length (e.g. both separators) usually cover a
        // sprite run. Always compare the whole address. Cache entries, never
        // pixels: Get still owns first-use recency and reload checks each frame.
        readonly (string? Address, Entry? Entry)[] recent = new (string?, Entry?)[32];
        // Numbered frames frequently have equal-length names. Once both
        // slots fill, keep the first two hot and index only the overflow.
        Dictionary<string,Entry>? overflow;

        void ResetRecent()
        {
            Array.Clear(recent);
            overflow?.Clear();
        }

        Entry? Recent(string address)
        {
            int i = (address.Length & 15) * 2;
            if (address == recent[i].Address) return recent[i].Entry;
            if (address == recent[i+1].Address) return recent[i+1].Entry;
            return recent[i+1].Entry != null && overflow != null && overflow.TryGetValue(address,out var entry)
                ? entry : null;
        }

        void Remember(string address, Entry entry)
        {
            int i = (address.Length & 15) * 2;
            if (recent[i+1].Entry != null)
            {
                overflow ??= new(StringComparer.Ordinal);
                if (overflow.Count < 128) overflow[address] = entry;
                return;
            }
            recent[i+1] = recent[i];
            recent[i] = (address,entry);
        }
        GameArchive? mount;
        FileSystemWatcher? watcher;
        int refreshIndex;
        Task? aliasWarmup;
        readonly Dictionary<string, Task<Result>> reads = new(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> queue = new();
        readonly Queue<string> deferredNames = new();
        readonly HashSet<string> queued = new(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> recency = new();
        public readonly List<TextureMap> Retired = [];
        Lazy<AssetIndex>? index;
        AssetIndex.ByteAliases? byteAliases;
        string? looseRoot;
        string? root;
        long version, frame, now, retryIndexAt;
        bool background;
        int replacements;
        public long Bytes { get; private set; }
        public long Budget = 256L * 1024 * 1024;

        public AtlasStats[] Snapshot()
        {
            var result = new AtlasStats[entries.Count];
            var names = aliases.Count == 0 ? null : aliases.Where(a => a.Key != a.Value)
                .ToLookup(a => a.Value, a => a.Key, StringComparer.OrdinalIgnoreCase);
            int index = 0;
            for (var node = recency.Last; node != null; node = node.Previous)
            {
                var e = entries[node.Value];
                result[index++] = new(node.Value, e.Map?.Width ?? 0, e.Map?.Height ?? 0, e.Map?.StoredByteCount ?? 0,
                    (int)e.LastFrame, e.LastFrame == frame, reads.ContainsKey(node.Value), e.Error)
                    { Aliases = names != null && names.Contains(node.Value) ? names[node.Value].ToArray() : null };
            }
            return result;
        }

        public void Clear(bool retire = false)
        {
            ResetRecent();
            if (retire)
            {
                foreach (var entry in entries.Values)
                    if (entry.Map != null) Retired.Add(entry.Map);
            }
            else Retired.Clear();
            entries.Clear();
            aliases.Clear();
            watcher?.Dispose();
            watcher = null;
            Interlocked.Exchange(ref refreshIndex,0);
            reads.Clear();
            queue.Clear();
            deferredNames.Clear();
            queued.Clear();
            recency.Clear();
            index = null;
            byteAliases = null;
            looseRoot = null;
            aliasWarmup = null;
            Bytes = retryIndexAt = 0;
        }

        public void Begin(string? project, bool backgroundReload)
        {
            ResetRecent();
            frame++;
            now = Environment.TickCount64;
            background = backgroundReload;
            replacements = 0;
            long current = Resources.IndexVersion;
            var archive = string.IsNullOrWhiteSpace(project) ? null : GameFiles.At(project);
            if (project == root && version == current && ReferenceEquals(mount,archive))
            {
                if (Interlocked.Exchange(ref refreshIndex,0) != 0)
                {
                    aliases.Clear();
                    RefreshIndex();
                }
                return;
            }
            bool remounted = project == root && !ReferenceEquals(mount,archive);
            Clear(retire: true);
            mount = archive;
            root = project;
            version = current;
            if (remounted) RefreshIndex();
        }

        void RefreshIndex()
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            string folder = root;
            WatchNames();
            index = new(() => new AssetIndex(folder));
            looseRoot = mount == null && Path.IsPathFullyQualified(folder) ? folder : null;
            byteAliases = null;
            aliasWarmup = null;
        }

        Lazy<AssetIndex>? Index()
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            if (index == null)
            {
                // Observe structural changes from the first read, even when a
                // full path precedes the first short name by several frames.
                WatchNames();
                string folder = root;
                var shared = Resources.CurrentIndex;
                bool bound = shared != null && string.Equals(folder,shared.Root,StringComparison.OrdinalIgnoreCase);
                looseRoot = !bound && mount == null && Path.IsPathFullyQualified(folder) ? folder : null;
                index = new(() => bound ? shared! : new AssetIndex(folder));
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

        // AssetIndex treats both separators as '/'. Resolve the cache key before
        // prefetch as well as binding, without allocating per sprite on a hit.
        string Normalize(string address)
        {
            if (!address.Contains('\\')) return address;
            if (address.Length > 512) return address.Replace('\\', '/');
            Span<char> path = stackalloc char[address.Length];
            address.AsSpan().Replace(path, '\\', '/');
            if (entries.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out var key, out _) ||
                aliases.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out key, out _) ||
                reads.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out key, out _) ||
                queued.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out key)) return key;
            return new string(path);
        }

        // Resolve aliases using the same byte-asset ranking as Read. Full project
        // paths stay on the asynchronous fast path. Never guess from a basename.
        string? AtlasKey(string address, bool prefetch = false)
        {
            address = Normalize(address);
            if (address.StartsWith(AssetIndex.Prefix,StringComparison.OrdinalIgnoreCase) && Path.HasExtension(address))
                return address;
            if (aliases.TryGetValue(address,out var key)) return key;
            try
            {
                var source = Index();
                // Only the owner thread mutates the per-name lookup. File names
                // and extensionless relatives use byte candidates. Metadata IDs,
                // play-session indexes and mounted archives require the full index.
                if (looseRoot != null && source != null && !Guid.TryParseExact(address,"N",out _))
                    source = (byteAliases ??= new(looseRoot,source,null,null)).For(address);
                // A loose project can have thousands of assets. Warm both
                // lazy lookups off-thread, then resolve from that exact index
                // on the owner thread. Only Get must wait for cold pixels.
                if (aliasWarmup != null)
                {
                    if (prefetch && !aliasWarmup.IsCompleted) return null;
                    aliasWarmup.GetAwaiter().GetResult();
                    aliasWarmup = null;
                }
                if (prefetch && source is { IsValueCreated:false })
                {
                    aliasWarmup = WarmAliases(source,address);
                    return null;
                }
                var assets = source?.Value ?? Resources.CurrentIndex;
                var file = assets?.Find(typeof(byte[]),address);
                key = file != null && assets!.Find(typeof(byte[]),file.Relative) == file ? file.Relative : address;
                if (key != address && entries.TryGetValue(address,out var failed) && failed.Map == null)
                {
                    recency.Remove(failed.Node);
                    entries.Remove(address);
                }
                aliases[address] = key;
                return key;
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException
                or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
            {
                return address; // Read publishes diagnostics and preserves the last good pixels.
            }
        }

        static Task WarmAliases(Lazy<AssetIndex> source, string address) => Task.Run(() =>
        {
            try { source.Value.Find(typeof(byte[]),address); }
            catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException
                or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
            {
                // An offscreen request may never be consumed. Read handles
                // the same cached exception if the asset is actually used.
            }
        });

        // Loose projects can gain a second file with the same short name.
        // Rebuild only after a structural edit, outside the watcher callback.
        void WatchNames()
        {
            if (watcher != null || mount != null || string.IsNullOrWhiteSpace(root)) return;
            string folder = Path.Combine(root,"Assets");
            if (!Directory.Exists(folder)) return;
            try
            {
                watcher = new(folder) { IncludeSubdirectories=true,
                    NotifyFilter=NotifyFilters.FileName | NotifyFilters.DirectoryName };
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += Changed;
                watcher.Error += Changed;
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                watcher?.Dispose();
                watcher = null;
            }
            void Changed(object sender, EventArgs args) => Interlocked.Exchange(ref refreshIndex,1);
        }

        public void Start(string? address)
        {
            if (string.IsNullOrEmpty(address) || Recent(address) != null ||
                string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(root)) return;
            if (entries.TryGetValue(address,out var entry))
            {
                if (entry.Map != null) Remember(address,entry);
                return;
            }
            // Repeated sprites can arrive before the first lookup has finished.
            if (deferredNames.Count > 0 && queued.Contains(address)) return;
            var key = AtlasKey(address, prefetch:true);
            if (key == null)
            {
                // While the first short name warms the index, retain the rest
                // of this view's requests instead of decoding them one by one.
                if (queued.Add(address)) deferredNames.Enqueue(address);
                return;
            }
            if (entries.TryGetValue(key,out entry))
            {
                if (entry.Map != null) Remember(address,entry);
                return;
            }
            if (reads.ContainsKey(key) || !queued.Add(key)) return;
            queue.Enqueue(key);
            Pump();
        }

        void Pump(bool resolveNames = false)
        {
            while (reads.Count < MaxReads)
            {
                if (queue.TryDequeue(out var address)) queued.Remove(address);
                else if (resolveNames && deferredNames.TryDequeue(out var name))
                {
                    queued.Remove(name);
                    address = AtlasKey(name)!;
                    if (reads.ContainsKey(address)) continue;
                }
                else break;
                if (entries.ContainsKey(address)) continue;
                var source = Index();
                reads.Add(address, ReadAsync(source,looseRoot,address,null,0));
            }
        }

        // Isolate the worker closure. Creating it in Get allocates even for
        // an empty address or the same cached atlas on the very next sprite.
        static Task<Result> ReadAsync(Lazy<AssetIndex>? source, string? folder, string address, TextureMap? old, long stamp)
            => Task.Run(() => Read(source,folder,address,old,stamp));

        public TextureMap? Get(string? address)
        {
            if (string.IsNullOrEmpty(address)) return null;
            var entry = Recent(address);
            if (entry != null)
            {
                if (entry.LastFrame == frame) return entry.Map;
                address = entry.Node.Value;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(address)) return null;
                string requested = address;
                if (!entries.TryGetValue(address, out entry) || entry.Map == null)
                {
                    address = AtlasKey(address)!;
                    // Only a blocking consumer may resolve deferred names.
                    // Keep a single request inline and fill available workers
                    // for a burst. Aliases still share one read by canonical key.
                    if (deferredNames.Count > 1 && queued.Contains(requested)) Pump(resolveNames:true);
                    entries.TryGetValue(address,out entry);
                }
                if (entry?.Map != null) Remember(requested,entry);
            }
            if (entry != null)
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
                    reads.Add(address, ReadAsync(source,looseRoot,address,old,stamp));
                return old;
            }
            if (defer && (!pending!.IsCompleted || replacements >= 2)) return old;

            var result = pending == null ? Read(source,looseRoot,address,old,stamp) : pending.GetAwaiter().GetResult();
            reads.Remove(address);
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
                    Interlocked.Exchange(ref refreshIndex,1);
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
            // Publish first so aliases that arrive out of order do not start
            // a second decode of the image we just finished.
            if (queue.Count > 0 || deferredNames.Count > 0) Pump(resolveNames:aliasWarmup == null);
            return entry.Map;
        }

        public void Trim()
        {
            ResetRecent();
            queue.Clear();
            deferredNames.Clear();
            queued.Clear();
            if (aliases.Count > 4096) { aliases.Clear(); byteAliases = null; }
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

        static Result Read(Lazy<AssetIndex>? source, string? folder, string address, TextureMap? old, long stamp)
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
                    // Exact loose paths outrank every alias. OpenLooseStream still
                    // checks runtime visibility, directory links and local roots.
                    // A miss can denote an extensionless alias or a packed asset.
                    using var direct = folder != null && address.StartsWith(AssetIndex.Prefix,StringComparison.Ordinal)
                        && AssetIndex.KindOf(Path.GetExtension(address)) == typeof(byte[])
                        ? RuntimeAssets.OpenLooseStream(folder,address) : null;
                    var file = direct == null ? source.Value.Find(typeof(byte[]),address,true)! : null;
                    string path = file?.FullName ?? Path.Combine(folder!,address);
                    long modified = GameFiles.IsPacked(path) ? 0 : File.GetLastWriteTimeUtc(path).Ticks;
                    if (old != null && modified == stamp) return new(old, stamp);
                    stamp = modified;
                    using var indexed = file == null ? null : RuntimeAssets.OpenStream(source.Value.Root!,file.Relative);
                    var stream = direct ?? indexed!;
                    if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("图集文件超过 32 MiB。");
                    bytes = new byte[checked((int)stream.Length)];
                    stream.ReadExactly(bytes);
                }

                if (bytes.AsSpan().StartsWith("#?RADIANCE"u8) || bytes.AsSpan().StartsWith("#?RGBE"u8))
                {
                    using var hdr = new MemoryStream(bytes, writable:false);
                    return new(RadiancePanorama.Read(hdr,address), stamp);
                }
                if (AtlasPng.TryDecode(bytes,address) is { } png) return new(png,stamp);
                if (OperatingSystem.IsWindows()) _ = DecoderSession.Shared.Value;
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
