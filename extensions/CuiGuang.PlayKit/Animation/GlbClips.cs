using System.IO;
using System.Numerics;
using SharpGLTF.Schema2;

namespace CuiGuang.PlayKit.Animation;

/// <summary>Import a self-contained GLB. All baked clips from one bank share a rig for MotionTree blending.</summary>
public sealed class GlbClips
{
    readonly ModelRoot model;
    readonly Node?[] nodes;
    readonly int[] parents;
    public Skeleton Rig { get; }
    public IReadOnlyList<string> Names { get; }
    public static GlbClips Load(string path)
    {
        if (new FileInfo(path).Length > 128L * 1024 * 1024) throw new InvalidDataException("预览文件不能超过 128 MiB。");
        return new GlbClips(File.ReadAllBytes(path));
    }
    public GlbClips(byte[] data)
    {
        model = ModelRoot.ParseGLB(new ArraySegment<byte>(data));
        if (model.LogicalAnimations.Count == 0) throw new InvalidDataException("此 GLB 没有动画片段。");
        Names = model.LogicalAnimations.Select((a,i) => $"{i + 1}   {a.Name ?? "动作"}   {a.Duration:0.##} s").ToArray();
        // Include helper nodes between joints. Their transforms can carry the actual animation.
        var selected = new HashSet<Node>();
        var skin = model.LogicalSkins.MaxBy(s => s.JointsCount);
        if (skin != null)
        {
            for (int i = 0; i < skin.JointsCount; i++)
            {
                var (joint, _) = skin.GetJoint(i);
                for (Node? n = joint; n != null && selected.Add(n); n = n.VisualParent) { }
            }
        }
        else foreach (var node in model.LogicalNodes) selected.Add(node);
        if (selected.Count is < 2 or > 512) throw new InvalidDataException("骨线预览支持 2 到 512 个骨骼或层级节点。");
        var order = new List<Node?>();
        var hierarchy = new List<int>();
        var roots = selected.Where(n => n.VisualParent == null).ToArray();
        if (roots.Length > 1) { order.Add(null); hierarchy.Add(-1); }
        void Visit(Node node, int parent)
        {
            int here = order.Count;
            order.Add(node); hierarchy.Add(parent);
            foreach (var child in node.VisualChildren)
                if (selected.Contains(child)) Visit(child, here);
        }
        foreach (var root in roots) Visit(root, roots.Length > 1 ? 0 : -1);
        if (order.Count < selected.Count) throw new InvalidDataException("GLB 节点层级不完整。");
        nodes = order.ToArray(); parents = hierarchy.ToArray();
        var names = new HashSet<string>();
        var boneList = new List<Bone>();
        var rest = ReadFrame(-1, 0);
        for (int i = 0; i < nodes.Length; i++)
        {
            string key = nodes[i]?.Name ?? "";
            if (string.IsNullOrWhiteSpace(key)) key = "Node" + i;
            while (!names.Add(key)) key += "_" + i;
            boneList.Add(new Bone(key, parents[i], rest[i]));
        }
        Rig = new Skeleton(boneList);
    }

    // Preserve scaled bone lengths in world space, then remove scale when constructing the rigid hierarchy.
    JointPose[] ReadFrame(int index, float time)
    {
        var world = new Matrix4x4[nodes.Length];
        var rotations = new Quaternion[nodes.Length];
        var pose = new JointPose[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i]; int p = parents[i];
            var local = n == null ? Matrix4x4.Identity : index < 0 ? n.LocalMatrix :
                n.GetLocalTransform(model.LogicalAnimations[index], time).Matrix;
            world[i] = p < 0 ? local : local * world[p];
            if (!Matrix4x4.Decompose(world[i], out _, out rotations[i], out var point))
                throw new InvalidDataException("节点含无法分解的剪切变换。");
            var inverse = p < 0 ? Quaternion.Identity : Quaternion.Inverse(rotations[p]);
            pose[i] = new JointPose(p < 0 ? point : Vector3.Transform(point - world[p].Translation, inverse),
                Quaternion.Normalize(inverse * rotations[i]));
        }
        return pose;
    }
    public MotionClip Bake(int index, int fps = 30)
    {
        var clip = model.LogicalAnimations[index];
        float seconds = clip.Duration;
        if (!(seconds > 0 && seconds <= 600) || fps is < 1 or > 120)
            throw new InvalidDataException("动作须大于 0 秒且不超过 10 分钟。");
        int intervals = Math.Clamp((int)MathF.Ceiling(seconds * fps), 1, Math.Min(3600, 300000 / Rig.Count));
        var channels = Enumerable.Range(0, Rig.Count).Select(_ => new MotionKey[intervals + 1]).ToArray();
        for (int frame = 0; frame <= intervals; frame++)
        {
            float phase = frame / (float)intervals;
            var pose = ReadFrame(index, phase * seconds);
            for (int i = 0; i < pose.Length; i++) channels[i][frame] = new MotionKey(phase, pose[i]);
        }
        // Root motion stays in the original root track. No second displacement is applied.
        return new MotionClip(Names[index], Rig, seconds, Vector3.Zero,
            Enumerable.Range(0, Rig.Count).ToDictionary(i => Rig[i].Name, i => channels[i]));
    }
}

/// <summary>Map common humanoid names, transfer world limb directions rather than assuming matching local axes.</summary>
internal sealed class GlbPlayback
{
    readonly Dictionary<string,int> index = [];
    readonly MotionTree tree;
    readonly Vector3 hipOrigin;
    readonly float sizeRatio;
    public readonly Pose Original;
    public readonly Vector3 Center;
    public readonly float Size;
    public readonly bool CanMap;
    public bool Retarget;
    public double Phase => tree.Phase;
    public string Name => tree.Dominant;
    public GlbPlayback(MotionClip clip)
    {
        tree = new MotionTree((0, clip));
        Original = new Pose(clip.Rig);
        var boundsMin = new Vector3(float.PositiveInfinity);
        var boundsMax = new Vector3(float.NegativeInfinity);
        for (int i = 0; i <= 32; i++)
        {
            clip.Sample(Original, i / 32.0, false);
            foreach (var joint in Original.World)
            {
                boundsMin = Vector3.Min(boundsMin, joint.Position);
                boundsMax = Vector3.Max(boundsMax, joint.Position);
            }
        }
        Center = (boundsMin + boundsMax) * .5f;
        Size = Math.Max(.001f, (boundsMax - boundsMin).Length());
        clip.Sample(Original, 0);
        string Clean(string value) => new string(value.Split(':')[^1].Where(char.IsLetterOrDigit).ToArray())
            .ToLowerInvariant().Replace("mixamorig", "");
        var names = Enumerable.Range(0, clip.Rig.Count).Select(i => Clean(clip.Rig[i].Name)).ToArray();
        void Map(string target, params string[] options)
        {
            foreach (var alias in options.Prepend(target))
            {
                int id = Array.IndexOf(names, Clean(alias));
                if (id >= 0) { index[target] = id; return; }
            }
        }
        Map("Pelvis", "Hips"); Map("Spine", "Spine01"); Map("Chest", "Spine2", "Spine03", "UpperChest");
        Map("Neck", "Neck01"); Map("Head");
        foreach (var side in TrainingRig.Sides)
        {
            string prefix = side == "L" ? "Left" : "Right";
            Map(side + "Hip", prefix + "UpLeg", prefix + "UpperLeg", "thigh" + side);
            Map(side + "Knee", prefix + "Leg", prefix + "LowerLeg", "calf" + side);
            Map(side + "Foot", prefix + "Foot", "foot" + side);
            Map(side + "Shoulder", prefix + "Arm", prefix + "UpperArm", "upperarm" + side);
            Map(side + "Elbow", prefix + "ForeArm", prefix + "LowerArm", "lowerarm" + side);
            Map(side + "Hand", prefix + "Hand", "hand" + side);
        }
        if (index.Count != 17) return;
        hipOrigin = Point("Pelvis");
        float height = Vector3.Distance(Point("Head"), (Point("LFoot") + Point("RFoot")) * .5f);
        if (height < 1e-5f) return;
        sizeRatio = 1.53f / height;
        CanMap = Retarget = true;
    }

    Vector3 Point(string joint) => Original.World[index[joint]].Position;
    public void Advance(float dt, Pose target)
    {
        tree.Advance(Original, 0, dt);
        if (!CanMap || !Retarget) return;
        target.Reset();
        var hips = Point("RHip") - Point("LHip");
        var travel = (Point("Pelvis") - hipOrigin) * sizeRatio;
        target.Local[0] = new(target.Local[0].Position + Vector3.UnitY * travel.Y,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-hips.Z, hips.X)));
        target.Update();
        void Aim(string a, string b) => target.Aim(a, b, Point(b) - Point(a));
        Aim("Spine", "Chest"); Aim("Chest", "Neck"); Aim("Neck", "Head");
        foreach (string s in TrainingRig.Sides)
        {
            Aim(s + "Hip", s + "Knee"); Aim(s + "Knee", s + "Foot");
            Aim(s + "Shoulder", s + "Elbow"); Aim(s + "Elbow", s + "Hand");
        }
        float lowest = Math.Min(target.World[target.Rig["LFoot"]].Position.Y, target.World[target.Rig["RFoot"]].Position.Y);
        target.Local[0] = target.Local[0] with { Position = target.Local[0].Position + Vector3.UnitY * Math.Max(0, .105f - lowest) };
        target.Update();
    }
}
