using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelShapesChecks
{
    static void Require(bool pass, string what)
    {
        if (!pass) throw new InvalidDataException("形状检查失败 " + what);
    }

    static void Closed(ModelDocument m, int euler = 2)
    {
        m.Validate();
        Require(m.PartFaces(0).Length == m.FaceCount, "single connected part");
        Require(m.Indices.Distinct().Count() == m.Vertices.Count, "no unused vertices");
        Require(m.UV.All(p => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1), "UV range");
        var edges = new HashSet<(int A, int B)>();
        double volume = 0;
        for (int k = 0; k < m.Indices.Count; k += 3)
        {
            int a = m.Indices[k], b = m.Indices[k+1], c = m.Indices[k+2];
            Require(edges.Add((a,b)) && edges.Add((b,c)) && edges.Add((c,a)), "unique directed edge");
            Require(m.FaceNormal(k/3).LengthSquared() > .99f, "triangle area");
            volume += Vector3.Dot(m.Vertices[a], Vector3.Cross(m.Vertices[b], m.Vertices[c]));
        }
        Require(edges.All(e => edges.Contains((e.B,e.A))), "watertight edges");
        Require(m.Vertices.Count - edges.Count/2 + m.FaceCount == euler, "topology");
        Require(volume > 0, "outward winding");
    }

    public static void Run()
    {
        RoundExistingBox();
        ProfileTubes();
        var arc = ModelDocument.QuadraticPath(-Vector3.UnitX, Vector3.UnitY, Vector3.UnitX);
        Require(arc.Length == 25 && arc[0] == -Vector3.UnitX && arc[^1] == Vector3.UnitX
            && arc[12] == Vector3.UnitY*.5f, "quadratic path");
        var center = new Vector3(-.25f, .5f, 1);
        foreach (float r in new[] { 0f, .21f, .5f })
        {
            var box = new ModelDocument();
            box.AddRoundedBox(center, new(3, 2, 1), r);
            Closed(box);
            var core = new Vector3(1.5f, 1, .5f) - new Vector3(r);
            Require(box.Vertices.All(p => Math.Abs(Vector3.Distance(p-center,
                Vector3.Clamp(p-center, -core, core)) - r) < 1e-5f), "round box radius");
            if (r > 0) Require(box.FaceCount > 100, "rounded corners have multiple segments");
            var cylinder = new ModelDocument();
            cylinder.AddRoundCylinder(center, .5f, 1, r);
            Closed(cylinder);
            Require(cylinder.Vertices.Min(p => p.Y) == 0 && cylinder.Vertices.Max(p => p.Y) == 1,
                "bevel preserves cylinder height");
        }
        var ring = new ModelDocument();
        ring.AddTorus(default, 1, .2f);
        Closed(ring, 0);
        Require(ring.Vertices.All(p => Math.Abs(new Vector2(new Vector2(p.X,p.Z).Length()-1,p.Y).Length() - .2f)
            < 1e-5f), "torus radius");
        var tube = new ModelDocument();
        tube.AddTube([default, Vector3.UnitY], .1f, ribs: 6);
        Closed(tube);
        Require(tube.Vertices.Count(p => new Vector2(p.X,p.Z).Length() > .0999f) == 6 * 12,
            "rib count on a two-point path");
        var curve = new ModelDocument();
        Vector3[] path = [new(0,-1,0), new(-.1f,-.5f,.1f), default, new(.1f,.5f,-.1f), new(0,1,0)];
        curve.AddTube(path, .1f);
        Closed(curve);
        int first = curve.FaceCount, slot = curve.AddMaterial(new("黄铜", Vector4.One));
        Require(curve.AddRoundCylinder(default, 1, .2f, .1f, slot:slot) == first &&
            curve.FaceMaterials.Take(first).All(s => s == 0) && curve.FaceMaterials.Skip(first).All(s => s == slot),
            "first face and per-part material");
        var before = curve.Clone();
        void Reject(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
            {
                curve.Validate();
                Require(curve.Vertices.SequenceEqual(before.Vertices) && curve.UV.SequenceEqual(before.UV)
                    && curve.Weights.SequenceEqual(before.Weights) && curve.Indices.SequenceEqual(before.Indices)
                    && curve.FaceMaterials.SequenceEqual(before.FaceMaterials), "atomic failure");
                return;
            }
            throw new InvalidDataException("未拒绝无效的形状参数。");
        }
        Reject(() => curve.AddRoundedBox(default, Vector3.One, .6f));
        Reject(() => curve.AddRoundCylinder(default, float.NaN, 1));
        Reject(() => curve.AddTorus(default, 1, 1));
        Reject(() => curve.AddTube([default, default], 1));
        Reject(() => curve.AddTube(path, 1, ribs:int.MaxValue));
        Reject(() => curve.AddTube(path, 1, slot:-1));
        Reject(() => curve.AddProfileTube(default, Vector3.UnitX, Vector3.UnitY, -.1f, 1, 0));
        Reject(() => curve.AddProfileTube(default, Vector3.UnitX, Vector3.UnitY, 1, 0, 1));
        Reject(() => curve.AddProfileTube(default, Vector3.UnitX, Vector3.UnitY, 0, 1, float.NaN));
        Reject(() => curve.AddProfileTube(default, Vector3.UnitX, Vector3.UnitY, 0, 1, 0, aspect:0));
        Reject(() => curve.AddProfileTube(default, Vector3.UnitX, Vector3.UnitY, 0, 1, 0, slot:-1));
        Reject(() => ModelDocument.QuadraticPath(default, Vector3.UnitY, Vector3.UnitX, 1));
        Console.WriteLine("PASS rounded box, bevel cylinder, torus, capped path, tapered profiles, hose ribs and material assignment");
    }

    static void ProfileTubes()
    {
        var straight = new ModelDocument();
        straight.AddProfileTube(-Vector3.UnitY, default, Vector3.UnitY, .1f, .4f, .2f, .5f);
        Closed(straight);
        foreach (var (y, radius) in new[] { (-1f,.1f), (0f,.4f), (1f,.2f) })
        {
            var section = straight.Vertices.Where(p => MathF.Abs(p.Y - y) < 1e-5f);
            Require(MathF.Abs(section.Max(p => p.X) - radius) < 1e-5f
                && MathF.Abs(section.Max(p => p.Z) - radius * .5f) < 1e-5f, "elliptical profile radii");
        }
        foreach (float start in new[] { 0f, .1f })
        {
            var tail = new ModelDocument();
            tail.AddProfileTube(-Vector3.UnitX, Vector3.UnitY, Vector3.UnitX, start, .3f, 0, .5f);
            Closed(tail);
            Require(tail.Vertices.Count(p => p == Vector3.UnitX) == 1 &&
                MathF.Abs(tail.Vertices.Max(p => p.Z) - .15f) < 1e-5f, "single tip and flat bend");
        }
    }

    static void RoundExistingBox()
    {
        var box = new ModelDocument();
        box.AddPrimitive("cube", default);
        var center = new Vector3(-2, .5f, .2f);
        var scale = new Vector3(1.2f, .9f, .5f);
        var rotation = Quaternion.CreateFromYawPitchRoll(.75f, .32f, -.28f);
        for (int i = 0; i < box.Vertices.Count; i++)
            box.Vertices[i] = center + Vector3.Transform(scale * box.Vertices[i], rotation);
        for (int i = 0; i < 6; i++)
            box.AssignMaterial(box.AddMaterial(new($"面{i}", Vector4.One)), 2*i);
        var normals = Enumerable.Range(0,6).Select(i => box.FaceNormal(i*2)).ToArray();
        box.AddBone(-1, default, Vector3.UnitY);
        box.AddBone(0, Vector3.UnitY, 2*Vector3.UnitY);
        box.BindRigid(1);
        var copy = box.Clone();
        Require(copy.RoundBoxPart(5, .2f, 4) == 0, "replace the only part");
        Closed(copy);
        Require(copy.Weights.All(w => w == ModelWeight.Rigid(1)), "retain joint binding");
        var extent = copy.Vertices.Select(p => Vector3.Abs(Vector3.Transform(p-center, Quaternion.Inverse(rotation))))
            .Aggregate(Vector3.Max);
        Require(Vector3.DistanceSquared(extent, scale) < 1e-8f, "preserve world orientation and size");
        for (int i = 0; i < normals.Length; i++)
            Require(Enumerable.Range(0, copy.FaceCount).Count(f => copy.FaceMaterials[f] == i+1
                && Vector3.Dot(copy.FaceNormal(f), normals[i]) > .99999f) == 2, "retain per-side material");
        box.AddPrimitive("cube", new(4,0,0));
        copy = box.Clone();
        Require(copy.RoundBoxPart(0, .1f, 3) == 12 && copy.PartFaces(0).Length == 12
            && copy.Vertices.Take(8).SequenceEqual(box.Vertices.Skip(8)), "keep other components independent");
        copy.Validate();
        void Reject(Action<ModelDocument> change)
        {
            var invalid = box.Clone();
            change(invalid);
            var before = invalid.Clone();
            try { invalid.RoundBoxPart(0, .1f, 3); }
            catch (InvalidOperationException)
            {
                Require(invalid.Vertices.SequenceEqual(before.Vertices) && invalid.UV.SequenceEqual(before.UV)
                    && invalid.Weights.SequenceEqual(before.Weights) && invalid.Indices.SequenceEqual(before.Indices)
                    && invalid.FaceMaterials.SequenceEqual(before.FaceMaterials), "keep unsupported parts unchanged");
                return;
            }
            throw new InvalidDataException("不支持的部件被替换为圆角长方体。");
        }
        Reject(d => d.MoveVertex(0, new(.08f,0,0)));
        Reject(d => d.Extrude(0, .2f));
        Reject(d => d.Subdivide());
        Reject(d => d.FaceMaterials[0] = 0);
        Reject(d => d.Weights[0] = ModelWeight.Rigid(0));
    }
}
