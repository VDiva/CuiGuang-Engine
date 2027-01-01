using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

public sealed class RigBone2D
{
    public string Name { get; set; } = "";
    public string Parent { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Rotation { get; set; }
    public float Length { get; set; } = 40;
    public float ScaleX { get; set; } = 1;
    public float ScaleY { get; set; } = 1;
}

public sealed class RigSlot2D
{
    public string Name { get; set; } = "";
    public string Bone { get; set; } = "";
    public string Shape { get; set; } = "rect";
    public string Texture { get; set; } = "";
    public string Color { get; set; } = "#FFFFFF";
    public float X { get; set; }
    public float Y { get; set; }
    public float Rotation { get; set; }
    public float Width { get; set; } = 32;
    public float Height { get; set; } = 32;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RigMesh2D? Mesh { get; set; }

    // Maps a unit quad centred at the origin to character space (pixels, Y up).
    public Matrix3x2 World(Rig2D rig, Matrix3x2[] pose) =>
        Matrix3x2.CreateScale(Width, Height) * Matrix3x2.CreateRotation(float.DegreesToRadians(Rotation))
        * Matrix3x2.CreateTranslation(X, Y) * pose[rig.BoneIndex(Bone)];
}

public sealed class RigKey2D
{
    public string Bone { get; set; } = "";
    public float Time { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Rotation { get; set; }
    public float ScaleX { get; set; } = 1;
    public float ScaleY { get; set; } = 1;
    public string Curve { get; set; } = "linear";
}

public sealed class RigClip2D
{
    public string Name { get; set; } = "";
    public float Duration { get; set; } = 1;
    public bool Loop { get; set; } = true;
    public List<RigKey2D> Keys { get; set; } = [];

    // Keys may arrive in any order. A missing track leaves the bind pose intact.
    public RigKey2D Sample(string bone, float time)
    {
        RigKey2D? left = null, right = null, first = null, last = null;
        foreach (var key in Keys)
        {
            if (key.Bone != bone) continue;
            if (first == null || key.Time < first.Time) first = key;
            if (last == null || key.Time > last.Time) last = key;
            if (key.Time <= time && (left == null || key.Time > left.Time)) left = key;
            if (key.Time >= time && (right == null || key.Time < right.Time)) right = key;
        }
        var result = new RigKey2D { Bone = bone, Time = time };
        if (first == null) return result;
        float start = left?.Time ?? (Loop ? last!.Time - Duration : first.Time);
        float end = right?.Time ?? (Loop ? first.Time + Duration : last!.Time);
        left ??= Loop ? last! : first;
        right ??= Loop ? first : last!;
        float t = end > start ? (time - start) / (end - start) : 0;
        t = left.Curve switch { "step" => 0, "smooth" => t * t * (3 - 2 * t), _ => t };
        result.X = float.Lerp(left.X, right.X, t);
        result.Y = float.Lerp(left.Y, right.Y, t);
        // Preserve authored turns, including a full spin from 0 to 360.
        result.Rotation = float.Lerp(left.Rotation, right.Rotation, t);
        result.ScaleX = float.Lerp(left.ScaleX, right.ScaleX, t);
        result.ScaleY = float.Lerp(left.ScaleY, right.ScaleY, t);
        result.Curve = left.Curve;
        return result;
    }
}

/// <summary>Native cutout animation. Bones are parent-first, slots are back-to-front.</summary>
public sealed partial class Rig2D
{
    public int Version { get; set; } = 1;
    public List<RigBone2D> Bones { get; set; } = [];
    public List<RigSlot2D> Slots { get; set; } = [];
    public List<RigClip2D> Clips { get; set; } = [];
    public List<RigIk2D> Ik { get; set; } = [];
    [JsonIgnore] public string Revision { get; private set; } = "";

    public static Rig2D Blank() => new()
    {
        Bones = [new() { Name = "root", Rotation = 90, Length = 80 }],
        Clips = [new() { Name = "待机" }]
    };

    public int BoneIndex(string name)
    {
        for (int i = 0; i < Bones.Count; i++) if (Bones[i].Name == name) return i;
        return -1;
    }

    public Matrix3x2[] Pose(RigClip2D? clip, float time) => Pose(clip, time, null);

    internal Matrix3x2[] Pose(RigClip2D? clip, float time, IReadOnlyDictionary<string, Vector2>? targets)
    {
        if (clip != null)
            time = clip.Loop && time > clip.Duration ? time % clip.Duration : Math.Clamp(time, 0, clip.Duration);
        var result = new Matrix3x2[Bones.Count];
        var locals = clip != null && Ik.Count > 0 ? new Matrix3x2[Bones.Count] : null;
        for (int i = 0; i < Bones.Count; i++)
        {
            var bone = Bones[i];
            var delta = clip?.Sample(bone.Name, time);
            var local = Matrix3x2.CreateScale(bone.ScaleX * (delta?.ScaleX ?? 1), bone.ScaleY * (delta?.ScaleY ?? 1))
                * Matrix3x2.CreateRotation(float.DegreesToRadians(bone.Rotation + (delta?.Rotation ?? 0)))
                * Matrix3x2.CreateTranslation(bone.X + (delta?.X ?? 0), bone.Y + (delta?.Y ?? 0));
            if (locals != null) locals[i] = local;
            result[i] = bone.Parent.Length == 0 ? local : local * result[BoneIndex(bone.Parent)];
            if (targets != null && targets.TryGetValue(bone.Name, out var target)) result[i].Translation = target;
        }
        if (locals != null) SolveIk(locals, result, targets);
        return result;
    }

    public void Validate()
    {
        static bool Name(string? s) => s is { Length: > 0 and <= 64 } && s.Trim() == s && !s.Any(char.IsControl);
        static bool Position(float x, float y, float rotation) =>
            Math.Abs(x) <= 32768 && Math.Abs(y) <= 32768 && Math.Abs(rotation) <= 36000;
        static bool Size(float v) => v is >= 1 and <= 8192;
        if (Version != 1 || Bones is not { Count: >= 1 and <= 128 } ||
            Slots is not { Count: <= 512 } || Clips is not { Count: >= 1 and <= 64 })
            throw new InvalidDataException("2D 骨骼资源需要版本 1、1 至 128 根骨骼、最多 512 个附件、1 至 64 个动作。");
        var names = new HashSet<string>();
        foreach (var bone in Bones)
        {
            if (bone == null || !Name(bone.Name) || bone.Parent != "" && !names.Contains(bone.Parent) ||
                !names.Add(bone.Name) || !Size(bone.Length) || !Position(bone.X, bone.Y, bone.Rotation) ||
                Math.Abs(bone.ScaleX) is not (>= .001f and <= 100) || Math.Abs(bone.ScaleY) is not (>= .001f and <= 100))
                throw new InvalidDataException($"骨骼「{bone?.Name}」无效。名称需唯一，父骨必须在前，长度为 1 至 8192。");
        }
        ValidateIk(names);
        var slots = new HashSet<string>();
        int vertices = 0;
        foreach (var slot in Slots)
        {
            if (slot == null || !Name(slot.Name) || !slots.Add(slot.Name) || !names.Contains(slot.Bone) ||
                slot.Shape is not ("rect" or "ellipse" or "triangle" or "image") ||
                !Position(slot.X, slot.Y, slot.Rotation) || !Size(slot.Width) || !Size(slot.Height) ||
                slot.Color is not { Length: 7 } || slot.Color[0] != '#' || !slot.Color.Skip(1).All(Uri.IsHexDigit))
                throw new InvalidDataException($"附件「{slot?.Name}」无效。请检查名称、骨骼、尺寸及 #RRGGBB 颜色。");
            if (slot.Shape != "image" ? slot.Texture != "" :
                slot.Texture is not { Length: <= 1024 } || !RuntimeAssets.IsRuntimePath(slot.Texture) ||
                !slot.Texture.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"附件「{slot.Name}」仅图片类型可引用项目内 PNG，请使用 Assets/ 开头的路径。");
            slot.Mesh?.Validate(this);
            if ((vertices += slot.Mesh?.Vertices.Count ?? 0) > 32768)
                throw new InvalidDataException("每个角色最多 32768 个网格顶点。");
        }
        var clips = new HashSet<string>();
        foreach (var clip in Clips)
        {
            if (clip == null || !Name(clip.Name) || !clips.Add(clip.Name) || clip.Duration is not (>= .05f and <= 300)
                || clip.Keys is not { Count: <= 4096 })
                throw new InvalidDataException($"动作「{clip?.Name}」无效。名称需唯一，时长 0.05 至 300 秒，最多 4096 个关键帧。");
            var times = new HashSet<(string, float)>();
            var scales = new Dictionary<string, float>();
            foreach (var key in clip.Keys)
            {
                if (key == null || !names.Contains(key.Bone) || !(key.Time >= 0 && key.Time <= clip.Duration)
                    || !times.Add((key.Bone, key.Time)) || !Position(key.X, key.Y, key.Rotation)
                    || key.ScaleX is not (>= -100 and <= 100) || key.ScaleY is not (>= -100 and <= 100)
                    || key.Curve is not ("linear" or "smooth" or "step"))
                    throw new InvalidDataException($"动作「{clip.Name}」的关键帧无效。请检查骨骼、时间、曲线和缩放，同一骨骼同一时刻只能有一帧。");
                scales[key.Bone] = Math.Max(scales.GetValueOrDefault(key.Bone, 1), Math.Max(Math.Abs(key.ScaleX), Math.Abs(key.ScaleY)));
            }
            // Bound the accumulated transform even when many nested bones animate together.
            foreach (var bone in Bones)
            {
                float scale = scales.GetValueOrDefault(bone.Parent, 1) * scales.GetValueOrDefault(bone.Name, 1)
                    * Math.Max(Math.Abs(bone.ScaleX), Math.Abs(bone.ScaleY));
                if (scale > 10000) throw new InvalidDataException("骨骼层级的累计缩放过大。");
                scales[bone.Name] = scale;
            }
        }
        if (Pose(null, 0).Any(m => !(Math.Abs(m.GetDeterminant()) >= 1e-12f)))
            throw new InvalidDataException("骨骼绑定姿势不可逆，请检查累计缩放。");
    }

    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };
    const int MaxBytes = 16 * 1024 * 1024;
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static Rig2D Read(Stream input)
    {
        if (input.Length - input.Position > MaxBytes) throw new InvalidDataException("2D 骨骼资源不能超过 16 MiB。");
        byte[] bytes = new byte[checked((int)(input.Length - input.Position))];
        input.ReadExactly(bytes);
        var rig = JsonSerializer.Deserialize<Rig2D>(bytes, Json) ?? throw new InvalidDataException("2D 骨骼资源为空。");
        rig.Validate();
        rig.Revision = Hash(bytes);
        return rig;
    }

    public static Rig2D Load(string path)
    {
        using var input = GameFiles.OpenRead(path);
        return Read(input);
    }

    public void Save(string path, bool overwrite = true, string? expectedRevision = null)
    {
        Validate();
        path = Path.GetFullPath(path);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("2D 骨骼资源不能超过 16 MiB。");
        // Serialize the compare-and-replace across Studio windows and MCP sessions.
        using var gate = new Mutex(false, "CuiGuang.Rig2D." + Hash(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        try
        {
            if (!gate.WaitOne(3000)) throw new IOException("2D 骨骼资源正在保存，请稍后重试。");
        }
        catch (AbandonedMutexException) { /* The previous holder exited. We own the mutex. */ }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (expectedRevision != null && (!File.Exists(path) || Load(path).Revision != expectedRevision))
                throw new IOException("2D 骨骼资源已在其他窗口或 MCP 中修改，请重新读取或另存为副本。");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) stream.Write(bytes);
            File.Move(temp, path, overwrite);
            Revision = Hash(bytes);
        }
        finally
        {
            gate.ReleaseMutex();
            File.Delete(temp);
        }
    }
}
