using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelImports
{
    // Keep separate material primitives, joint/weight streams, morph targets
    // and animation channels. No welding or reindexing of skinned vertices.
    internal static byte[] Process(ModelRoot model, Settings options)
    {
        static Vector3 Unit(Vector3 v, Vector3 fallback) =>
            v.LengthSquared() is > 1e-22f and < float.PositiveInfinity ? Vector3.Normalize(v) : fallback;
        foreach (var p in model.LogicalMeshes.SelectMany(m => m.Primitives))
        {
            if (!options.normals && !options.tangents) break;
            if (p.GetVertexAccessor("POSITION")?.AsVector3Array() is not { } vertices) continue;
            var original = p.GetVertexAccessor("NORMAL")?.AsVector3Array();
            bool normals = options.normals || original == null;
            var uv = options.tangents ? p.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array() : null;
            var n = new Vector3[vertices.Count];
            var u = uv == null ? [] : new Vector3[vertices.Count];
            var v = uv == null ? [] : new Vector3[vertices.Count];
            if (!normals)
                for (int i = 0; i < vertices.Count; ++i) n[i] = original![i];
            bool faces = false;
            foreach (var (a,b,c) in p.GetTriangleIndices())
            {
                faces = true;
                var ab = vertices[b] - vertices[a];
                var ac = vertices[c] - vertices[a];
                if (normals)
                {
                    var normal = Vector3.Cross(ab, ac);
                    n[a] += normal; n[b] += normal; n[c] += normal;
                }
                if (uv == null) continue;
                var ds = uv[b] - uv[a];
                var dt = uv[c] - uv[a];
                float det = ds.X * dt.Y - dt.X * ds.Y;
                if (Math.Abs(det) < 1e-12f) continue;
                var tan = (ab * dt.Y - ac * ds.Y) / det;
                var bitan = (ac * ds.X - ab * dt.X) / det;
                u[a] += tan; u[b] += tan; u[c] += tan;
                v[a] += bitan; v[b] += bitan; v[c] += bitan;
            }
            if (!faces) continue;
            void Set<T>(string key, T[] values, DimensionType dimensions) where T : unmanaged
            {
                var data = model.CreateAccessor();
                var bytes = MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
                data.SetVertexData(model.UseBufferView(new ArraySegment<byte>(bytes)), 0, values.Length,
                    new AttributeFormat(dimensions, EncodingType.FLOAT));
                p.SetVertexAccessor(key, data);
            }
            for (int i = 0; i < n.Length; ++i) n[i] = Unit(n[i], Vector3.UnitY);
            if (normals) Set("NORMAL", n, DimensionType.VEC3);
            if (uv == null) continue;
            var t = new Vector4[vertices.Count];
            for (int i = 0; i < n.Length; ++i)
            {
                var axis = Math.Abs(n[i].Y) < .95f ? Vector3.UnitY : Vector3.UnitZ;
                var tangent = Unit(u[i] - n[i] * Vector3.Dot(n[i],u[i]), Vector3.Normalize(Vector3.Cross(axis, n[i])));
                t[i] = new(tangent, Vector3.Dot(Vector3.Cross(n[i], tangent), v[i]) < 0 ? -1 : 1);
            }
            Set("TANGENT", t, DimensionType.VEC4);
        }
        var glb = model.WriteGLB().ToArray();
        return options.compact ? Compact(glb) : glb;
    }

    // Pack eligible isolated 32-bit triangle index streams without quantizing
    // coordinates. Preserve buffer view IDs so other accessors remain valid.
    static byte[] Compact(byte[] glb)
    {
        int header = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        var json = JsonNode.Parse(glb.AsSpan(20, header))!;
        if (json["extensionsUsed"] is JsonArray extensions &&
            extensions.Any(e => e?.GetValue<string>() == "EXT_meshopt_compression")) return glb;
        if (json["bufferViews"] is not JsonArray views || json["accessors"] is not JsonArray accessors ||
            json["meshes"] is not JsonArray meshes) return glb;
        int data = checked(header + 28);
        var indices = meshes.SelectMany(m => m!["primitives"]!.AsArray()).Select(p => p!["indices"]?.GetValue<int>())
            .OfType<int>().Distinct();
        var references = accessors.Select(a => a!["bufferView"]?.GetValue<int>()).OfType<int>().CountBy(i => i)
            .ToDictionary();
        var ranges = new Dictionary<int, JsonNode>();
        foreach (int i in indices)
        {
            var a = accessors[i]!;
            if (a["componentType"]!.GetValue<int>() != 5125 || a["bufferView"]?.GetValue<int>() is not int id ||
                references[id] != 1 || a["sparse"] != null || (a["byteOffset"]?.GetValue<int>() ?? 0) != 0) continue;
            var view = views[id]!;
            if (view["byteStride"] != null || a["count"]!.GetValue<int>() * 4 != view["byteLength"]!.GetValue<int>()) continue;
            ranges[id] = a;
        }
        if (ranges.Count == 0) return glb;
        var ordered = views.Select((v, i) => (View:v!, Id:i, Offset:v!["byteOffset"]?.GetValue<int>() ?? 0))
            .OrderBy(v => v.Offset);
        using var binary = new MemoryStream();
        using var writer = new BinaryWriter(binary);
        int last = 0;
        bool changed = false;
        foreach (var (view, id, offset) in ordered)
        {
            if (last > offset || view["buffer"]!.GetValue<int>() != 0) return glb;
            int length = view["byteLength"]!.GetValue<int>();
            last = checked(offset + length);
            view["byteOffset"] = (int)binary.Position;
            var source = glb.AsSpan(checked(data + offset), length);
            if (ranges.TryGetValue(id,out var accessor) &&
                !MemoryMarshal.Cast<byte,uint>(source).ContainsAnyInRange(65535u,uint.MaxValue))
            {
                foreach (uint index in MemoryMarshal.Cast<byte,uint>(source)) writer.Write((ushort)index);
                view["byteLength"] = length / 2;
                accessor["componentType"] = 5123;
                changed = true;
            }
            else writer.Write(source);
            while ((binary.Length & 3) != 0) writer.Write((byte)0);
        }
        if (!changed) return glb;
        json["buffers"]![0]!["byteLength"] = (int)binary.Length;
        byte[] description = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json);
        int padded = (description.Length + 3) & ~3;
        using var output = new MemoryStream();
        using var file = new BinaryWriter(output);
        file.Write(0x46546C67); file.Write(2); file.Write(28 + padded + (int)binary.Length);
        file.Write(padded); file.Write(0x4E4F534A); file.Write(description);
        for (int i = description.Length; i < padded; i++) file.Write((byte)32);
        file.Write((int)binary.Length); file.Write(0x004E4942);
        binary.Position = 0;
        binary.CopyTo(output);
        return output.ToArray();
    }
}
