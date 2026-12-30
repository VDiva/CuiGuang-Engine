using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector4 Color, Vector2 UV);

public sealed record Material(string Name, float Roughness = 0.65f, float Metallic = 0, float Emission = 0, int Kind = 0);

// Mesh data is immutable once uploaded. Copies of an object can share the same GPU resources.
public sealed class Mesh(Vertex[] vertices, int[] indices, Material material)
{
    public Vertex[] Vertices { get; } = vertices;
    public int[] Indices { get; } = indices;
    public Material Material { get; } = material;
    public byte[]? BaseColorBgra { get; init; }
    public int TextureWidth { get; init; }
    public int TextureHeight { get; init; }
}

public partial class GameObject(string name)
{
    public string Name { get; set; } = name;
    [JsonIgnore] public GameObject? Parent { get; internal set; }
    Vector3 position, rotation, scale = Vector3.One;
    Matrix4x4? local;
    public Vector3 Position { get => position; set { position = value; local = null; } }
    public Vector3 Rotation { get => rotation; set { rotation = value; local = null; } }
    public Vector3 Scale { get => scale; set { scale = value; local = null; } }
    public Vector4 Tint { get; set; } = Vector4.One;
    public bool Enabled { get; set; } = true;
    public float Roughness { get; set; } = -1;
    public float Metallic { get; set; } = -1;
    [JsonIgnore] // SceneFile embeds mesh buffers separately.
    public List<Mesh> Meshes { get; } = new();
    public List<Component> Components { get; set; } = new();
    public string Source { get; set; } = "";
    public string AssetId { get; set; } = "";
    public string PrefabId { get; set; } = "";
    public string MaterialId { get; set; } = "";
    public const float Rad = MathF.PI / 180f;
    internal static Matrix4x4 Transform(Vector3 position, Vector3 rotation, Vector3 scale) =>
        Matrix4x4.CreateScale(scale) *
        Matrix4x4.CreateFromYawPitchRoll(rotation.Y * Rad, rotation.X * Rad, rotation.Z * Rad) *
        Matrix4x4.CreateTranslation(position);
    Matrix4x4 Local => local ??= Transform(Position, Rotation, Scale);

    public Matrix4x4 World
    {
        get
        {
            var result = Local;
            for (var p = Parent; p != null; p = p.Parent) result *= p.Local;
            return result;
        }
    }

    [JsonIgnore]
    public Vector3 WorldPosition
    {
        get => World.Translation;
        set
        {
            if (!TrySetWorldPosition(value)) throw new InvalidOperationException("无法将世界坐标转换到父级空间。");
        }
    }

    public bool TrySetWorldPosition(Vector3 value)
    {
        if (Parent != null)
        {
            if (!Matrix4x4.Invert(Parent.World, out var inverse)) return false;
            value = Vector3.Transform(value, inverse);
        }
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z)) return false;
        Position = value;
        return true;
    }

    public bool ActiveInHierarchy
    {
        get
        {
            for (GameObject? p = this; p != null; p = p.Parent)
                if (!p.Enabled) return false;
            return true;
        }
    }

    /// <summary>Copy one object in local space, without hierarchy links.</summary>
    public GameObject Clone()
    {
        var copy = new GameObject(Name)
        {
            Position = Position,
            Rotation = Rotation,
            Scale = Scale,
            Enabled = Enabled,
            Tint = Tint,
            Roughness = Roughness,
            Metallic = Metallic,
            Source = Source
        };
        copy.AssetId = AssetId;
        copy.PrefabId = PrefabId;
        copy.MaterialId = MaterialId;
        copy.Meshes.AddRange(Meshes);
        CopyGraphics(copy);
        foreach (var component in Components) copy.Components.Add(component.Clone());
        return copy;
    }

    public (Vector3 Center, float Radius) Bounds()
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        IncludeGeometry(ref min, ref max);
        return FinishBounds(min, max);
    }

    internal void IncludeGeometry(ref Vector3 min, ref Vector3 max)
    {
        var world = World;
        foreach (var mesh in Meshes)
            foreach (var v in mesh.Vertices)
            {
                var p = Vector3.Transform(v.Position, world);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
    }

    internal (Vector3 Center, float Radius) FinishBounds(Vector3 min, Vector3 max) =>
        min.X > max.X ? (WorldPosition, 1) : ((min + max) / 2, MathF.Max(0.1f, Vector3.Distance(min, max) / 2));
}

public partial class Scene
{
    public string Name { get; set; } = "新场景";
    public List<GameObject> Objects { get; } = new();
    public float SunIntensity { get; set; } = 1;
    public bool Shadows { get; set; } = true;

    public void Start()
    {
        foreach (var owner in Objects)
            foreach (var component in owner.Components)
            {
                component.Started = owner.ActiveInHierarchy && component.Enabled;
                if (component.Started) component.Start(owner);
            }
    }

    /// <summary>Advance all active behaviours by dt seconds.</summary>
    public void Update(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        foreach (var owner in Objects)
        {
            if (owner.Components.Count == 0 || !owner.ActiveInHierarchy) continue;
            foreach (var component in owner.Components)
            {
                if (!component.Enabled) continue;
                // Also covers behaviours attached or enabled after play began.
                if (!component.Started)
                {
                    component.Start(owner);
                    component.Started = true;
                }
                component.Update(owner, dt);
            }
        }
    }

    public Scene Clone()
    {
        var copy = new Scene { Name = Name, SunIntensity = SunIntensity, Shadows = Shadows };
        CloneInto(copy, Objects, null);
        return copy;
    }
}

public sealed record RenderFrame(int Width, int Height, Matrix4x4 View, Matrix4x4 Projection,
    Vector3 CameraPosition, Vector3 SunDirection, float SunIntensity, float Time, bool Shadows,
    bool Wireframe, bool Grid, GameObject? Selected)
{
    public IReadOnlyCollection<GameObject>? Selection { get; init; }
}
