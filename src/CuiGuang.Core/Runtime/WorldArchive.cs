using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using ZipMethod = ICSharpCode.SharpZipLib.Zip.CompressionMethod;

namespace CuiGuang.Runtime;

/// <summary>Address assets by archive key. Entries are streamed, never extracted to their path.</summary>
public sealed class AssetPack
{
    readonly string path;
    const long MaxBytes = 512L * 1024 * 1024;
    public IReadOnlyList<string> Keys { get; }
    public AssetPack(string file)
    {
        path = Path.GetFullPath(file);
        using var zip = ZipFile.OpenRead(path);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
            if (!names.Add(Key(entry.FullName)) || entry.Length > MaxBytes || names.Count > 65536)
                throw new InvalidDataException("资源包有重复条目或超出容量限制");
        Keys = names.Order().ToArray();
    }

    static string Key(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length is < 1 or > 512 || key.Contains('\\') || key.Contains(':') ||
            key.Split('/').Any(x => x is "." or ".." || string.IsNullOrWhiteSpace(x)))
            throw new InvalidDataException("资源包路径无效");
        return key;
    }

    public static Task BuildAsync(string destination, IReadOnlyDictionary<string,string> files,
        CancellationToken token = default) => Task.Run(() =>
    {
        Write(destination, (zip, ct) =>
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name,file) in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!used.Add(Key(name)) || used.Count > 65536) throw new InvalidDataException("资源数量或键名无效");
                using var input = File.OpenRead(file);
                if (input.Length > MaxBytes) throw new InvalidDataException("单个资源最大 512 MiB");
                // Keep video bytes directly addressable for seeks during playback.
                var level = RuntimeAssets.Video(Path.GetExtension(name).ToLowerInvariant())
                    ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
                using var target = zip.CreateEntry(name, level).Open();
                input.CopyToAsync(target, ct).GetAwaiter().GetResult();
            }
        },token);
    },token);

    internal static void Write(string destination, Action<ZipArchive,CancellationToken> build, CancellationToken token)
    {
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create)) build(zip,token);
            token.ThrowIfCancellationRequested();
            File.Move(tmp,destination,true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Open an independent, seekable entry. Dispose it to release the archive handle.</summary>
    public Stream OpenStream(string key)
    {
        Key(key);
        var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(path);
        try
        {
            int index = zip.FindEntry(key, ignoreCase:false);
            if (index < 0) throw new FileNotFoundException("资源包中不存在 " + key);
            var entry = zip[index];
            if (zip.Count > 65536 || entry.Size is < 0 or > MaxBytes)
                throw new InvalidDataException("资源超出限制");
            if (entry.IsCrypted || entry.CompressionMethod is not (ZipMethod.Stored or ZipMethod.Deflated) ||
                entry.CompressionMethod == ZipMethod.Stored && entry.CompressedSize != entry.Size)
                throw new InvalidDataException("资源包条目格式无效或不支持。");
            return new AssetPackStream(zip, index, entry.Size);
        }
        catch { zip.Close(); throw; }
    }

    internal T Read<T>(string key, Func<Stream,T> decode)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry(Key(key)) ?? throw new FileNotFoundException("资源包中不存在 " + key);
        if (entry.Length > MaxBytes) throw new InvalidDataException("资源超出限制");
        using var stream = entry.Open();
        return decode(stream);
    }
    public Task<byte[]> ReadAsync(string key, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(Key(key)) ?? throw new FileNotFoundException(key);
            if (entry.Length > MaxBytes) throw new InvalidDataException("资源超出限制");
            using var stream = entry.Open();
            var buffer = new byte[(int)entry.Length];
            await stream.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
            return buffer;
        }, token);
    public Task<Scene> LoadSceneAsync(string key, CancellationToken token = default) =>
        Task.Run(() => { var result = Read(key, SceneFile.Read); token.ThrowIfCancellationRequested(); return result; }, token);
}

public readonly record struct Cell(int X, int Z)
{
    public static Cell At(Vector3 p, float size) =>
        new(checked((int)MathF.Floor(p.X / size)),checked((int)MathF.Floor(p.Z / size)));
    internal string Path => $"cells/{X}_{Z}.cgs";
}

/// <summary>Partitions root hierarchies and the static geometry of world plans.</summary>
public sealed class WorldArchive
{
    sealed record Index(int Version, float Size, Cell[] Cells, Dictionary<string,Dictionary<int,int>>? Parents);
    readonly Dictionary<string,Dictionary<int,int>> parents;
    readonly AssetPack pack;
    readonly HashSet<Cell> cells;
    public float Size { get; }
    public int Count => cells.Count;
    public IEnumerable<Cell> Cells => cells.Select(c=>c);
    public WorldArchive(string path)
    {
        pack = new(path);
        var index = pack.Read("world.json", s => JsonSerializer.Deserialize<Index>(s));
        if (index is not {Version:1, Size:>=1 and <=100000, Cells.Length:<=10000})
            throw new InvalidDataException("无效的世界分区目录");
        Size = index.Size;
        cells = index.Cells.ToHashSet();
        parents = index.Parents ?? [];
        if (cells.Count != index.Cells.Length) throw new InvalidDataException("重复的分区");
    }

    sealed class Fragment
    {
        readonly Dictionary<int,int> indices = [];
        readonly List<Vertex> vertices = [];
        readonly List<int> triangles = [];
        public void Add(Mesh mesh,int index)
        {
            if (!indices.TryGetValue(index,out int mapped))
            {
                indices.Add(index,mapped=vertices.Count);
                vertices.Add(mesh.Vertices[index]);
            }
            triangles.Add(mapped);
        }
        public Mesh Build(Material material) => new(vertices.ToArray(),triangles.ToArray(),material);
    }

    // Generated terrain and foliage are often large, single meshes. Partition their
    // triangles in world space while preserving the original local vertices and normals.
    static IEnumerable<(Cell cell,GameObject proxy)> Fragments(GameObject owner,float size,CancellationToken token)
    {
        var mesh = owner.Meshes[0];
        var transform = owner.World;
        var parts = new Dictionary<Cell,Fragment>();
        for(int i=0;i<mesh.Indices.Length;i+=3)
        {
            if ((i & 4095)==0) token.ThrowIfCancellationRequested();
            int a=mesh.Indices[i], b=mesh.Indices[i+1], c=mesh.Indices[i+2];
            var p=(mesh.Vertices[a].Position+mesh.Vertices[b].Position+mesh.Vertices[c].Position)/3;
            var key=Cell.At(Vector3.Transform(p,transform),size);
            if(!parts.TryGetValue(key,out var part)) parts[key]=part=new();
            part.Add(mesh,a); part.Add(mesh,b); part.Add(mesh,c);
        }
        foreach (var (key,part) in parts)
        {
            var proxy = new GameObject(owner.Name+" · "+key.X+","+key.Z)
            {
                Source=WorldBuilder.Part,Tint=owner.Tint,Metallic=owner.Metallic,Roughness=owner.Roughness,
                MaterialId=owner.MaterialId,MaterialSlots=owner.MaterialSlots,AssetLinks=owner.AssetLinks
            };
            proxy.Meshes.Add(part.Build(mesh.Material));
            if (owner.Get<LodGroupComponent>() is { } lod) proxy.Add(lod.Clone());
            yield return (key,proxy);
        }
    }

    public static Task BakeAsync(Scene source, string path, float cellSize = 32, CancellationToken token = default)
    {
        if (!(cellSize is >=1 and <=100000)) throw new ArgumentOutOfRangeException(nameof(cellSize));
        var snapshot = source.Clone();
        return Task.Run(() => AssetPack.Write(path,(zip,ct) =>
        {
            var baseScene = new Scene {Name=snapshot.Name, Shadows=snapshot.Shadows, SunIntensity=snapshot.SunIntensity};
            var groups = new Dictionary<Cell,List<GameObject>>();
            var links = new Dictionary<string,Dictionary<int,int>>();
            List<GameObject> Group(Cell cell)
            {
                if(!groups.TryGetValue(cell,out var list)) groups.Add(cell,list=[]);
                return list;
            }
            var rigs = new HashSet<GameObject>();
            foreach (var obj in snapshot.Objects)
            {
                if (obj.Source is not (World.Camera or World.Light) &&
                    !obj.Components.Any(c => c is CameraComponent or LightComponent { Kind: LightKind.Directional })) continue;
                var rig = obj;
                while (rig.Parent != null) rig = rig.Parent;
                rigs.Add(rig);
            }
            foreach (var o in snapshot.Objects)
            {
                ct.ThrowIfCancellationRequested();
                var root = o;
                while (root.Parent != null) root = root.Parent;
                if (rigs.Contains(root)) { baseScene.Objects.Add(o); continue; }
                if (root.Get<WorldKitComponent>()!=null)
                {
                    // Keep the editable height field, colliders, animated routes and weather resident.
                    if (o.Source==WorldBuilder.Part && o.Meshes.Count==1 && o.Meshes[0].BaseColorBgra==null &&
                        o.Components.All(c=>c is ColliderComponent {Static:true} or LodGroupComponent))
                    {
                        foreach (var (key,proxy) in Fragments(o,cellSize,ct))
                        {
                            var group=Group(key);
                            if (!links.TryGetValue(key.Path,out var map)) links[key.Path]=map=[];
                            map.Add(group.Count,baseScene.Objects.Count);
                            group.Add(proxy);
                        }
                        o.Meshes.Clear();
                    }
                    baseScene.Objects.Add(o);
                    continue;
                }
                Group(Cell.At(root.Position,cellSize)).Add(o);
            }
            if (groups.Count>10000) throw new InvalidDataException("分区数量超过 10000，请增大分区尺寸");
            using (var manifest = zip.CreateEntry("world.json").Open())
                JsonSerializer.Serialize(manifest,new Index(1,cellSize,groups.Keys.ToArray(),links));
            void WriteScene(string key, Scene scene)
            {
                ct.ThrowIfCancellationRequested();
                using var stream = zip.CreateEntry(key,CompressionLevel.NoCompression).Open();
                SceneFile.Write(scene,stream);
            }
            WriteScene("base.cgs",baseScene);
            foreach (var (cell,objects) in groups)
            {
                var chunk = new Scene();
                chunk.Objects.AddRange([new GameObject("camera"){Source=World.Camera},new GameObject("light"){Source=World.Light}]);
                chunk.Objects.AddRange(objects);
                WriteScene(cell.Path,chunk);
            }
        },token),token);
    }

    public async Task<WorldStream> OpenAsync(CancellationToken token = default) =>
        new(this,await pack.LoadSceneAsync("base.cgs",token).ConfigureAwait(false));

    public sealed class WorldStream
    {
        readonly WorldArchive archive;
        readonly GameObject[] anchors;
        readonly Dictionary<Cell,List<GameObject>> resident = [];
        readonly SemaphoreSlim update = new(1);
        public Scene Scene { get; }
        public int LoadedCount => resident.Count;
        public Cell[] LoadedCells => resident.Keys.ToArray();
        internal WorldStream(WorldArchive archive, Scene scene) { this.archive = archive; Scene = scene; anchors=scene.Objects.ToArray(); }

        public Task MoveAsync(Vector3 focus, int radius = 1, CancellationToken token = default) =>
            MoveManyAsync([focus], radius: radius, token: token);

        /// <summary>
        /// Keep the union of all players' neighborhoods and optional predicted landing points.
        /// Pass empty collections to release every streamed cell. Anchors always stay resident.
        /// Invoke on the owning synchronization context. No partial changes on I/O error or cancellation.
        /// </summary>
        public async Task MoveManyAsync(IEnumerable<Vector3> focuses, IEnumerable<Vector3>? predictedLandings = null,
            int radius = 1, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(focuses);
            if (radius is <0 or >32) throw new ArgumentOutOfRangeException(nameof(radius));
            // Snapshot mutable player positions before waiting for the previous load.
            var centers = new HashSet<Cell>();
            foreach (var focus in predictedLandings == null ? focuses : focuses.Concat(predictedLandings))
            {
                token.ThrowIfCancellationRequested();
                centers.Add(Cell.At(focus,archive.Size));
            }
            await update.WaitAsync(token);
            try
            {
                var desired = new HashSet<Cell>();
                foreach (var cell in archive.cells)
                    foreach (var center in centers)
                        if (Math.Abs((long)cell.X-center.X)<=radius && Math.Abs((long)cell.Z-center.Z)<=radius)
                        {
                            desired.Add(cell);
                            break;
                        }
                var arrived = new System.Collections.Concurrent.ConcurrentDictionary<Cell,List<GameObject>>();
                var jobs = new JobGraph();
                foreach (var cell in desired.Except(resident.Keys))
                    jobs.Add(cell.Path, async ct =>
                    {
                        var chunk = await archive.pack.LoadSceneAsync(cell.Path,ct).ConfigureAwait(false);
                        chunk.Objects.RemoveAll(o=>o.Source is World.Camera or World.Light);
                        if (chunk.Objects.Any(o=>o.Parent?.Source is World.Camera or World.Light))
                            throw new InvalidDataException("分区不能引用其他分区的父对象");
                        if (archive.parents.TryGetValue(cell.Path,out var links))
                            foreach (var (item,parent) in links)
                            {
                                if ((uint)item>=chunk.Objects.Count || (uint)parent>=anchors.Length)
                                    throw new InvalidDataException("分区网格挂点无效");
                            }
                        arrived[cell] = chunk.Objects;
                    });
                await jobs.RunAsync(4,token);
                token.ThrowIfCancellationRequested();
                var gone = resident.Keys.Except(desired).ToArray();
                var remove = gone.SelectMany(c=>resident[c]).ToHashSet();
                foreach (var obj in remove)
                    if (obj.Parent != null && !remove.Contains(obj.Parent)) obj.Parent = null;
                Scene.Objects.RemoveAll(remove.Contains);
                foreach (var cell in gone) resident.Remove(cell);
                foreach (var (cell,list) in arrived.OrderBy(x=>x.Key.X).ThenBy(x=>x.Key.Z))
                {
                    // Linking a node mutates the anchor's Children collection. Do this only
                    // on the owner thread after all reads and cancellation checks succeed.
                    if (archive.parents.TryGetValue(cell.Path, out var links))
                        foreach (var (item, parent) in links) list[item].Parent = anchors[parent];
                    resident.Add(cell,list);
                    Scene.Objects.AddRange(list);
                }
                if (gone.Length != 0 || !arrived.IsEmpty) Scene.NotifyStructureChanged();
            }
            finally { update.Release(); }
        }
    }
}
