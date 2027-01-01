using System.Numerics;
using CuiGuang.Modeling;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelMeshExchange
{
    internal static void CheckBuiltIn()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidDataException("内置网格处理检查失败 " + detail);
        }
        static void Rejected(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidDataException("网格修改器未拒绝无效参数。");
        }
        static bool Closed(ModelDocument m) => TriangleEdges.Opposites(m.Indices).All(j => j >= 0) &&
            Enumerable.Range(0, m.FaceCount).All(f => m.FaceNormal(f) != Vector3.Zero);
        static bool Packed(ModelDocument m) => m.UV.All(t => t.X is >= 0 and <= 1 && t.Y is >= 0 and <= 1) &&
            Enumerable.Range(0, m.FaceCount).All(f =>
            {
                var p = m.UV[m.Indices[3*f]];
                var a = m.UV[m.Indices[3*f+1]] - p;
                var b = m.UV[m.Indices[3*f+2]] - p;
                return MathF.Abs(a.X*b.Y-a.Y*b.X) > 1e-10f;
            });

        var cube = new ModelDocument();
        cube.AddPrimitive("cube", new(3,0,0));
        cube.AddBone(-1, default, Vector3.UnitY);
        cube.AddBone(0, Vector3.UnitY, Vector3.UnitY*2);
        cube.BindRigid(1);
        cube.SetKey(0, [Quaternion.Identity, Quaternion.Identity]);
        cube.AddMaterial(new("检查材质", Vector4.One));
        cube.AssignMaterial(1, 0);
        var original = cube.Clone();
        var mirror = Run(cube, [new("mirror",0)]);
        Check(mirror.FaceCount == 24 && mirror.Vertices[8].X == -cube.Vertices[0].X &&
            mirror.FaceNormal(12) == cube.FaceNormal(0) && mirror.UV.Skip(8).SequenceEqual(cube.UV) &&
            mirror.FaceMaterials.Skip(12).SequenceEqual(cube.FaceMaterials), "镜像与绕序");

        var bevel = Run(cube, [new("bevel",.1f,3)]);
        var one = Run(cube, [new("bevel",.1f,2)], [(5,4)]);
        Check(Closed(bevel) && Closed(one) && bevel.FaceCount > one.FaceCount && one.FaceCount > 12 &&
            bevel.FaceMaterials.Contains(1) && bevel.Weights.All(w => w == ModelWeight.Rigid(1)), "锐边与选边倒角");
        var skin = cube.Clone();
        skin.Weights[4] = ModelWeight.Rigid(0);
        var rounded = Run(skin, [new("bevel",.1f,8)], [(4,5),(5,6)]);
        Check(Closed(rounded) && rounded.Weights.Any(w => w.Count == 2) &&
            rounded.Weights.All(w => Math.Abs(w.Influence(0)+w.Influence(1)-1) < 1e-5f) &&
            rounded.Keys[0].SequenceEqual(cube.Keys[0]) && !ReferenceEquals(rounded.Keys[0], skin.Keys[0]),
            "相邻边倒角、混合权重和动作副本");
        var smooth = Run(cube, [new("subdivision",1)]);
        var lod = Run(smooth, [new("decimate",.5f)]);
        Check(smooth.FaceCount == 48 && lod.FaceCount == 24 && Closed(lod) &&
            lod.Weights.All(w => w == ModelWeight.Rigid(1)), "细分与减面");
        var stack = Run(cube, [new("mirror",0), new("bevel",.05f), new("subdivision",1), new("decimate",.5f)]);
        Check(Closed(stack) && stack.Parts().Length == 2, "修改器堆栈");
        var smart = Run(cube, [new("smart",.01f)]);
        var repack = Run(smart, [new("pack",.02f)]);
        Check(smart.Vertices.Count == 24 && Packed(smart) && Packed(repack) &&
            repack.FaceMaterials.SequenceEqual(cube.FaceMaterials) &&
            repack.Weights.All(w => w == ModelWeight.Rigid(1)), "智能投影与 UV 排布");
        var plane = new ModelDocument();
        plane.AddPrimitive("plane", Vector3.UnitX);
        var cut = Run(plane, [new("unwrap",.01f)], [(0,2)]);
        Check(cut.Vertices.Count == 6 && Packed(cut) &&
            Run(plane, [new("unwrap",.01f)]).Vertices.Count == 4, "UV 切缝");
        Check(Run(plane, [new("mirror",0)]).Vertices.Count == 6, "镜像中缝");
        var flat = Run(plane, [new("bevel",.05f,3)], [(0,2)]);
        Check(Enumerable.Range(0,flat.FaceCount).All(f => flat.FaceNormal(f) == Vector3.UnitY), "边界倒角绕序");
        Rejected(() => Run(cube, [new("mirror",0), new("bevel",.1f,int.MaxValue)]));
        Rejected(() => Run(cube, [new("decimate",float.NaN)]));
        Rejected(() => Run(cube, [new("mirror",3)]));
        Check(original.Vertices.SequenceEqual(cube.Vertices) && original.Indices.SequenceEqual(cube.Indices) &&
            original.Weights.SequenceEqual(cube.Weights) && original.UV.SequenceEqual(cube.UV) &&
            original.FaceMaterials.SequenceEqual(cube.FaceMaterials), "保留源文档");
    }
}
