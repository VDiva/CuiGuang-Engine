using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Couple a glowing mesh slot to a local light, or sample one diffuse
/// bounce from the owner's existing local lights. Flux is relative to the slot's
/// emission and pulse. The local offset selects the luminous centre.</summary>
[ComponentDiscriminator("radiance")]
public sealed class RadianceComponent : GameComponent
{
    public int EmissionSlot { get; set; } = 0;
    public Vector3 Offset { get; set; }
    public Vector3 Color { get; set; } = Vector3.One;
    public float Flux { get; set; } = 1;
    public float Range { get; set; } = 6;
    public float BounceStrength { get; set; } = .35f;
    public int BounceSamples { get; set; } = 6;
    public float BounceRadius { get; set; } = 3;
    /// <summary>Limit the radius by a second visibility ray along the hit normal.</summary>
    public bool ClipBounce { get; set; }
}
