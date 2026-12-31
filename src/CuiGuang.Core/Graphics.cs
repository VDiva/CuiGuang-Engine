using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

[JsonConverter(typeof(JsonStringEnumConverter<TextureCompression>))]
public enum TextureCompression { None, BC1, BC3 }

// Keep the original Bgra field on disk for uncompressed assets. Block-compressed
// maps serialize their complete mip chain instead, never the optional CPU preview.
public sealed record TextureMap
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextureMap, byte[]> previews = new();
    // Preserve the original named constructor, init accessor and deconstruction
    // for project code. The serializer can also create a map directly from blocks.
    [JsonConstructor] private TextureMap() { }
    public TextureMap(string Name, int Width, int Height, byte[] Bgra) =>
        (this.Name, this.Width, this.Height, Pixels) = (Name, Width, Height, Bgra);
    public void Deconstruct(out string Name, out int Width, out int Height, out byte[] Bgra) =>
        (Name, Width, Height, Bgra) = (this.Name, this.Width, this.Height, this.Bgra);
    public string Name { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    [JsonInclude, JsonPropertyName("Bgra"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? Pixels { get; private init; }
    public bool Radiance { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TextureCompression Compression { get; private init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal byte[]? Blocks { get; private init; }
    [JsonIgnore] public int StoredByteCount => (Blocks ?? Pixels)?.Length ?? 0;
    [JsonIgnore] public byte[] Bgra
    {
        get => Pixels ?? previews.GetValue(this, static map =>
            map.Valid ? BlockTexture.Decode(map) : throw new InvalidDataException("无效的压缩纹理。"));
        init
        {
            Pixels = value;
            Compression = TextureCompression.None;
            Blocks = null;
        }
    }
    [JsonIgnore]
    public bool Valid => Width is > 0 and <= 8192 && Height is > 0 and <= 8192 && Compression switch
    {
        TextureCompression.None => Blocks == null && Pixels?.Length == Width * Height * 4,
        TextureCompression.BC1 or TextureCompression.BC3 => !Radiance && Pixels == null &&
            (Width | Height) % 4 == 0 && Blocks?.Length == BlockTexture.ByteCount(Width, Height, Compression),
        _ => false
    };

    /// <summary>Encode an immutable mip chain. Opaque maps use BC1 and maps with opacity use BC3.
    /// Use srgb=false for linear data such as ORM. The original map stays unchanged.</summary>
    public TextureMap Compress(bool srgb = true)
    {
        if (!Valid || Radiance || (Width | Height) % 4 != 0)
            throw new InvalidDataException("BC 压缩需要有效的非 HDR 贴图，宽高均为 4 的倍数。");
        if (Compression != TextureCompression.None) return this;
        var mode = TextureCompression.BC1;
        for (int i = 3; i < Pixels!.Length; i += 4)
            if (Pixels[i] != 255) { mode = TextureCompression.BC3; break; }
        return new TextureMap
        {
            Name = Name, Width = Width, Height = Height,
            Compression = mode, Blocks = BlockTexture.Encode(Pixels, Width, Height, mode, srgb)
        };
    }
}

/// <summary>Auto keeps authored tint fades and the default 0.5 texture cutout.</summary>
public enum MaterialAlphaMode { Auto, Opaque, Mask, Blend }

/// <summary>Legacy mesh material kinds 0–7 map to these models. A slot can override the mesh.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SurfaceModel>))]
public enum SurfaceModel { Inherit = -1, Standard, Water, Stone, Wood, Foliage, Tile, Lamp, Distant }

/// <summary>Object-space grain, transmitted light and screen reflection controls.
/// Null values keep the selected model's defaults. All lighting colors are linear.</summary>
public sealed record SurfaceSettings
{
    public SurfaceModel Model { get; init; } = SurfaceModel.Inherit;
    public Vector2? GrainScale { get; init; }
    public float? GrainStrength { get; init; }
    public Vector3? Transmission { get; init; }
    public float? Reflection { get; init; }
    public float? LampRadius { get; init; }
    /// <summary>World height of the high-water mark on a porous surface, in metres.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? WetLine { get; init; }

    public static float DefaultGrain(SurfaceModel model) => model switch
    {
        SurfaceModel.Stone => .55f, SurfaceModel.Wood or SurfaceModel.Tile => .37f, _ => 0f
    };
    public static Vector2 DefaultScale(SurfaceModel model) =>
        model == SurfaceModel.Wood ? new(13, 1.4f) : new(1.7f);
    public static Vector3 DefaultTransmission(SurfaceModel model) =>
        model == SurfaceModel.Foliage ? new(2.24f, 1.25f, .42f) : Vector3.Zero;
}

public sealed class MaterialSlot
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToonSettings? Toon { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceSettings? Surface { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public MaterialAlphaMode AlphaMode { get; set; }
    float alphaCutoff = .5f;
    public float AlphaCutoff
    {
        get => alphaCutoff;
        set => alphaCutoff = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DoubleSided { get; set; }
    public Vector4? Tint { get; set; }
    public float Metallic { get; set; } = -1;
    public float Roughness { get; set; } = -1;
    public float Emission { get; set; } = -1;
    public float NormalStrength { get; set; } = 1;
    public Vector2 Tiling { get; set; } = Vector2.One;
    public Vector2 Offset { get; set; }
    public TextureMap? Albedo { get; set; }
    public TextureMap? Normal { get; set; }
    TextureMap? orm;
    public TextureMap? Orm // R occlusion, G roughness, B metallic, all linear.
    {
        get => orm;
        set
        {
            // Explicitly replacing a baked map in the inspector changes the source
            // for future edits. Initial deserialization must work in either key order.
            if (orm != null && !ReferenceEquals(orm, value)) GraphOrmSource = null;
            orm = value;
        }
    }
    // The source may itself be null when a graph created this slot's first ORM.
    // Keep it out of the node graph and its undo snapshots. Both maps are immutable.
    internal sealed record OrmSource(TextureMap? Original);
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal OrmSource? GraphOrmSource { get; set; }
    public MaterialSlot Clone() => (MaterialSlot)MemberwiseClone();

    // Same shallow copy as Clone, including immutable textures and the graph's
    // original map. Going through the Orm setter would treat this as an edit.
    internal void CopySnapshotState(MaterialSlot source)
    {
        Toon = source.Toon;
        Surface = source.Surface;
        AlphaMode = source.AlphaMode;
        alphaCutoff = source.alphaCutoff;
        DoubleSided = source.DoubleSided;
        Tint = source.Tint;
        Metallic = source.Metallic;
        Roughness = source.Roughness;
        Emission = source.Emission;
        NormalStrength = source.NormalStrength;
        Tiling = source.Tiling;
        Offset = source.Offset;
        Albedo = source.Albedo;
        Normal = source.Normal;
        orm = source.orm;
        GraphOrmSource = source.GraphOrmSource;
    }
}

public partial class GameObject
{
    private Dictionary<int, MaterialSlot> slots = new();
    public Dictionary<int, MaterialSlot> MaterialSlots
    {
        get => slots;
        set => slots = value != null && value.All(pair => pair.Key >= 0 && pair.Value != null)
            ? value : throw new InvalidDataException("无效的材质槽。");
    }

    void CopyGraphics(GameObject copy)
    {
        foreach (var (index, slot) in MaterialSlots) copy.MaterialSlots[index] = slot.Clone();
    }
}

public abstract class LocalLightComponent : Component
{
    public Vector3 Color { get; set; } = new(1, .81f, .57f);
    public float Intensity { get; set; } = 12;
    public float Range { get; set; } = 8;
    /// <summary>Opt in to dynamic local shadows. Existing lights keep their original cost.</summary>
    public bool CastShadows { get; set; }
    public override void Update(GameObject owner, float dt) { }
}

public sealed class PointLightComponent : LocalLightComponent { }

public sealed class SpotLightComponent : LocalLightComponent
{
    // The cone faces the object's local -Z. Angles describe the full opening.
    public float InnerAngle { get; set; } = 24;
    public float OuterAngle { get; set; } = 50;
}

public sealed class CameraProjectionComponent : Component
{
    float size = 5;
    public bool Orthographic { get; set; }
    /// <summary>Half of the visible vertical span, in scene units.</summary>
    public float OrthographicSize
    {
        get => size;
        set => size = float.IsFinite(value) && value > 0
            ? Math.Clamp(value,.0075f,150) : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public override void Update(GameObject owner,float dt) { }
}

public sealed class EnvironmentComponent : Component
{
    // The first edit of a scene's sky should preserve its pipeline's lighting and post effects.
    internal static EnvironmentComponent ForPreset(RenderPipelinePreset preset) => preset switch
    {
        RenderPipelinePreset.URP => new()
        {
            Cascades = false, AmbientOcclusion = 0, Bloom = .45f, Vignette = .35f
        },
        RenderPipelinePreset.HDRP => new()
        {
            GlobalIllumination = .85f, Reflections = .3f, AmbientOcclusion = 1.15f, Bloom = 1.12f
        },
        RenderPipelinePreset.Toon => new()
        {
            AmbientOcclusion = 0, Bloom = .18f, Vignette = 0, Saturation = 1.08f, FogDensity = .6f
        },
        _ => new()
    };

    /// <summary>Linear RGB radiance before applying directional light color and intensity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Vector3? SunRadiance { get; set; }
    public TextureMap? Panorama { get; set; }
    public float SkyRotation { get; set; }
    public float SkyBrightness { get; set; } = 1;
    public float Ambient { get; set; } = 1;

    float globalIllumination;
    /// <summary>Diffuse light bounce strength. Zero preserves legacy lighting, one is the normal response.</summary>
    public float GlobalIllumination
    {
        get => globalIllumination;
        set => globalIllumination = float.IsFinite(value) ? Math.Clamp(value, 0, 2) : 0;
    }

    public float FogDensity { get; set; } = 1;
    public Vector3 FogTint { get; set; } = Vector3.One;
    public float Exposure { get; set; }
    public float Bloom { get; set; } = 1;
    public float AmbientOcclusion { get; set; } = 1;
    public float Vignette { get; set; } = 1;
    public float Saturation { get; set; } = 1;
    public float Contrast { get; set; } = 1;
    public float Temperature { get; set; }
    public float FocusDistance { get; set; } = 6;
    public float Aperture { get; set; }
    public float Reflections { get; set; }
    public bool Cascades { get; set; } = true;
    public bool Instancing { get; set; } = true;
    public override void Update(GameObject owner, float dt) { }
}

/// <summary>Screen-space detail for eligible static meshes, with distance-based fallback in metres.</summary>
public sealed class LodGroupComponent : Component
{
    internal const float MinPixelError = .1f, MaxPixelError = 32f;
    const float DefaultPixelError = 1.5f;
    float pixelError = DefaultPixelError;

    /// <summary>Choose detail per cluster on supported static meshes. Existing scenes keep distance LOD.</summary>
    public bool VirtualGeometry { get; set; }
    /// <summary>Target projected simplification error in pixels. Lower values retain more detail.</summary>
    public float PixelError
    {
        get => pixelError;
        set => pixelError = float.IsFinite(value) ? Math.Clamp(value, MinPixelError, MaxPixelError) : DefaultPixelError;
    }

    public float MediumDistance { get; set; } = 20;
    public float FarDistance { get; set; } = 55;
    public float CullDistance { get; set; } = 0;
    public override void Update(GameObject owner, float dt) { }
}
