using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

// Texture pixels are immutable after import. Scene and undo copies share the same pixel buffers.
public sealed record TextureMap(string Name, int Width, int Height, byte[] Bgra)
{
    [JsonIgnore]
    public bool Valid => Width is > 0 and <= 8192 && Height is > 0 and <= 8192 && Bgra?.Length == Width * Height * 4;
}

public sealed class MaterialSlot
{
    public Vector4? Tint { get; set; }
    public float Metallic { get; set; } = -1;
    public float Roughness { get; set; } = -1;
    public float Emission { get; set; } = -1;
    public float NormalStrength { get; set; } = 1;
    public Vector2 Tiling { get; set; } = Vector2.One;
    public Vector2 Offset { get; set; }
    public TextureMap? Albedo { get; set; }
    public TextureMap? Normal { get; set; }
    public TextureMap? Orm { get; set; } // R occlusion, G roughness, B metallic, all linear.
    public MaterialSlot Clone() => (MaterialSlot)MemberwiseClone();
}

public partial class GameObject
{
    public Dictionary<int, MaterialSlot> MaterialSlots { get; set; } = new();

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
    public override void Update(GameObject owner, float dt) { }
}

public sealed class PointLightComponent : LocalLightComponent { }

public sealed class SpotLightComponent : LocalLightComponent
{
    // The cone faces the object's local -Z. Angles describe the full opening.
    public float InnerAngle { get; set; } = 24;
    public float OuterAngle { get; set; } = 50;
}

public sealed class EnvironmentComponent : Component
{
    public TextureMap? Panorama { get; set; }
    public float SkyRotation { get; set; }
    public float SkyBrightness { get; set; } = 1;
    public float Ambient { get; set; } = 1;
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

/// <summary>Per-object automatic vertex clustering, in metres from the camera.</summary>
public sealed class LodGroupComponent : Component
{
    public float MediumDistance { get; set; } = 20;
    public float FarDistance { get; set; } = 55;
    public float CullDistance { get; set; } = 0;
    public override void Update(GameObject owner, float dt) { }
}
