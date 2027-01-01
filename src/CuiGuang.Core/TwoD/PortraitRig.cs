using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Turn a segmented front-view character into an ordinary, editable game rig.
/// Joint coordinates are source pixels, +Y down. The returned rig is in pixels, +Y up.</summary>
public static partial class PortraitRig
{
    static float Angle(Vector2 v) => float.RadiansToDegrees(MathF.Atan2(v.Y, v.X));
    static float Wrap(float degrees) => MathF.IEEERemainder(degrees, 360f);
    static Vector2 Rotate(Vector2 v, float degrees) =>
        Vector2.TransformNormal(v, Matrix3x2.CreateRotation(float.DegreesToRadians(degrees)));

    sealed record Limb(int Side, string Upper, string Lower, string End, Vector2 Start, Vector2 Mid, Vector2 Tip)
    {
        public string Goal => End + ".target";
        public Vector2 Proximal => Mid - Start;
        public Vector2 Distal => Tip - Mid;
        public float Bend => Wrap(Angle(Distal) - Angle(Proximal));
        public int Sign => Math.Abs(Bend) > .001f ? Math.Sign(Bend) : Side;
        public float Length => Proximal.Length() + Distal.Length();
    }

    public static Rig2D Create(IReadOnlyDictionary<string, Vector2> joints, IReadOnlyList<PortraitPiece> parts,
        string textureDirectory)
    {
        ArgumentNullException.ThrowIfNull(joints);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentException.ThrowIfNullOrWhiteSpace(textureDirectory);
        if (parts.Count is < 1 or > 15) throw new InvalidDataException("请提供 1 至 15 张角色部件图。");
        if (parts.Any(p => p == null || p.Width is < 1 or > 4096 || p.Height is < 1 or > 4096 ||
            p.Pixels?.Length != p.Width * p.Height * 4 || string.IsNullOrWhiteSpace(p.Name)))
            throw new InvalidDataException("请提供有效的部件名称、图片尺寸和 BGRA 像素。");
        Vector2 Point(string key)
        {
            if (!joints.TryGetValue(key, out var p) || !float.IsFinite(p.X) || !float.IsFinite(p.Y))
                throw new InvalidDataException($"缺少有效的 {key} 关节。");
            return p;
        }

        // Ground the character at the soles, ignoring padding in both the source and the cropped parts.
        float center = (Point("ankle.L").X + Point("ankle.R").X) / 2;
        int floor = int.MinValue;
        foreach (var part in parts.Where(p => p.Name is "foot.L" or "foot.R"))
        {
            for (int i = part.Pixels.Length - 1; i >= 3; i -= 4)
            {
                if (part.Pixels[i] < 24) continue;
                floor = Math.Max(floor, part.Y + i / 4 / part.Width + 1);
                break;
            }
        }
        float bottom = floor == int.MinValue ? Math.Max(Point("foot.L").Y, Point("foot.R").Y) : floor;
        Vector2 World(Vector2 p) => new(p.X - center, bottom - p.Y);
        Vector2 Joint(string name) => World(Point(name));

        var rig = new Rig2D();
        var frames = new Dictionary<string, (Vector2 Origin, float Angle)>();
        void Bone(string name, string parent, Vector2 from, Vector2 to)
        {
            float length = (to - from).Length();
            if (!(length >= 1 && length <= 8192))
                throw new InvalidDataException($"骨骼 {name} 长度无效，请调整相邻关节位置。");
            var space = parent.Length == 0 ? default : frames[parent];
            var local = Rotate(from - space.Origin, -space.Angle);
            float angle = Angle(to - from);
            rig.Bones.Add(new() { Name = name, Parent = parent, X = local.X, Y = local.Y,
                Rotation = Wrap(angle - space.Angle), Length = length });
            frames.Add(name, (from, angle));
        }

        var pelvis = Joint("pelvis");
        var neck = Joint("neck");
        float torso = (neck - pelvis).Length();
        float control = Math.Max(1, torso * .095f);
        Bone("root", "", default, new(control, 0));
        Bone("hips", "root", pelvis, pelvis + new Vector2(control * 2, 0));
        Bone("body", "hips", pelvis, neck);
        Bone("head", "body", neck, Joint("head"));

        var arms = new List<Limb>();
        var legs = new List<Limb>();
        foreach (int sign in new[] { 1, -1 })
        {
            string suffix = sign == 1 ? ".L" : ".R";
            void Chain(bool arm, string upper, string lower, string end, string origin, string hinge, string goal)
            {
                var limb = new Limb(sign, upper + suffix, lower + suffix, end + suffix,
                    Joint(origin + suffix), Joint(hinge + suffix), Joint(goal + suffix));
                Bone(limb.Upper, arm ? "body" : "hips", limb.Start, limb.Mid);
                Bone(limb.Lower, limb.Upper, limb.Mid, limb.Tip);
                Bone(limb.End, limb.Lower, limb.Tip, Joint(limb.End));
                (arm ? arms : legs).Add(limb);
            }
            Chain(true, "arm", "forearm", "hand", "shoulder", "elbow", "wrist");
            Chain(false, "thigh", "shin", "foot", "hip", "knee", "ankle");
        }
        foreach (var limb in arms.Concat(legs))
        {
            // Wrists follow the torso. Ankle controls live under the root so planted
            // feet stay put when the hips rise, crouch or shift from side to side.
            Bone(limb.Goal, arms.Contains(limb) ? "body" : "root", limb.Tip, limb.Tip + new Vector2(control, 0));
            rig.Ik.Add(new() { Name = limb.End + ".ik", Target = limb.Goal,
                Bones = [limb.Upper, limb.Lower], BendPositive = limb.Sign > 0 });
        }

        var pose = rig.BindMatrices();
        var inverse = pose.ToDictionary(kv => kv.Key, kv =>
            Matrix3x2.Invert(kv.Value, out var inv) ? inv : throw new InvalidDataException("角色骨架不可逆。"));
        foreach (var part in parts)
        {
            if (!frames.TryGetValue(part.Name, out var frame) || part.Name == "root" || part.Name.EndsWith(".target", StringComparison.Ordinal))
                throw new InvalidDataException($"无法匹配部件 {part.Name} 对应的骨骼。");
            var worldCenter = World(new(part.X + part.Width * .5f, part.Y + part.Height * .5f));
            var centerLocal = Vector2.Transform(worldCenter, inverse[part.Name]);
            var slot = new RigSlot2D
            {
                Bone = part.Name, Name = part.Name, Shape = "image", Texture = textureDirectory + "/" + part.Name + ".png",
                Width = part.Width, Height = part.Height, Rotation = -frame.Angle, X = centerLocal.X, Y = centerLocal.Y
            };
            rig.Slots.Add(slot);
            Skin(rig, slot, worldCenter, torso, pose, inverse);
        }
        Animate(rig, arms, legs, frames["body"].Angle);
        rig.Validate();
        return rig;
    }

    // Associate a cut piece only with its anatomical neighbours. Nearest-bone
    // weighting by itself would make e.g. a wrist drive an overlapping belt.
    static void Skin(Rig2D rig, RigSlot2D slot, Vector2 center, float torso,
        Dictionary<string, Matrix3x2> pose, Dictionary<string, Matrix3x2> inverse)
    {
        var bone = rig.Bones[rig.BoneIndex(slot.Bone)];
        var zones = new List<(string Bone, Vector2 Center, float Radius, float Strength)>();
        void Zone(string name, Vector2 pivot, float r, float strength) =>
            zones.Add((name, pivot, Math.Max(1, r), strength));
        var start = pose[bone.Name].Translation;
        if (slot.Name == "body")
        {
            Zone("hips", start, torso * .55f, .85f);
            Zone("head", pose["head"].Translation, torso * .14f, .12f);
        }
        else if (slot.Name == "hips") Zone("body", start, torso * .37f, .38f);
        else if (slot.Name == "head") Zone("body", start, torso * .24f, .23f);
        else
        {
            string kind = bone.Name.Split('.')[0];
            float length = bone.Length;
            float radius = kind is "foot" or "hand" ? Math.Max(.15f * torso, length * .6f) : length * .44f;
            float blend = kind switch { "arm" => .13f, "thigh" => .21f, "hand" or "foot" => .20f, _ => .28f };
            Zone(bone.Parent, start, radius, blend);
            if (rig.Bones.Find(b => b.Parent == bone.Name) is { } child)
                Zone(child.Name, pose[child.Name].Translation, length * .43f, .22f);
        }

        // Fewer cells over faces and hands, more along long sleeves and legs.
        // Keep the generated file and the editor's triangle draw count modest.
        int Cells(float size) => Math.Clamp((int)MathF.Ceiling(size / Math.Max(1, torso * .145f)), 3, 9);
        var mesh = RigMesh2D.Grid(slot.Shape, Cells(slot.Width), Cells(slot.Height));
        foreach (var vertex in mesh.Vertices)
        {
            Vector2 p = center + new Vector2((vertex.U - .5f) * slot.Width, (.5f - vertex.V) * slot.Height);
            void Influence(string name, float w)
            {
                var local = Vector2.Transform(p, inverse[name]);
                vertex.Weights.Add(new RigWeight2D { Bone = name, X = local.X, Y = local.Y, Weight = w });
            }
            float rest = 1;
            foreach (var zone in zones)
            {
                float t = 1 - Vector2.Distance(p, zone.Center) / zone.Radius;
                if (t <= 0) continue;
                float weight = t * t * (3 - 2 * t) * zone.Strength;
                if (weight < .001f) continue;
                rest -= weight;
                Influence(zone.Bone, weight);
            }
            Influence(bone.Name, rest);
        }
        slot.Mesh = mesh;
    }
}
