using System.Numerics;

namespace CuiGuang.Core;

public enum TrackChannel { PositionX, PositionY, PositionZ, Pitch, Yaw, Roll, ScaleX, ScaleY, ScaleZ }
public enum CurveMode { Smooth, Linear, Hold, Hermite }
public enum CameraRig { Keyframes, Aim, Follow, Orbit }

/// <summary>Interpolation belongs to the outgoing segment. Slopes are in units per second.</summary>
public sealed record CurveKey(float Seconds, float Value, CurveMode Mode = CurveMode.Smooth, float InSlope = 0, float OutSlope = 0);

public sealed class AnimationCurve
{
    public List<CurveKey> Keys { get; init; } = [];

    public void Put(CurveKey key)
    {
        if (!float.IsFinite(key.Seconds) || key.Seconds < 0 || !float.IsFinite(key.Value)
            || !float.IsFinite(key.InSlope) || !float.IsFinite(key.OutSlope))
            throw new ArgumentOutOfRangeException(nameof(key));
        int index = Keys.FindIndex(k => k.Seconds >= key.Seconds);
        if (index < 0) Keys.Add(key);
        else if (Keys[index].Seconds == key.Seconds) Keys[index] = key;
        else Keys.Insert(index, key);
    }

    public float At(float seconds, float fallback = 0)
    {
        if (Keys.Count == 0 || !float.IsFinite(seconds)) return fallback;
        if (seconds <= Keys[0].Seconds) return Keys[0].Value;
        if (seconds >= Keys[^1].Seconds) return Keys[^1].Value;
        int left = 0, right = Keys.Count - 1;
        while (right - left > 1)
        {
            int middle = left + (right - left) / 2;
            if (Keys[middle].Seconds > seconds) right = middle;
            else left = middle;
        }
        var a = Keys[left];
        var b = Keys[right];
        double span = b.Seconds - (double)a.Seconds;
        if (span <= 0 || a.Mode == CurveMode.Hold) return a.Value;
        double t = (seconds - (double)a.Seconds) / span;
        double w = a.Mode == CurveMode.Linear ? t : t * t * (3 - 2 * t);
        double value = (1 - w) * a.Value + w * b.Value;
        if (a.Mode == CurveMode.Hermite)
            value += span * t * (1 - t) * ((1 - t) * a.OutSlope - t * b.InSlope);
        return float.IsFinite((float)value) ? (float)value : a.Value;
    }
}

/// <summary>Per-object local transform channels share a playback clock. Scrubbing never starts gameplay.</summary>
public sealed class TimelineComponent : GameComponent
{
    public float Duration { get; set; } = 5;
    public bool Loop { get; set; } = true;
    public Dictionary<TrackChannel, AnimationCurve> Tracks { get; set; } = [];
    public CameraRig Rig { get; set; }
    public string Target { get; set; } = "";
    public Vector3 Offset { get; set; } = new(0, 3, 6);
    public float OrbitDegrees { get; set; } = 360;
    float elapsed;

    public override Component Clone() => new TimelineComponent
    {
        Duration = Duration, Loop = Loop, Rig = Rig, Target = Target, Offset = Offset, OrbitDegrees = OrbitDegrees, Enabled = Enabled,
        Tracks = Tracks.ToDictionary(p => p.Key, p => new AnimationCurve { Keys = [..p.Value.Keys] })
    };

    public AnimationCurve Track(TrackChannel channel)
    {
        if (!Tracks.TryGetValue(channel, out var curve)) Tracks[channel] = curve = new();
        return curve;
    }

    public static float Read(GameObject owner, TrackChannel channel)
    {
        int index = (int)channel;
        return (index < 3 ? owner.Position : index < 6 ? owner.Rotation : owner.Scale)[index % 3];
    }

    public void Capture(GameObject owner, float seconds)
    {
        foreach (var channel in Enum.GetValues<TrackChannel>())
            Track(channel).Put(new(seconds, Read(owner, channel)));
    }

    public override void Start(GameObject owner)
    {
        elapsed = 0;
        Sample(owner, 0, PlaySession.Current?.Scene);
    }

    public override void Update(GameObject owner, float dt)
    {
        float length = Math.Clamp(Duration, .01f, 86400);
        elapsed = Loop ? (elapsed + dt) % length : Math.Min(length, elapsed + dt);
        Sample(owner, elapsed, PlaySession.Current?.Scene);
    }

    /// <summary>Seek to an absolute point, including the final frame of a looping track.</summary>
    public void Sample(GameObject owner, float time, Scene? scene)
    {
        float length = Math.Clamp(Duration, .01f, 86400);
        time = Math.Clamp(time, 0, length);
        Vector3 p = owner.Position, r = owner.Rotation, s = owner.Scale;
        foreach (var (channel, curve) in Tracks)
        {
            int i = (int)channel;
            if ((uint)i >= 9 || curve.Keys.Count == 0) continue;
            float v = curve.At(time);
            if (i < 3) p[i] = v;
            else if (i < 6) r[i - 3] = v;
            else s[i - 6] = Math.Abs(v) < .000001f ? MathF.CopySign(.000001f, v) : v;
        }
        if (p != owner.Position) owner.Position = p;
        if (r != owner.Rotation) owner.Rotation = r;
        if (s != owner.Scale) owner.Scale = s;
        ResolveRig(owner, scene, time, length);
    }

    // The camera is usually object zero. Re-evaluate only its constraint after physics and LateUpdate,
    // without advancing the timeline or rewinding a script-driven camera transform.
    internal static void ResolveCamera(Scene scene)
    {
        var camera = scene.Objects.Count > 0 && scene.Objects[0].Source == World.Camera
            ? scene.Objects[0] : scene.Objects.FirstOrDefault(o => o.Source == World.Camera);
        if (camera is not { ActiveInHierarchy: true }) return;
        foreach (var component in camera.Components)
            if (component is TimelineComponent { Enabled: true, Rig: not CameraRig.Keyframes } timeline)
                timeline.ResolveRig(camera, scene, timeline.elapsed, Math.Clamp(timeline.Duration, .01f, 86400));
    }

    void ResolveRig(GameObject owner, Scene? scene, float time, float length)
    {
        if (owner.Source != World.Camera || Rig == CameraRig.Keyframes || string.IsNullOrEmpty(Target)) return;
        if (scene?.Objects.FirstOrDefault(o => o.Name == Target && o != owner) is not { } focus) return;
        var target = focus.WorldPosition;
        if (Rig is CameraRig.Orbit or CameraRig.Follow)
        {
            var offset = Rig == CameraRig.Orbit
                ? Vector3.Transform(Offset, Matrix4x4.CreateRotationY(time / length * OrbitDegrees * GameObject.Rad))
                : Offset;
            owner.TrySetWorldPosition(target + offset);
        }
        Vector3 delta = target - owner.WorldPosition;
        if (delta.LengthSquared() > 1e-10f)
            owner.Rotation = new(MathF.Atan2(delta.Y, new Vector2(delta.X, delta.Z).Length()) / GameObject.Rad,
                MathF.Atan2(delta.X, -delta.Z) / GameObject.Rad, 0);
    }
}
