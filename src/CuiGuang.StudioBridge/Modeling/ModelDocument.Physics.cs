using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;

namespace CuiGuang.StudioBridge.Modeling;

internal enum ModelSimulation { Dynamics, Impact, Ragdoll }

internal sealed partial class ModelDocument
{
    public ModelPhysics Physics { get; set; } = new();

    void ValidatePhysics()
    {
        if (Physics == null) throw new InvalidDataException("缺少模型物理设置。");
        Physics.Validate(Bones.Count);
        foreach (var j in Physics.Joints.Where(j => j.Mode != ModelJointMode.Passive))
            if (Bones.Count(b => b.Name == Bones[j.Bone].Name) != 1)
                throw new InvalidDataException("头发与布料动力学需要唯一骨骼名。");
    }

    public void GenerateColliders(CollisionShape shape, bool parts)
    {
        if (Vertices.Count == 0 || FaceCount == 0) throw new InvalidDataException("请先建立网格。");
        ModelCollider Fit(int[] ids)
        {
            var p = ids.Select(i => Vertices[i]).ToArray();
            var lo = p.Aggregate(Vector3.Min);
            var hi = p.Aggregate(Vector3.Max);
            var center = (lo + hi) * .5f;
            var size = Vector3.Max(hi - lo, new(.002f));
            if (shape == CollisionShape.Sphere)
                size = new(Math.Max(.002f, p.Max(v => Vector3.Distance(v, center)) * 2));
            if (shape == CollisionShape.Capsule)
            {
                float diameter = Math.Max(.002f, 2 * p.Max(v => (new Vector2(v.X - center.X, v.Z - center.Z)).Length()));
                float halfShaft = p.Max(v =>
                {
                    var d = v - center;
                    return Math.Abs(d.Y) - MathF.Sqrt(Math.Max(0, diameter * diameter * .25f - d.X*d.X - d.Z*d.Z));
                });
                size = new(diameter, diameter + 2 * Math.Max(0, halfShaft), diameter);
            }
            return new(shape, center, size);
        }
        if (parts)
        {
            var groups = Parts();
            if (groups.Length > 64) throw new InvalidDataException("独立部件超过 64 个，请使用整体碰撞。");
            Physics.Colliders = groups.Select(g => Fit(g.SelectMany(f => Indices.GetRange(3*f,3)).Distinct().ToArray())).ToList();
        }
        else Physics.Colliders = [Fit(Indices.Distinct().ToArray())];
        Physics.Floor = Physics.Colliders.Min(c => c.Center.Y - c.Size.Y / 2);
    }

    public ModelJoint JointSettings(int id)
    {
        CheckJoint(id);
        var b = Bones[id];
        return Physics.Joints.Find(j => j.Bone == id) ??
            new ModelJoint(id, Math.Clamp(Vector3.Distance(b.Tail, b.Head) * .12f, .001f, 1), b.Parent < 0 ? 165 : 75);
    }

    public int[] HierarchyOrder()
    {
        var depth = new int[Bones.Count];
        for (int i = 0; i < Bones.Count; i++)
            for (int k = Bones[i].Parent; k >= 0; k = Bones[k].Parent) depth[i]++;
        return Enumerable.Range(0, Bones.Count).OrderBy(i => depth[i]).ToArray();
    }

    public void SetupJoints(ModelJoint? apply = null, bool branch = false)
    {
        if (Bones.Count == 0) throw new InvalidOperationException("请先建立骨骼。");
        var order = HierarchyOrder();
        var settings = Physics.Joints.ToDictionary(j => j.Bone);
        var ids = new HashSet<int>();
        foreach (int i in order)
        {
            if (apply == null) settings[i] = JointSettings(i);
            else if (i == apply.Bone || branch && ids.Contains(Bones[i].Parent))
            {
                ids.Add(i);
                settings[i] = apply with { Bone = i };
            }
        }
        Physics.Joints = order.Where(settings.ContainsKey).Select(i => settings[i]).ToList();
    }

    static Quaternion Swing(Vector3 from, Vector3 to, float max = 180)
    {
        if (from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f || max == 0) return Quaternion.Identity;
        var a = Vector3.Normalize(from);
        var b = Vector3.Normalize(to);
        float angle = Math.Min(max * MathF.PI / 180, MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)));
        if (angle < 1e-6f) return Quaternion.Identity;
        var axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-12f) axis = Vector3.Cross(a, Math.Abs(a.X) < .8f ? Vector3.UnitX : Vector3.UnitY);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
    }

    // Build into an isolated clip. UI timing cannot affect the integration or mutate source keys.
    public ModelAction Simulate(string name, ModelSimulation mode, int bone, int hitFrame, Vector3 velocity)
    {
        ValidatePhysics();
        CheckJoint(bone);
        var clip = Clips[ActiveClip];
        int end = clip.EndFrame;
        if (mode != ModelSimulation.Dynamics && (hitFrame < 0 || hitFrame >= end))
            throw new InvalidOperationException("请在末帧之前选择受击起始帧。");
        if (mode == ModelSimulation.Dynamics && !Physics.Joints.Any(j => j.Mode != ModelJointMode.Passive))
            throw new InvalidOperationException("请先为至少一根骨骼应用头发或布料动力学。");
        if (!(velocity.LengthSquared() <= 400)) throw new InvalidOperationException("初速长度不能超过 20。");
        if (end > 30 * Fps || end > 3600 || mode == ModelSimulation.Ragdoll && Bones.Count > 128)
            throw new InvalidOperationException("请先裁剪到 30 秒、3600 帧内。布娃娃最多 128 根骨骼。");
        int[] order = HierarchyOrder();
        var settings = Enumerable.Range(0, Bones.Count).Select(JointSettings).ToArray();
        var offsets = BindOffsets();
        var rest = new Matrix4x4[Bones.Count];
        var tail = new Vector3[Bones.Count];
        var world = new Matrix4x4[Bones.Count];
        var previous = new Vector3[Bones.Count];
        var speed = new Vector3[Bones.Count];
        foreach (int i in order)
        {
            var b = Bones[i];
            rest[i] = Matrix4x4.CreateScale(b.RestScale) * Matrix4x4.CreateFromQuaternion(b.RestRotation)
                * Matrix4x4.CreateTranslation(offsets[i]) * (b.Parent < 0 ? Matrix4x4.Identity : rest[b.Parent]);
            if (!Matrix4x4.Invert(rest[i], out var inverse)) throw new InvalidDataException("骨骼变换不可逆。");
            tail[i] = Vector3.Transform(b.Tail, inverse);
        }

        if (mode == ModelSimulation.Ragdoll) return Ragdoll();
        int steps = Math.Max(1, (int)Math.Ceiling(120d / Fps));
        float dt = 1f / (steps * Fps);
        Dictionary<int,(Vector3 At, Vector3 Bind)> cloth = [];
        return BakeMotion(name, end, f =>
        {
            var pose = SamplePose(f);
            for (int k = f == 0 ? steps : 1; k <= steps; k++)
            {
                float time = f-1+(float)k/steps;
                var input = k == steps ? pose : SamplePose(time);
                cloth.Clear();
                foreach (int i in order)
                {
                    var b = Bones[i];
                    var j = settings[i];
                    var parent = b.Parent < 0 ? Matrix4x4.Identity : world[b.Parent];
                    var origin = offsets[i] + input.Translations[i];
                    var rotation = b.RestRotation * input.Rotations[i];
                    var scale = Matrix4x4.CreateScale(b.RestScale * input.Scales[i]);
                    var location = Matrix4x4.CreateTranslation(origin) * parent;
                    world[i] = scale * Matrix4x4.CreateFromQuaternion(rotation) * location;
                    if (mode == ModelSimulation.Impact ? i != bone : j.Mode == ModelJointMode.Passive) continue;
                    var goal = Vector3.Transform(tail[i], world[i]);
                    if (time <= (mode == ModelSimulation.Impact ? hitFrame : 0))
                    {
                        previous[i] = goal;
                        speed[i] = i == bone ? velocity : Vector3.Zero;
                        continue;
                    }
                    float gravity = mode == ModelSimulation.Impact ? 0 : j.Gravity;
                    var force = (goal - previous[i]) * j.Stiffness - Vector3.UnitY * gravity;
                    speed[i] = (speed[i] + force * dt) * MathF.Exp(-j.Damping * dt);
                    var p = previous[i] + speed[i] * dt;
                    bool fabric = mode == ModelSimulation.Dynamics && j.Mode == ModelJointMode.Cloth;
                    if (fabric && cloth.TryGetValue(j.Row, out var neighbor))
                    {
                        var side = p - neighbor.At;
                        float gap = side.Length();
                        if (gap > 1e-6f) p -= side * ((gap - Vector3.Distance(goal, neighbor.Bind)) / gap * .5f);
                    }
                    if (mode == ModelSimulation.Dynamics) p.Y = Math.Max(p.Y, Physics.Floor + j.Radius);
                    if (!Matrix4x4.Invert(parent, out var inverse)) throw new InvalidDataException("父骨骼缩放为零。");
                    var swing = Swing(Vector3.Transform(goal, inverse) - origin, Vector3.Transform(p, inverse) - origin, j.Limit);
                    rotation = Rotation(swing * rotation);
                    input.Rotations[i] = Rotation(Quaternion.Inverse(b.RestRotation) * rotation);
                    world[i] = scale * Matrix4x4.CreateFromQuaternion(rotation) * location;
                    var point = Vector3.Transform(tail[i], world[i]);
                    speed[i] = (point - previous[i]) / dt;
                    if (speed[i].LengthSquared() > 2500) speed[i] = Vector3.Normalize(speed[i]) * 50;
                    previous[i] = point;
                    if (fabric) cloth[j.Row] = (point, goal);
                }
            }
            return pose;
        });

        ModelAction Ragdoll()
        {
            using var sim = new BepuWorld(velocityIterations: 10);
            // Disable internal contacts. Adjacent bone capsules often overlap at the bind pose.
            sim.SetLayerCollision(1, 1, false);
            sim.AddBody(new() { IsStatic = true, Size = new(1000, 1, 1000), Position = new(0, Physics.Floor - .5f, 0) });
            var initial = SamplePose(hitFrame);
            var bind = SkinMatrices(initial);
            var bodies = new PhysicsBodyHandle[Bones.Count];
            var axes = new Quaternion[Bones.Count];
            var bases = new Quaternion[Bones.Count];
            var half = new float[Bones.Count];
            var heads = new Vector3[Bones.Count];
            var animated = new Quaternion[Bones.Count];
            foreach (int i in order)
            {
                var b = Bones[i];
                bases[i] = (b.Parent < 0 ? Quaternion.Identity : bases[b.Parent]) * b.RestRotation * initial.Rotations[i];
                heads[i] = Vector3.Transform(b.Head, bind[i]);
                var endPos = Vector3.Transform(b.Tail, bind[i]);
                var length = Vector3.Distance(heads[i], endPos);
                if (!(length is >= .005f and <= 100)) throw new InvalidDataException("布娃娃骨长需要在 0.005 到 100 之间。");
                half[i] = length / 2;
                axes[i] = Swing(Vector3.UnitY, endPos - heads[i]);
                float radius = Math.Min(half[i], settings[i].Radius);
                bodies[i] = sim.AddBody(new()
                {
                    Shape = PhysicsShapeKind.Capsule, Radius = radius, Length = Math.Max(.002f, length - 2*radius),
                    Position = (endPos + heads[i]) / 2, Rotation = axes[i], Layer = 1, ContinuousDetection = true,
                    AngularDamping = .35f, LinearDamping = Math.Min(Physics.Drag, 1), Mass = Physics.Mass / Bones.Count,
                    Material = new(Restitution: Physics.Bounce), LinearVelocity = i == bone ? velocity : default
                });
                if (b.Parent >= 0) sim.AddBallSocket(bodies[b.Parent], bodies[i], heads[i]);
            }
            int substeps = Math.Max(1, (int)Math.Ceiling(120d / Fps));
            return BakeMotion(name, end, frame =>
            {
                if (frame <= hitFrame) return SamplePose(frame);
                for (int s = 0; s < substeps; s++) sim.Step(1f / (substeps * Fps));
                var result = SamplePose(hitFrame);
                foreach (int i in order)
                {
                    if (!sim.TryGetPose(bodies[i], out var position, out var q) ||
                        !(Vector3.DistanceSquared(position, heads[i]) < 1e8f) || !(q.LengthSquared() is >.9f and <1.1f))
                        throw new InvalidDataException("布娃娃运动超出范围，已停止模拟。");
                    var b = Bones[i];
                    var parentRotation = b.Parent < 0 ? Quaternion.Identity : animated[b.Parent];
                    var desired = q * Quaternion.Conjugate(axes[i]) * bases[i];
                    var reference = parentRotation * b.RestRotation * initial.Rotations[i];
                    var change = Rotation(Quaternion.Inverse(reference) * desired);
                    float angle = 2 * MathF.Acos(Math.Min(1, Math.Abs(change.W)));
                    float limit = settings[i].Limit * MathF.PI / 180;
                    if (angle > limit) change = Quaternion.Slerp(Quaternion.Identity, change, limit / angle);
                    animated[i] = Rotation(reference * change);
                    result.Rotations[i] = Rotation(initial.Rotations[i] * change);
                    if (b.Parent < 0)
                        result.Translations[i] += position - Vector3.Transform(Vector3.UnitY * half[i], q) - heads[i];
                }
                // Project the constrained skeleton above the floor after limiting joint rotations.
                var skin = SkinMatrices(result);
                float lift = 0;
                foreach (int i in order)
                {
                    float y = Math.Min(Vector3.Transform(Bones[i].Head, skin[i]).Y, Vector3.Transform(Bones[i].Tail, skin[i]).Y);
                    lift = Math.Max(lift, Physics.Floor - y);
                }
                if (lift > 0)
                    foreach (int i in order) if (Bones[i].Parent < 0) result.Translations[i].Y += lift;
                return result;
            });
        }
    }
}
