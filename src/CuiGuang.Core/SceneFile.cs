using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CuiGuang.Core;

// CGS1 embeds mesh buffers and textures. A scene remains usable if the source files move.
public static class SceneFile
{
    static readonly JsonSerializerOptions Options = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    const int Magic = 0x31534743;
    const long MaxBytes = 512L * 1024 * 1024;
    public static void Save(Scene scene, string path)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var file = File.Create(temp)) Write(scene, file);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Write(Scene scene, Stream file)
    {
        if (scene.Objects.Count > 10000 || scene.Objects.Any(o => o.Meshes.Count > 10000))
            throw new InvalidDataException("场景中的对象或网格数量超过 10000。");
        var indices = new Dictionary<GameObject, int>();
        foreach (var item in scene.Objects)
            if (!indices.TryAdd(item, indices.Count)) throw new InvalidDataException("场景中有重复的对象引用。");
        var unique = new Dictionary<Mesh, int>();
        long budget = MaxBytes;
        using (var packed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new BinaryWriter(packed))
        {
            writer.Write(Magic);
            writer.Write(scene.Name);
            writer.Write(scene.SunIntensity);
            writer.Write(scene.Shadows);
            writer.Write(scene.Objects.Count);
            foreach (var o in scene.Objects)
            {
                if (o.Parent == null) writer.Write(JsonSerializer.Serialize(o, Options));
                else
                {
                    if (!indices.TryGetValue(o.Parent, out int parent) || o.Source is World.Camera or World.Light)
                        throw new InvalidDataException("场景包含无效的父级。");
                    var data = JsonSerializer.SerializeToNode(o, Options)!.AsObject();
                    data["ParentIndex"] = parent;
                    writer.Write(data.ToJsonString());
                }
                writer.Write(o.Meshes.Count);
                foreach (var m in o.Meshes)
                {
                    // A repeated mesh stores its table index instead of another material/buffer block.
                    if (unique.TryGetValue(m, out int id)) { writer.Write("@" + id); continue; }
                    unique.Add(m, unique.Count);
                    budget -= (long)m.Vertices.Length * Marshal.SizeOf<Vertex>() + m.Indices.Length * 4L + (m.BaseColorBgra?.LongLength ?? 0);
                    if (budget < 0) throw new InvalidDataException("场景资源超过 512 MB，未覆盖原文件。");
                    if (m.Vertices.Length > 8_000_000 || m.Indices.Length > 24_000_000 || m.TextureWidth > 8192 || m.TextureHeight > 8192)
                        throw new InvalidDataException("单个模型或贴图过大，未覆盖原文件。");
                    writer.Write(JsonSerializer.Serialize(m.Material, Options));
                    writer.Write(m.Vertices.Length);
                    writer.Write(MemoryMarshal.AsBytes(m.Vertices.AsSpan()));
                    writer.Write(m.Indices.Length);
                    writer.Write(MemoryMarshal.AsBytes(m.Indices.AsSpan()));
                    writer.Write(m.TextureWidth);
                    writer.Write(m.TextureHeight);
                    if (m.BaseColorBgra != null) writer.Write(m.BaseColorBgra);
                }
            }
        }
    }

    public static Scene Load(string path)
    {
        using var file = File.OpenRead(path);
        var result = Read(file);
        result.SourcePath = Path.GetFullPath(path);
        return result;
    }

    public static Scene Read(Stream file) => Read(file, null);
    internal static Scene Read(Stream file, Action<float>? progress)
    {
        using var packed = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new BinaryReader(packed);
        if (reader.ReadInt32() != Magic) throw new InvalidDataException("无法识别的场景版本。");
        var scene = new Scene { Name = reader.ReadString(), SunIntensity = reader.ReadSingle(), Shadows = reader.ReadBoolean() };
        int Count(int max)
        {
            int n = reader.ReadInt32();
            return n >= 0 && n <= max ? n : throw new InvalidDataException("场景数据超出范围。");
        }
        long budget = MaxBytes;
        var unique = new List<Mesh>();
        T[] Buffer<T>(int n) where T : unmanaged
        {
            budget -= n * (long)Marshal.SizeOf<T>();
            if (budget < 0) throw new InvalidDataException("场景资源超过 512 MB。");
            T[] items = new T[n];
            packed.ReadExactly(MemoryMarshal.AsBytes(items.AsSpan()));
            return items;
        }
        int objects = Count(10000);
        var parents = new int[objects];
        Array.Fill(parents, -1); // Original CGS1 objects have no ParentIndex and remain roots.
        for (int i = 0; i < objects; i++)
        {
            using var data = JsonDocument.Parse(reader.ReadString());
            var o = data.RootElement.Deserialize<GameObject>(Options) ?? throw new InvalidDataException();
            if (o.Name == null || o.Components == null || o.Components.Any(c => c == null))
                throw new InvalidDataException("场景包含无效组件。");
            if (data.RootElement.TryGetProperty("ParentIndex", out var parent))
            {
                if (parent.ValueKind != JsonValueKind.Number || !parent.TryGetInt32(out int index)
                    || (uint)index >= objects || o.Source is World.Camera or World.Light)
                    throw new InvalidDataException("场景包含无效的父级。");
                parents[i] = index;
            }
            int meshes = Count(10000);
            for (int m = 0; m < meshes; m++)
            {
                string entry = reader.ReadString();
                if (entry.StartsWith('@'))
                {
                    if (!int.TryParse(entry.AsSpan(1), out int index) || (uint)index >= unique.Count) throw new InvalidDataException();
                    o.Meshes.Add(unique[index]); continue;
                }
                var mat = JsonSerializer.Deserialize<Material>(entry, Options) ?? throw new InvalidDataException();
                var v = Buffer<Vertex>(Count(8_000_000));
                var t = Buffer<int>(Count(24_000_000));
                if (t.Length == 0 || t.Length % 3 != 0 || t.Any(k => (uint)k >= v.Length)) throw new InvalidDataException();
                int w = Count(8192), h = Count(8192);
                if ((w == 0) != (h == 0)) throw new InvalidDataException();
                o.Meshes.Add(new(v, t, mat) { TextureWidth = w, TextureHeight = h, BaseColorBgra = w == 0 ? null : Buffer<byte>(w * h * 4) });
                unique.Add(o.Meshes[^1]);
            }
            scene.Objects.Add(o);
            progress?.Invoke((i + 1f) / objects);
        }
        if (new[] { World.Camera, World.Light }.Any(id => scene.Objects.Count(o => o.Source == id) != 1))
            throw new InvalidDataException("场景缺少唯一的主摄像机或光源。");
        LinkParents(scene.Objects, parents);
        return scene;
    }

    // Validate even forward references in linear time, without recursing into untrusted input.
    static void LinkParents(List<GameObject> objects, int[] parents)
    {
        var state = new byte[parents.Length]; // 0 unseen, 1 current path, 2 validated
        for (int i = 0; i < objects.Count; i++)
        {
            int p = i;
            while (p >= 0 && state[p] == 0) { state[p] = 1; p = parents[p]; }
            if (p >= 0 && state[p] == 1) throw new InvalidDataException("场景中的父子关系存在循环。");
            for (p = i; p >= 0 && state[p] == 1; p = parents[p]) state[p] = 2;
            if (parents[i] >= 0) objects[i].Parent = objects[parents[i]];
        }
    }
}
