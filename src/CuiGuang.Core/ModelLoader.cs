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
                var uv = prim.GetVertexAccessor("TEXCOORD_" + (baseColor?.TextureCoordinate ?? 0))?.AsVector2Array();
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
                var img = baseColor?.Texture?.PrimaryImage;
                (byte[]? pixels, int width, int height) = img != null && decode != null
                    ? decode(img.Content.Content) : (null, 0, 0);
                obj.Meshes.Add(new(vertices, indices.ToArray(), material)
                {
                    BaseColorBgra = pixels,
                    TextureWidth = width,
                    TextureHeight = height
                });
            }
        }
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
    static void MakeNormals(Vertex[] vertices, List<int> indices)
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
