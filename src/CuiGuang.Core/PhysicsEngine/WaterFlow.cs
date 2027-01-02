using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

/// <summary>A current below a horizontal unit plane, or below a WorldBuilder river ribbon.</summary>
[DisallowMultipleComponent]
public sealed class WaterFlowComponent : GameComponent
{
    float speed = 1.5f, depth = 2, drag = 6, buoyancy = 2, foam = .55f, ripples = .55f;
    float waveHeight, waveLength = 10, waveDirection, breaking = .85f, interaction = 1;
    float clarity, caustics = 1;
    int fluidChannel = -1;

    /// <summary>World metres per second along local +Z or increasing river V.</summary>
    public float Speed { get => speed; set => speed = Limit(value, -50, 50); }
    /// <summary>World metres below the surface, independent of the object's scale.</summary>
    public float Depth { get => depth; set => depth = Limit(value, .01f, 1000); }
    /// <summary>Rate at which a fully submerged body's velocity approaches the current, in s⁻¹.</summary>
    public float Drag { get => drag; set => drag = Limit(value, 0, 100); }
    /// <summary>Multiple of vertical gravity cancelled at full immersion.</summary>
    public float Buoyancy { get => buoyancy; set => buoyancy = Limit(value, 0, 20); }
    public float Foam { get => foam; set => foam = Limit(value, 0, 1); }
    public float Ripples { get => ripples; set => ripples = Limit(value, 0, 1); }
    /// <summary>Peak height in metres above the mean level. Zero keeps the surface flat.</summary>
    public float WaveHeight { get => waveHeight; set => waveHeight = Limit(value, 0, 3); }
    /// <summary>Dominant wavelength in world metres.</summary>
    public float WaveLength { get => waveLength; set => waveLength = Limit(value, 2, 80); }
    /// <summary>Wave heading in degrees from local +Z towards +X, independent of the current.</summary>
    public float WaveDirection { get => waveDirection; set => waveDirection = Limit(value, -180, 180); }
    /// <summary>Intensity of breaking crests.</summary>
    public float Breaking { get => breaking; set => breaking = Limit(value, 0, 1); }
    /// <summary>Obstacle response, contact ripples and wakes. Zero keeps the unperturbed current.</summary>
    public float Interaction { get => interaction; set => interaction = Limit(value, 0, 2); }
    /// <summary>Use the first mesh's triangles and river UVs instead of a unit rectangle.</summary>
    public bool FollowRiver { get; set; }
    /// <summary>Integrate local fog above this plane in its planar reflection pass.</summary>
    public bool ReflectFog { get; set; }
    /// <summary>Optical attenuation length in metres. Zero preserves the original water model.</summary>
    public float Clarity { get => clarity; set => clarity = Limit(value, 0, 40); }
    /// <summary>Light focused by the moving surface onto submerged geometry.</summary>
    public float Caustics { get => caustics; set => caustics = Limit(value, 0, 4); }
    /// <summary>XZ LiveFlow field to use for local shear and foam, or -1 to leave disconnected.</summary>
    public int FluidChannel { get => fluidChannel; set => fluidChannel = Math.Clamp(value, -1, 255); }

    static float Limit(float value, float min, float max) => float.IsFinite(value)
        ? Math.Clamp(value, min, max) : throw new ArgumentOutOfRangeException(nameof(value));
}

public readonly record struct WaterSample(GameObject Owner, float SurfaceY, float Depth, Vector3 Velocity);

public static class WaterFlow
{
    /// <summary>Restrict steepness on short waves. River heights are defined by their ribbon.</summary>
    public static float WaveAmplitude(WaterFlowComponent flow) =>
        flow.FollowRiver ? 0 : Math.Min(flow.WaveHeight, .095f * flow.WaveLength);

    /// <summary>Evaluate a known water surface at many world positions with one transform
    /// inversion. XYZ is wave orbital velocity, W is elevation or NaN outside this surface.
    /// Excludes local contact wakes and mean current.</summary>
    public static bool SampleSurface(GameObject owner, float time, ReadOnlySpan<Vector3> points, Span<Vector4> samples)
    {
        if (samples.Length < points.Length || !float.IsFinite(time) || !owner.ActiveInHierarchy ||
            owner.Get<WaterFlowComponent>() is not { } flow || !Volume.TryCreate(owner, flow, time, out var volume))
            return false;
        for (int i = 0; i < points.Length; ++i)
            samples[i] = volume.Evaluate(points[i], out var y, out _, out var orbital)
                ? new Vector4(orbital, y) : new Vector4(0, 0, 0, float.NaN);
        return true;
    }

    /// <summary>World XZ heading, preserving mirrored axes without stretching the wave with the object.</summary>
    public static Vector2 WaveDirection(Matrix4x4 world, float degrees)
    {
        var (sin, cos) = MathF.SinCos(degrees * GameObject.Rad);
        var x = Vector2.Normalize(new(world.M11, world.M13));
        var z = Vector2.Normalize(new(world.M31, world.M33));
        return Vector2.Normalize(x * sin + z * cos);
    }

    /// <summary>Sample at the active scene's simulation time, or at time zero outside play.</summary>
    public static bool TrySample(Scene scene, Vector3 worldPosition, out WaterSample sample)
        => TrySample(scene, worldPosition, PlaySession.Current is { } game && game.Scene == scene
            ? game.Physics.SampleTime(game.Elapsed) : 0, out sample);

    /// <summary>Sample the highest active volume at a given time in seconds. Ties follow scene order.</summary>
    public static bool TrySample(Scene scene, Vector3 worldPosition, float time, out WaterSample sample)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        sample = default;
        Volume current = default;
        foreach (var obj in scene.Objects)
        {
            if (obj.Get<WaterFlowComponent>() is not { } flow || !obj.ActiveInHierarchy ||
                !Volume.TryCreate(obj, flow, time, out var volume) ||
                !volume.Intersect(worldPosition, 0, out var hit) || current.Flow != null && hit.SurfaceY <= sample.SurfaceY) continue;
            sample = hit;
            current = volume;
        }
        if (current.Flow == null) return false;
        if (current.Flow.Interaction > 0)
            sample = WaterObstacles.Sample(scene, worldPosition, sample, current);
        return true;
    }

    // Four Gerstner components in parallel. Coordinates are in the wave
    // heading/right basis. Match oceanWave in Surface.hlsl (spacing = 0).
    readonly struct Wave
    {
        const float Orbit = .64f;
        readonly Vector4 along, across, k, omega, amplitude, shift;

        public Wave(Vector4 along, Vector4 across, Vector4 k, Vector4 amplitude, float time, Vector4 phase)
        {
            this.along = along;
            this.across = across;
            this.k = k;
            this.amplitude = amplitude;
            omega = Vector4.SquareRoot(9.81f * k);
            shift = phase - omega * time;
        }

        Vector4 Phase(Vector2 p) => k * (along * p.X + across * p.Y) + shift;
        Vector2 Project(Vector4 v) => new(Vector4.Dot(along, v), Vector4.Dot(across, v));

        // Symmetric Jacobian stored as (xx, xz, zz). At the steepness cap
        // sum(orbit * amplitude * k) < .60, so the surface cannot fold over.
        public void Displace(Vector2 p, ref Vector2 residual, ref Vector3 jacobian)
        {
            var (s, c) = Vector4.SinCos(Phase(p));
            residual += Orbit * Project(amplitude * c);
            var slope = Orbit * amplitude * k * s;
            jacobian -= new Vector3(Vector4.Dot(slope, along * along),
                                    Vector4.Dot(slope, along * across),
                                    Vector4.Dot(slope, across * across));
        }

        // Orbital velocity of the water particle, with its elevation in W.
        public Vector4 Sample(Vector2 p)
        {
            var (s, c) = Vector4.SinCos(Phase(p));
            var horizontal = Orbit * Project(amplitude * omega * s);
            return new(horizontal.X, -Vector4.Dot(amplitude * omega, c), horizontal.Y, Vector4.Dot(amplitude, s));
        }
    }

    // The physics pass inverts each transform once per step, not once per body.
    internal readonly struct Volume
    {
        public readonly GameObject Owner;
        public readonly WaterFlowComponent Flow;
        readonly Matrix4x4 world, inverse;
        readonly Mesh? river;
        readonly Wave swell, chop;
        readonly Vector2 heading;
        readonly float waveNumber;

        Volume(GameObject owner, WaterFlowComponent flow, Matrix4x4 world, Matrix4x4 inverse, float time)
        {
            (Owner, Flow, this.world, this.inverse) = (owner, flow, world, inverse);
            river = flow.FollowRiver ? owner.Meshes[0] : null;
            float a = WaveAmplitude(flow);
            if (a <= 0) return;
            heading = WaveDirection(world, flow.WaveDirection);
            waveNumber = MathF.Tau / flow.WaveLength;
            swell = new(new(1, .92050f, .97030f, .79864f), new(0, -.39073f, .24192f, .60182f),
                waveNumber * new Vector4(1, .81f, 1.37f, 1.73f), a * new Vector4(.37f, .14f, .14f, .13f),
                time, new(0, -1.2f, 1.35f, 1.7f));
            chop = new(new(.73135f, .96126f, .60182f, .40674f), new(-.68200f, -.27564f, .79864f, -.91355f),
                waveNumber * new Vector4(2.20f, 2.87f, 3.56f, 4.83f), a * new Vector4(.08f, .065f, .045f, .03f),
                time, new(2.65f, 4.1f, 5.15f, 3.6f));
        }

        public static bool TryCreate(GameObject owner, WaterFlowComponent flow, float time, out Volume volume)
        {
            volume = default;
            var world = owner.World;
            // Like height-field support, the surface must be upright in world space.
            if (world.M22 <= 0 || Math.Abs(world.M12) + Math.Abs(world.M32) + Math.Abs(world.M21) + Math.Abs(world.M23) > .0001f ||
                !Matrix4x4.Invert(world, out var inverse) || flow.FollowRiver && owner.Meshes.Count == 0) return false;
            volume = new(owner, flow, world, inverse, time);
            return true;
        }

        public bool Surface(Vector3 center, out float surfaceY, out Vector3 tangent, out float verticalSpeed)
        {
            bool inside = Evaluate(center, out surfaceY, out tangent, out var orbital);
            verticalSpeed = orbital.Y;
            return inside;
        }

        internal bool Evaluate(Vector3 center, out float surfaceY, out Vector3 tangent, out Vector3 orbital)
        {
            surfaceY = 0;
            orbital = default;
            var p = Vector3.Transform(center, inverse);
            float level = 0;
            tangent = Vector3.UnitZ;
            if (river != null)
            {
                if (!RiverSurface(river, p, out level, out tangent)) return false;
            }
            else if (!(Math.Abs(p.X) <= .5f && Math.Abs(p.Z) <= .5f)) return false;

            surfaceY = world.M42 + level * world.M22;
            if (waveNumber > 0)
            {
                var xz = new Vector2(center.X, center.Z);
                var right = new Vector2(heading.Y, -heading.X);
                var target = new Vector2(Vector2.Dot(xz, heading), Vector2.Dot(xz, right));
                // The GPU moves each vertex horizontally. Find the particle
                // under this world point with two Newton steps in that plane.
                var uv = target;
                for (int i = 0; i < 2; i++)
                {
                    var residual = uv - target;
                    var j = new Vector3(1, 0, 1);
                    swell.Displace(uv, ref residual, ref j);
                    chop.Displace(uv, ref residual, ref j);
                    uv -= new Vector2(j.Z * residual.X - j.Y * residual.Y, j.X * residual.Y - j.Y * residual.X)
                          / (j.X * j.Z - j.Y * j.Y);
                }
                var wave = swell.Sample(uv) + chop.Sample(uv);
                surfaceY += wave.W;
                var horizontal = heading * wave.X + right * wave.Z;
                orbital = new(horizontal.X, wave.Y, horizontal.Y);
            }
            return true;
        }

        public bool Intersect(Vector3 center, float halfHeight, out WaterSample sample)
        {
            sample = default;
            if (!Evaluate(center, out var surfaceY, out var tangent, out var orbital)) return false;
            float bottom = surfaceY - Flow.Depth;
            // Points include both boundaries. A body must displace some water.
            if (halfHeight == 0 ? !(center.Y <= surfaceY && center.Y >= bottom)
                                : !(center.Y - halfHeight < surfaceY && center.Y + halfHeight > bottom)) return false;
            var direction = Vector3.TransformNormal(tangent, world);
            direction.Y = 0;
            float length = direction.Length();
            if (!float.IsFinite(length) || length <= 0) return false;
            var velocity = direction / length * Flow.Speed;
            if (waveNumber > 0)
                velocity += orbital * MathF.Exp(-waveNumber * Math.Max(0, surfaceY - center.Y));
            sample = new(Owner, surfaceY, Flow.Depth, velocity);
            return true;
        }
    }

    // Use the rendered triangles, including the height of each bank. Reuse the picking
    // index so saved scenes need neither duplicated spline data nor per-frame mesh scans.
    static bool RiverSurface(Mesh mesh, Vector3 p, out float level, out Vector3 tangent)
    {
        static bool Contains(in World.PickBox box, Vector3 p) =>
            p.X >= box.Min.X && p.X <= box.Max.X && p.Z >= box.Min.Z && p.Z <= box.Max.Z;
        static float Cross(Vector3 a, Vector3 b) => a.X * b.Z - a.Z * b.X;

        level = float.NegativeInfinity;
        tangent = default;
        var boxes = World.MeshBounds(mesh);
        if (!Contains(boxes[0], p)) return false;
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        foreach (ref readonly var box in boxes.AsSpan(1))
        {
            if (!Contains(box, p)) continue;
            for (int i = box.Start; i + 2 < box.End; i += 3)
            {
                ref readonly var a = ref vertices[indices[i]];
                ref readonly var b = ref vertices[indices[i+1]];
                ref readonly var c = ref vertices[indices[i+2]];
                var ab = b.Position - a.Position;
                var ac = c.Position - a.Position;
                float det = Cross(ab, ac);
                if (Math.Abs(det) < 1e-10f) continue;
                float u = Cross(p - a.Position, ac) / det;
                float v = Cross(ab, p - a.Position) / det;
                if (u < -1e-5f || v < -1e-5f || u + v > 1.00001f) continue;
                float y = a.Position.Y + u * ab.Y + v * ac.Y;
                if (y <= level) continue;
                // dP/dV at fixed U points along the river even around bends.
                var db = b.UV - a.UV;
                var dc = c.UV - a.UV;
                float uvDet = db.X * dc.Y - db.Y * dc.X;
                if (Math.Abs(uvDet) < 1e-10f) continue;
                tangent = (db.X * ac - dc.X * ab) / uvDet;
                level = y;
            }
        }
        return float.IsFinite(level);
    }
}

public sealed partial class Physics
{
    readonly WaterObstacles obstacles = new();

    // The volume below a plane through a sphere, as a fraction of the
    // whole sphere. t is the cap height divided by the diameter.
    static float SphereCapFraction(float t) => t * t * (3 - 2 * t);

    void ApplyWater(Scene scene, float step)
    {
        bool indexed = false;
        foreach (var obj in scene.Objects)
        {
            if (MovableBody(obj) is not { } body || !obj.ActiveInHierarchy ||
                PrimaryCollider(obj) is not { Trigger: false } collider) continue;
            var box = Bounds.From(obj, collider);
            if (box.Half.Y <= 0) continue;
            WaterFlow.Volume chosen = default;
            WaterSample sample = default;
            // A column through the collider centre approximates the submerged fraction.
            // Use one current at crossings so adjacent volumes cannot double the force.
            foreach (ref readonly var volume in CollectionsMarshal.AsSpan(water))
            {
                if (obj == volume.Owner || Ignored(obj, volume.Owner) ||
                    !volume.Intersect(box.Center, box.Half.Y, out var hit) ||
                    chosen.Flow != null && hit.SurfaceY <= sample.SurfaceY) continue;
                chosen = volume;
                sample = hit;
            }
            if (chosen.Flow is not { } current) continue;
            if (current.Interaction > 0)
            {
                if (!indexed)
                {
                    obstacles.Build(scene);
                    indexed = true;
                }
                sample = obstacles.At(this, obj, box.Center, sample, chosen);
            }
            float height = 2 * box.Half.Y;
            float surface = sample.SurfaceY - box.Center.Y + box.Half.Y;
            float top = Math.Clamp(surface / height, 0, 1);
            float bottom = Math.Clamp((surface - sample.Depth) / height, 0, 1);
            float submerged = top - bottom;
            float response = 1 - MathF.Exp(-current.Drag * submerged * step);
            body.Velocity = Vector3.Lerp(body.Velocity, sample.Velocity, response);
            if (body.Gravity && Gravity.Y < 0)
            {
                // A shallow volume may cut the ball at both the surface and the bed.
                float displaced = box.Sphere ? SphereCapFraction(top) - SphereCapFraction(bottom) : submerged;
                body.Velocity -= Vector3.UnitY * (Gravity.Y * current.Buoyancy * displaced * step);
            }
        }
        if (indexed) obstacles.Clear();
    }
}
