using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

namespace CuiGuang.StudioBridge.Modeling;

internal static class ModelRetargetChecks
{
    public static void Run()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("动作重定向自检失败 · " + message);
        }
        static void Reject(Action test)
        {
            try { test(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("无效的重定向请求被接受。");
        }
        static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;
        static Quaternion Turn(Vector3 axis, float angle) => Quaternion.CreateFromAxisAngle(axis, angle);

        // Different armature scales and axes, different bone lengths and rest
        // rotations, and one unmapped helper on each side. The source has no mesh.
        var source = ModelRoot.CreateModel();
        var origin = source.CreateLogicalNode();
        origin.Name = "Origin";
        origin.LocalTransform = new AffineTransform(new Vector3(2), Turn(Vector3.UnitZ, MathF.PI/2), Vector3.Zero);
        var hip = origin.CreateNode("Hip");
        var helper = hip.CreateNode("Helper");
        var hand = helper.CreateNode("Hand");
        hip.LocalTransform = new AffineTransform(Vector3.One, Turn(Vector3.UnitY, .4f), Vector3.UnitY);
        helper.LocalMatrix = hand.LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitY);
        var motion = source.CreateAnimation("Swing");
        motion.Extras = new JsonObject { ["cuiguangFps"] = 48 };
        motion.CreateTranslationChannel(hip, new Dictionary<float,Vector3>
            { [0] = Vector3.UnitY, [1] = Vector3.UnitY + Vector3.UnitX }, true);
        motion.CreateRotationChannel(hip, new Dictionary<float,Quaternion>
            { [0] = Turn(Vector3.UnitY, .4f), [1] = Turn(Vector3.UnitY, 1f) }, true);
        motion.CreateRotationChannel(helper, new Dictionary<float,Quaternion>
            { [0] = Quaternion.Identity, [.5f] = Turn(Vector3.UnitX, 1.2f), [1] = Quaternion.Identity }, true);
        var unrelated = origin.CreateNode("Unmapped");
        source.CreateAnimation("Other").CreateRotationChannel(unrelated, new Dictionary<float,Quaternion>
            { [0] = Quaternion.Identity, [1] = Turn(Vector3.UnitZ, .7f) }, true);
        source.CreateAnimation("Scale").CreateScaleChannel(hip, new Dictionary<float,Vector3>
            { [0] = Vector3.One, [1] = new(2) }, true);

        var target = ModelRoot.CreateModel();
        var scene = target.UseScene(0);
        var rig = scene.CreateNode("Rig");
        rig.LocalTransform = new AffineTransform(new Vector3(.5f), Turn(Vector3.UnitX, .7f), Vector3.UnitZ);
        var root = rig.CreateNode("Root");
        root.LocalTransform = new AffineTransform(Vector3.One, Turn(Vector3.UnitX, .3f), Vector3.UnitY * 2);
        var middle = root.CreateNode("Middle");
        middle.LocalMatrix = Matrix4x4.CreateTranslation(0, 2, 0);
        var tip = middle.CreateNode("Tip");
        tip.LocalTransform = new AffineTransform(Vector3.One, Turn(Vector3.UnitZ, .1f), Vector3.UnitY * 4);
        var skin = target.CreateSkin();
        skin.BindJoints(Matrix4x4.Identity, root, middle, tip);
        Triangle(scene.CreateNode("Body"), skin);
        target.CreateAnimation("Existing").CreateRotationChannel(tip, new Dictionary<float,Quaternion>
            { [0] = Quaternion.Identity, [.5f] = Turn(Vector3.UnitY, .3f) }, true);
        var mapping = new Dictionary<int,int> { [tip.LogicalIndex] = hand.LogicalIndex, [root.LogicalIndex] = hip.LogicalIndex };
        var result = ModelRoot.ParseGLB(ModelRetargeter.Transfer(target, source, 0, mapping, root.LogicalIndex, true, .25f, "挥动"));
        Require(result.LogicalAnimations is [{ Name: "Existing", Duration: .5f }, { Name: "挥动", Duration: 1f }] &&
            result.LogicalMaterials.Single().Name == "Paint" && result.LogicalMeshes.Count == 1 &&
            result.LogicalSkins.Single().JointsCount == 3, "保留目标模型及原片段");
        var transferred = result.LogicalAnimations[1];
        Require(transferred.Extras?["cuiguangFps"]?.GetValue<int>() == 48, "源片段帧率");
        var targetRoot = result.LogicalNodes[root.LogicalIndex];
        var targetTip = result.LogicalNodes[tip.LogicalIndex];
        Matrix4x4.Invert(hand.WorldMatrix, out var inverse);
        foreach (float time in new[] { 0f, .25f, .5f, 1f })
        {
            var rootPose = targetRoot.GetWorldMatrix(transferred, time);
            var tipPose = targetTip.GetWorldMatrix(transferred, time);
            var expected = tip.WorldMatrix * inverse * hand.GetWorldMatrix(motion, time);
            Require(Near(rootPose.Translation, root.WorldMatrix.Translation + Vector3.UnitY * (.5f * time)), "根位移转换与缩放");
            Require(MathF.Abs(Vector3.Distance(tipPose.Translation, rootPose.Translation) - 3) < 1e-4f, "保留目标骨长");
            foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitZ })
                Require(Near(Vector3.TransformNormal(axis, tipPose), Vector3.TransformNormal(axis, expected)), "静止轴与中间骨骼姿势");
        }
        var again = ModelRoot.ParseGLB(ModelRetargeter.Transfer(result, source, 0, mapping, -1, false, 1, "原地"));
        Require(again.LogicalAnimations.Count == 3 && again.LogicalAnimations[2].Channels.All(c => c.TargetNodePath == PropertyPath.rotation)
            && target.LogicalAnimations.Count == 1 && result.LogicalAnimations.Count == 2 && source.LogicalAnimations.Count == 3,
            "多次追加及原地动作不改动输入");

        // A rigid part can move along its own slide without a skin.
        var machine = ModelRoot.CreateModel();
        var rail = machine.UseScene(0).CreateNode("Rail");
        var slider = rail.CreateNode("Slider");
        slider.LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitY);
        Triangle(slider, null);
        source.CreateAnimation("Slide").CreateTranslationChannel(hand, new Dictionary<float,Vector3>
            { [0] = Vector3.UnitY, [.5f] = Vector3.UnitY * 2, [1] = Vector3.UnitY }, false);
        var part = new Dictionary<int,int> { [slider.LogicalIndex] = hand.LogicalIndex };
        var rigid = ModelRoot.ParseGLB(ModelRetargeter.Transfer(machine, source, 3, part, -1, false, 1, "滑块"));
        var slide = rigid.LogicalAnimations.Single();
        var moved = rigid.LogicalNodes[slider.LogicalIndex];
        Require(Near(moved.GetWorldMatrix(slide,.49f).Translation, Vector3.UnitY) &&
            Near(moved.GetWorldMatrix(slide,.5f).Translation, Vector3.UnitY - 2 * Vector3.UnitX), "机械部件阶梯位移");

        Reject(() => ModelRetargeter.Transfer(target, source, 0, new Dictionary<int,int>(), -1, false, 1, "空"));
        Reject(() => ModelRetargeter.Transfer(target, source, 0, new Dictionary<int,int> { [root.LogicalIndex] = -1 }, -1, false, 1, "坏索引"));
        var reversed = new Dictionary<int,int> { [tip.LogicalIndex] = hip.LogicalIndex, [root.LogicalIndex] = hand.LogicalIndex };
        Reject(() => ModelRetargeter.Transfer(target, source, 0, reversed, -1, false, 1, "父子反接"));
        Reject(() => ModelRetargeter.Transfer(target, source, 0, mapping, middle.LogicalIndex, true, 1, "缺少根映射"));
        Reject(() => ModelRetargeter.Transfer(target, source, 1, mapping, -1, false, 1, "无关轨道"));
        Reject(() => ModelRetargeter.Transfer(target, source, 2, mapping, -1, false, 1, "仅缩放"));
        Reject(() => ModelRetargeter.Transfer(target, source, 3, mapping, -1, false, 1, "禁止改变骨长"));
        source.CreateAnimation("Huge").CreateRotationChannel(hand, new Dictionary<float,Quaternion>
            { [0] = Quaternion.Identity, [1_000_000] = Turn(Vector3.UnitZ, .3f) }, true);
        Reject(() => ModelRetargeter.Transfer(target, source, 4, mapping, -1, false, 1, "超长"));
        Console.WriteLine("PASS retarget pose, helper joints, root motion, rigid parts and GLB append");
    }

    static void Triangle(Node node, Skin? skin)
    {
        var model = node.LogicalParent;
        node.Mesh = model.CreateMesh();
        var primitive = node.Mesh.CreatePrimitive();
        primitive.Material = model.CreateMaterial("Paint");
        void Attribute(string name, byte[] bytes, DimensionType size, EncodingType type)
        {
            var data = model.CreateAccessor();
            data.SetVertexData(model.UseBufferView(bytes), 0, 3, new SharpGLTF.Memory.AttributeFormat(size, type));
            primitive.SetVertexAccessor(name, data);
        }
        Vector3[] vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        Attribute("POSITION", MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray(), DimensionType.VEC3, EncodingType.FLOAT);
        if (skin == null) return;
        Vector4[] weights = [Vector4.UnitX, Vector4.UnitX, Vector4.UnitX];
        Attribute("WEIGHTS_0", MemoryMarshal.AsBytes(weights.AsSpan()).ToArray(), DimensionType.VEC4, EncodingType.FLOAT);
        Attribute("JOINTS_0", [0,0,0,0, 1,0,0,0, 2,0,0,0], DimensionType.VEC4, EncodingType.UNSIGNED_BYTE);
        node.Skin = skin;
    }
}
