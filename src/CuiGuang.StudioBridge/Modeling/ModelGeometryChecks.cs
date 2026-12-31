using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelGeometryChecks
{
    static void Check(bool value, string what)
    {
        if (!value) throw new InvalidDataException("Model check failed: " + what);
    }

    static void Near(Vector3 value, Vector3 expected, string what) =>
        Check(Vector3.DistanceSquared(value, expected) < 1e-8f, what);

    static void Reject(Action action, string what)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { return; }
        throw new InvalidDataException("Unexpectedly accepted: " + what);
    }

    // On a closed, consistently wound solid every directed edge occurs once
    // and has an opposite. In particular, extrusion must not wall off a diagonal.
    static void Closed(ModelDocument m)
    {
        m.Validate();
        var edges = new HashSet<(int, int)>();
        for (int k = 0; k < m.Indices.Count; k += 3)
        {
            int a = m.Indices[k], b = m.Indices[k + 1], c = m.Indices[k + 2];
            Check(edges.Add((a, b)) && edges.Add((b, c)) && edges.Add((c, a)), "repeated edge");
            Check(m.FaceNormal(k / 3).LengthSquared() > .99f, "zero area");
        }
        Check(edges.All(edge => edges.Contains((edge.Item2, edge.Item1))), "open edge");
        Check(m.Indices.Distinct().Count() == m.Vertices.Count, "unused vertices");
        Check(m.Vertices.Count - edges.Count / 2 + m.FaceCount == 2, "solid topology");
    }

    public static void Run()
    {
        CheckParts();
        foreach (var (name, group) in new[] { ("cube", 2), ("sphere", 1), ("cylinder", 24) })
        {
            var doc = new ModelDocument();
            doc.AddPrimitive(name, default);
            Closed(doc);
            Check(Enumerable.Range(0, doc.FaceCount).All(f =>
                Vector3.Dot(doc.FaceNormal(f), doc.Vertices[doc.Indices[f * 3]]) > 0), name + " winding");
            Check(doc.FaceGroup(0).Length == group, name + " polygon");
            int count = doc.FaceCount;
            doc.Subdivide();
            Closed(doc);
            Check(doc.FaceCount == 4 * count && doc.FaceGroup(0).Length == 4 * group, name + " subdivision");
            doc.Extrude(0, .2f);
            Closed(doc);
            doc.MoveFace(0, new(.01f, 0, 0));
            Closed(doc);
            doc.DeleteFace(0);
            doc.Validate();
            Check(doc.Indices.Distinct().Count() == doc.Vertices.Count, name + " delete");
        }
        var m = new ModelDocument();
        m.AddPrimitive("plane", default);
        m.Subdivide();
        var mirrored=m.Clone();
        mirrored.Sculpt(Vector3.UnitX,.3f,.2f,"draw",true);
        foreach(int sign in new[]{-1,1})
            Near(mirrored.Vertices[m.Vertices.IndexOf(sign*Vector3.UnitX)],new(sign,.2f,0),"mirrored draw");
        mirrored.Sculpt(default,.3f,.2f,"draw",true);
        Near(mirrored.Vertices[m.Vertices.IndexOf(default)],new(0,.2f,0),"mirror seam not applied twice");
        int middle = m.Vertices.IndexOf(Vector3.Zero);
        Check(middle >= 0 && m.Vertices.Count == 9, "shared midpoint");
        m.Sculpt(default, .5f, .2f, "draw");
        Near(m.Vertices[middle], new(0, .2f, 0), "draw");
        m.Sculpt(m.Vertices[middle], .5f, -.1f, "inflate");
        Near(m.Vertices[middle], new(0, .1f, 0), "negative inflate");
        m.Sculpt(m.Vertices[middle], .5f, 1, "smooth");
        Near(m.Vertices[middle], default, "smooth");
        Reject(() => m.Sculpt(default, 1, float.NaN, "draw"), "invalid brush");

        m.AddBone(-1, default, Vector3.UnitX);
        m.SetKey(0, [Quaternion.Identity]);
        m.AddBone(0, Vector3.UnitX, Vector3.UnitX * 2);
        Check(m.Keys[0][1] == Quaternion.Identity, "extend rest poses");
        m.AutoWeights();
        m.Validate();
        m.BindRigid(1);
        Check(m.Weights.All(w => w == ModelWeight.Rigid(1)), "rigid binding");
        m.PaintWeight(1, default, .5f, -.5f);
        Check(m.Weights[middle] == new ModelWeight(1, 0, .5f) && m.Weights[0] == ModelWeight.Rigid(1), "weight brush");
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * .5f);
        m.SetKey(24, [turn, turn]);
        var matrices = m.SkinMatrices(m.Sample(24));
        Near(Vector3.Transform(Vector3.UnitX, matrices[1]), Vector3.UnitY, "joint follows parent");
        Near(Vector3.Transform(Vector3.UnitX * 2, matrices[1]), new(-1, 1, 0), "local child rotation");
        Near(Vector3.Transform(Vector3.UnitX, m.SkinMatrices(m.Sample(12))[0]),
            Vector3.Normalize(new(1, 1, 0)), "spherical interpolation");
        Near(m.Deform(m.Sample(24))[middle], new(.5f, .5f, 0), "linear blend");
        var copy = m.Clone();
        copy.Keys[24][0] = Quaternion.Identity;
        copy.MoveVertex(0, Vector3.UnitY);
        Check(m.Keys[24][0] != Quaternion.Identity && m.Vertices[0] != copy.Vertices[0], "independent undo copy");
        copy.Bones[0] = copy.Bones[0] with { Parent = 1 };
        Reject(copy.Validate, "bone cycle");
        Reject(() => m.SetKey(0, [Quaternion.Identity, default]), "invalid quaternion");
        m.Subdivide();
        m.Validate();
    }

    static void CheckParts()
    {
        var doc = new ModelDocument();
        doc.AddPrimitive("cube", default);
        int second = doc.AddPrimitive("cube", default);
        doc.UV[8] = new(.13f, .37f);
        Check(doc.PartFaces(second + 3).SequenceEqual(Enumerable.Range(second, 12)), "overlapping disconnected parts");
        var welded = doc.Clone();
        welded.Indices[second * 3] = welded.Indices[0];
        Check(welded.PartFaces(0).Length == 24, "single shared vertex connects parts");
        doc.AddBone(-1, default, Vector3.UnitX);
        doc.AddBone(0, Vector3.UnitX, Vector3.UnitX * 2);
        Reject(() => doc.BindPart(second, 2), "missing part joint");
        doc.BindPart(second, 1);
        Check(doc.Weights.Take(8).All(w => w == ModelWeight.Rigid(0)) &&
            doc.Weights.Skip(8).All(w => w == ModelWeight.Rigid(1)), "isolated rigid binding");
        doc.Subdivide();
        Check(doc.PartFaces(0).Length == 48, "subdivided part");
        doc.DeletePart(0);
        Closed(doc);
        Check(doc.FaceCount == 48 && doc.UV[0] == new Vector2(.13f, .37f) &&
            doc.Weights.All(w => w == ModelWeight.Rigid(1)), "reindexed UV and weights");
        Reject(() => doc.DeletePart(0), "deleting the last part");
        Check(doc.FaceCount == 48, "failed delete preserves mesh");
        Reject(() => doc.PartFaces(48), "stale face");
    }
}
