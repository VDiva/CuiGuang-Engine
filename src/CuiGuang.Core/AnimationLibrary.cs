using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

/// <summary>A portable set of source clips. Node keys survive glTF accessor and node reordering.</summary>
public sealed record MotionLibrary(string Asset, MotionLibrary.Take[] Clips, MotionLibrary.Joint[] Bones,
    string Root, bool RootMotion, float Scale, bool Rigid, bool All=false, FootPlant[]? Feet=null)
{
    public sealed record Take(string Name, int Occurrence, string Label);
    public sealed record Joint(string Target, string Source, float X, float Y, float Z, float W)
    {
        [JsonIgnore] internal Quaternion Offset => new(X,Y,Z,W);
    }

    internal static string[] NodeIds(IReadOnlyList<Node> nodes)
    {
        var repeated = nodes.GroupBy(n => n.Name ?? "").Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var ids = new string[nodes.Count];
        var count = new Dictionary<string,int>();
        for (int i=0; i<nodes.Count; i++)
        {
            var name = nodes[i].Name ?? "";
            // Unique names also survive inserting a helper or changing the root.
            if (!repeated.Contains(name)) { ids[i] = "=" + name; continue; }
            var parent = nodes[i].VisualParent;
            string key = $"{parent?.Name?.Length ?? 0}:{parent?.Name}/{name}";
            ids[i] = $"#{count[key] = count.GetValueOrDefault(key) + 1}:{key}";
        }
        return ids;
    }

    internal static (string Name,int Occurrence)[] Catalog(IEnumerable<string> names)
    {
        var count = new Dictionary<string,int>();
        return names.Select(n => (n, count[n] = count.GetValueOrDefault(n) + 1)).ToArray();
    }

    internal int[] Select(IEnumerable<string> names)
    {
        var byKey = Catalog(names).Select((k,i)=>(k,i)).ToDictionary(p => p.k, p => p.i);
        return Clips.Select(c => byKey.TryGetValue((c.Name,c.Occurrence),out int i) ? i :
            throw new InvalidDataException($"找不到引用的来源片段「{c.Name}」。")).ToArray();
    }

    internal MotionLibrary IncludeNew(IEnumerable<string> names)
    {
        if (!All) return this;
        var existing = Clips.Select(c => (c.Name,c.Occurrence)).ToHashSet();
        var extra = Catalog(names).Where(k=>!existing.Contains(k))
            .Select(k=>new Take(k.Name,k.Occurrence,string.IsNullOrWhiteSpace(k.Name)?"Clip":k.Name)).ToArray();
        if (extra.Length==0) return this;
        var next = this with { Clips = [..Clips,..extra] };
        next.Validate();
        return next;
    }

    internal void Validate()
    {
        if (!Guid.TryParseExact(Asset,"N",out _) || Clips is not { Length: >0 and <=4096 } ||
            Clips.Any(c => c == null || c.Name == null || c.Occurrence <= 0 || string.IsNullOrWhiteSpace(c.Label)) ||
            Bones is not { Length: >0 and <=16384 } || Bones.Any(b => b == null || b.Target == null || b.Source == null ||
                b.Offset.LengthSquared() is not (>=.99f and <=1.01f)) || Scale is not (>=0 and <=100) ||
            Bones.DistinctBy(b=>b.Target).Count()!=Bones.Length || Bones.DistinctBy(b=>b.Source).Count()!=Bones.Length ||
            Feet != null && (Feet.Length!=2 || Feet.Any(f=>f==null || string.IsNullOrWhiteSpace(f.Bone) ||
                f.Probe is not (>0 and <=1000) || f.FootHeight is not (>=0 and <=1000) || f.Weight is not (>=0 and <=1))) ||
            RootMotion && !Bones.Any(b=>b.Target==Root))
            throw new InvalidDataException("动作引用的片段、根骨、位移倍率或骨架映射无效。");
    }

    // Weak references allow an unloaded project to release its source motion
    // data. Scene clones and other live characters retain shared immutable bytes.
    static readonly Dictionary<string,(long Stamp,long Length,WeakReference<byte[]> Bytes)> files =
        new(StringComparer.OrdinalIgnoreCase);

    sealed record Embedded(string Format,byte[]? Glb);
    internal static byte[] Read(string path)
    {
        path = Path.GetFullPath(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".glb" or ".gltf" or ".cganim") || GameFiles.Length(path) > (180L << 20))
            throw new InvalidDataException("动作引用需要有效的 GLB 或 glTF 资源。");
        byte[] Load()
        {
            if (ext == ".glb") return GameFiles.ReadAllBytes(path);
            if (ext == ".cganim")
            {
                using var stream = GameFiles.OpenRead(path);
                var clip = JsonSerializer.Deserialize<Embedded>(stream,new JsonSerializerOptions { PropertyNameCaseInsensitive=true });
                if (clip is {Format:"CuiGuang.Animation/1",Glb:{Length:>0 and <=134217728}}) return clip.Glb;
                throw new InvalidDataException("直接引用需要带模型片段的 .cganim，程序动作请使用「链接当前」。");
            }
            return ModelLoader.ReadGltf(path,SharpGLTF.Validation.ValidationMode.Strict).WriteGLB().ToArray();
        }
        if (GameFiles.IsPacked(path) || ext == ".gltf") return Load();
        var file = new FileInfo(path);
        var stamp = file.LastWriteTimeUtc.Ticks;
        lock (files)
        {
            if (files.TryGetValue(path,out var old) && old.Stamp == stamp && old.Length == file.Length &&
                old.Bytes.TryGetTarget(out var shared)) return shared;
            var bytes = Load();
            if (files.Count >= 512) files.Clear();
            files[path] = (stamp, file.Length, new(bytes));
            return bytes;
        }
    }
}

public sealed partial class AnimatorComponent
{
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public MotionLibrary? MotionLibrary { get; private set; }
    AnimationSource? directSource;

    // A source's isolated curves are decoded once for all characters. Only the
    // parent mapping and rest offsets differ between two character skeletons.
    sealed class LibraryCache
    {
        public readonly ConditionalWeakTable<byte[],Dictionary<string,WeakReference<AnimationSource>>> Sources = new();
    }
    static readonly ConditionalWeakTable<byte[],LibraryCache> libraries = new();
    static readonly ConditionalWeakTable<byte[],Lazy<AnimationRig>> motionCurves = new();

    internal void UseMotionLibrary(MotionLibrary library,byte[] source)
    {
        library.Validate();
        if (Data.Length == 0) throw new InvalidDataException("目标骨架数据缺失。");
        var motion = motionCurves.GetValue(source,static bytes =>
            new(() => new AnimationRig(ModelRoot.ParseGLB(bytes),curvesOnly:true))).Value;
        if (library.Feet != null)
        {
            var rig = SourceFor(Data).Rig.Value;
            foreach (var foot in library.Feet)
                if (!rig.NodesByName.TryGetValue(foot.Bone,out int tip) || rig.Parents[tip]<0 ||
                    rig.Parents[rig.Parents[tip]]<0 || rig.NodeNames.Count(n=>n==foot.Bone)!=1)
                    throw new InvalidDataException($"自动贴地需要唯一脚骨与两级父骨骼 · {foot.Bone}");
        }
        library = library.IncludeNew(motion.Clips.Select(c=>c.Name));
        var cache = libraries.GetOrCreateValue(Data).Sources.GetValue(source,_ => new());
        var key = JsonSerializer.Serialize(library);
        AnimationSource? resolved;
        lock(cache)
        {
            if (!cache.TryGetValue(key,out var previous) || !previous.TryGetTarget(out resolved))
            {
                var model = SourceFor(Data).Rig.Value;
                resolved = new(new AnimationRig(model,motion,library));
                if (cache.Count >= 128) cache.Clear();
                cache[key] = new(resolved);
            }
        }
        Data = Data;
        MotionLibrary = library;
        directSource = resolved;
        sourceBytes = source;
        clips = resolved.Labels.ToArray();
    }

    byte[]? sourceBytes;

    void ApplyLibraryFeet(GameObject owner)
    {
        if (MotionLibrary?.Feet is not { } feet || PreviewOnly || PlaySession.Current is not { } game ||
            !Matrix4x4.Invert(owner.World,out var inverse)) return;
        float scale = Vector3.TransformNormal(Vector3.UnitY,owner.World).Length();
        foreach (var foot in feet)
        {
            // An explicit foot solver on the controller takes priority.
            bool configured=false;
            if (Tracks?.Dynamics is { } dynamics)
                foreach (var custom in dynamics.Feet)
                    if (StringComparer.OrdinalIgnoreCase.Equals(custom.Bone,foot.Bone)) { configured=true; break; }
            if (!configured) Plant(owner,game,foot,inverse,scale);
        }
    }

    sealed class MotionSampler
    {
        readonly record struct Bone(Vector3 Scale, Quaternion Rotation, Vector3 Translation);
        readonly record struct Mapping(int Source, Quaternion Correction);
        readonly AnimationRig target, source;
        readonly MotionLibrary library;
        readonly Bone[] bind;
        readonly Mapping[] map;
        readonly int motionRoot;

        static (Bone[] Local, Quaternion[] World) Rest(AnimationRig rig)
        {
            Bone[] local = new Bone[rig.Parents.Length];
            Quaternion[] world = new Quaternion[local.Length];
            for (int i=0; i<local.Length; i++)
            {
                if (!Matrix4x4.Decompose(rig.BindLocal[i],out var scale,out var rotation,out var point))
                    throw new InvalidDataException("动作引用的骨架包含不可分解的变换。");
                local[i] = new(scale,rotation,point);
                int parent = rig.Parents[i];
                world[i] = parent < 0 ? rotation : Quaternion.Normalize(world[parent]*rotation);
            }
            return (local,world);
        }

        public MotionSampler(AnimationRig target,AnimationRig source,MotionLibrary library)
        {
            this.target = target;
            this.source = source;
            this.library = library;
            var (local,world) = Rest(target);
            bind = local;
            var sourceWorld = Rest(source).World;
            map = new Mapping[bind.Length];
            Array.Fill(map,new(-1,Quaternion.Identity));
            motionRoot = Array.IndexOf(target.NodeIds,library.Root);
            static Dictionary<string,int> Index(AnimationRig rig) =>
                rig.NodeIds.Select((key,i)=>(key,i)).ToDictionary(p=>p.key,p=>p.i);
            var to = Index(target);
            var from = Index(source);
            foreach (var bone in library.Bones)
            {
                if (!to.TryGetValue(bone.Target,out int i) || !from.TryGetValue(bone.Source,out int s))
                    throw new InvalidDataException($"骨架节点已发生变化，请重新配置引用 · {bone.Target} / {bone.Source}");
                map[i] = new(s,Quaternion.Normalize(Quaternion.Inverse(sourceWorld[s])*bone.Offset*world[i]));
            }
        }

        // Evaluations are synchronous. A worker reuses its scratch arrays across
        // all animated characters, including layered and blended state samples.
        [ThreadStatic] static Scratch? temp;
        sealed class Scratch(int count)
        {
            public readonly Matrix4x4[] Local = new Matrix4x4[count], Basis = new Matrix4x4[count];
            public readonly Quaternion[] Rotation = new Quaternion[count], Desired = new Quaternion[count];
            public readonly Vector3[] Offset = new Vector3[count], Delta = new Vector3[count];
        }

        public Matrix4x4[] Sample(NodeTrack[] tracks,float time)
        {
            int size = Math.Max(tracks.Length,map.Length);
            if (temp == null || temp.Local.Length < size) temp = new Scratch(size);
            var frame = temp;
            for (int i=0; i<tracks.Length; i++)
            {
                var local = tracks[i].Sample(time);
                int parent = source.Parents[i];
                if (!Matrix4x4.Decompose(local,out _,out var q,out var point)) q = Quaternion.Identity;
                frame.Rotation[i] = parent < 0 ? q : Quaternion.Normalize(frame.Rotation[parent]*q);
                var offset = point - source.BindLocal[i].Translation;
                frame.Offset[i] = parent < 0 ? offset : Vector3.TransformNormal(offset,frame.Basis[parent]);
                frame.Delta[i] = frame.Offset[i] + (parent < 0 ? default : frame.Delta[parent]);
                frame.Basis[i] = parent < 0 ? local : local*frame.Basis[parent];
            }
            for (int i=0; i<map.Length; i++)
            {
                int parent = target.Parents[i], index = map[i].Source;
                var parentWorld = parent < 0 ? Quaternion.Identity : frame.Desired[parent];
                Matrix4x4 local;
                if (index < 0)
                {
                    frame.Desired[i] = Quaternion.Normalize(parentWorld*bind[i].Rotation);
                    local = target.BindLocal[i];
                }
                else
                {
                    var world = frame.Desired[i] = Quaternion.Normalize(frame.Rotation[index]*map[i].Correction);
                    var rotation = Quaternion.Normalize(Quaternion.Inverse(parentWorld)*world);
                    var point = bind[i].Translation;
                    bool root = i == motionRoot;
                    if (root ? library.RootMotion : library.Rigid && parent >= 0)
                    {
                        var delta = (root ? frame.Delta[index] : frame.Offset[index])*library.Scale;
                        if (parent < 0) point += delta;
                        else if (Matrix4x4.Invert(frame.Basis[parent],out var inverse)) point += Vector3.TransformNormal(delta,inverse);
                    }
                    local = Matrix4x4.CreateScale(bind[i].Scale)*Matrix4x4.CreateFromQuaternion(rotation);
                    local.Translation = point;
                }
                frame.Local[i] = local;
                frame.Basis[i] = parent < 0 ? local : local*frame.Basis[parent];
            }
            return frame.Local;
        }
    }
}
