using System.Globalization;
using System.Numerics;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

public static class ModelLoader
{
    public delegate (byte[]? Bgra, int Width, int Height) DecodeImage(ReadOnlyMemory<byte> content);

    public static GameObject Load(string path, DecodeImage? decode = null)
    {
        var obj = new GameObject(Path.GetFileNameWithoutExtension(path)) { Source = "model" };
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".obj") LoadObj(path, obj);
        else if (ext is ".glb" or ".gltf") LoadGltf(path, obj, decode);
        else throw new NotSupportedException("请选择 .obj、.gltf 或 .glb 模型。");
        if (obj.Meshes.Count == 0) throw new InvalidDataException("模型中没有可渲染的三角形。");
        return obj;
    }

    static void LoadGltf(string path, GameObject obj, DecodeImage? decode)
    {
        var model = ModelRoot.Load(path);
        var scene = model.DefaultScene ?? model.LogicalScenes.FirstOrDefault()
            ?? throw new InvalidDataException("缺少 glTF 场景。");
        if (model.LogicalAnimations.Count != 0)
        {
            var animator = obj.Add(new AnimatorComponent { Data = model.WriteGLB().ToArray() });
            animator.ReadClips(model);
        }
        Dictionary<SharpGLTF.Schema2.Image, TextureMap> images = [];
        Dictionary<(TextureMap?, TextureMap?, float), TextureMap> packedMaps = [];
        TextureMap? Decode(MaterialChannel? channel)
        {
            var image = channel?.Texture?.PrimaryImage;
            if (decode == null || image == null) return null;
            if (images.TryGetValue(image, out var cached)) return cached;
            var (pixels, width, height) = decode(image.Content.Content);
            if (pixels == null) return null;
            var map = new TextureMap(image.Name ?? $"Texture {image.LogicalIndex + 1}", width, height, pixels);
            if (!map.Valid) throw new InvalidDataException("无效的 glTF 贴图尺寸。");
            return images[image] = map;
        }
        static float Factor(MaterialChannel? channel) =>
            channel?.Parameters.FirstOrDefault()?.Value is float value ? value : 1;
        foreach (var node in Node.Flatten(scene))
        {
            if (node.Mesh == null || !Matrix4x4.Invert(node.WorldMatrix, out var inv)) continue;
            Matrix4x4 normals = Matrix4x4.Transpose(inv);
            foreach (var prim in node.Mesh.Primitives)
            {
                var p = prim.GetVertexAccessor("POSITION")?.AsVector3Array();
                if (p == null) continue;
                var ns = prim.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var cs = prim.GetVertexAccessor("COLOR_0")?.AsColorArray(1);
                var baseColor = prim.Material?.FindChannel("BaseColor");
                var mr = prim.Material?.FindChannel("MetallicRoughness");
                var normal = prim.Material?.FindChannel("Normal");
                var occlusion = prim.Material?.FindChannel("Occlusion");
                int texCoord = new[] { baseColor, normal, mr, occlusion }
                    .FirstOrDefault(c => c?.Texture != null)?.TextureCoordinate ?? 0;
                var uv = prim.GetVertexAccessor("TEXCOORD_" + texCoord)?.AsVector2Array();
                var albedo = baseColor?.Color ?? Vector4.One;
                var vertices = new Vertex[p.Count];
                static float Gamma(float v) => MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f);
                for (int i = 0; i < p.Count; i++)
                {
                    var color = albedo * (cs?[i] ?? Vector4.One);
                    vertices[i] = new(Vector3.Transform(p[i], node.WorldMatrix),
                        ns == null ? Vector3.Zero : Unit(Vector3.TransformNormal(ns[i], normals)),
                        new(Gamma(color.X), Gamma(color.Y), Gamma(color.Z), color.W), uv?[i] ?? default);
                }
                var indices = new List<int>();
                foreach (var (a, b, c) in prim.GetTriangleIndices()) indices.AddRange([a, b, c]);
                if (indices.Count == 0) continue;
                var material = new Material(prim.Material?.Name ?? "glTF",
                    mr?.GetFactor("RoughnessFactor") ?? .65f, mr?.GetFactor("MetallicFactor") ?? 0);
                if (ns == null) MakeNormals(vertices, indices);
                var albedoMap = Decode(baseColor);
                var normalMap = Decode(normal);
                var mrMap = Decode(mr);
                var aoMap = Decode(occlusion);
                TextureMap? orm = null;
                if (mrMap != null || aoMap != null)
                {
                    float strength = Math.Clamp(Factor(occlusion), 0, 1);
                    var key = (mrMap, aoMap, strength);
                    if (!packedMaps.TryGetValue(key, out orm))
                        packedMaps[key] = orm = CombineOrm(mrMap, aoMap, strength);
                }
                if (normalMap != null || orm != null)
                    obj.MaterialSlots[obj.Meshes.Count] = new() { Normal = normalMap, NormalStrength = Factor(normal), Orm = orm };
                obj.Meshes.Add(new(vertices, indices.ToArray(), material)
                {
                    BaseColorBgra = albedoMap?.Bgra,
                    TextureWidth = albedoMap?.Width ?? 0,
                    TextureHeight = albedoMap?.Height ?? 0
                });
            }
        }
    }

    // glTF stores metallic in blue and roughness in green. Occlusion can use
    // a separate, differently sized image. Missing channels are neutral (1).
    static TextureMap CombineOrm(TextureMap? mr, TextureMap? ao, float strength)
    {
        if (mr != null && mr == ao && strength == 1) return mr;
        var size = mr ?? ao!;
        int width = size.Width, height = size.Height;
        var result = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                result[i] = mr?.Bgra[i] ?? 255;
                result[i + 1] = mr?.Bgra[i + 1] ?? 255;
                byte red = 255;
                if (ao != null)
                {
                    int ax = (2 * x + 1) * ao.Width / (2 * width), ay = (2 * y + 1) * ao.Height / (2 * height);
                    red = ao.Bgra[(ay * ao.Width + ax) * 4 + 2];
                }
                result[i + 2] = (byte)MathF.Round(255 - strength * (255 - red));
                result[i + 3] = 255;
            }
        }
        return new("ORM", width, height, result);
    }

    static void LoadObj(string path, GameObject obj)
    {
        List<Vector3> points = [], normals = [];
        List<Vector2> uvs = [];
        List<Vertex> vertices = [];
        List<int> indices = [];
        Dictionary<(int, int, int), int> map = [];
        static float F(string v) => float.Parse(v, CultureInfo.InvariantCulture);
        static int Index(string s, int count)
        {
            var i = int.Parse(s, CultureInfo.InvariantCulture);
            return i < 0 ? count + i : i - 1;
        }
        int Get(string str)
        {
            var f = str.Split('/');
            int a = Index(f[0], points.Count);
            int b = f.Length > 1 && f[1].Length > 0 ? Index(f[1], uvs.Count) : -1;
            int c = f.Length > 2 && f[2].Length > 0 ? Index(f[2], normals.Count) : -1;
            if (map.TryGetValue((a, b, c), out var found)) return found;
            map[(a, b, c)] = vertices.Count;
            vertices.Add(new(points[a], c < 0 ? Vector3.Zero : Unit(normals[c]), Vector4.One, b < 0 ? default : uvs[b]));
            return vertices.Count - 1;
        }
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            Vector3 V() => new(F(parts[1]), F(parts[2]), F(parts[3]));
            switch (parts[0])
            {
                case "v": points.Add(V()); break;
                case "vn": normals.Add(V()); break;
                case "vt": uvs.Add(new(F(parts[1]), 1 - F(parts[2]))); break;
                case "f":
                    int first = Get(parts[1]), last = Get(parts[2]);
                    for (int i = 3; i < parts.Length; i++)
                    {
                        int next = Get(parts[i]);
                        indices.AddRange([first, last, next]);
                        last = next;
                    }
                    break;
            }
        }
        if (indices.Count == 0) return;
        var array = vertices.ToArray();
        MakeNormals(array, indices);
        obj.Meshes.Add(new(array, indices.ToArray(), new Material("OBJ")));
    }

    static Vector3 Unit(Vector3 n) => n.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(n);
    internal static void MakeNormals(Vertex[] vertices, IReadOnlyList<int> indices)
    {
        Vector3[] normals = new Vector3[vertices.Length];
        for (int i = 0; i < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var n = Vector3.Cross(vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position);
            normals[a] += n; normals[b] += n; normals[c] += n;
        }
        for (int i = 0; i < vertices.Length; i++)
            if (vertices[i].Normal == default) vertices[i] = vertices[i] with { Normal = Unit(normals[i]) };
    }
}
