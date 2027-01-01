using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Core.PhysicsEngine;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

public sealed record ModelCollider(CollisionShape Shape, Vector3 Center, Vector3 Size);
public enum ModelJointMode { Passive, Strand, Cloth }
public sealed record ModelJoint(int Bone, float Radius, float Limit = 75, ModelJointMode Mode = ModelJointMode.Passive,
    float Stiffness = 65, float Damping = 9, float Gravity = 5, int Row = 1);

/// <summary>Optional local-space collision and secondary motion authored in the model workbench.</summary>
public sealed class ModelPhysics
{
    public List<ModelCollider> Colliders { get; set; } = [];
    public List<ModelJoint> Joints { get; set; } = [];
    public bool Dynamic { get; set; }
    public float Mass { get; set; } = 1;
    public float Bounce { get; set; }
    public float Drag { get; set; } = .08f;
    public float Floor { get; set; }

    public ModelPhysics Copy() => new()
    {
        Colliders = [..Colliders], Joints = [..Joints], Dynamic = Dynamic, Mass = Mass,
        Bounce = Bounce, Drag = Drag, Floor = Floor
    };

    public void Validate(int bones)
    {
        if (Colliders == null || Colliders.Count > 64 || Joints == null || Joints.Count > 256 ||
            Mass is not (>= .01f and <= 10000) || Bounce is not (>= 0 and <= 1) ||
            Drag is not (>= 0 and <= 100) || Floor is not (>= -10000 and <= 10000))
            throw new InvalidDataException("物理设置无效。质量 0.01 到 10000，弹性 0 到 1，阻力 0 到 100，碰撞体最多 64 个。");
        foreach (var c in Colliders)
        {
            if (c == null || c.Shape is not (CollisionShape.Box or CollisionShape.Sphere or CollisionShape.Capsule) ||
                !(c.Center.LengthSquared() <= 1e10f) || !(c.Size.LengthSquared() <= 1e10f) ||
                Math.Min(c.Size.X, Math.Min(c.Size.Y, c.Size.Z)) < .002f ||
                c.Shape == CollisionShape.Sphere && (c.Size.X != c.Size.Y || c.Size.X != c.Size.Z) ||
                c.Shape == CollisionShape.Capsule && (c.Size.Y < c.Size.X || c.Size.X != c.Size.Z))
                throw new InvalidDataException("碰撞体尺寸无效。各轴至少 0.002，球体直径一致，胶囊沿 Y 轴。");
        }
        HashSet<int> used = [];
        foreach (var j in Joints)
            if (j == null || (uint)j.Bone >= bones || !used.Add(j.Bone) || !Enum.IsDefined(j.Mode) ||
                j.Radius is not (>= .001f and <= 1) || j.Limit is not (>= 0 and <= 180) ||
                j.Stiffness is not (>= 0 and <= 1000) || j.Damping is not (>= 0 and <= 100) ||
                j.Gravity is not (>= -100 and <= 100) || j.Row is < 1 or > 256)
                throw new InvalidDataException("骨骼物理设置无效。半径 0.001 到 1，摆角 0 到 180，刚度 0 到 1000，阻尼 0 到 100，重力 ±100，布料行 1 到 256。");
    }

    const string Key = "cuiguangPhysics";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    public void Write(ModelRoot model)
    {
        if (Colliders.Count == 0 && Joints.Count == 0) return;
        model.Extras ??= new JsonObject();
        model.Extras[Key] = JsonSerializer.SerializeToNode(this, Json);
    }

    public static ModelPhysics Read(ModelRoot model, int bones)
    {
        if (model.Extras is not JsonObject table || table[Key] is not {} data) return new();
        if (data is not JsonObject obj || obj[nameof(Colliders)] is JsonArray { Count: >64 } ||
            obj[nameof(Joints)] is JsonArray { Count: >256 })
            throw new InvalidDataException("模型物理设置超出限制。");
        var result = data.Deserialize<ModelPhysics>(Json) ?? throw new InvalidDataException("模型物理设置无效。");
        result.Validate(bones);
        return result;
    }

    internal static void Apply(ModelRoot model, GameObject actor)
    {
        if ((model.Extras as JsonObject)?[Key] == null) return;
        var skin = model.LogicalSkins.FirstOrDefault();
        var settings = Read(model, skin?.JointsCount ?? 0);
        settings.AddShapes(actor);

        if (skin == null || actor.Get<AnimatorComponent>() is not {} animator) return;
        var springs = new List<BoneSpring>();
        foreach (var j in settings.Joints.Where(j => j.Mode != ModelJointMode.Passive))
        {
            var (node, inverse) = skin.GetJoint(j.Bone);
            if (string.IsNullOrWhiteSpace(node.Name) || model.LogicalNodes.Count(n => n.Name == node.Name) != 1 ||
                (node.Extras as JsonObject)?["cuiguangTail"] is not JsonArray { Count: 3 } xyz)
                throw new InvalidDataException("动态骨骼需要唯一名称和骨尾坐标。");
            Vector3 tail = new(xyz[0]!.GetValue<float>(), xyz[1]!.GetValue<float>(), xyz[2]!.GetValue<float>());
            tail = Vector3.Transform(tail, inverse);
            if (!(tail.LengthSquared() is > 1e-12f and < 1e10f)) throw new InvalidDataException("动态骨骼长度无效。");
            springs.Add(new BoneSpring(node.Name, j.Stiffness, j.Damping, j.Gravity, j.Limit,
                j.Mode == ModelJointMode.Cloth ? $"row{j.Row}" : "", j.Radius) { LocalTail = new(tail.X, tail.Y, tail.Z) });
        }
        if (springs.Count > 0)
        {
            animator.Tracks ??= new();
            animator.Tracks.Dynamics ??= new();
            animator.Tracks.Dynamics.Springs = springs;
        }
    }

    internal void AddShapes(GameObject actor)
    {
        foreach (var collider in Colliders)
            actor.Add(new ColliderComponent { Shape = collider.Shape, Center = collider.Center, Size = collider.Size,
                Static = !Dynamic, Bounce = Bounce });
        if (Dynamic && Colliders.Count > 0)
            actor.Add(new RigidBodyComponent { Mass = Mass, Drag = Drag });
    }
}

public sealed partial class Physics
{
    /// <summary>Short independent drop test using the runtime compound shape builder. Returns 120 Hz object poses.</summary>
    public static Matrix4x4[] PreviewDrop(ModelPhysics setup, float height, Vector3 velocity)
    {
        setup.Validate(256);
        if (setup.Colliders.Count == 0 || !(height is >=0 and <=100) || !(velocity.LengthSquared() <= 400))
            throw new InvalidOperationException("请生成碰撞体，使用 0 到 100 的下落高度及不超过 20 的初速。");
        var copy = setup.Copy();
        copy.Dynamic = true;
        var obj = new GameObject("预览");
        copy.AddShapes(obj);
        var first = obj.Get<ColliderComponent>()!;
        var rb = obj.Get<RigidBodyComponent>()!;
        rb.Velocity = velocity;
        float lift = height + setup.Floor - copy.Colliders.Min(c => c.Center.Y - c.Size.Y / 2);
        using var world = new BepuWorld();
        world.AddBody(new() { IsStatic = true, Size = new(1000, 1, 1000), Position = new(0, setup.Floor - .5f, 0) });
        var body = RegisterShapes(world, obj, first, rb);
        world.SetPose(body, first.Center + Vector3.UnitY * lift, Quaternion.Identity);
        var frames = new Matrix4x4[361];
        for (int i = 0; i < frames.Length; ++i)
        {
            if (i > 0) world.Step(1f / 120);
            if (!world.TryGetPose(body, out var position, out var rotation) ||
                !((position - first.Center).LengthSquared() < 1e10f) || !(rotation.LengthSquared() is >.9f and <1.1f))
                throw new InvalidOperationException("物理状态超出范围，已终止模拟。");
            frames[i] = Matrix4x4.CreateTranslation(-first.Center) * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(position);
        }
        return frames;
    }
}
