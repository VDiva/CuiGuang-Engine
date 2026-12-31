using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelModifiersChecks
{
    static void Require(bool value, string test)
    {
        if (!value) throw new InvalidDataException("模型修改检查失败 " + test);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { return; }
        throw new InvalidDataException("模型修改接受了无效参数或拓扑。");
    }

    public static void Run()
    {
        static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a,b) < 1e-8f;
        var m = new ModelDocument();
        m.AddPrimitive("cube", new(3,0,0));
        m.AddBone(-1, default, Vector3.UnitY);
        m.AddBone(0, Vector3.UnitY, Vector3.UnitY * 2);
        m.BindRigid(1);
        m.AddMaterial(new("细节", Vector4.One));
        m.AssignMaterial(1, 0);
        var source = m.Clone();
        int mirror = m.CopyPart(0, default, mirrorAxis:0, pivot:Vector3.UnitX);
        Require(mirror == 12 && m.PartFaces(mirror).Length == 12 && m.Vertices[8] == new Vector3(0,-1,-1),
            "mirror around offset pivot");
        Require(m.FaceNormal(mirror) == Vector3.UnitZ && m.FaceMaterials.Skip(12).SequenceEqual(source.FaceMaterials)
            && m.UV.Skip(8).SequenceEqual(source.UV) && m.Weights.Skip(8).SequenceEqual(source.Weights),
            "mirrored winding, UVs, weights and materials");
        int copy = m.CopyPart(0, Vector3.UnitZ, 2, rotationAxis:2, stepDegrees:90, pivot:Vector3.UnitX);
        Require(copy == 24 && Near(m.Vertices[16],new(2,1,0)) && Near(m.Vertices[24],new(0,1,1))
            && m.PartFaces(copy).Length == 12, "rotated array with translation");
        Reject(() => m.CopyPart(0, default, int.MaxValue));
        Reject(() => m.CopyPart(0, default, rotationAxis:3));
        Reject(() => m.CopyPart(0, new(float.NaN,0,0)));
        Require(m.FaceCount == 48 && m.Vertices.Count == 32, "invalid copy is atomic");
        m.SmoothSubdivide(mirror);
        m.Validate();
        Require(m.PartFaces(mirror).Length == 48 && m.Vertices.Count == 50 && m.FaceCount == 84
            && m.Vertices.Take(8).SequenceEqual(source.Vertices) && m.PartFaces(copy).Length == 12,
            "isolated Loop subdivision");
        Require(m.PartFaces(mirror).Count(f => m.FaceMaterials[f] == 1) == 8
            && m.Weights.All(w => w == ModelWeight.Rigid(1)), "subdivision inherits the surface and skin");

        var plane = new ModelDocument();
        plane.AddPrimitive("plane", default);
        plane.SmoothSubdivide();
        plane.Validate();
        Require(plane.FaceCount == 8 && plane.Vertices.Count == 9 && Near(plane.Vertices[0], new(-.75f,0,-.75f))
            && plane.Vertices.Contains(default), "Loop boundary and shared midpoint");
        var broken = source.Clone();
        broken.AddPrimitive("cube", new(3,0,0));
        for (int i=36; i<broken.Indices.Count; i++)
            if (broken.Indices[i] == 8) broken.Indices[i] = 0;
        Reject(() => broken.SmoothSubdivide());
        broken = source.Clone();
        broken.Indices.AddRange(source.Indices.Take(3));
        broken.FaceMaterials.Add(0);
        Reject(() => broken.SmoothSubdivide());
        Reject(() => broken.Inset(0,.5f,.1f));

        Reject(() => source.Inset(0,1,.1f));
        Reject(() => source.Inset(0,.25f,0));
        source.Inset(0,.25f,-.2f);
        source.Validate();
        Require(source.FaceGroup(0).Length == 2 && source.Vertices.Count == 12 && source.FaceCount == 20
            && Near(source.Vertices[source.Indices[0]], new(2.25f,-.75f,.8f))
            && source.FaceMaterials.Skip(12).All(slot => slot == 1), "inset cap and material ring");
        source.Extrude(0,.5f);
        source.SmoothSubdivide();
        source.Validate();
        Require(source.FaceCount == 112, "inset stays connected and can be extruded again");
    }
}
