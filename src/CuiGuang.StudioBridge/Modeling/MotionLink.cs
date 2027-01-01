using System.Security.Cryptography;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// A linked GLB is a derived asset. The game only needs its ordinary model and
// controller references; the editable recipe stays with the project settings.
internal sealed partial record MotionLink(int Version, MotionLink.Asset Target, MotionLink.Asset Source,
    MotionLink.Asset Output, MotionLink.Asset? Controller, MotionLink.Take[] Takes, bool All,
    string? Name, bool RootMotion, float Scale, string Inputs, string Generated, Dictionary<string,string> Bones,
    bool AlignArms = false, MotionLibrary? Direct = null, MotionLink.Asset? SourceFile = null, MotionLink.Asset? TargetFile = null)
{
    internal sealed record Asset(string Id, string Relative)
    {
        public static Asset From(ProjectDatabase db, string file)
        {
            var asset = db.RefreshFile(file) ?? throw new InvalidDataException("共享动作需要项目内的资源。");
            return new(asset.Id, Path.GetRelativePath(db.AssetRoot, asset.Path));
        }

        public string Resolve(string root)
        {
            var assets = ProjectDatabase.Inside(root, Path.Combine(root, "Assets"));
            var path = ProjectDatabase.Inside(assets, Path.Combine(assets, Relative));
            if (File.Exists(path) && ResourceFiles.ReadId(path) == Id) return path;
            // Renaming a model moves its GUID. A file with the old name is not its replacement.
            return ProjectDatabase.ReadAssetIndex(root).FirstOrDefault(a => a.Id == Id)?.Path
                ?? throw new FileNotFoundException($"共享动作找不到资源「{Relative}」。");
        }
    }

    internal sealed record Take(string Name, int Occurrence);
    static Take[] Catalog(RigAsset source)
    {
        Dictionary<string, int> seen = [];
        return source.Clips.Select(clip => new Take(clip.name, seen[clip.name] = seen.GetValueOrDefault(clip.name) + 1)).ToArray();
    }

    // Existing controller states must keep their original numeric clip indices
    // when the exporter reorders takes. Append newly added motions at the end.
    static int[] Select(Take[] takes, Take[] available)
    {
        var byKey = available.Select((t,i) => (t,i)).ToDictionary(p => p.t, p => p.i);
        return takes.Select(t => byKey.TryGetValue(t, out int i) ? i :
            throw new InvalidDataException($"来源动作「{t.Name}」已移除或改名，已保留原有动作库。")).ToArray();
    }

    internal int SourceIndex(RigAsset source) => Select(Takes,Catalog(source))[0];

    // A second character can be linked after an exporter has reordered the
    // source. All characters sharing this controller must agree on state IDs.
    static Take[] SharedOrder(ProjectDatabase db, Asset source, Asset controller, Take[] available)
    {
        if (!Directory.Exists(Folder(db.Root))) return available;
        foreach (string file in Directory.EnumerateFiles(Folder(db.Root), "*.json"))
        {
            MotionLink prior;
            try { prior = Read(db.Root, file); }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { continue; }
            if (prior.Source.Id == source.Id && prior.Controller?.Id == controller.Id &&
                db.Find(prior.Output.Id) != null)
                return prior.Takes.Union(available).ToArray();
        }
        return available;
    }

    internal static string Folder(string root) =>
        ProjectDatabase.Inside(root, Path.Combine(root, "ProjectSettings", "ModelMotionLinks"));

    static string Location(string root, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("共享动作的资源标识无效。");
        return ProjectDatabase.Inside(root, Path.Combine(Folder(root), id + ".json"));
    }

    internal static MotionLink Read(string root, string file)
    {
        var link = ProjectDatabase.Read<MotionLink>(ProjectDatabase.Inside(root, file));
        if (link.Version != 1 || link.Target == null || link.Source == null || link.Output == null ||
            link.Takes is not { Length: > 0 } || link.Bones == null || link.Takes.Any(t => t == null) ||
            link.Takes.Distinct().Count() != link.Takes.Length || !link.All && link.Takes.Length != 1 ||
            (link.Output.Id == link.Target.Id) != (link.Direct != null) || link.Output.Id == link.Source.Id ||
            link.Direct != null && (link.SourceFile?.Id != link.Direct.Asset || link.TargetFile == null) ||
            !StringComparer.OrdinalIgnoreCase.Equals(Location(root, link.Output.Id), file))
            throw new InvalidDataException("共享动作配置无效。");
        return link;
    }

    sealed record RuntimeReceipt(string Id);

    public static MotionLink? ForModel(string? root, string? path)
    {
        if (string.IsNullOrEmpty(root) || path == null ||
            Path.GetExtension(path).ToLowerInvariant() is not (".glb" or ".gltf" or ".fbx" or ".cgmodel")
            || !Directory.Exists(Folder(root)) || ResourceFiles.ReadId(path) is not { } id) return null;
        string file = Location(root, id);
        if (File.Exists(file)) return Read(root, file);
        // Mesh import options can change a scene reference to a generated GLB.
        // Only follow it back when its import receipt confirms both identities.
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(path),
                Path.Combine(root, "Assets", "Auto", "ModelImports"))) return null;
        string original = Path.GetFileNameWithoutExtension(path);
        if (!Guid.TryParseExact(original, "N", out _)) return null;
        file = Location(root, original);
        if (!File.Exists(file)) return null;
        var receipt = ProjectDatabase.Inside(root, Path.Combine(root, "ProjectSettings", "ModelImports", original + ".runtime.json"));
        return File.Exists(receipt) && ProjectDatabase.Read<RuntimeReceipt>(receipt).Id == id ? Read(root, file) : null;
    }

    static IEnumerable<string> Dependencies(string root, string file)
    {
        yield return file;
        yield return ModelRig.SettingsPaths(root, file).Read;
        if (file.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
            foreach (string other in RuntimeAssets.GltfReferences(file))
                yield return ProjectDatabase.Inside(Path.GetDirectoryName(file)!, other);
        if (file.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) && ProjectFbx.CachePath(root, file) is { } cache)
            yield return cache;
    }

    static string Digest(IEnumerable<string> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in files)
        {
            if (!File.Exists(path)) { hash.AppendData([0]); continue; }
            using var stream = File.OpenRead(path);
            if (stream.Length > 180L << 20) throw new InvalidDataException("共享动作的输入文件过大。");
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    static Dictionary<string,string> BoneNames(RigAsset target, RigAsset source, Dictionary<int,int> map)
    {
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var duplicate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (to,from) in map)
        {
            var name = source.Model.LogicalNodes[from].Name;
            var bone = target.Model.LogicalNodes[to].Name;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(bone) && !result.TryAdd(name, bone))
                duplicate.Add(name);
        }
        foreach (var name in duplicate) result.Remove(name);
        return result;
    }

    // Rebind a private copy, never the .cgstate shared by other characters.
    void Bind(string root, AnimatorComponent animator)
    {
        if (Controller == null) return;
        if (LogicAsset.Load(Controller.Resolve(root)) is not StateMachineAsset state)
            throw new InvalidDataException("请选择 .cgstate 动画控制器。");
        var names = new Dictionary<string,string>(Bones, StringComparer.OrdinalIgnoreCase);
        string Bone(string name) => names.GetValueOrDefault(name, name);
        foreach (var layer in state.Layers ?? [])
        {
            if (layer.RootBoneMask != null) layer.RootBoneMask = Bone(layer.RootBoneMask);
            if (layer.BoneMask != null) layer.BoneMask = layer.BoneMask.Select(Bone).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        if (state.Tracks is { } tracks)
        {
            tracks.Pins = tracks.Pins.Select(p => p with { Bone = Bone(p.Bone) }).ToList();
            foreach (var montage in tracks.Montages) montage.RootBone = Bone(montage.RootBone);
            if (tracks.Dynamics is { } d)
            {
                d.MotionBone = Bone(d.MotionBone);
                d.Goals = d.Goals.Select(g => g with { Bone = Bone(g.Bone) }).ToList();
                d.Feet = d.Feet.Select(f => f with { Bone = Bone(f.Bone) }).ToList();
                d.Springs = d.Springs.Select(s => s with { Bone = Bone(s.Bone) }).ToList();
                d.BoneMap = d.BoneMap.ToDictionary(p => Bone(p.Key), p => p.Value);
            }
        }
        state.Apply(animator);
    }

    internal static bool ApplyController(string root, string? modelPath, GameObject owner, ProjectAsset? requested = null)
    {
        var link = ForModel(root, modelPath);
        if (link?.Direct != null && requested == null) link.AttachReference(root,owner);
        if (link is not { All: true } || owner.GetComponent<AnimatorComponent>() is not { } animator) return false;
        if (requested != null)
        {
            if (requested.Extension != ".cgstate") return false;
            link = link with { Controller = new(requested.Id, Path.GetRelativePath(Path.Combine(root, "Assets"), requested.Path)) };
        }
        if (link.Controller == null) return false;
        link.Bind(root, animator);
        if (requested != null) animator.Enabled = true;
        owner.AssetLinks[".cgstate"] = link.Controller.Id;
        return true;
    }

    public static MotionLink Create(RigAsset target, RigAsset source, int selected, bool all, string name,
        bool rootMotion, float scale, string? controller, string output, bool alignArms = false)
    {
        var root = target.Project;
        if (root == null || source.Project != root) throw new InvalidDataException("请先把来源和目标放进同一项目的 Assets 目录。");
        var db = ProjectDatabase.Open(root);
        var to = Asset.From(db, target.FileName);
        var from = Asset.From(db, source.FileName);
        var state = controller == null ? null : Asset.From(db, controller);
        if (state != null && !all) throw new InvalidDataException("复用动画控制器需要链接全部动作。");
        if (!target.Rig.IsCurrent() || !source.Rig.IsCurrent()) throw new IOException("请重新打开已更改的模型或骨骼设置。");
        var available = Catalog(source);
        if (!all && (uint)selected >= available.Length) throw new InvalidDataException("请选择来源动作。");
        var takes = !all ? [available[selected]] : state == null ? available : SharedOrder(db, from, state, available);
        var map = target.Rig.Match(source.Rig, rootMotion);
        var inputs = Digest(Dependencies(root, target.FileName).Concat(Dependencies(root, source.FileName)));
        var bytes = target.Transfer(source, Select(takes, available), map,
            rootMotion, scale, all ? null : name, true, alignArms);
        var link = new MotionLink(1, to, from, new("", ""), state, takes, all, all ? null : name, rootMotion,
            scale, inputs, Convert.ToHexString(SHA256.HashData(bytes)), BoneNames(target, source, map), alignArms);
        link.Bind(root, new AnimatorComponent { Data = bytes });
        source.CheckUnchanged();
        Directory.CreateDirectory(Folder(root));
        var path = target.SaveModel(output, bytes, takes.Length, out _, true);
        link = link with { Output = Asset.From(db, path) };
        ProjectDatabase.Write(Location(root, link.Output.Id), link, false);
        return link;
    }

    public bool Refresh(string root, HashSet<string>? changes = null, CancellationToken stop = default)
    {
        var settings = Location(root, Output.Id);
        var revision = ProjectFbx.Digest(settings);
        string target = Target.Resolve(root), source = Source.Resolve(root);
        IEnumerable<string> Files() => Dependencies(root, target).Concat(Dependencies(root, source));
        if (changes != null && !Files().Any(changes.Contains)) return false;
        string input = Digest(Files());
        if (input == Inputs) return false;
        if (Direct != null)
        {
            var current = new RigAsset(root,source);
            var nextTakes = All ? Takes.Union(Catalog(current)).ToArray() : Takes;
            var refreshed = PrepareReference(new RigAsset(root,target),current,nextTakes,All,Name,
                RootMotion,Scale,Controller?.Resolve(root),AlignArms,Direct.Feet!=null);
            stop.ThrowIfCancellationRequested();
            if (ProjectFbx.Digest(settings)!=revision) throw new IOException("动作配置已更改，请重试。");
            ProjectDatabase.Write(settings,refreshed);
            return true;
        }
        var path = Output.Resolve(root);
        if (!path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || ProjectFbx.Digest(path) != Generated)
            throw new IOException($"「{Output.Relative}」已手动修改，自动同步不会覆盖它。");
        var to = new RigAsset(root, target);
        var from = new RigAsset(root, source);
        if (!to.Rig.IsCurrent() || !from.Rig.IsCurrent()) throw new IOException("骨架设置无法读取，请检查后重试。");
        var available = Catalog(from);
        var next = All ? this with { Takes = Takes.Union(available).ToArray() } : this;
        var map = to.Rig.Match(from.Rig, RootMotion);
        var data = to.Transfer(from, Select(next.Takes, available), map, RootMotion, Scale, Name, true, AlignArms);
        next = next with { Inputs = input, Generated = Convert.ToHexString(SHA256.HashData(data)), Bones = BoneNames(to, from, map) };
        next.Bind(root, new AnimatorComponent { Data = data });
        string temp = Path.Combine(Path.GetDirectoryName(path)!, ".motion-" + Guid.NewGuid().ToString("N") + ".glb");
        string backup = temp + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            ModelLoader.Load(temp, out var report);
            if (report.Animations != next.Takes.Length) throw new InvalidDataException("共享动作回读失败。");
            stop.ThrowIfCancellationRequested();
            if (Digest(Files()) != input || ProjectFbx.Digest(path) != Generated || ProjectFbx.Digest(settings) != revision)
                throw new IOException("同步期间文件发生变化，请重试。");
            File.Replace(temp, path, backup);
            try { ProjectDatabase.Write(settings, next); }
            catch { File.Move(backup, path, true); throw; }
            File.Delete(backup);
            return true;
        }
        finally { File.Delete(temp); }
    }

    public void Disconnect(string root)
    {
        var config = Location(root, Output.Id);
        if (Read(root, config).Generated != Generated) throw new IOException("共享动作已更新，请重新打开。");
        File.Delete(config);
    }
}
