using System.Text.Json.Nodes;

namespace CuiGuang.Core;

public sealed partial class AnimatorComponent
{
    /// <summary>
    /// Markers embedded in a model by the animation workbench. Names are data,
    /// never methods to invoke. Controller markers remain a separate track.
    /// </summary>
    public event Action<string>? ClipEvent;

    /// <summary>Opt-in notification carrying the event name and project-relative sound or effect asset.</summary>
    public event Action<string, string>? ClipAssetEvent;

    internal static bool IsClipAsset(string? asset)
    {
        if (string.IsNullOrWhiteSpace(asset) || asset.Length > 512 ||
            !asset.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
            asset.Contains(':') || asset.Contains('\\') || asset.Contains('%') || asset.Any(char.IsControl) ||
            asset.Split('/').Any(p => p is "" or "." or ".." || p.EndsWith(' ') || p.EndsWith('.'))) return false;
        return Path.GetExtension(asset).ToLowerInvariant() is ".wav" or ".mp3" or ".ogg" or ".flac" or ".m4a" or ".aac" or ".opus" or ".cgfx";
    }

    static (float, string, string?)[] ReadClipEvents(SharpGLTF.Schema2.Animation animation)
    {
        if (animation.Extras is not JsonObject metadata ||
            metadata["cuiguangEvents"] is not JsonArray { Count: > 0 and <= 4096 } events ||
            metadata["cuiguangFps"] is not JsonValue rate || !rate.TryGetValue<int>(out int fps) || fps is < 1 or > 240)
            return [];
        var list = new List<(float, string, string?)>();
        foreach (var item in events)
        {
            if (item is not JsonObject e || e["frame"] is not JsonValue at || !at.TryGetValue<int>(out int frame) ||
                e["name"] is not JsonValue label || !label.TryGetValue<string>(out var name) ||
                string.IsNullOrWhiteSpace(name) || name.Length > 96) continue;
            float time = (float)frame / fps;
            string? asset = e["asset"] is JsonValue file && file.TryGetValue<string>(out var path) && IsClipAsset(path) ? path : null;
            if (time >= 0 && time <= animation.Duration) list.Add((time, name, asset));
        }
        return list.OrderBy(e => e.Item1).ToArray();
    }

    void EmitClipEvents((float Time, string Name, string? Asset)[] events, float from, float to, bool loop, bool entering)
    {
        var notify = ClipEvent;
        var notifyAsset = ClipAssetEvent;
        if ((notify == null && notifyAsset == null) || from == to || !float.IsFinite(to) || duration <= 0) return;
        markerState = State;
        if (events.Length == 0) return;
        bool forward = to > from;
        double travel = Math.Abs((double)to - from);
        // Visit the current partial lap then complete and partial laps in
        // playback order. Bound replay when a very short clip wraps many times.
        int budget = 4096;
        double origin = from;
        float length = duration;
        do
        {
            for (int k = 0; k < events.Length; ++k)
            {
                var e = events[forward ? k : events.Length - k - 1];
                double distance = forward ? e.Time - origin : origin - e.Time;
                if (distance < 0 || !entering && distance == 0) continue;
                if (distance > travel) break;
                notify?.Invoke(e.Name);
                if (e.Asset != null) notifyAsset?.Invoke(e.Name, e.Asset);
                if (--budget == 0) return;
            }
            travel -= forward ? length - origin : origin;
            if (!loop || travel < 0) break;
            origin = forward ? 0 : length;
            entering = true;
        } while (true);
    }
}
