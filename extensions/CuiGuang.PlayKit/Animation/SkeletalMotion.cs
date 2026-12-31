using System.Numerics;

namespace CuiGuang.PlayKit.Animation;

/// <summary>Positions and rotations are parent-local unless sampled from Pose.World.</summary>
public readonly record struct JointPose(Vector3 Position, Quaternion Rotation)
{
    public JointPose(Vector3 position) : this(position, Quaternion.Identity) { }
    public static JointPose Mix(JointPose a, JointPose b, float weight) =>
        new(Vector3.Lerp(a.Position, b.Position, weight), Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, weight)));
    public JointPose Child(JointPose local) => new(Position + Vector3.Transform(local.Position, Rotation),
        Quaternion.Normalize(Rotation * local.Rotation));
    internal JointPose Checked()
    {
        if (!float.IsFinite(Position.LengthSquared()) || !float.IsFinite(Rotation.LengthSquared()) || Rotation.LengthSquared() < 1e-12f)
            throw new ArgumentException("骨骼变换无效");
        return this with { Rotation = Quaternion.Normalize(Rotation) };
    }
}

public sealed record Bone(string Name, int Parent, JointPose Bind);
public sealed record Socket(string Name, string Joint, JointPose Offset);
public sealed record Wearable(string Slot, string Item, string SocketName, JointPose Offset);

/// <summary>A single rooted skeleton. Parent indices precede their children.</summary>
public sealed class Skeleton
{
    readonly Bone[] bones;
    readonly Dictionary<string,int> index = new(StringComparer.Ordinal);
    public int Count => bones.Length;
    public Bone this[int i] => bones[i];
    public int this[string name] => index[name];
    public bool Find(string name, out int i) => index.TryGetValue(name, out i);
    public Skeleton(IEnumerable<Bone> source)
    {
        bones = source.ToArray();
        if (bones.Length == 0) throw new ArgumentException("缺少根节点");
        for (int i = 0; i < bones.Length; i++)
        {
            var b = bones[i];
            if (string.IsNullOrWhiteSpace(b.Name) || !index.TryAdd(b.Name, i) ||
                (i == 0 ? b.Parent != -1 : b.Parent < 0 || b.Parent >= i))
                throw new ArgumentException("骨骼重名或父级顺序无效");
            bones[i] = b with { Bind = b.Bind.Checked() };
        }
    }

    public int[] Branch(string name)
    {
        var included = new bool[Count];
        int start = this[name];
        included[start] = true;
        for (int i = start + 1; i < Count; i++) included[i] = included[bones[i].Parent];
        return Enumerable.Range(start, Count - start).Where(i => included[i]).ToArray();
    }
}

public sealed class Pose
{
    public Skeleton Rig { get; }
    public JointPose[] Local { get; }
    public JointPose[] World { get; }
    public Pose(Skeleton rig)
    {
        Rig = rig;
        Local = new JointPose[rig.Count];
        World = new JointPose[rig.Count];
        Reset();
    }
    public void Reset()
    {
        for (int i = 0; i < Rig.Count; i++) Local[i] = Rig[i].Bind;
        Update();
    }
    public void Update()
    {
        World[0] = Local[0];
        for (int i = 1; i < Rig.Count; i++) World[i] = World[Rig[i].Parent].Child(Local[i]);
    }

    public JointPose Resolve(Socket socket) => World[Rig[socket.Joint]].Child(socket.Offset);

    public void Layer(Pose overlay, ReadOnlySpan<int> mask, float weight)
    {
        if (Rig != overlay.Rig) throw new ArgumentException("叠加前需重定向到当前骨架");
        weight = Math.Clamp(weight, 0, 1);
        foreach (int i in mask) Local[i] = JointPose.Mix(Local[i], overlay.Local[i], weight);
        Update();
    }

    /// <summary>Map target bone names to source names. Preserves bind lengths, assumes matching local axes.</summary>
    public void Retarget(Pose source, float rootScale = 1, IReadOnlyDictionary<string,string>? names = null)
    {
        if (ReferenceEquals(this, source) || !float.IsFinite(rootScale) || rootScale <= 0)
            throw new ArgumentException("需使用独立姿态和正数比例");
        for (int i = 0; i < Rig.Count; i++)
        {
            var target = Rig[i];
            string key = names != null && names.TryGetValue(target.Name, out var alias) ? alias : target.Name;
            Local[i] = target.Bind;
            if (!source.Rig.Find(key, out int j)) continue;
            var rest = source.Rig[j].Bind;
            var anim = source.Local[j];
            Local[i] = new(target.Bind.Position + (i == 0 ? (anim.Position - rest.Position) * rootScale : Vector3.Zero),
                Quaternion.Normalize(target.Bind.Rotation * Quaternion.Inverse(rest.Rotation) * anim.Rotation));
        }
        Update();
    }

    static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(from, to), -1, 1);
        if (dot < -.99999f)
        {
            var axis = Math.Abs(from.X) < .8f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, axis)), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + dot));
    }

    internal void Aim(string bone, string child, Vector3 direction)
    {
        int i = Rig[bone];
        Vector3 current = World[Rig[child]].Position - World[i].Position;
        if (direction.LengthSquared() > 1e-10f && current.LengthSquared() > 1e-10f)
            SetWorldRotation(i, FromTo(current, direction) * World[i].Rotation);
    }
    void SetWorldRotation(int index, Quaternion worldRotation)
    {
        int parent = Rig[index].Parent;
        var q = parent < 0 ? worldRotation : Quaternion.Inverse(World[parent].Rotation) * worldRotation;
        Local[index] = Local[index] with { Rotation = Quaternion.Normalize(q) };
        Update();
    }

    /// <summary>Analytic two-link IK, with world-space pole point and optional end orientation.</summary>
    public float SolveTwoBone(string tip, Vector3 target, Vector3 pole, Quaternion? tipRotation = null)
    {
        int end = Rig[tip], middle = Rig[end].Parent;
        int start = middle >= 0 ? Rig[middle].Parent : -1;
        if (start < 0 || !float.IsFinite(target.LengthSquared()) || !float.IsFinite(pole.LengthSquared()))
            throw new ArgumentException("IK 链或目标无效");
        Vector3 a = World[start].Position, b = World[middle].Position, c = World[end].Position;
        float upper = Vector3.Distance(a, b), lower = Vector3.Distance(b, c);
        if (Math.Min(upper, lower) < .00001f) throw new ArgumentException("IK 骨长必须大于零");
        var axis = target - a;
        float raw = axis.Length();
        axis = raw < 1e-6f ? Vector3.Normalize(b - a) : axis / raw;
        var side = pole - a;
        side -= Vector3.Dot(axis, side) * axis;
        if (side.LengthSquared() < 1e-9f)
            side = Vector3.Cross(axis, Math.Abs(axis.Z) < .95f ? Vector3.UnitZ : Vector3.UnitX);
        float d = Math.Clamp(raw, MathF.Abs(upper - lower) + 1e-6f, upper + lower);
        float along = (upper * upper - lower * lower + d * d) / (2 * d);
        float height = MathF.Sqrt(MathF.Max(0, upper * upper - along * along));
        var bend = a + axis * along + Vector3.Normalize(side) * height;
        SetWorldRotation(start, FromTo(b - a, bend - a) * World[start].Rotation);
        var pivot = World[middle].Position;
        SetWorldRotation(middle, FromTo(World[end].Position - pivot, a + axis * d - pivot) * World[middle].Rotation);
        if (tipRotation is { } q) SetWorldRotation(end, new JointPose(Vector3.Zero, q).Checked().Rotation);
        return Vector3.Distance(target, World[end].Position);
    }
}

/// <summary>One item per slot. A socket follows the current bone and its ancestors.</summary>
public sealed class AttachmentSet(IEnumerable<Socket> sockets)
{
    readonly Dictionary<string,Socket> anchors = sockets.ToDictionary(x => x.Name);
    readonly Dictionary<string,Wearable> items = new();
    public void Equip(Wearable item)
    {
        if (!anchors.ContainsKey(item.SocketName)) throw new ArgumentException("缺少挂点");
        items[item.Slot] = item;
    }
    public bool Remove(string slot) => items.Remove(slot);
    public (string Item, JointPose World)? Get(Pose pose, string slot) =>
        !items.TryGetValue(slot, out var item) ? null :
        (item.Item, pose.Resolve(anchors[item.SocketName]).Child(item.Offset));
}

public readonly record struct MotionKey(float Phase, JointPose Transform);
public readonly record struct MotionEvent(float Phase, string Name);

/// <summary>Key times are normalized to [0,1]. CycleTravel is extracted separately from local poses.</summary>
public sealed class MotionClip
{
    readonly Dictionary<int,MotionKey[]> tracks = new();
    readonly MotionEvent[] events;
    public string Name { get; }
    public Skeleton Rig { get; }
    public float Seconds { get; }
    public Vector3 CycleTravel { get; }

    public MotionClip(string name, Skeleton rig, float seconds, Vector3 cycleTravel,
        IReadOnlyDictionary<string,MotionKey[]> channels, IEnumerable<MotionEvent>? markers = null)
    {
        if (seconds <= 0 || !float.IsFinite(seconds) || !float.IsFinite(cycleTravel.LengthSquared()))
            throw new ArgumentException("片段时长或根位移无效");
        Rig = rig; Name = name; Seconds = seconds; CycleTravel = cycleTravel;
        foreach (var (bone, keys) in channels)
        {
            if (keys.Length == 0) throw new ArgumentException("空动画轨道");
            var ordered = keys.OrderBy(k => k.Phase).ToArray();
            float last = -1;
            for (int i = 0; i < ordered.Length; i++)
            {
                var k = ordered[i];
                if (!(k.Phase >= 0 && k.Phase <= 1 && k.Phase > last)) throw new ArgumentException("关键帧位置无效或重复");
                ordered[i] = k with { Transform = k.Transform.Checked() };
                last = k.Phase;
            }
            tracks.Add(rig[bone], ordered);
        }
        events = markers?.OrderBy(k => k.Phase).ToArray() ?? [];
        if (events.Any(m => !(m.Phase >= 0 && m.Phase < 1))) throw new ArgumentException("事件位置须位于 [0,1)");
    }

    public void Sample(Pose into, double cycles, bool loop = true)
    {
        if (into.Rig != Rig || !double.IsFinite(cycles)) throw new ArgumentException("骨架或采样时间错误");
        float t = (float)(loop ? cycles - Math.Floor(cycles) : Math.Clamp(cycles, 0, 1));
        into.Reset();
        foreach (var (joint, keys) in tracks)
        {
            int lo = 0, hi = keys.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (keys[mid].Phase < t) lo = mid + 1;
                else hi = mid;
            }
            var b = keys[lo];
            if (lo == 0 || t >= b.Phase) into.Local[joint] = b.Transform;
            else
            {
                var a = keys[lo - 1];
                into.Local[joint] = JointPose.Mix(a.Transform, b.Transform, (t - a.Phase) / (b.Phase - a.Phase));
            }
        }
        into.Update();
    }

    public void Notify(double from, double to, Action<string> send)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || to < from || to - from > 1000 ||
            Math.Abs(to) > 1e12) throw new ArgumentOutOfRangeException(nameof(to));
        for (long cycle = (long)Math.Floor(from); cycle <= (long)Math.Floor(to); cycle++)
            foreach (var marker in events)
            {
                double t = cycle + (double)marker.Phase;
                if (t > from && t <= to) send(marker.Name);
            }
    }
}

/// <summary>Phase-synchronized 1D locomotion. Emit markers from the dominant clip only.</summary>
public sealed class MotionTree
{
    readonly (float Threshold, MotionClip Clip)[] nodes;
    readonly Pose other;
    readonly int[] all;
    public double Phase { get; private set; }
    public float Period { get; private set; }
    public string Dominant { get; private set; }
    public MotionTree(params (float Threshold, MotionClip Clip)[] children)
    {
        if (children.Length == 0) throw new ArgumentException("至少一个动作");
        nodes = children.OrderBy(c => c.Threshold).ToArray();
        var rig = nodes[0].Clip.Rig;
        if (nodes.Any(c => !float.IsFinite(c.Threshold) || c.Clip.Rig != rig) ||
            nodes.Select(c => c.Threshold).Distinct().Count() != nodes.Length)
            throw new ArgumentException("阈值重复或骨架不符");
        other = new(rig); all = Enumerable.Range(0, rig.Count).ToArray(); Dominant = nodes[0].Clip.Name;
    }
    public Vector3 Advance(Pose output, float parameter, float dt, Action<string>? send = null)
    {
        if (!(dt >= 0 && dt <= 60) || !float.IsFinite(parameter)) throw new ArgumentOutOfRangeException(nameof(dt));
        int i = 0;
        while (i < nodes.Length - 1 && nodes[i + 1].Threshold <= parameter) i++;
        var a = nodes[i]; var b = nodes[Math.Min(i + 1, nodes.Length - 1)];
        float w = a.Threshold == b.Threshold ? 0 : Math.Clamp((parameter - a.Threshold) / (b.Threshold - a.Threshold), 0, 1);
        var active = w >= .5f ? b.Clip : a.Clip;
        Dominant = active.Name;
        Period = (1 - w) * a.Clip.Seconds + w * b.Clip.Seconds;
        double next = Phase + dt / Period;
        a.Clip.Sample(output, next);
        if (w > 0) { b.Clip.Sample(other, next); output.Layer(other, all, w); }
        if (send != null) active.Notify(Phase, next, send);
        Phase = next - Math.Floor(next);
        return Vector3.Lerp(a.Clip.CycleTravel / a.Clip.Seconds, b.Clip.CycleTravel / b.Clip.Seconds, w) * dt;
    }
}
