using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;
using CuiGuang.Modeling;

namespace CuiGuang.Art;

internal sealed class GlbWriter
{
    readonly List<object> views = [], accessors = [], textures = [], images = [], materials = [], meshes = [];
    readonly Dictionary<byte[], int> encoded = [];
    readonly MemoryStream binary = new();
    int atlasSide, atlasCell;

    int View<T>(T[] source) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(source.AsSpan());
        if (binary.Length + bytes.Length > 512L << 20) throw new InvalidDataException("导出网格和贴图超过 512 MiB。");
        views.Add(new { buffer = 0, byteOffset = binary.Position, byteLength = bytes.Length });
        binary.Write(bytes);
        while (binary.Length % 4 != 0) binary.WriteByte(0);
        return views.Count - 1;
    }

    int Accessor<T>(T[] data, string type, float[]? min = null, float[]? max = null) where T : unmanaged
    {
        accessors.Add(new { bufferView = View(data), type, componentType = type == "SCALAR" ? 5125 : 5126, count = data.Length, min, max });
        return accessors.Count - 1;
    }

    int Texture(TextureMap map)
    {
        if (encoded.TryGetValue(map.Bgra, out int index)) return index;
        index = textures.Count;
        images.Add(new { bufferView = View(Images.Png(map)), mimeType = "image/png" });
        textures.Add(new { source = index });
        return encoded[map.Bgra] = index;
    }

    static float[] Three(Vector3 v) => [v.X, v.Y, v.Z];
    static Vector4 Linear(Vector4 value) =>
        new(MathF.Pow(Math.Clamp(value.X, 0, 1), 2.2f), MathF.Pow(Math.Clamp(value.Y, 0, 1), 2.2f),
            MathF.Pow(Math.Clamp(value.Z, 0, 1), 2.2f), Math.Clamp(value.W, 0, 1));

    object Primitive(GameObject owner, int index)
    {
        var mesh = owner.Meshes[index];
        var slot = MeshTools.Effective(owner, index);
        var tint = slot.Tint ?? Vector4.One;
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        if (atlasSide > 0)
        {
            // Separate meshes can share one texture. Reserve one square per
            // primitive and apply world scale only for projection, not export.
            var world = owner.World;
            var points = vertices.Select(v => Vector3.TransformNormal(v.Position, world)).ToArray();
            var (original, uv, triangles) = SmartUv.Project(points, indices);
            var offset = new Vector2(atlasCell % atlasSide, atlasCell / atlasSide);
            atlasCell++;
            vertices = original.Select((id, i) => mesh.Vertices[id] with { UV = (uv[i] + offset) / atlasSide }).ToArray();
            indices = triangles;
            slot.Tiling = Vector2.One;
            slot.Offset = Vector2.Zero;
        }
        var positions = vertices.Select(v => v.Position).ToArray();
        var lo = positions.Aggregate(Vector3.Min);
        var hi = positions.Aggregate(Vector3.Max);
        var attributes = new
        {
            POSITION = Accessor(positions, "VEC3", Three(lo), Three(hi)),
            NORMAL = Accessor(vertices.Select(v => MeshTools.Normal(v.Normal)).ToArray(), "VEC3"),
            COLOR_0 = Accessor(vertices.Select(v => Linear(v.Color * tint)).ToArray(), "VEC4"),
            TEXCOORD_0 = Accessor(vertices.Select(v => v.UV * slot.Tiling + slot.Offset).ToArray(), "VEC2")
        };
        var orm = slot.Orm == null ? null : new { index = Texture(slot.Orm) };
        float glow = Math.Clamp(slot.Emission, 0, 1);
        materials.Add(new
        {
            name = mesh.Material.Name,
            pbrMetallicRoughness = new
            {
                baseColorTexture = slot.Albedo == null ? null : new { index = Texture(slot.Albedo) },
                metallicFactor = Math.Clamp(slot.Metallic, 0, 1), roughnessFactor = Math.Clamp(slot.Roughness, 0, 1),
                metallicRoughnessTexture = orm
            },
            normalTexture = slot.Normal == null ? null : new { index = Texture(slot.Normal), scale = slot.NormalStrength },
            occlusionTexture = orm,
            emissiveFactor = new[] { glow, glow, glow },
            doubleSided = true
        });
        return new { attributes, indices = Accessor(indices, "SCALAR"), material = materials.Count - 1 };
    }

    int? Mesh(GameObject owner)
    {
        if (owner.Meshes.Count == 0) return null;
        var primitives = Enumerable.Range(0, owner.Meshes.Count).Select(i => Primitive(owner, i)).ToArray();
        meshes.Add(new { name = owner.Name, primitives });
        return meshes.Count - 1;
    }

    public static void Write(Scene scene, string path, bool unwrap = false)
    {
        var writer = new GlbWriter();
        if (unwrap) writer.atlasSide = (int)Math.Ceiling(Math.Sqrt(scene.Objects.Sum(o => o.Meshes.Count)));
        using var binary = writer.binary;
        var indices = scene.Objects.Select((o, i) => (o, i)).ToDictionary(p => p.o, p => p.i);
        var children = scene.Objects.ToLookup(o => o.Parent, o => indices[o]);
        var nodes = scene.Objects.Select(o =>
        {
            var r = o.Rotation * GameObject.Rad;
            var q = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(r.Y, r.X, r.Z));
            return new
            {
                name = o.Name, translation = Three(o.Position), rotation = new[] { q.X, q.Y, q.Z, q.W }, scale = Three(o.Scale),
                children = children.Contains(o) ? children[o].ToArray() : null, mesh = writer.Mesh(o)
            };
        }).ToArray();
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0", generator = "CuiGuang Art" },
            scene = 0, scenes = new[] { new { nodes = children[null].ToArray() } }, nodes,
            meshes = writer.meshes, materials = writer.materials,
            textures = writer.textures.Count > 0 ? writer.textures : null,
            images = writer.images.Count > 0 ? writer.images : null,
            accessors = writer.accessors, bufferViews = writer.views, buffers = new[] { new { byteLength = binary.Length } }
        }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        int padded = (json.Length + 3) & ~3;
        using var output = new BinaryWriter(File.Open(path, FileMode.CreateNew));
        output.Write(0x46546C67); output.Write(2); output.Write(checked(padded + (int)binary.Length + 28));
        output.Write(padded); output.Write(0x4E4F534A); output.Write(json);
        for (int i = json.Length; i < padded; i++) output.Write((byte)32);
        output.Write((int)binary.Length); output.Write(0x004E4942);
        binary.WriteTo(output.BaseStream);
    }
}
