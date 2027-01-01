using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// Only unsupported rig/animation features should trigger the explicit offer
// to open a static copy. Invalid files and resource limits remain hard errors.
internal sealed class ModelFeaturesException(string message) : Exception(message);

// Geometry, materials, skin and animation are standard glTF. Editor extras
// preserve frame rate, bone endpoints and topology across material boundaries.
internal static partial class ModelFiles
{
    public static ModelDocument Load(string path) => Load(path, staticMesh: false);
    public static ModelDocument LoadStatic(string path) => Load(path, staticMesh: true);

    static ModelDocument Load(string path, bool staticMesh)
    {
        if (new FileInfo(path).Length > 128L << 20) throw new InvalidDataException("工作台支持最大 128 MiB 的模型。");
        var doc = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".glb" or ".gltf" => ReadGltf(Path.GetFullPath(path), staticMesh),
            ".obj" => ReadObj(path),
            _ => throw new InvalidDataException("请选择 GLB、glTF 或 OBJ 文件。")
        };
        CheckMesh(doc);
        return doc;
    }

    static void CheckMesh(ModelDocument doc)
    {
        if (doc.Indices.Count == 0) throw new InvalidDataException("模型中没有三角面。");
        doc.Validate();
    }

    // The editor stages each save in a new file before replacing its own asset.
    public static void Save(ModelDocument model, string path)
    {
        CheckMesh(model);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".glb" or ".obj")) throw new InvalidDataException("请选择 GLB 或 OBJ 格式。");
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            {
                if (extension == ".obj") WriteObj(model, stream);
                else
                {
                    BuildGlb(model).WriteGLB(stream);
                    if (stream.Length > 128L << 20)
                        throw new InvalidDataException("GLB 超过 128 MiB，请减小贴图或网格后再保存。");
                }
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    static ModelDocument ReadObj(string path)
    {
        // Use the same face triangulation, negative indices and UV seams as the player.
        var doc = new ModelDocument();
        foreach (var mesh in ModelLoader.Load(path).Meshes)
        {
            int offset = doc.Vertices.Count;
            foreach (var vertex in mesh.Vertices)
            {
                doc.Vertices.Add(vertex.Position);
                doc.UV.Add(vertex.UV);
                doc.Weights.Add(new(0, 0, 1));
            }
            foreach (int id in mesh.Indices) doc.Indices.Add(offset + id);
        }
        doc.FaceMaterials.AddRange(Enumerable.Repeat(0, doc.FaceCount));
        return doc;
    }

    static void WriteObj(ModelDocument doc, Stream output)
    {
        using var text = new StreamWriter(output, new UTF8Encoding(false), leaveOpen:true);
        text.WriteLine("# CuiGuang Studio - static mesh");
        foreach (var p in doc.Vertices) text.WriteLine(FormattableString.Invariant($"v {p.X:R} {p.Y:R} {p.Z:R}"));
        foreach (var uv in doc.UV) text.WriteLine(FormattableString.Invariant($"vt {uv.X:R} {1-uv.Y:R}"));
        foreach (var n in doc.Normals()) text.WriteLine(FormattableString.Invariant($"vn {n.X:R} {n.Y:R} {n.Z:R}"));
        for (int i = 0; i < doc.Indices.Count; i += 3)
        {
            int a = doc.Indices[i]+1, b = doc.Indices[i+1]+1, c = doc.Indices[i+2]+1;
            text.WriteLine(FormattableString.Invariant($"f {a}/{a}/{a} {b}/{b}/{b} {c}/{c}/{c}"));
        }
    }

    const string OrderKey = "cuiguangMeshOrder";

    static void WriteMesh(ModelDocument doc, SharpGLTF.Schema2.Mesh mesh)
    {
        var glb = mesh.LogicalParent;
        WriteMaterials(glb, doc);
        var normals = doc.Normals();
        BufferView View<T>(T[] values) where T : unmanaged =>
            glb.UseBufferView(new ArraySegment<byte>(MemoryMarshal.AsBytes(values.AsSpan()).ToArray()));
        // The player builds a vertex stream per primitive. Keep each compact,
        // including the skin attributes, even when a slot only paints one face.
        var groups = Enumerable.Range(0, doc.FaceCount).GroupBy(f => doc.FaceMaterials[f]).OrderBy(g => g.Key).ToArray();
        var order = new List<int>();
        var faces = new List<int>();
        foreach (var group in groups)
        {
            var prim = mesh.CreatePrimitive();
            prim.Material = glb.LogicalMaterials[group.Key];
            int[] vertices, indices;
            if (groups.Length == 1)
            {
                vertices = Enumerable.Range(0, doc.Vertices.Count).ToArray();
                indices = doc.Indices.ToArray();
            }
            else
            {
                var local = new Dictionary<int, int>();
                indices = new int[group.Count() * 3];
                int i = 0;
                foreach (int face in group)
                {
                    faces.Add(face);
                    for (int k = 0; k < 3; ++k)
                    {
                        int vertex = doc.Indices[3 * face + k];
                        local.TryAdd(vertex, local.Count);
                        indices[i++] = local[vertex];
                    }
                }
                if (group == groups[0])
                    foreach (int id in Enumerable.Range(0, doc.Vertices.Count).Except(doc.Indices))
                        local.Add(id, local.Count); // Retain loose vertices once.
                vertices = new int[local.Count];
                foreach (var (id, index) in local) vertices[index] = id;
                order.AddRange(vertices);
            }
            void Attribute<T>(string name, T[] values, DimensionType type, EncodingType encoding = EncodingType.FLOAT) where T : unmanaged
            {
                var data = glb.CreateAccessor();
                data.SetVertexData(View(values), 0, vertices.Length, new AttributeFormat(type, encoding));
                prim.SetVertexAccessor(name, data);
            }
            Attribute("POSITION", vertices.Select(i => doc.Vertices[i]).ToArray(), DimensionType.VEC3);
            Attribute("NORMAL", vertices.Select(i => normals[i]).ToArray(), DimensionType.VEC3);
            Attribute("TEXCOORD_0", vertices.Select(i => doc.UV[i]).ToArray(), DimensionType.VEC2);
            prim.IndexAccessor = glb.CreateAccessor();
            prim.IndexAccessor.SetIndexData(View(indices), 0, indices.Length, IndexEncodingType.UNSIGNED_INT);
            if (doc.Bones.Count == 0) continue;
            int sets = vertices.Any(i => doc.Weights[i].Count > 4) ? 2 : 1;
            for (int set = 0; set < sets; set++)
            {
                var ids = new ushort[vertices.Length * 4];
                var weights = new Vector4[vertices.Length];
                for (int i = 0; i < weights.Length; i++)
                {
                    var w = doc.Weights[vertices[i]];
                    for (int j = 0; j < 4 && set * 4 + j < w.Count; j++)
                    {
                        ids[i*4+j] = checked((ushort)w.Joint(set * 4 + j));
                        weights[i][j] = w.Weight(set * 4 + j);
                    }
                }
                Attribute("JOINTS_" + set, ids, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT);
                Attribute("WEIGHTS_" + set, weights, DimensionType.VEC4);
            }
        }
        if (groups.Length > 1)
        {
            // Only the editor needs to weld shared IDs (never by position) and
            // recover the original triangle order after splitting by material.
            var view = View<int>([doc.Vertices.Count, doc.FaceCount, .. order, .. faces]);
            view.Name = OrderKey;
            mesh.Extras = new JsonObject { [OrderKey] = view.LogicalIndex };
        }
    }

    internal static ModelRoot BuildGlb(ModelDocument doc)
    {
        var glb = ModelRoot.CreateModel();
        // Keep the original global frame rate for older readers. Selection in the
        // editor must not change the exported order or any clip's time base.
        var actions = doc.Clips.Where(action => action.Keys.Count > 0).ToArray();
        glb.Extras = new JsonObject { ["cuiguangFps"] = (actions.FirstOrDefault() ?? doc.Clips[0]).Fps };
        doc.Physics.Write(glb);
        if (doc.Poses.Count > 0)
            glb.Extras["cuiguangPoses"] = System.Text.Json.JsonSerializer.SerializeToNode(doc.Poses, TimelineJson);
        var scene = glb.UseScene(0);
        var shape = scene.CreateNode();
        shape.Mesh = glb.CreateMesh();
        WriteMesh(doc, shape.Mesh);
        if (doc.Bones.Count == 0) return glb;

        var rig = scene.CreateNode();
        var joints = new Node[doc.Bones.Count];
        var offsets = doc.BindOffsets();
        Node Joint(int i)
        {
            if (joints[i] != null) return joints[i];
            var bone = doc.Bones[i];
            var parent = bone.Parent < 0 ? rig : Joint(bone.Parent);
            var joint = parent.CreateNode(bone.Name);
            joint.LocalTransform = new SharpGLTF.Transforms.AffineTransform(bone.RestScale, bone.RestRotation, offsets[i]);
            joint.Extras = new JsonObject { ["cuiguangTail"] = new JsonArray(bone.Tail.X, bone.Tail.Y, bone.Tail.Z) };
            return joints[i] = joint;
        }
        for (int i = 0; i < joints.Length; i++) Joint(i);
        var skin = glb.CreateSkin();
        skin.BindJoints(Matrix4x4.Identity, joints);
        shape.Skin = skin;
        foreach (var action in actions)
        {
            var clip = glb.CreateAnimation(action.Name);
            int last = action.Keys.Keys.Last();
            int end = Math.Max(1, action.TimelineEnd ?? Math.Max(last, Math.Max(
                action.Events.Select(e => e.Frame).DefaultIfEmpty().Max(),
                action.Expressions.Values.Select(c => c.Keys.LastOrDefault()).DefaultIfEmpty().Max())));
            var settings = new JsonObject { ["cuiguangFps"] = action.Fps, ["cuiguangEndFrame"] = end };
            if (action.Events.Count > 0)
                settings["cuiguangEvents"] = System.Text.Json.JsonSerializer.SerializeToNode(action.Events.OrderBy(e => e.Frame), TimelineJson);
            if (action.Expressions.Count > 0)
                settings["cuiguangExpressions"] = System.Text.Json.JsonSerializer.SerializeToNode(action.Expressions, TimelineJson);
            // glTF derives the duration from the last key. Hold the final pose
            // through the requested playback range without adding editor keys.
            if (end > last) settings["cuiguangHoldFrom"] = last;
            clip.Extras = settings;
            WriteKeys(clip, action, joints, last, end);
        }
        return glb;
    }
}
