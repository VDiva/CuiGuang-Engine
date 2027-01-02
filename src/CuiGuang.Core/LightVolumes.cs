using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Local -Z is the emitting side. Width and height are in metres.</summary>
[ComponentDiscriminator("rectLight")]
public sealed class RectLightComponent : LocalLightComponent
{
    public float Width { get; set; } = 2;
    public float Height { get; set; } = 1;
    public float BarnDoorAngle { get; set; }
    public float BarnDoorLength { get; set; }
}

/// <summary>World-axis-aligned influence box centred on its owner's position, in metres.</summary>
public abstract class LightVolumeComponent : Component
{
    /// <summary>Primary rays per frame. Zero keeps baked lighting. The renderer also enforces a shared view budget.</summary>
    public int DynamicRaysPerFrame { get; set; }
    public float DynamicRange { get; set; } = 24;
    public Vector3 Size { get; set; } = new(10, 5, 10);
    public float BlendDistance { get; set; } = 1;
    public float Strength { get; set; } = 1;
    public int Priority { get; set; }
    internal bool ValidSize => Size.X > 0 && Size.Y > 0 && Size.Z > 0 && float.IsFinite(Size.X + Size.Y + Size.Z);
    public override void Update(GameObject owner, float dt) { }
}

[ComponentDiscriminator("reflectionProbe")]
public sealed class ReflectionProbeComponent : LightVolumeComponent
{
    public bool BoxProjection { get; set; } = true;
    public string PanoramaPath { get; set; } = "";
    /// <summary>Optional equirectangular override. With no override, Bake captures the local surroundings.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureMap? Panorama { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BakedProbe? Capture { get; internal set; }
}

/// <summary>Cosine-convolved first-order spherical harmonics in world space.</summary>
public readonly record struct LightSample(Vector3 Average, Vector3 X, Vector3 Y, Vector3 Z);
public sealed record BakedLightVolume(Vector3 Center, Vector3 Size, int Grid, LightSample[] Samples)
{
    public string Fingerprint { get; init; } = "";
    // First opaque hit distance along +X, +Y, +Z and -X, -Y, -Z per probe.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Vector3[]? Clearance { get; init; }
}

[ComponentDiscriminator("lightProbeVolume")]
public sealed class LightProbeVolumeComponent : LightVolumeComponent
{
    public float VisibilityBias { get; set; }
    public int Grid { get; set => field = Math.Clamp(value, 2, 5); } = 3;

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BakedLightVolume? Capture { get; internal set; }
}
