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
            ResetRuntimeState();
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
    internal Skeleton2DComponent Defaults() => new() { Asset = Asset, rig = rig };
    internal IReadOnlyList<RigClip2D>? Clips => rig?.Clips;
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

    public void Play(string? clip = null, bool restart = true)
    {
        if (clip != null)
        {
            if (rig != null && clip.Length > 0 && !rig.Clips.Exists(c => c.Name == clip))
                throw new ArgumentException("找不到 2D 骨骼动作 · " + clip, nameof(clip));
            Clip = clip;
        }
        if (restart) ResetRuntimeState();
        Playing = true;
    }
    public void Pause() => Playing = false;
    public void Stop() { Playing = false; ResetRuntimeState(); }
    void Invalidate() { parts = null; geometry = null; }
    public override void ResetRuntimeState() { time = 0; Invalidate(); }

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
            var pose = rig.Pose(ActiveClip, CurrentTime);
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
