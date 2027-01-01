using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>A linked .cgrig2d character in the owner's local XY plane.</summary>
[DisallowMultipleComponent, ComponentDiscriminator("skeleton2d")]
public sealed class Skeleton2DComponent : Graphic2DComponent
{
    public Skeleton2DComponent() => Unlit = true;

    // Loaded rigs are shared read-only. Time and sampled poses belong to each instance.
    Rig2D? rig;
    double time;
    // Copy-on-write: a shallow render snapshot can outlive the current game tick.
    Dictionary<string, Vector2>? targets;
    Matrix3x2[]? sampled;
    Part[]? parts;
    Mesh? geometry;
    public string Asset
    {
        get;
        set
        {
            if (field == value) return;
            field = value ?? "";
            rig = null;
            ResetRuntimeState();
        }
    } = "";
    /// <summary>Empty selects the first animation, or the bind pose when there are no animations.</summary>
    public string Clip
    {
        get;
        set
        {
            if (field == value) return;
            field = value ?? "";
            ResetClock();
        }
    } = "";
    public float PixelsPerUnit
    {
        get;
        set
        {
            if (!float.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
            Invalidate();
        }
    } = 100;
    public float Speed
    {
        get;
        set => field = float.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = 1;
    public bool Playing { get; set; } = true;
    [JsonIgnore] public float CurrentTime => (float)time;
    [JsonIgnore] public float CurrentDuration => ActiveClip?.Duration ?? 0;
    [JsonIgnore] public IReadOnlyList<string> ClipNames => rig?.Clips.Select(c => c.Name).ToArray() ?? [];
    [JsonIgnore] public IReadOnlyList<string> IkTargets => rig?.Ik.Select(k => k.Target).Distinct().ToArray() ?? [];
    internal Skeleton2DComponent Defaults() => new() { Asset = Asset, rig = rig };
    internal IReadOnlyList<RigClip2D>? Clips => rig?.Clips;
    internal IReadOnlyList<RigSlot2D>? LoadedSlots => rig?.Slots;
    RigClip2D? ActiveClip => rig?.Clips.Find(c => c.Name == Clip) ?? rig?.Clips.FirstOrDefault();

    public static Skeleton2DComponent Attach(GameObject owner, ProjectAsset asset)
    {
        if (asset.Extension != ".cgrig2d" || string.IsNullOrWhiteSpace(asset.Id))
            throw new InvalidDataException("请选择项目内的 .cgrig2d 骨骼角色。");
        using var input = GameFiles.OpenRead(asset.Path);
        var data = Rig2D.Read(input);
        var component = owner.GetComponent<Skeleton2DComponent>() ?? owner.Add(new Skeleton2DComponent());
        if (component.Asset != asset.Id || !data.Clips.Exists(c => c.Name == component.Clip))
            component.Clip = "";
        component.Asset = asset.Id;
        component.Bind(data);
        owner.AssetLinks[".cgrig2d"] = asset.Id;
        return component;
    }

    internal static Rig2D Read(AssetIndex index, string asset)
    {
        var file = index.Find(typeof(byte[]), asset, true)!;
        if (!file.Relative.EndsWith(".cgrig2d", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("2D 骨骼角色需要 .cgrig2d 资源。");
        using var stream = index.OpenStream(file.Relative);
        return Rig2D.Read(stream);
    }

    internal void Bind(Rig2D data)
    {
        rig = data;
        ResetRuntimeState();
    }

    public override void Start(GameObject owner)
    {
        if (rig != null || Asset.Length == 0) return;
        using var stream = Resources.OpenStream(Asset);
        Bind(Rig2D.Read(stream));
    }

    /// <summary>Load a project .cgrig2d by Assets path or GUID during a PlaySession.
    /// The current character and playback are preserved if loading fails.</summary>
    public void Load(string pathOrId, string? clip = null, bool play = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrId);
        if (!pathOrId.EndsWith(".cgrig2d", StringComparison.OrdinalIgnoreCase) && !Guid.TryParse(pathOrId, out _))
            throw new ArgumentException("请提供项目中 .cgrig2d 的路径或 GUID。", nameof(pathOrId));
        using var input = Resources.OpenStream(pathOrId);
        var data = Rig2D.Read(input);
        if (clip is { Length: > 0 } && !data.Clips.Exists(c => c.Name == clip))
            throw new ArgumentException("找不到 2D 骨骼动作 · " + clip, nameof(clip));
        Asset = pathOrId;
        Bind(data);
        Clip = clip ?? "";
        Playing = play;
    }

    Rig2D RequireRig() => rig ?? throw new InvalidOperationException("请先加载 2D 骨骼角色。");
    Matrix3x2[] SamplePose() => sampled ??= RequireRig().Pose(ActiveClip, CurrentTime, targets);

    /// <summary>Seek in seconds. Clamp to the active clip without changing playback state.</summary>
    public void Seek(float seconds)
    {
        RequireRig();
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        time = Math.Clamp(seconds, 0, CurrentDuration);
        Invalidate();
    }

    /// <summary>Override a target bone in character-local pixels, +Y up. This takes
    /// precedence over its animation until cleared, stopped or another rig is loaded.</summary>
    public void SetIkTarget(string target, Vector2 position)
    {
        if (!RequireRig().Ik.Exists(k => k.Target == target))
            throw new ArgumentException("找不到 IK 目标骨骼 · " + target, nameof(target));
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            throw new ArgumentOutOfRangeException(nameof(position));
        if (targets != null && targets.TryGetValue(target, out var old) && old == position) return;
        var updated = targets == null ? new Dictionary<string, Vector2>() : new(targets);
        updated[target] = position;
        targets = updated;
        Invalidate();
    }

    /// <summary>Restore the animated goal on one target, or on all targets when omitted.</summary>
    public void ClearIkTarget(string? target = null)
    {
        if (targets == null) return;
        if (target == null) targets = null;
        else
        {
            if (!targets.ContainsKey(target)) return;
            var updated = new Dictionary<string, Vector2>(targets);
            updated.Remove(target);
            targets = updated.Count == 0 ? null : updated;
        }
        Invalidate();
    }

    /// <summary>Sample a joint after IK in character-local pixels. Use along=1 for the tip.</summary>
    public Vector2 GetBonePosition(string bone, float along = 0)
    {
        var source = RequireRig();
        int index = source.BoneIndex(bone);
        if (index < 0) throw new ArgumentException("找不到骨骼 · " + bone, nameof(bone));
        if (!float.IsFinite(along)) throw new ArgumentOutOfRangeException(nameof(along));
        var matrix = SamplePose()[index];
        return Vector2.Transform(new Vector2(source.Bones[index].Length * along, 0), matrix);
    }

    public void Play(string? clip = null, bool restart = true)
    {
        if (clip != null)
        {
            if (rig != null && clip.Length > 0 && !rig.Clips.Exists(c => c.Name == clip))
                throw new ArgumentException("找不到 2D 骨骼动作 · " + clip, nameof(clip));
            Clip = clip;
        }
        if (restart) ResetClock();
        Playing = true;
    }
    public void Pause() => Playing = false;
    public void Stop() { Playing = false; ResetRuntimeState(); }
    void Invalidate() { sampled = null; parts = null; geometry = null; }
    void ResetClock() { time = 0; Invalidate(); }
    public override void ResetRuntimeState() { targets = null; ResetClock(); }

    public override void Update(GameObject owner, float dt)
    {
        if (rig == null && Started) Start(owner);
        if (!Playing || !float.IsFinite(dt) || dt <= 0 || Speed == 0 || ActiveClip is not { } clip) return;
        time += (double)dt * Speed;
        if (time >= clip.Duration)
        {
            if (clip.Loop) time %= clip.Duration;
            else { time = clip.Duration; Playing = false; }
        }
        Invalidate();
    }

    static readonly Mesh Ellipse = Polygon(48);
    static readonly Mesh Triangle = Polygon(3);
    static Mesh Polygon(int count)
    {
        var vertices = new Vertex[count];
        int[] indices = new int[3 * (count - 2)];
        for (int i = 0; i < count; i++)
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / count);
            Vector2 p = count == 3
                ? i switch { 0 => new(-.5f, -.5f), 1 => new(.5f, -.5f), _ => new(0, .5f) }
                : new(cos * .5f, sin * .5f);
            vertices[i] = new(new(p, 0), Vector3.UnitZ, Vector4.One, new(p.X + .5f, .5f - p.Y));
            if (i < 2) continue;
            indices[3 * (i - 2) + 1] = i - 1;
            indices[3 * (i - 2) + 2] = i;
        }
        return new(vertices, indices, Surface);
    }

    internal readonly record struct Part(Mesh Mesh, Matrix4x4 Local, Vector4 Tint, string Texture, bool Dynamic = false);

    // Never mutate a sampled frame. A RenderSnapshot may still be drawing the prior one.
    internal ReadOnlySpan<Part> Parts
    {
        get
        {
            if (rig == null) return [];
            if (parts != null) return parts;
            var pose = SamplePose();
            Dictionary<string, Matrix3x2>? transforms = null;
            var result = new Part[rig.Slots.Count];
            for (int i = 0; i < result.Length; i++)
            {
                var slot = rig.Slots[i];
                int rgb = int.Parse(slot.Color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var color = new Vector4(rgb >> 16, (rgb >> 8) & 255, rgb & 255, 255) / 255;
                string texture = slot.Shape == "image" ? slot.Texture : "";
                if (slot.Mesh is { } skin)
                {
                    transforms ??= RigMesh2D.Transforms(rig, pose);
                    var vertices = new Vertex[skin.Vertices.Count];
                    for (int j = 0; j < vertices.Length; j++)
                    {
                        var v = skin.Vertices[j];
                        var p = skin.DeformVertex(j, transforms) / PixelsPerUnit;
                        vertices[j] = new(new(p, 0), Vector3.UnitZ, Vector4.One, new(v.U, v.V));
                    }
                    // Keep the index buffer stable so the renderer can stream only the new positions.
                    result[i] = new(new(vertices, skin.Triangles, Surface), Matrix4x4.Identity, color, texture, true);
                    continue;
                }
                var matrix = slot.World(rig, pose) * Matrix3x2.CreateScale(1 / PixelsPerUnit);
                var mesh = slot.Shape switch
                {
                    "ellipse" => Ellipse, "triangle" => Triangle, _ => SpriteRendererComponent.UnitQuad
                };
                result[i] = new(mesh, new Matrix4x4(matrix), color, texture);
            }
            parts = result;
            return result;
        }
    }

    // Picking uses a single mesh in object space. Renderers draw individual attachments.
    internal override Mesh? Geometry
    {
        get
        {
            if (geometry != null) return geometry;
            var frame = Parts;
            if (frame.IsEmpty) return null;
            int v = 0, k = 0;
            foreach (var part in frame) { v += part.Mesh.VertexCount; k += part.Mesh.Indices.Length; }
            var vertices = new Vertex[v];
            var indices = new int[k];
            v = k = 0;
            foreach (var part in frame)
            {
                foreach (int index in part.Mesh.Indices) indices[k++] = v + index;
                foreach (var vertex in part.Mesh.Vertices)
                    vertices[v++] = vertex with { Position = Vector3.Transform(vertex.Position, part.Local), Color = part.Tint };
            }
            return geometry = new(vertices, indices, Surface);
        }
    }
}
