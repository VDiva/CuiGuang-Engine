using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// IDs are glTF logical node indices, never list offsets or skin-local joint indices.
internal sealed partial class ModelRig
{
    sealed record Role(string Key, string Label, bool Required, params string[] Names);

    static IEnumerable<Role> HumanRoles()
    {
        yield return new("Hips", "骨盆", true, "hips", "pelvis", "hip", "骨盆", "盆骨", "髋部", "胯部", "臀部", "下半身");
        yield return new("Spine", "脊柱", true, "spine", "spine01", "spine1", "waist", "脊柱", "脊椎", "腰", "腰部", "上半身");
        yield return new("Chest", "胸部", false, "chest", "spine1", "spine02", "spine2", "胸部", "胸腔", "胸", "上半身2");
        yield return new("UpperChest", "上胸", false, "upperchest", "spine05", "spine03", "spine2", "spine3", "上胸", "上胸部");
        yield return new("Neck", "颈部", false, "neck", "neck01", "neck1", "脖子", "颈部", "颈", "首");
        yield return new("Head", "头部", true, "head", "head01", "头", "头部", "头骨", "頭");
        foreach (var (side, cn) in new[] { ("Left", "左"), ("Right", "右") })
        {
            Role Limb(string key, string label, bool required, params string[] parts)
            {
                string word = side.ToLowerInvariant(), letter = word[..1];
                var names = parts.SelectMany(p => new[] { word + p, letter + p, p + letter, p + word, cn + p, p + cn });
                return new(side + key, cn + label, required, names.ToArray());
            }
            yield return Limb("Shoulder", "肩", false, "clavicle", "shoulder", "锁骨", "肩", "肩膀");
            yield return Limb("UpperArm", "上臂", true, "upperarm", "arm", "uparm", "armupper", "上臂", "大臂", "臂", "腕");
            yield return Limb("LowerArm", "前臂", true, "lowerarm", "forearm", "elbow", "armlower", "前臂", "小臂", "肘", "肘部", "ひじ");
            yield return Limb("Hand", "手", true, "hand", "wrist", "手", "手腕", "手首");
            yield return Limb("UpperLeg", "大腿", true, "upleg", "thigh", "upperleg", "legupper", "hip", "大腿", "髋", "髋部", "上腿");
            yield return Limb("LowerLeg", "小腿", true, "calf", "lowerleg", "leglower", "leg", "knee", "shin", "小腿", "膝", "膝盖", "下腿", "ひざ");
            yield return Limb("Foot", "脚", true, "foot", "ankle", "脚", "脚踝", "踝", "足首", "足");
            yield return Limb("Toes", "脚趾", false, "toebase", "toe0", "toes", "toe", "ball", "趾", "脚趾", "足尖");
        }
    }

    static readonly Role[] definitions = HumanRoles().ToArray();
    public static readonly string[] Roles = definitions.Select(r => r.Key).ToArray();
    public static readonly string[] Labels = definitions.Select(r => r.Label).ToArray();
    public static bool Required(string role) => definitions.Any(r => r.Key == role && r.Required);

    public bool Humanoid { get; set; }
    public bool Configured { get; private set; }
    public int Root { get; set; }
    public IReadOnlyList<(int Id, string Name)> Bones { get; }
    public Dictionary<string, int> Slots { get; } = [];
    public Dictionary<int, string> Aliases { get; } = [];
    readonly Dictionary<int, (string Name, int Parent, Vector3 Point)> joints = [];
    readonly HashSet<int> translations = [];
    readonly HashSet<int> rigidParts = [];
    readonly int firstJoint;
    readonly string? projectRoot;
    readonly string file;
    readonly (long Length, long Modified)? sourceStamp;

    ModelRig(string? projectRoot, string file, ModelRoot model)
    {
        this.file = Path.GetFullPath(file);
        this.projectRoot = projectRoot;
        sourceStamp = Stamp(this.file);
        var nodes = model.LogicalNodes;
        var parents = Enumerable.Repeat(-1, nodes.Count).ToArray();
        foreach (var node in nodes)
            foreach (var child in node.VisualChildren) parents[child.LogicalIndex] = node.LogicalIndex;

        var included = new HashSet<int>();
        void Include(int id)
        {
            while (id >= 0 && included.Add(id)) id = parents[id];
        }
        firstJoint = model.LogicalSkins.SelectMany(s => s.Joints).FirstOrDefault()?.LogicalIndex ?? -1;
        foreach (var joint in model.LogicalSkins.SelectMany(s => s.Joints)) Include(joint.LogicalIndex);
        foreach (var channel in model.LogicalAnimations.SelectMany(a => a.Channels))
        {
            if (channel.TargetNode is not { } node) continue;
            Include(node.LogicalIndex);
            if (channel.TargetNodePath == PropertyPath.translation) translations.Add(node.LogicalIndex);
        }
        // Rigid hierarchies can be retargeting destinations even without any keys.
        if (firstJoint < 0 && nodes.Count > 1)
            foreach (var node in nodes) included.Add(node.LogicalIndex);

        // One pass over the hierarchy, including unanimated parents. Avoid repeated
        // VisualParent and WorldMatrix walks on deep or high-node-count imports.
        var pending = new Stack<(Node Node, Matrix4x4 Parent)>();
        foreach (var node in nodes.Reverse())
            if (parents[node.LogicalIndex] == -1) pending.Push((node, Matrix4x4.Identity));
        List<(int, string)> bones = [];
        while (pending.TryPop(out var item))
        {
            int id = item.Node.LogicalIndex;
            if (!included.Contains(id)) continue;
            var world = item.Node.LocalMatrix * item.Parent;
            var name = item.Node.Name ?? "";
            joints.Add(id, (name, parents[id], world.Translation));
            if (firstJoint < 0 && item.Node.VisualChildren.Any() &&
                item.Node.VisualChildren.All(child => child.Mesh != null && string.IsNullOrWhiteSpace(child.Name)))
                rigidParts.Add(id);
            bones.Add((id, string.IsNullOrWhiteSpace(name) ? $"节点 {id}" : name));
            foreach (var child in item.Node.VisualChildren.Reverse()) pending.Push((child, world));
        }
        Bones = bones;
    }

    public float Height
    {
        get
        {
            bool Point(string role, out Vector3 point)
            {
                point = default;
                if (!Slots.TryGetValue(role, out int id) || !joints.TryGetValue(id, out var joint)) return false;
                point = joint.Point;
                return true;
            }
            if (Point("Head", out var head) && Point("LeftFoot", out var left) && Point("RightFoot", out var right))
            {
                float length = Vector3.Distance(head, (left + right) * .5f);
                if (float.IsFinite(length) && length > 1e-6f) return length;
            }
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var (_, _, point) in joints.Values)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            var size = max - min;
            float height = size.Y > 1e-6f ? size.Y : Math.Max(size.X, size.Z);
            return float.IsFinite(height) && height > 1e-6f ? height : 1;
        }
    }

    public float LegLength
    {
        get
        {
            float total=0;
            foreach (string side in new[]{"Left","Right"})
            {
                if (!Slots.TryGetValue(side+"UpperLeg",out var hip) || !Slots.TryGetValue(side+"LowerLeg",out var knee) ||
                    !Slots.TryGetValue(side+"Foot",out var foot)) return 0;
                var (_,_,a)=joints[hip];
                var (_,_,b)=joints[knee];
                var (_,_,c)=joints[foot];
                float length=Vector3.Distance(a,b)+Vector3.Distance(b,c);
                if (!float.IsFinite(length) || length<1e-5f) return 0;
                total+=length;
            }
            return total*.5f;
        }
    }

    static string ShortName(string name) => name[(name.LastIndexOfAny([':', '|', '/', '\\']) + 1)..];
    static readonly string[] prefixes = ["mixamorig", "bip", "ccbase", "armature", "def", "jbipc", "jbip", "vbipc", "vbip", "skel", "bnd"];

    static string Token(string name)
    {
        var key = new string(ShortName(name).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        foreach (string prefix in prefixes)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            int first = prefix.Length;
            while (first < key.Length && char.IsDigit(key[first])) first++;
            return first == key.Length && prefix == "bip" ? "root" : key[first..];
        }
        return key;
    }

    // Do not guess between two identically named joints.
    Dictionary<string, int> Names(Func<string, string> key)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, joint) in joints)
        {
            string name = key(joint.Name);
            if (!string.IsNullOrWhiteSpace(name) && !result.TryAdd(name, id)) result[name] = -1;
        }
        return result;
    }

    public void Detect()
    {
        Configured = false;
        Slots.Clear();
        Aliases.Clear();
        var names = Names(Token);
        foreach (var role in definitions)
            foreach (string name in role.Names)
                if (names.TryGetValue(name, out int id) && id >= 0 && !Slots.ContainsValue(id))
                {
                    Slots.Add(role.Key, id);
                    break;
                }
        // A shoulder/elbow/wrist chain without a separate clavicle starts at the upper arm.
        foreach (string side in new[] { "Left", "Right" })
            if (!Slots.ContainsKey(side + "UpperArm") && Slots.ContainsKey(side + "LowerArm")
                && Slots.Remove(side + "Shoulder", out int shoulder))
                Slots[side + "UpperArm"] = shoulder;
        // On some rigid characters the neck pivot drives every head mesh.
        if (!Slots.ContainsKey("Head") && Slots.TryGetValue("Neck", out int neck) && rigidParts.Contains(neck)
            && definitions.All(r => !r.Required || r.Key == "Head" || Slots.ContainsKey(r.Key)))
        {
            Slots.Remove("Neck");
            Slots.Add("Head", neck);
        }
        int hips = Slots.GetValueOrDefault("Hips", -1);
        Root = new[] { "root", "rootmotion", "根骨骼", "根骨", "根" }
            .Select(name => names.GetValueOrDefault(name, -1)).FirstOrDefault(id => id >= 0, -1);
        if (hips >= 0 && (Root < 0 || !translations.Contains(Root) && translations.Contains(hips))) Root = hips;
        if (Root < 0) Root = firstJoint >= 0 ? firstJoint : Bones.Select(b => b.Id)
            .FirstOrDefault(translations.Contains, Bones.Count == 0 ? -1 : Bones[0].Id);
    }

    public void Validate()
    {
        if (!joints.ContainsKey(Root)) throw new InvalidDataException("请选择有效的根骨骼。");
        if (Slots.Any(p => !Roles.Contains(p.Key) || !joints.ContainsKey(p.Value)))
            throw new InvalidDataException("人形槽位或骨骼无效，请重新选择。");
        if (Humanoid && Slots.Values.Distinct().Count() != Slots.Count)
            throw new InvalidDataException("同一骨骼不能分配给多个人形槽位。");
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in Aliases)
        {
            if (!joints.ContainsKey(id) || name == null) throw new InvalidDataException("通用骨骼映射无效。");
            if (!Humanoid && name.Length > 0 && !used.Add(name)) throw new InvalidDataException("同一来源骨骼不能分配给多个目标。");
        }
        if (!Humanoid) return;
        var missing = definitions.Where(r => r.Required && !Slots.ContainsKey(r.Key)).Select(r => r.Label).ToArray();
        if (missing.Length > 0) throw new InvalidDataException("请先映射" + string.Join("、", missing) + "。");
        void Chain(params string[] roles)
        {
            int previous = -1;
            foreach (var role in roles)
            {
                if (!Slots.TryGetValue(role, out int id)) continue;
                int parent = joints[id].Parent;
                while (parent >= 0 && parent != previous) parent = joints[parent].Parent;
                if (parent != previous) throw new InvalidDataException(Labels[Array.IndexOf(Roles, role)] + "的骨骼层级不正确。");
                previous = id;
            }
        }
        Chain("Hips", "Spine", "Chest", "UpperChest", "Neck", "Head");
        foreach (string side in new[] { "Left", "Right" })
        {
            Chain("Spine", side + "Shoulder", side + "UpperArm", side + "LowerArm", side + "Hand");
            Chain("Hips", side + "UpperLeg", side + "LowerLeg", side + "Foot", side + "Toes");
        }
    }

    public Dictionary<int, int> Match(ModelRig source, bool rootMotion = false)
    {
        Dictionary<int, int> result = [];
        if (Humanoid)
        {
            foreach (var role in Roles)
                if (Slots.TryGetValue(role, out int target) && source.Slots.TryGetValue(role, out int from)
                    && Slots.Values.Count(id => id == target) == 1 && source.Slots.Values.Count(id => id == from) == 1)
                    result.Add(target, from);
            if (rootMotion && Root >= 0 && source.Root >= 0 && !result.ContainsKey(Root) && !result.ContainsValue(source.Root))
                result.Add(Root, source.Root);
            return result;
        }

        // Explicit aliases reserve their source even when ambiguous. Empty or
        // unresolved aliases opt the target out of both automatic matching passes.
        var full = source.Names(n => n);
        var used = new HashSet<int>();
        foreach (var group in Aliases.Where(p => p.Value.Length != 0).GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase))
        {
            if (!full.TryGetValue(group.Key, out int id) || id < 0) continue;
            used.Add(id);
            if (group.Count() == 1) result.Add(group.First().Key, id);
        }
        void Map(Dictionary<string, int> targets, Dictionary<string, int> sources)
        {
            foreach (var (name, target) in targets)
                if (target >= 0 && !Aliases.ContainsKey(target) && !result.ContainsKey(target)
                    && sources.TryGetValue(name, out int id) && id >= 0 && used.Add(id)) result.Add(target, id);
        }
        Map(Names(n => n), full);
        Map(Names(ShortName), source.Names(ShortName));
        return result;
    }

    public void CopyFrom(ModelRig other)
    {
        if (ReferenceEquals(this, other)) return;
        other.Validate();
        if (Signature() != other.Signature()) throw new InvalidDataException("模型骨架不一致，无法复制映射。");
        Apply(other.Humanoid, other.Root, other.Slots, other.Aliases);
        bool restore = string.Equals(file, other.file, StringComparison.OrdinalIgnoreCase);
        Configured = restore && other.Configured;
        if (restore) loaded = other.loaded;
    }

    void Apply(bool humanoid, int root, Dictionary<string, int> slots, Dictionary<int, string> aliases)
    {
        Humanoid = humanoid;
        Root = root;
        Slots.Clear();
        Aliases.Clear();
        foreach (var pair in slots) Slots.Add(pair.Key, pair.Value);
        foreach (var pair in aliases) Aliases.Add(pair.Key, pair.Value);
    }

    sealed record Settings(int Version, string Signature, bool Humanoid, int Root,
        Dictionary<string, int> Slots, Dictionary<int, string> Aliases);
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    string Signature() => Hash(JsonSerializer.SerializeToUtf8Bytes(joints.Select(p =>
        new { Id = p.Key, p.Value.Name, p.Value.Parent })));
    static (long Length, long Modified)? Stamp(string path) =>
        new FileInfo(path) is { Exists: true } info ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
    (string Path, (long Length, long Modified)? Stamp)? loaded;

    // GUIDs survive project moves and asset renames. A freshly exported GLB can
    // receive its rig before the project has had a chance to assign a GUID.
    (string Read, string Write) Paths() => SettingsPaths(projectRoot, file);
    internal static (string Read, string Write) SettingsPaths(string? projectRoot, string file)
    {
        static string Key(string path) => Hash(Encoding.UTF8.GetBytes(path.ToUpperInvariant())) + ".json";
        if (!string.IsNullOrEmpty(projectRoot))
        {
            var root = Path.GetFullPath(projectRoot);
            var assets = Path.Combine(root, "Assets");
            if (file.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                ProjectDatabase.Inside(root, file);
                var folder = Path.Combine(root, "ProjectSettings", "ModelRigs");
                var fallback = ProjectDatabase.Inside(root, Path.Combine(folder, Key(Path.GetRelativePath(assets, file))));
                if (ResourceFiles.ReadId(file) is not { } guid) return (fallback, fallback);
                var path = ProjectDatabase.Inside(root, Path.Combine(folder, guid + ".json"));
                return (File.Exists(path) || !File.Exists(fallback) ? path : fallback, path);
            }
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var external = ProjectDatabase.Inside(local, Path.Combine(local, "CuiGuang", "Studio", "ModelRigs", Key(file)));
        return (external, external);
    }

    public static ModelRig Load(string? projectRoot, string file, ModelRoot model)
    {
        var rig = new ModelRig(projectRoot, file, model);
        if (rig.Bones.Count > 0)
        {
            try
            {
                string path = rig.Paths().Read;
                rig.loaded = (path, Stamp(path));
                if (rig.loaded.Value.Stamp != null)
                {
                    var saved = ProjectDatabase.Read<Settings>(path);
                    if (saved.Version != 1 || saved.Slots == null || saved.Aliases == null)
                        throw new InvalidDataException("骨骼配置格式无效。");
                    if (saved.Signature == rig.Signature())
                    {
                        rig.Apply(saved.Humanoid, saved.Root, saved.Slots, saved.Aliases);
                        rig.Validate();
                        rig.Configured = true;
                        return rig;
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // Preserve unrecognized configuration files. Browsing and
                // auto-detection should still work for the model itself.
                rig.loaded = null;
            }
        }
        rig.Detect();
        rig.Humanoid = definitions.All(r => !r.Required || rig.Slots.ContainsKey(r.Key));
        if (rig.Humanoid)
            try { rig.Validate(); }
            catch (InvalidDataException) { rig.Humanoid = false; }
        return rig;
    }

    internal bool IsCurrent()
    {
        if (sourceStamp == null || sourceStamp != Stamp(file)) return false;
        if (Bones.Count == 0) return true;
        var read = Paths().Read;
        return loaded is { } previous && previous.Stamp == Stamp(read)
            && (previous.Stamp == null || previous.Path == read);
    }

    public void Save()
    {
        Validate();
        if (sourceStamp == null || sourceStamp != Stamp(file))
            throw new IOException("模型已更改，请重新打开后设置骨骼。");
        var (read, write) = Paths();
        if (loaded is not { } previous || previous.Stamp != Stamp(read)
            || previous.Stamp != null && previous.Path != read)
            throw new IOException("骨骼配置已更改或无法读取，请检查配置并重新打开。");
        Directory.CreateDirectory(Path.GetDirectoryName(write)!);
        ProjectDatabase.Write(write, new Settings(1, Signature(), Humanoid, Root, Slots, Aliases),
            replace: previous.Stamp != null && previous.Path == write);
        loaded = (write, Stamp(write));
        Configured = true;
    }
}
