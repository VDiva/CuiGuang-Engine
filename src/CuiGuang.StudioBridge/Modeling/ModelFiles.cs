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

// Geometry, skin and animation are standard glTF. Only the editing frame rate
// and bone endpoints need extras, so the player never needs a second importer.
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
                else BuildGlb(model).WriteGLB(stream);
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

    static ModelRoot BuildGlb(ModelDocument doc)
    {
        var glb = ModelRoot.CreateModel();
        glb.Extras = new JsonObject { ["cuiguangFps"] = doc.Fps };
        var scene = glb.UseScene(0);
        var shape = scene.CreateNode();
        shape.Mesh = glb.CreateMesh();
        var prim = shape.Mesh.CreatePrimitive();
        BufferView View<T>(T[] values) where T : unmanaged =>
            glb.UseBufferView(new ArraySegment<byte>(MemoryMarshal.AsBytes(values.AsSpan()).ToArray()));
        void Attribute<T>(string name, T[] values, DimensionType type, EncodingType encoding = EncodingType.FLOAT) where T : unmanaged
        {
            var data = glb.CreateAccessor();
            data.SetVertexData(View(values), 0, doc.Vertices.Count, new AttributeFormat(type, encoding));
            prim.SetVertexAccessor(name, data);
        }
        Attribute("POSITION", doc.Vertices.ToArray(), DimensionType.VEC3);
        Attribute("NORMAL", doc.Normals(), DimensionType.VEC3);
        Attribute("TEXCOORD_0", doc.UV.ToArray(), DimensionType.VEC2);
        var indices = glb.CreateAccessor();
        indices.SetIndexData(View(doc.Indices.ToArray()), 0, doc.Indices.Count, IndexEncodingType.UNSIGNED_INT);
        prim.IndexAccessor = indices;
        if (doc.Bones.Count == 0) return glb;

        var rig = scene.CreateNode();
        var joints = new Node[doc.Bones.Count];
        Node Joint(int i)
        {
            if (joints[i] != null) return joints[i];
            var bone = doc.Bones[i];
            var parent = bone.Parent < 0 ? rig : Joint(bone.Parent);
            var delta = bone.Head - (bone.Parent < 0 ? Vector3.Zero : doc.Bones[bone.Parent].Head);
            var joint = parent.CreateNode(bone.Name);
            joint.LocalTransform = new SharpGLTF.Transforms.AffineTransform(Vector3.One, Quaternion.Identity, delta);
            joint.Extras = new JsonObject { ["cuiguangTail"] = new JsonArray(bone.Tail.X, bone.Tail.Y, bone.Tail.Z) };
            return joints[i] = joint;
        }
        for (int i = 0; i < joints.Length; i++) Joint(i);
        var skin = glb.CreateSkin();
        skin.BindJoints(Matrix4x4.Identity, joints);
        shape.Skin = skin;
        var ids = new ushort[doc.Vertices.Count * 4];
        var weights = new Vector4[doc.Vertices.Count];
        for (int i = 0; i < weights.Length; i++)
        {
            var w = doc.Weights[i];
            ids[i*4] = checked((ushort)w.Joint0);
            ids[i*4+1] = checked((ushort)w.Joint1);
            float a = w.Joint0 == w.Joint1 ? 1 : w.Weight0;
            weights[i] = new(a, 1-a, 0, 0);
        }
        Attribute("JOINTS_0", ids, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT);
        Attribute("WEIGHTS_0", weights, DimensionType.VEC4);
        if (doc.Keys.Count > 0)
        {
            var clip = glb.CreateAnimation("Action");
            for (int i = 0; i < joints.Length; i++)
                clip.CreateRotationChannel(joints[i],
                    doc.Keys.ToDictionary(k => (float)k.Key / doc.Fps, k => Quaternion.Normalize(k.Value[i])), true);
        }
        return glb;
    }
}
