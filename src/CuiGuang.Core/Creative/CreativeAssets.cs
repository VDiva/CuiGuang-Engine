using System.Numerics;
using System.Text.Json;

namespace CuiGuang.Core;

// Keep source documents independent of scene indices and of the objects used for preview.
static class CreativeFile
{
    sealed record FileData<T>(string Kind, int Version, T Data);
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public static T Load<T>(string path, string kind) where T : class
    {
        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<FileData<T>>(stream, Json);
        return file is { Version: 1, Data: not null } && file.Kind == kind ? file.Data
            : throw new InvalidDataException($"无效或版本不兼容的 {kind} 文件。");
    }

    public static void Save<T>(string path, string kind, T data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
                JsonSerializer.Serialize(file, new FileData<T>(kind, 1, data), Json);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed record TimelineBinding(string Name, TimelineComponent Clip);

/// <summary>Subject follows the drop target. Additional tracks bind to unique object names.</summary>
public sealed record TimelineAsset(TimelineComponent? Subject, TimelineComponent? Camera = null)
{
    public List<TimelineBinding> Bindings { get; init; } = [];
    public static TimelineAsset Load(string path) => CreativeFile.Load<TimelineAsset>(path, "cgtimeline").Validate();
    public void Save(string path) => CreativeFile.Save(path, "cgtimeline", Validate());

    TimelineAsset Validate()
    {
        if (Bindings == null || Bindings.Any(b => b == null || string.IsNullOrWhiteSpace(b.Name) || b.Clip == null)
            || Bindings.Select(b=>b.Name).Distinct().Count() != Bindings.Count)
            throw new InvalidDataException("附加轨道的绑定名称必须非空且唯一。");
        if (Subject == null && Camera == null && Bindings.Count == 0) throw new InvalidDataException("时间轴中没有轨道。");
        foreach (var clip in new[] { Subject, Camera }.Concat(Bindings.Select(b=>b.Clip)))
        {
            if (clip == null) continue;
            if (clip.Duration is < .01f or > 86400 || !float.IsFinite(clip.Duration) || !Enum.IsDefined(clip.Rig)
                || clip.Target == null || clip.Tracks == null) throw new InvalidDataException("时间轴设置无效。");
            foreach (var (channel, curve) in clip.Tracks)
            {
                if (!Enum.IsDefined(channel) || curve?.Keys == null) throw new InvalidDataException("时间轴通道无效。");
                float previous = -1;
                foreach (var key in curve.Keys)
                {
                    if (key == null || !Enum.IsDefined(key.Mode) || !float.IsFinite(key.Seconds) || key.Seconds < 0
                        || key.Seconds <= previous || !float.IsFinite(key.Value) || !float.IsFinite(key.InSlope)
                        || !float.IsFinite(key.OutSlope)) throw new InvalidDataException("关键帧无效或顺序错误。");
                    previous = key.Seconds;
                }
            }
        }
        return this;
    }

    public Action Prepare(Scene scene, GameObject target)
    {
        Validate();
        var camera = World.FindMainCamera(scene) ?? throw new InvalidOperationException("场景缺少摄像机。");
        if (camera == target && Subject != null && Camera != null)
            throw new InvalidOperationException("时间轴同时包含物体与摄像机轨道，请选择场景中的物体。");
        var rig = Camera ?? (camera == target ? Subject : null);
        var extra = new List<(GameObject owner, TimelineComponent track)>();
        if (Bindings.Count > 0)
        {
            var byName = scene.Objects.ToLookup(o=>o.Name);
            foreach (var binding in Bindings)
            {
                var matches = byName[binding.Name];
                if (matches.Count()!=1 || matches.First()==camera || Subject!=null && matches.First()==target)
                    throw new InvalidOperationException($"请为轨道「{binding.Name}」指定场景中唯一且未占用的对象。");
                extra.Add((matches.First(), binding.Clip));
            }
        }
        if (rig is { Rig: not CameraRig.Keyframes } && scene.Objects.Count(o => o != camera && o.Name == rig.Target) != 1)
            throw new InvalidOperationException("请指定场景中唯一的镜头目标。");

        static void Attach(GameObject owner, TimelineComponent source)
        {
            var next = (TimelineComponent)source.Clone();
            int i = owner.Components.FindIndex(c => c is TimelineComponent);
            if (i >= 0) owner.Components[i] = next; else owner.Add(next);
            if (World.IsCamera(owner) && next.Enabled && owner.Get<CameraFollowComponent>() is { } follow)
                follow.Enabled = false;
        }
        return () =>
        {
            if (Subject != null) Attach(target, Subject);
            if (Camera != null) Attach(camera, Camera);
            foreach (var (owner, clip) in extra) Attach(owner,clip);
        };
    }
}

public sealed record HudAsset(List<HudComponent> Elements)
{
    public static HudAsset Load(string path) => CreativeFile.Load<HudAsset>(path, "cgui").Validate();
    public void Save(string path) => CreativeFile.Save(path, "cgui", Validate());

    HudAsset Validate()
    {
        if (Elements == null || Elements.Any(h => h == null || !Enum.IsDefined(h.Kind) || !Enum.IsDefined(h.Click)
            || h.Color == null || h.Text == null || h.Target == null || !float.IsFinite(h.X)
            || !float.IsFinite(h.Y) || !float.IsFinite(h.FontSize))) throw new InvalidDataException("界面元素无效。");
        return this;
    }

    public void Apply(GameObject target)
    {
        Validate();
        target.Components.RemoveAll(c => c is HudComponent);
        foreach (var hud in Elements) target.Add(hud.Clone());
    }
}

/// <summary>Parent materials are resolved by project GUID. Null parameters inherit across parent edits.</summary>
public sealed record MaterialInstanceAsset
{
    public string ParentId { get; init; } = "";
    public Vector4? Tint { get; init; }
    public float? Metallic { get; init; }
    public float? Roughness { get; init; }
    public float? Emission { get; init; }
    public static MaterialInstanceAsset Load(string path) => CreativeFile.Load<MaterialInstanceAsset>(path, "cgmi").Validate();
    public void Save(string path) => CreativeFile.Save(path, "cgmi", Validate());

    MaterialInstanceAsset Validate()
    {
        if (ParentId == null || Metallic is < 0 or > 1 || Roughness is < 0 or > 1 || Emission is < 0 or > 16)
            throw new InvalidDataException("材质实例参数无效。");
        return this;
    }

    public MaterialAsset Resolve(ProjectDatabase? project)
    {
        Validate();
        var source = ParentId == "" ? new MaterialAsset(Vector4.One, 0, .65f, [])
            : project?.Find(ParentId) is { Extension: ".cgmat" } parent ? MaterialAsset.Load(parent.Path)
            : throw new InvalidDataException("找不到父材质，请重新选择项目中的材质。");
        return ResolveFrom(source);
    }

    /// <summary>Apply overrides to a freshly loaded parent without creating a writable project index.
    /// The caller transfers ownership of the parent's slots and graphs to this instance.</summary>
    public MaterialAsset ResolveFrom(MaterialAsset source)
    {
        Validate();
        if (Emission.HasValue) source.Slots.TryAdd(0, new());
        foreach (var slot in source.Slots.Values)
        {
            slot.Tint = Tint ?? slot.Tint;
            slot.Metallic = Metallic ?? slot.Metallic;
            slot.Roughness = Roughness ?? slot.Roughness;
            slot.Emission = Emission ?? slot.Emission;
        }
        foreach (var (index, graph) in source.Graphs)
        {
            // Instance values replace graph outputs. Neutralize just those baked
            // masks, including the source used by subsequent graph edits.
            bool metal = Metallic.HasValue && graph.MetallicInput != 0;
            bool rough = Roughness.HasValue && graph.RoughnessInput != 0;
            if ((metal || rough) && source.Slots.TryGetValue(index, out var slot))
            {
                var prior = slot.GraphOrmSource;
                slot.Orm = SurfaceGraph.ReplaceOrmChannels(slot.Orm, metal, rough);
                if (prior != null)
                    slot.GraphOrmSource = new(SurfaceGraph.ReplaceOrmChannels(prior.Original, metal, rough));
            }
            if (metal) graph.MetallicInput = 0;
            if (rough) graph.RoughnessInput = 0;
            if (Emission.HasValue) graph.EmissionInput = 0;
            graph.Metallic = Metallic ?? graph.Metallic;
            graph.Roughness = Roughness ?? graph.Roughness;
            graph.Emission = Emission ?? graph.Emission;
        }
        return source with { Tint = Tint ?? source.Tint, Metallic = Metallic ?? source.Metallic,
            Roughness = Roughness ?? source.Roughness };
    }
}
