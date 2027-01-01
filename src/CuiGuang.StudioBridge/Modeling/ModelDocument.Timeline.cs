using System.Numerics;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelAction
{
    public void ValidateTimeline()
    {
        if (Events.Count > 4096 || Events.Any(e => e == null || e.Frame < 0 || e.Frame > EndFrame ||
            string.IsNullOrWhiteSpace(e.Name) || e.Name.Length > 96 || e.Asset != null && !Core.AnimatorComponent.IsClipAsset(e.Asset)) ||
            Events.Distinct().Count() != Events.Count)
            throw new InvalidDataException("动画事件重复、名称无效或超出时间范围。");
        if (Expressions.Count > 64 || Expressions.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Key.Length > 80 ||
            p.Value.Count > ModelDocument.MaxKeys || p.Value.Any(k => k.Key < 0 || k.Key > EndFrame ||
                !float.IsFinite(k.Value) || k.Value is < 0 or > 1)))
            throw new InvalidDataException("表情曲线无效或超出时间范围。");
        if (Keys.Count == 0 && (Events.Count > 0 || Expressions.Count > 0))
            throw new InvalidOperationException("该片段包含事件或表情，请保留至少一个姿态关键帧。");
    }

    public float Expression(string name, float frame)
    {
        if (!Expressions.TryGetValue(name, out var keys) || keys.Count == 0) return 0;
        var previous = keys.First();
        foreach (var next in keys)
        {
            if (next.Key >= frame)
                return next.Key == previous.Key ? previous.Value :
                    float.Lerp(previous.Value, next.Value, (frame - previous.Key) / (next.Key - previous.Key));
            previous = next;
        }
        return previous.Value;
    }

    public void SetExpression(string name, int frame, float amount)
    {
        if (!Expressions.TryGetValue(name, out var keys)) Expressions[name] = keys = [];
        keys[frame] = amount;
    }

    public void CopyAuxiliary(ModelAction source, int start, int last)
    {
        Events.AddRange(source.Events.Where(e => e.Frame >= start && e.Frame <= last)
            .Select(e => e with { Frame = e.Frame - start }));
        foreach (var (name, keys) in source.Expressions)
        {
            SetExpression(name, 0, source.Expression(name, start));
            foreach (var (f, value) in keys)
                if (f > start && f < last) SetExpression(name, f - start, value);
            SetExpression(name, last - start, source.Expression(name, last));
        }
    }

    public ModelAction CopyFrames(IReadOnlySet<int> selection)
    {
        if (selection.Count == 0 || !selection.All(Keys.ContainsKey))
            throw new InvalidOperationException("请先选择关键帧。");
        var block = new ModelAction { Fps = Fps, EndFrame = EndFrame, Imported = Imported };
        foreach (int f in selection) block.Store(f, At(f));
        foreach (var ((bone, path), track) in Tracks)
        {
            var target = block.Track(bone, path);
            target.Mode = track.Mode;
            target.Frames = track.Frames?.Where(selection.Contains).ToArray();
            foreach (var (key, pair) in track.Tangents)
                if (selection.Contains(key)) target.Tangents[key] = pair;
        }
        block.Events.AddRange(Events.Where(e => selection.Contains(e.Frame)));
        foreach (var (name, values) in Expressions)
            foreach (var (key, value) in values)
                if (selection.Contains(key)) block.SetExpression(name, key, value);
        return block;
    }

    // Remove whole columns in one pass. Events and expression keys move with
    // the column only for an explicit multiframe edit.
    public void DeleteFrames(IReadOnlySet<int> selection)
    {
        foreach (int f in selection)
        {
            Keys.Remove(f);
            Translations.Remove(f);
            Scales.Remove(f);
        }
        frames = null;
        foreach (var track in Tracks.Values)
        {
            if (track.Frames != null) track.Frames = track.Frames.Where(k => !selection.Contains(k)).ToArray();
            foreach (var key in selection) track.Tangents.Remove(key);
        }
        Events.RemoveAll(e => selection.Contains(e.Frame));
        foreach (var (name, values) in Expressions.ToArray())
        {
            foreach (int f in selection) values.Remove(f);
            if (values.Count == 0) Expressions.Remove(name);
        }
        if (Keys.Count == 0)
        {
            Imported = false;
            foreach (var track in Tracks.Values) track.Frames = null;
        }
    }

    public int[] PasteFrames(ModelAction block, int start, double factor, bool move, int bones)
    {
        if (block.Keys.Count == 0 || block.Keys.First().Value.Length != bones)
            throw new InvalidOperationException("复制的关键帧与当前骨架不匹配。");
        if (!double.IsFinite(factor) || factor <= 0 || factor > 1000)
            throw new InvalidOperationException("关键帧缩放比例须大于 0 且不超过 1000。");
        int first = block.Frames[0];
        int Map(int f) => checked(start + (int)Math.Round((f - first) * factor, MidpointRounding.AwayFromZero));
        var moved = block.Frames.Select(Map).ToArray();
        if (start < 0 || moved[^1] > ModelDocument.MaxFrame || moved.Distinct().Count() != moved.Length)
            throw new InvalidOperationException("缩放导致帧重合或超出范围，请调整比例或起始帧。");
        if (moved.Any(f => Keys.ContainsKey(f) && (!move || !block.Keys.ContainsKey(f))))
            throw new InvalidOperationException("目标位置已有关键帧，未覆盖。请调整插入位置。");
        if (!move && Keys.Count + moved.Length > ModelDocument.MaxKeys)
            throw new InvalidOperationException("粘贴后关键帧过多。");
        foreach (var (name, points) in block.Expressions)
            if (Expressions.TryGetValue(name, out var old) && points.Keys.Any(f => old.ContainsKey(Map(f)) &&
                (!move || !block.Keys.ContainsKey(Map(f)))))
                throw new InvalidOperationException("目标位置已有表情关键帧。");
        bool empty = Keys.Count == 0;
        bool imported = Imported;
        if (move) DeleteFrames(block.Frames.ToHashSet());
        Imported = empty ? block.Imported : imported;
        foreach (int f in block.Frames) Store(Map(f), block.At(f));
        foreach (var key in Tracks.Keys.Union(block.Tracks.Keys).ToArray())
        {
            var source = block.Tracks.GetValueOrDefault(key);
            var track = Track(key.Bone, key.Path);
            if (source != null)
            {
                if (empty) track.Mode = source.Mode;
                foreach (var (f, pair) in source.Tangents) track.Tangents[Map(f)] = pair;
            }
            if (empty || move && moved.Length == Keys.Count)
                track.Frames = source?.Frames?.Select(Map).ToArray();
            else if (track.Frames != null)
                track.Frames = track.Frames.Concat((source?.Frames ?? block.Frames).Select(Map)).Distinct().Order().ToArray();
        }
        foreach (var e in block.Events)
        {
            var item = e with { Frame = Map(e.Frame) };
            if (!Events.Contains(item)) Events.Add(item);
        }
        foreach (var (name, points) in block.Expressions)
            foreach (var (f, value) in points) SetExpression(name, Map(f), value);
        EndFrame = Math.Max(EndFrame, moved[^1]);
        return moved;
    }

    public int[] ChannelFrames(int bone, PropertyPath path)
    {
        if (Tracks.TryGetValue((bone, path), out var track)) return track.Frames ?? Frames;
        if (!Imported || path == PropertyPath.rotation && Keys.Values.Any(k => k[bone] != Quaternion.Identity) ||
            path == PropertyPath.translation && Translations.Values.Any(k => k[bone] != Vector3.Zero) ||
            path == PropertyPath.scale && Scales.Values.Any(k => k[bone] != Vector3.One)) return Frames;
        return [];
    }

    public static Vector4 Component(ModelPose pose, int bone, PropertyPath path) => path switch
    {
        PropertyPath.rotation => pose.Rotations[bone].AsVector4(),
        PropertyPath.translation => new(pose.Translations[bone], 0),
        _ => new(pose.Scales[bone], 0)
    };
}
