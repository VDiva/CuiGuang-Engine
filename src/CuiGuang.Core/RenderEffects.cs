using System.Numerics;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

/// <summary>Optional second lobe and detail layer. A slot of -1 affects all non-water surfaces.</summary>
[ComponentDiscriminator("layeredMaterial")]
public sealed class LayeredMaterialComponent : GameComponent
{
    public int Slot { get; set; } = -1;
    public float ClearCoat { get; set; } = .5f;
    public float CoatRoughness { get; set; } = .17f;
    public string CoatNormalMap { get; set; } = "";
    public float CoatNormalStrength { get; set; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureMap? CoatNormalTexture { get; set; }
    /// <summary>Linear red coverage of the top coat. White is intact and black exposes the base.</summary>
    public string CoatMaskMap { get; set; } = "";
    public float CoatMaskStrength { get; set; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureMap? CoatMaskTexture { get; set; }
    public float Sheen { get; set; }
    public float Anisotropy { get; set; }
    public float Subsurface { get; set; }
    public Vector3 ScatterColor { get; set; } = new(1,.34f,.12f);
    public float DetailScale { get; set; } = 4;
    public string DetailNormalMap { get; set; } = "";
    public float DetailNormal { get; set; }
    public string HeightMap { get; set; } = "";
    public float HeightScale { get; set; }
    public float Snow { get; set; }
    public float Wetness { get; set; }
    /// <summary>Screen refraction requires a Blend material and a positive thickness in metres.</summary>
    public float Thickness { get; set; }
    /// <summary>Rain on refractive glass, from 0 (dry) to 1. UV +V points down the pane.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float RainFilm { get; set; }
    /// <summary>Diffuse transmission through a thin sheet, attenuated by Thickness and Absorption.</summary>
    public float Backlight { get; set; }
    public float RefractiveIndex { get; set; } = 1.5f;
    public Vector3 Absorption { get; set; } = new(.55f,.15f,.08f);
}

/// <summary>Density is extinction per metre in a rotated box, using full local extents.</summary>
[ComponentDiscriminator("localFogVolume")]
public sealed class LocalFogVolumeComponent : GameComponent
{
    public Vector3 Size { get; set; } = new(8,2,8);
    public Vector3 Color { get; set; } = new(.54f,.73f,.91f);
    public float Density { get; set; } = .14f;
    public float EdgeFade { get; set; } = .2f;
    public float Noise { get; set; } = .3f;
    public float Speed { get; set; } = .24f;
    public float LightScattering { get; set; } = .6f;
    /// <summary>Additional in-scattering from nearby point and spot lights. Zero keeps sunlight only.</summary>
    public float LocalLightScattering { get; set; }
    /// <summary>Extra forward (+) or backward (-) scattering. Zero retains the original phase function.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Anisotropy { get; set; }
    /// <summary>Resolve local lighting on a 64 x 64 x 32 grid. Simulation stays on its own grid.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FineLighting { get; set; }
    // Weight of reprojected lighting in slowly drifting local fog. Simulated smoke stays instantaneous.
    public float LightingHistory { get; set; }
    /// <summary>Samples along a ray through a lit volume. Zero follows the pipeline budget.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RaySamples { get; set; }
    /// <summary>Track density and velocity on a local grid instead of filling the whole volume.</summary>
    public bool SimulateSmoke { get; set; }
    /// <summary>Air velocity in world metres per second, added to wind zones.</summary>
    public Vector3 Wind { get; set; }
    public float WindInfluence { get; set; } = 1;
    public float Turbulence { get; set; } = .4f;
    public float Buoyancy { get; set; } = 1.2f;
    /// <summary>Fractional density loss rate per second.</summary>
    public float Dissipation { get; set; } = .35f;
    public float SelfShadow { get; set; } = .7f;
    /// <summary>Relative to the box centre. The opposite sides are at -0.5 and +0.5.</summary>
    public Vector3 SourcePosition { get; set; } = new(0,-.32f,0);
    /// <summary>Source radius as a fraction of the shortest box dimension.</summary>
    public float SourceRadius { get; set; } = .13f;
    public float EmissionRate { get; set; } = 2;
    /// <summary>Use non-trigger box and sphere colliders as solid boundaries.</summary>
    public bool Collide { get; set; } = true;
}

[ComponentDiscriminator("skyAtmosphere")]
public sealed class SkyAtmosphereComponent : GameComponent
{
    /// <summary>Use directional daylight scattering in place of the default landscape sky.</summary>
    public bool OpenHorizon { get; set; }
    public float Haze { get; set; } = .4f;
    public float SunDisk { get; set; } = 1;
    public float CloudCoverage { get; set; } = .48f;
    public float CloudDensity { get; set; } = .8f;
    /// <summary>World-space altitude of the cloud base in metres.</summary>
    public float CloudHeight { get; set; } = 110;
    public float CloudSpeed { get; set; } = 1;
    /// <summary>Layer thickness as a fraction of <see cref="CloudHeight"/>.</summary>
    public float CloudThickness { get; set; } = .22f;
    public float CloudSelfShadow { get; set; } = .75f;
    public float CloudGroundShadow { get; set; } = .45f;
    public float CloudMultiScattering { get; set; } = .45f;
    public float SunShafts { get; set; } = .45f;
    public float CloudSilverLining { get; set; } = .65f;
    public float CloudDetail { get; set; } = .7f;
    public float AerialPerspective { get; set; } = .4f;
}

[ComponentDiscriminator("lensFlare")]
public sealed class LensFlareComponent : GameComponent
{
    public Vector3 Color { get; set; } = new(1,.77f,.48f);
    public float Intensity { get; set; } = .6f;
    public float Radius { get; set; } = .08f;
    public float Ghosts { get; set; } = .4f;
    public bool UseSun { get; set; }
}

[ComponentDiscriminator("highlight")]
public sealed class HighlightComponent : GameComponent
{
    public Vector3 Color { get; set; } = new(.08f,.64f,1);
    public float Intensity { get; set; } = 2;
    public float RimPower { get; set; } = 2;
    public float PulseHz { get; set; }
}

/// <summary>Secondary view displayed by CaptureDisplayComponent. Updates never recurse into another capture.</summary>
[ComponentDiscriminator("sceneCapture")]
public sealed class SceneCaptureComponent : GameComponent
{
    public string Channel { get; set; } = "Monitor";
    public int Width { get; set; } = 512;
    public int Height { get; set; } = 288;
    public int UpdateInterval { get; set; } = 3;
    public int CullingMask { get; set; } = -1;
    public float FieldOfView { get; set; } = 55;
    public bool Orthographic { get; set; }
    public float OrthoHeight { get; set; } = 16;
    public bool Shadows { get; set; }
}

[ComponentDiscriminator("captureDisplay")]
public sealed class CaptureDisplayComponent : GameComponent
{
    public string Channel { get; set; } = "Monitor";
    public int Slot { get; set; }
    public float Brightness { get; set; } = 1;
}
