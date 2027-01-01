using System.Numerics;
using CuiGuang.Modeling;
using static CuiGuang.Modeling.TriangleEdges;

namespace CuiGuang.StudioBridge.Modeling;

// A modifier stack works on a private document. A failed operation must never
// damage the source mesh, undo history, or a running preview.
internal static partial class ModelMeshExchange
{
    internal sealed record Step(string Op, float Value, int Segments = 2);

    internal static ModelDocument Run(ModelDocument source, IEnumerable<Step> steps,
        IEnumerable<(int A, int B)>? edges = null, int[]? operand = null, int[]? target = null)
    {
        if (source.FaceCount == 0) throw new InvalidOperationException("请先创建网格。");
        source.Validate();
        var mesh = source.Clone();
        var selected = edges?.Select(e => Edge(e.A, e.B)).ToHashSet() ?? [];
        foreach (var (op, value, segments) in steps)
        {
            if (!float.IsFinite(value)) throw new InvalidOperationException("网格参数必须是有效数字。");
            switch (op)
            {
                case "mirror": Mirror(mesh, value); break;
                case "catmull": new HalfEdges(mesh,true).CatmullClark();break;
                case "bend":case "twist":case "taper":case "lattice":mesh.DeformCage(op,value,segments);break;
                case "subdivision": mesh.SmoothSubdivide(); break;
                case "decimate": Decimate(mesh, value); break;
                case "bevel": Bevel(mesh, selected, value, segments); break;
                case "unwrap": case "smart": case "pack":
                    LayoutUV(mesh, selected, op, value);
                    break;
                case "union": case "intersect": case "difference":
                    if (operand is not { Length: > 0 })
                        throw new InvalidOperationException("请先选择布尔运算的工具部件。");
                    mesh = ModelMeshBoolean.Apply(mesh, op, operand, target);
                    break;
                default: throw new InvalidOperationException($"不支持的网格操作 {op}。");
            }
            if (mesh.FaceCount == 0) throw new InvalidOperationException("网格处理结果为空，请调整参数。");
            mesh.Validate();
        }
        return mesh;
    }

    static void LayoutUV(ModelDocument mesh, HashSet<(int,int)> seams, string op, float margin)
    {
        var layout = SmartUv.Layout(mesh.Vertices, mesh.Indices, mesh.UV, seams, op, margin, ModelDocument.MaxVertices);
        mesh.Vertices = layout.SourceVertices.Select(i => mesh.Vertices[i]).ToList();
        mesh.Weights = layout.SourceVertices.Select(i => mesh.Weights[i]).ToList();
        mesh.UV = [.. layout.UV];
        mesh.Indices = [.. layout.Indices];
    }

    static int AddPoint(ModelDocument mesh, Vector3 p, Vector2 uv, ModelWeight skin)
    {
        if (mesh.Vertices.Count >= ModelDocument.MaxVertices)
            throw new InvalidOperationException("网格处理将超出工作台顶点上限。");
        mesh.Vertices.Add(p);
        mesh.UV.Add(uv);
        mesh.Weights.Add(skin);
        return mesh.Vertices.Count - 1;
    }

    static void AddFace(ModelDocument mesh, int a, int b, int c, int slot)
    {
        if (mesh.FaceCount >= ModelDocument.MaxFaces)
            throw new InvalidOperationException("网格处理将超出工作台三角面上限。");
        mesh.Indices.Add(a);
        mesh.Indices.Add(b);
        mesh.Indices.Add(c);
        mesh.FaceMaterials.Add(slot);
    }

    // Reflect all components together. Reuse vertices on the mirror plane so
    // that applying another modifier to a half mesh leaves no open seam.
    static void Mirror(ModelDocument mesh, float value)
    {
        if (value is not (0 or 1 or 2)) throw new InvalidOperationException("请选择 X、Y 或 Z 镜像轴。");
        int axis = (int)value;
        int count = mesh.FaceCount;
        var map = new int[mesh.Vertices.Count];
        for (int i = 0; i < map.Length; ++i)
        {
            var p = mesh.Vertices[i];
            p[axis] *= -1;
            map[i] = p[axis] == 0 ? i : AddPoint(mesh, p, mesh.UV[i], mesh.Weights[i]);
        }
        for (int f = 0; f < count; ++f)
        {
            int a = mesh.Indices[f*3], b = mesh.Indices[f*3+1], c = mesh.Indices[f*3+2];
            if (a != map[a] || b != map[b] || c != map[c])
                AddFace(mesh, map[a], map[c], map[b], mesh.FaceMaterials[f]);
        }
    }
}
