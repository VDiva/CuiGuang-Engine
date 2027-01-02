using System.Globalization;
using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Visual attachments are extracted into the same snapshot as the scene they affect.</summary>
public abstract class VisualComponent : GameComponent
{
    internal virtual VisualComponent RenderCopy() => (VisualComponent)Clone();
}

/// <summary>Oriented box. Projects along local -Y onto the XZ plane. Sizes are full extents.</summary>
public sealed class DecalProjectorComponent : VisualComponent
{
    public Vector3 Size { get; set; } = new(1,.4f,1);
    public string Texture { get; set; } = "";
    public string NormalTexture { get; set; } = "";
    public Vector4 Tint { get; set; } = Vector4.One;
    public float ColorStrength { get; set; } = 1;
    public float NormalStrength { get; set; } = 1;
    /// <summary>A negative value leaves the receiving material's roughness unchanged.</summary>
    public float Roughness { get; set; } = -1;
    public float EdgeFade { get; set; } = .05f;
    public float MaxAngle { get; set; } = 70;
    public int Priority { get; set; }
}

/// <summary>A textured ribbon with width in world units. Points are local to the owner.</summary>
public sealed class LineRendererComponent : VisualComponent
{
    string points = "-1,0,0;1,0,0";
    internal Vector3[] Path { get; private set; } = [-Vector3.UnitX, Vector3.UnitX];
    public string Points
    {
        get => points;
        set
        {
            var path = new List<Vector3>();
            foreach (var point in (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = point.Split(',');
                if (path.Count >= 4096 || parts.Length != 3 || !Read(parts[0], out var x) ||
                    !Read(parts[1], out var y) || !Read(parts[2], out var z))
                    throw new InvalidDataException("折线最多 4096 个点，格式如 -1,0,0;0,1,0;1,0,0。");
                path.Add(new(x,y,z));
            }
            Path = path.ToArray();
            points = value ?? "";
            static bool Read(string s, out float n) =>
                float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && float.IsFinite(n);
        }
    }
    public bool Loop { get; set; }
    public float Width { get; set; } = .05f;
    public Vector4 Tint { get; set; } = Vector4.One;
    public string Texture { get; set; } = "";
    public float Intensity { get; set; } = 1;
    public int SortingOrder { get; set; }
}

/// <summary>World-space motion history sampled by the simulation, independent of camera count.</summary>
public sealed class TrailRendererComponent : VisualComponent
{
    public float Lifetime { get; set; } = .5f;
    public float MinDistance { get; set; } = .025f;
    public float Width { get; set; } = .15f;
    public Vector4 Tint { get; set; } = Vector4.One;
    public string Texture { get; set; } = "";
    public float Intensity { get; set; } = 1;
    public int SortingOrder { get; set; }

    internal readonly record struct Sample(Vector3 Position, double Time);
    internal List<Sample> History { get; private set; } = [];
    internal double Time { get; private set; }
    public void Clear() { History.Clear(); Time = 0; }
    public override void ResetRuntimeState() { History = []; Time = 0; }
    internal override VisualComponent RenderCopy()
    {
        var copy = (TrailRendererComponent)MemberwiseClone();
        copy.History = new(History);
        return copy;
    }
    public override void Update(GameObject owner, float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) return;
        if (!(Lifetime > 0)) { Clear(); return; }
        Time += dt;
        int expired = 0;
        while (expired < History.Count && History[expired].Time < Time - Lifetime) expired++;
        if (expired > 0) History.RemoveRange(0, expired);
        var p = owner.WorldPosition;
        if (History.Count != 0 && Vector3.DistanceSquared(p, History[^1].Position) < Math.Max(1e-10f, MinDistance*MinDistance))
            return;
        if (History.Count == 1024) History.RemoveAt(0);
        History.Add(new(p, Time));
    }
}

/// <summary>A camera-facing textured quad, independent of any mesh on the owner.</summary>
public sealed class BillboardComponent : VisualComponent
{
    public float Width { get; set; } = 1;
    public float Height { get; set; } = 1;
    public bool LockY { get; set; }
    public Vector4 Tint { get; set; } = Vector4.One;
    public string Texture { get; set; } = "";
    public float Intensity { get; set; } = 1;
    public int SortingOrder { get; set; }
}

/// <summary>Wind along local +X. A zero radius affects every patch.</summary>
public sealed class WindZoneComponent : VisualComponent
{
    public float Radius { get; set; }
    public float Strength { get; set; } = .35f;
    public float Speed { get; set; } = 2;
    public float Turbulence { get; set; } = .4f;
    /// <summary>Sideways and vertical gusts relative to the mean speed. Zero keeps axial wind.</summary>
    public float Crosswind { get; set; }
    /// <summary>Open fraction of this inlet. Closing it stops forcing, not existing air motion.</summary>
    public float Opening { get; set; } = 1;
    public bool AirOnly { get; set; }
}

/// <summary>Seeded grass blades in a local XZ rectangle, with tapered tips and rooted wind motion.</summary>
public sealed class FoliagePatchComponent : VisualComponent
{
    public float Width { get; set; } = 4;
    public float Depth { get; set; } = 4;
    public float BladeWidth { get; set; } = .045f;
    public float BladeHeight { get; set; } = .4f;
    public Vector4 Tint { get; set; } = new(.48f,.73f,.22f,1);
    public int Count { get; set; } = 400;
    public int Seed { get; set; } = 1;
    public float CullDistance { get; set; } = 60;
    public bool CastShadows { get; set; } = true;
}

/// <summary>Heightfield centred on local XZ. The red channel is linear height from zero to Height.</summary>
public sealed class TerrainRendererComponent : VisualComponent
{
    public string HeightMap { get; set; } = "";
    public string Texture { get; set; } = "";
    public string NormalTexture { get; set; } = "";
    public float Width { get; set; } = 32;
    public float Depth { get; set; } = 32;
    public float Height { get; set; } = 5;
    public int ChunksX { get; set; } = 4;
    public int ChunksZ { get; set; } = 4;
    public int ChunkResolution { get; set; } = 32;
    public float LodDistance { get; set; } = 20;
    public float TextureScale { get; set; } = 4;
    public float NormalStrength { get; set; } = 1;
    public float Roughness { get; set; } = .8f;
    public Vector4 Tint { get; set; } = Vector4.One;
    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;
}

/// <summary>XY point light. With no active 2D light, sprites retain their original unlit appearance.</summary>
public sealed class Light2DComponent : VisualComponent
{
    public Vector3 Color { get; set; } = new(1,.8f,.52f);
    public float Radius { get; set; } = 4;
    public float Intensity { get; set; } = 1.5f;
    public float Height { get; set; } = 1;
    public float Ambient { get; set; } = .2f;
    public bool CastShadows { get; set; } = true;
}

/// <summary>Rotatable XY occluder. Points inside the caster can receive light.</summary>
public sealed class ShadowCaster2DComponent : VisualComponent
{
    public float Width { get; set; } = 1;
    public float Height { get; set; } = 1;
    public float Opacity { get; set; } = 1;
}

/// <summary>Clips sprites and tilemaps in an inclusive sorting range using a box, ellipse or texture alpha.</summary>
public sealed class SpriteMaskComponent : VisualComponent
{
    public float Width { get; set; } = 1;
    public float Height { get; set; } = 1;
    public bool Ellipse { get; set; }
    public bool Invert { get; set; }
    public string Texture { get; set; } = "";
    public float Feather { get; set; } = .01f;
    public int MinOrder { get; set; }
    public int MaxOrder { get; set; }
}

/// <summary>Keeps a hierarchy together when sorting transparent 2D graphics.</summary>
[DisallowMultipleComponent]
public sealed class SortingGroup2DComponent : VisualComponent
{
    public int SortingOrder { get; set; }
}

/// <summary>Fits a reference canvas at whole-number magnification. The camera object remains untouched.</summary>
[DisallowMultipleComponent]
public sealed class PixelPerfectCameraComponent : VisualComponent
{
    public int PixelsPerUnit { get; set; } = 32;
    public int ReferenceWidth { get; set; } = 320;
    public int ReferenceHeight { get; set; } = 180;
    public bool SnapCamera { get; set; } = true;
    public bool PointFiltering { get; set; } = true;

    public void Apply(FlyCamera view, int width, int height)
    {
        if (width < 1 || height < 1 || !Enabled) return;
        int scale = Math.Max(1,Math.Min(width/Math.Max(1,ReferenceWidth),height/Math.Max(1,ReferenceHeight)));
        float pixels = (float)scale * Math.Clamp(PixelsPerUnit,1,16384);
        view.Orthographic = true;
        view.OrthoHeight = height/pixels;
        if (!SnapCamera) return;
        // Align world grid lines to screen pixel boundaries, including odd viewport sizes.
        float Shift(Vector3 axis, int span)
        {
            float p = Vector3.Dot(view.Position,axis)*pixels - .5f*span;
            return (MathF.Round(p)-p)/pixels;
        }
        view.Position += view.Right*Shift(view.Right,width) + view.Up*Shift(view.Up,height);
    }
}
