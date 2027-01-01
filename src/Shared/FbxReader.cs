using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;
using Ufbx.NET;

namespace CuiGuang.Modeling;

// FBX is an authoring format. Build the same in-memory glTF used by the
// inspector, animation tools and player, including files with only a skeleton.
internal sealed partial class FbxReader
{
    const int MaxBytes = 128 << 20;
    readonly ModelRoot model = ModelRoot.CreateModel();
    readonly Dictionary<UfbxNode, Node> nodes = [];
    readonly Dictionary<UfbxMaterial, Material> materials = [];
    readonly Dictionary<UfbxTexture, Image?> images = [];
    readonly Dictionary<Node, UfbxBlendChannel[]> morphs = [];
    readonly string directory;
    readonly ISet<string>? dependencies;
    long bytesLeft, geometryLeft = MaxBytes, trianglesLeft = 2_000_000;

    FbxReader(string file, long length, ISet<string>? dependencies)
    {
        directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        bytesLeft = MaxBytes - length;
        this.dependencies = dependencies;
    }

    public static byte[] Read(string file, ISet<string>? dependencies = null)
    {
        using var input = File.OpenRead(file);
        if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException("FBX 为空或超过 128 MiB。");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        // Never let an FBX request arbitrary files. Resolve texture references
        // separately, confined to the model directory and its subdirectories.
        var options = new UfbxLoadOpts
        {
            FileFormat = UfbxFileFormat.Fbx, LoadExternalFiles = false, NodeDepthLimit = 128,
            TargetAxes = UfbxCoordinateAxes.RightHandedYUp, TargetUnitMeters = 1,
            SpaceConversion = UfbxSpaceConversion.ModifyGeometry,
            GeometryTransformHandling = UfbxGeometryTransformHandling.ModifyGeometry,
            InheritModeHandling = UfbxInheritModeHandling.Compensate,
            GenerateMissingNormals = true, NormalizeNormals = true, CleanSkinWeights = true,
            TempAllocator = new() { MemoryLimit = 512 << 20 },
            ResultAllocator = new() { MemoryLimit = 512 << 20 }
        };
        var error = new UfbxError();
        var scene = UfbxApi.LoadMemory(bytes, options, error)
            ?? throw new InvalidDataException("无法读取 FBX。" + error.Description);
        try { return new FbxReader(file, bytes.Length, dependencies).ConvertScene(scene); }
        finally { UfbxApi.FreeScene(scene); }
    }

    static readonly UTF8Encoding Utf8 = new(false, true);

    // This version of the managed binding exposes binary FBX names as
    // byte-preserving Latin-1 strings. Leave actual Unicode names untouched.
    static string Name(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.All(c => c < 128) || text.Any(c => c > 255)) return text;
        try { return Utf8.GetString(Encoding.Latin1.GetBytes(text)); }
        catch (DecoderFallbackException) { return text; }
    }

    static Vector3 V(UfbxVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    static Quaternion Q(UfbxQuat q) => Quaternion.Normalize(new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
    static Matrix4x4 Matrix(UfbxMatrix m) => new(
        (float)m.M00, (float)m.M10, (float)m.M20, 0,
        (float)m.M01, (float)m.M11, (float)m.M21, 0,
        (float)m.M02, (float)m.M12, (float)m.M22, 0,
        (float)m.M03, (float)m.M13, (float)m.M23, 1);

    byte[] ConvertScene(UfbxScene source)
    {
        if (source.Nodes.Length > 65536 || source.AnimStacks.Length > 1024)
            throw new InvalidDataException("FBX 节点或动画片段数量过多。");
        var scene = model.UseScene(0);
        Node Create(UfbxNode item)
        {
            if (nodes.TryGetValue(item, out var existing)) return existing;
            string name = Name(item.Name);
            var node = item.Parent is { IsRoot: false } parent ? Create(parent).CreateNode(name) : scene.CreateNode(name);
            var t = item.LocalTransform;
            node.LocalTransform = new SharpGLTF.Transforms.AffineTransform(V(t.Scale), Q(t.Rotation), V(t.Translation));
            if (UfbxEvaluate.FindProp(item.Props, "cuiguangTail", out var prop))
            {
                var tail = V(prop.ValueVec3);
                node.Extras = new JsonObject { ["cuiguangTail"] = new JsonArray(tail.X, tail.Y, tail.Z) };
            }
            return nodes[item] = node;
        }
        foreach (var item in source.Nodes)
            if (!item.IsRoot) Create(item);
        foreach (var (item, node) in nodes)
        {
            if (item.Mesh is not { NumTriangles: > 0 } mesh) continue;
            if ((trianglesLeft -= mesh.NumTriangles) < 0 || mesh.MaxFaceTriangles > 65536)
                throw new InvalidDataException("FBX 网格过大，请先拆分网格。");
            if (mesh.SkinDeformers.Length > 1)
                throw new InvalidDataException("一个 FBX 网格含多组蒙皮，请先合并蒙皮。");
            var skin = mesh.SkinDeformers.FirstOrDefault();
            // glTF skinned nodes have identity transform. Their mesh placement
            // is already included in the geometry-to-bone bind matrices.
            Node shape = skin == null ? node : scene.CreateNode(node.Name);
            if (skin != null)
            {
                if (skin.Clusters.Length is 0 or > 65535)
                    throw new InvalidDataException("FBX 蒙皮的关节数量无效。");
                var joints = skin.Clusters.Select(c =>
                    (nodes[c.BoneNode ?? throw new InvalidDataException("FBX 蒙皮缺少骨骼。")], Matrix(c.GeometryToBone))).ToArray();
                var binding = model.CreateSkin();
                binding.BindJoints(joints);
                shape.Skin = binding;
            }
            shape.Mesh = model.CreateMesh(node.Name);
            Geometry(item, mesh, shape, skin);
        }
        Animations(source);
        if (model.LogicalMeshes.Count == 0 && model.LogicalAnimations.Count == 0)
            throw new InvalidDataException("FBX 中没有三角网格或动画。");
        var data = model.WriteGLB();
        if (data.Count > MaxBytes) throw new InvalidDataException("转换后的模型超过 128 MiB。");
        return data.ToArray();
    }

    BufferView Buffer<T>(T[] values) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(values.AsSpan());
        if ((geometryLeft -= bytes.Length) < 0) throw new InvalidDataException("FBX 展开后的网格超过 128 MiB。");
        return model.UseBufferView(new ArraySegment<byte>(bytes.ToArray()));
    }

    void Geometry(UfbxNode item, UfbxMesh mesh, Node shape, UfbxSkinDeformer? skin)
    {
        var slots = new Dictionary<uint, List<int>>();
        // A control point may have distinct UVs and normals on each face.
        var unique = new Dictionary<(uint Point, uint UV, uint Normal, uint Color), int>();
        var points = new List<uint>();
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uv = new List<Vector2>();
        var colors = new List<Vector4>();
        var tri = new uint[checked(3 * mesh.MaxFaceTriangles)];
        for (int i = 0; i < mesh.Faces.Length; i++)
        {
            var face = mesh.Faces[i];
            if (face.NumIndices < 3) continue;
            uint slot = mesh.FaceMaterial is { Length: > 0 } ? mesh.FaceMaterial[i] : 0;
            if (!slots.TryGetValue(slot, out var indices)) slots[slot] = indices = [];
            uint count = UfbxTopologyApi.TriangulateFace(tri, tri.Length, mesh, face);
            for (int j = 0; j < 3 * count; j++)
            {
                uint corner = tri[j], p = mesh.VertexIndices[corner];
                uint t = mesh.VertexUv.Exists ? mesh.VertexUv.Indices[corner] : 0;
                uint n = mesh.VertexNormal.Exists ? mesh.VertexNormal.Indices[corner] : 0;
                uint c = mesh.VertexColor.Exists ? mesh.VertexColor.Indices[corner] : 0;
                if (!unique.TryGetValue((p, t, n, c), out int id))
                {
                    if (points.Count >= 2_000_000) throw new InvalidDataException("FBX 展开后的顶点过多。");
                    unique[(p, t, n, c)] = id = points.Count;
                    points.Add(p);
                    positions.Add(V(mesh.Vertices[p]));
                    if (mesh.VertexNormal.Exists)
                    {
                        var normal = V(mesh.VertexNormal.Values[n]);
                        normals.Add(normal.LengthSquared() > 1e-16f ? Vector3.Normalize(normal) : Vector3.UnitY);
                    }
                    if (mesh.VertexUv.Exists)
                    {
                        var tex = mesh.VertexUv.Values[t];
                        uv.Add(new((float)tex.X, 1 - (float)tex.Y));
                    }
                    if (mesh.VertexColor.Exists)
                    {
                        var color = mesh.VertexColor.Values[c];
                        colors.Add(Vector4.Clamp(new((float)color.X, (float)color.Y, (float)color.Z, (float)color.W),
                            Vector4.Zero, Vector4.One));
                    }
                }
                indices.Add(id);
            }
        }
        var attrs = new Dictionary<string, Accessor>();
        Accessor Attribute<T>(T[] values, DimensionType type, EncodingType encoding = EncodingType.FLOAT) where T : unmanaged
        {
            var data = model.CreateAccessor();
            data.SetVertexData(Buffer(values), 0, points.Count, new AttributeFormat(type, encoding));
            return data;
        }
        attrs["POSITION"] = Attribute(positions.ToArray(), DimensionType.VEC3);
        if (normals.Count != 0) attrs["NORMAL"] = Attribute(normals.ToArray(), DimensionType.VEC3);
        if (uv.Count != 0) attrs["TEXCOORD_0"] = Attribute(uv.ToArray(), DimensionType.VEC2);
        if (colors.Count != 0) attrs["COLOR_0"] = Attribute(colors.ToArray(), DimensionType.VEC4);
        if (skin != null)
        {
            int sets = skin.MaxWeightsPerVertex > 4 ? 2 : 1;
            for (int set = 0; set < sets; set++)
            {
                var ids = new ushort[points.Count * 4];
                var weights = new Vector4[points.Count];
                for (int i = 0; i < points.Count; i++)
                {
                    var vertex = skin.Vertices[points[i]];
                    var influences = skin.Weights.AsSpan((int)vertex.WeightBegin, (int)Math.Min(8, vertex.NumWeights));
                    double total = 0;
                    foreach (var influence in influences) total += influence.Weight;
                    if (!(total > 0))
                    {
                        if (set == 0) weights[i].X = 1;
                        continue;
                    }
                    for (int k = set * 4; k < Math.Min(set * 4 + 4, influences.Length); k++)
                    {
                        ids[i * 4 + k % 4] = checked((ushort)influences[k].ClusterIndex);
                        weights[i][k % 4] = (float)(influences[k].Weight / total);
                    }
                }
                attrs["JOINTS_" + set] = Attribute(ids, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT);
                attrs["WEIGHTS_" + set] = Attribute(weights, DimensionType.VEC4);
            }
        }
        var targets = mesh.BlendDeformers.SelectMany(d => d.Channels).Where(c => c.TargetShape != null).ToArray();
        var deltas = new List<Dictionary<string, Accessor>>();
        if (targets.Length > 0)
        {
            morphs[shape] = targets;
            foreach (var channel in targets)
            {
                var offsets = points.Select(p => V(UfbxSkinApi.GetBlendShapeVertexOffset(channel.TargetShape, p))).ToArray();
                deltas.Add(new() { ["POSITION"] = Attribute(offsets, DimensionType.VEC3) });
            }
            shape.Mesh.Extras = new JsonObject { ["targetNames"] = new JsonArray(targets.Select(t =>
                (JsonNode?)JsonValue.Create(Name(t.Name))).ToArray()) };
        }
        var available = item.Materials.Length > 0 ? item.Materials : mesh.Materials;
        // A material may exist as a spare slot without any assigned polygons.
        foreach (var material in available)
            if (material != null) Surface(material);
        foreach (var (slot, indices) in slots)
        {
            var part = shape.Mesh.CreatePrimitive();
            foreach (var (key, attr) in attrs) part.SetVertexAccessor(key, attr);
            for (int i = 0; i < deltas.Count; i++) part.SetMorphTargetAccessors(i, deltas[i]);
            part.IndexAccessor = model.CreateAccessor();
            part.IndexAccessor.SetIndexData(Buffer(indices.ToArray()), 0, indices.Count, IndexEncodingType.UNSIGNED_INT);
            if (slot < available.Length && available[slot] is { } material) part.Material = Surface(material);
        }
        if (targets.Length != 0) shape.Mesh.SetMorphWeights(targets.Select(t => (float)t.Weight).ToArray());
    }
}
