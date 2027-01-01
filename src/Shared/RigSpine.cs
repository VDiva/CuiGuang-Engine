using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Editor;

// Interchange data only. No dependency on an installed editor or third-party runtime.
// Format reference: https://esotericsoftware.com/spine-json-format
internal static partial class RigSpine
{
    const int Limit = 16 * 1024 * 1024;
    static InvalidDataException Bad(string reason) => new("Spine JSON · " + reason);
    static JsonElement Get(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var result) ? result : default;
    static bool Has(JsonElement obj, string name) => Get(obj, name).ValueKind != JsonValueKind.Undefined;
    static string Text(JsonElement obj, string name, string? fallback = null) =>
        Get(obj, name) is { ValueKind: JsonValueKind.String } field ? field.GetString()! :
        !Has(obj, name) && fallback != null ? fallback : throw Bad($"找不到有效的 {name}。");
    static float Value(JsonElement field)
    {
        if (field.ValueKind == JsonValueKind.Number && field.TryGetSingle(out var n) && float.IsFinite(n)) return n;
        throw Bad("需要有限数值。");
    }
    static float Number(JsonElement obj, string name, float fallback = 0) =>
        Has(obj, name) ? Value(Get(obj, name)) : fallback;
    static bool Flag(JsonElement obj, string name, bool fallback = false) => Get(obj, name).ValueKind switch
    {
        JsonValueKind.Undefined => fallback, JsonValueKind.True => true, JsonValueKind.False => false,
        _ => throw Bad($"{name} 应为布尔值。")
    };
    static IEnumerable<JsonElement> Items(JsonElement obj, string name, int limit)
    {
        var a = Get(obj, name);
        if (a.ValueKind == JsonValueKind.Undefined) return [];
        if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() > limit) throw Bad($"{name} 应为最多 {limit} 项的数组。");
        return a.EnumerateArray();
    }
    static IEnumerable<JsonProperty> Fields(JsonElement obj) => obj.ValueKind switch
    {
        JsonValueKind.Undefined => [],
        JsonValueKind.Object => obj.EnumerateObject(),
        _ => throw Bad("应为 JSON 对象。")
    };

    static string AssetPath(string root, string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw Bad("请选择项目 Assets 下的文件。");
        string assets = ProjectDatabase.Inside(root, Path.Combine(root, "Assets"));
        path = ProjectDatabase.Inside(assets, path);
        string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        if (!RuntimeAssets.IsRuntimePath(relative)) throw Bad("资源路径无效或位于编辑器专用目录。");
        foreach (var part in relative.Split('/'))
        {
            string device = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (ProjectDatabase.ValidName(part) != part || device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                device.Length == 4 && device[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(device[3]))
                throw Bad("资源名称无效。");
        }
        return path;
    }

    static string JsonPath(string root, string path)
    {
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw Bad("请选择 .json 骨架文件。");
        return AssetPath(root, path);
    }

    static (int Width, int Height) InspectPng(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 32 * 1024 * 1024) throw Bad("PNG 不能超过 32 MiB。");
        var frame = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
        if (frame.PixelWidth is < 1 or > 4096 || frame.PixelHeight is < 1 or > 4096)
            throw Bad("PNG 边长应在 1 至 4096 像素之间。");
        return (frame.PixelWidth, frame.PixelHeight);
    }

    static string ImagesRoot(string root, string path, string? images, JsonElement header)
    {
        if (images == null)
        {
            string directory = Get(header, "images").ValueKind == JsonValueKind.Null
                ? "" : Text(header, "images", "").Replace('\\', '/');
            if (directory.Contains(':') || Path.IsPathRooted(directory))
                throw Bad("请指定项目内的图片目录，或在 skeleton.images 使用相对路径。");
            images = Path.Combine(Path.GetDirectoryName(path)!, directory);
        }
        if (!Path.IsPathFullyQualified(images)) throw Bad("请指定项目内的图片目录。");
        string assets = Path.Combine(root, "Assets");
        images = ProjectDatabase.Inside(assets, images, true);
        return images.Equals(assets, StringComparison.OrdinalIgnoreCase) ? assets : AssetPath(root, images);
    }

    static string TexturePath(string root, string images, string region)
    {
        region = region.Replace('\\', '/');
        if (region.Length == 0 || region.Contains(':') || Path.IsPathRooted(region) || region.Split('/').Contains(".."))
            throw Bad("附件路径须为图片目录中的相对路径。");
        if (!region.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) region += ".png";
        string file = AssetPath(root, ProjectDatabase.Inside(images, Path.Combine(images, region)));
        if (!File.Exists(file)) throw Bad($"找不到 {region}，请提供解包后的 PNG 并检查 skeleton.images。");
        return file;
    }

    internal static Rig2D Import(string projectRoot, string jsonPath, out string[] warnings, string? imagesDirectory = null)
    {
        string root = Path.GetFullPath(projectRoot);
        string path = JsonPath(root, jsonPath);
        using var file = File.OpenRead(path);
        if (file.Length > Limit) throw Bad("文件不能超过 16 MiB。");
        using var json = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 48 });
        var data = json.RootElement;
        var header = Get(data, "skeleton");
        string images = ImagesRoot(root, path, imagesDirectory, header);
        string version = Text(header, "spine", "");
        var notes = new HashSet<string>();
        if (version.Length != 0 && !version.StartsWith("4.2.", StringComparison.Ordinal) &&
            !version.StartsWith("4.3.", StringComparison.Ordinal))
            notes.Add($"文件来自 Spine {version}，将按 4.2 / 4.3 兼容字段解析。");
        foreach (string key in new[] { "transform", "path", "physics", "events" })
            if (Has(data, key)) notes.Add($"未导入 {key} 约束或事件。");

        var rig = new Rig2D();
        foreach (var b in Items(data, "bones", 128))
        {
            var name = Text(b, "name");
            if (Number(b, "shearX") != 0 || Number(b, "shearY") != 0 ||
                Text(b, "inherit", Text(b, "transform", "normal")) != "normal")
                notes.Add("忽略了骨骼剪切或特殊继承模式。");
            if (Flag(b, "skin")) notes.Add("皮肤专用骨骼将始终启用。");
            float length = Number(b, "length");
            if (length < 0) throw Bad($"骨骼 {name} 的长度不能为负。");
            rig.Bones.Add(new()
            {
                Name = name, Parent = Text(b, "parent", ""), Length = Math.Max(1, length),
                X = Number(b, "x"), Y = Number(b, "y"), Rotation = Number(b, "rotation"),
                ScaleX = Number(b, "scaleX", 1), ScaleY = Number(b, "scaleY", 1)
            });
        }
        if (rig.Bones.Count == 0) throw Bad("缺少 bones 骨架数组。");
        // Spine 4.3 puts constraints of all types in a single, ordered array.
        if (Has(data, "ik") && Has(data, "constraints"))
            throw Bad("不能同时指定 4.2 的 ik 和 4.3 的 constraints。");
        var constraints = Has(data, "constraints") ? Items(data, "constraints", 512) :
            Items(data, "ik", 128).OrderBy(i => Number(i, "order"));
        foreach (var ik in constraints)
        {
            if (Has(data, "constraints") && Text(ik, "type") != "ik")
            { notes.Add("未导入 IK 以外的约束。"); continue; }
            if (Flag(ik, "stretch") || Flag(ik, "compress") || Flag(ik, "skin") || Number(ik, "softness") != 0)
                notes.Add("忽略了 IK 伸缩、柔度或皮肤开关。");
            rig.Ik.Add(new()
            {
                Name = Text(ik, "name"), Target = Text(ik, "target"),
                Bones = Items(ik, "bones", 2).Select(b => b.GetString() ?? throw Bad("缺少 IK 链骨骼名。")).ToArray(),
                Mix = Number(ik, "mix", 1), BendPositive = Flag(ik, "bendPositive", true)
            });
        }

        var skins = Items(data, "skins", 512).ToArray();
        var skin = skins.FirstOrDefault(s => Text(s, "name") == "default");
        if (skin.ValueKind == JsonValueKind.Undefined && skins.Length != 0) skin = skins[0];
        if (skins.Length > 1) notes.Add("多皮肤文件只导入默认皮肤，没有默认皮肤时取第一套。");
        var attachments = Get(skin, "attachments");
        var dimensions = new Dictionary<string, (int Width, int Height)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Items(data, "slots", 512))
        {
            string name = Text(s, "name"), bone = Text(s, "bone");
            if (rig.BoneIndex(bone) < 0) throw Bad($"插槽 {name} 引用了未知骨骼 {bone}。");
            if (Get(s, "attachment").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            { notes.Add("未导入绑定姿势下没有附件的插槽。"); continue; }
            string key = Text(s, "attachment");
            var choices = Get(attachments, name);
            if (Fields(choices).Skip(1).Any()) notes.Add("同一插槽只保留绑定姿势下的附件。");
            var item = Get(choices, key);
            if (item.ValueKind != JsonValueKind.Object) throw Bad($"插槽 {name} 缺少附件 {key}。");
            string type = Text(item, "type", "region");
            if (type is not ("region" or "mesh")) { notes.Add($"跳过了不支持的 {type} 附件。"); continue; }
            if (Has(s, "dark") || Text(s, "blend", "normal") != "normal" || Has(item, "sequence"))
                notes.Add("忽略了双色、特殊混合或序列帧设置。");
            string texture = TexturePath(root, images, Text(item, "path", Text(item, "name", key)));
            if (!dimensions.TryGetValue(texture, out var size)) dimensions[texture] = size = InspectPng(texture);
            var slot = new RigSlot2D
            {
                Name = name, Bone = bone, Shape = "image", Texture = Path.GetRelativePath(root, texture).Replace('\\', '/'),
                Color = Tint(s, item, notes), Width = Number(item, "width", size.Width), Height = Number(item, "height", size.Height)
            };
            if (type == "mesh")
                slot.Mesh = ReadMesh(item, bone, rig, notes);
            else
            {
                slot.X = Number(item, "x");
                slot.Y = Number(item, "y");
                slot.Rotation = Number(item, "rotation");
                float sx = Number(item, "scaleX", 1), sy = Number(item, "scaleY", 1);
                slot.Width *= Math.Abs(sx);
                slot.Height *= Math.Abs(sy);
                if (sx < 0 || sy < 0) slot.Mesh = MirroredQuad(slot, sx < 0, sy < 0);
            }
            rig.Slots.Add(slot);
        }
        ReadAnimations(rig, data, notes);
        if (rig.Clips.Count == 0) rig.Clips.Add(new() { Name = "静止" });
        rig.Validate();
        warnings = notes.ToArray();
        return rig;
    }

    static string Tint(JsonElement slot, JsonElement item, HashSet<string> notes)
    {
        byte[] Read(JsonElement obj)
        {
            string color = Text(obj, "color", "FFFFFFFF");
            if (color.Length is not (6 or 8) || !color.All(Uri.IsHexDigit)) throw Bad("颜色应使用 RGB 或 RGBA 十六进制。");
            var rgba = Convert.FromHexString(color);
            if (rgba.Length == 4 && rgba[3] != 255) notes.Add("未保留插槽或附件的独立透明度，PNG 本身的透明度保留。");
            return rgba;
        }
        var a = Read(slot);
        var b = Read(item);
        return "#" + string.Concat(Enumerable.Range(0, 3).Select(i => ((a[i] * b[i] + 127) / 255).ToString("X2")));
    }

    static RigMesh2D MirroredQuad(RigSlot2D slot, bool flipX, bool flipY)
    {
        var mesh = new RigMesh2D { Triangles = [0, 1, 2, 0, 2, 3] };
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(slot.Rotation));
        foreach (var (u, v) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
        {
            float x = (u - .5f) * slot.Width * (flipX ? -1 : 1), y = (.5f - v) * slot.Height * (flipY ? -1 : 1);
            mesh.Vertices.Add(new() { U = u, V = v, Weights =
                [new() { Bone = slot.Bone, Weight = 1, X = slot.X + x * cos - y * sin, Y = slot.Y + x * sin + y * cos }] });
        }
        return mesh;
    }

    static RigMesh2D ReadMesh(JsonElement data, string bone, Rig2D rig, HashSet<string> notes)
    {
        var uv = Items(data, "uvs", 8192).Select(Value).ToArray();
        var vertices = Items(data, "vertices", 4096 * 129).Select(Value).ToArray();
        var mesh = new RigMesh2D { Triangles = Items(data, "triangles", 24576).Select(t => t.GetInt32()).ToArray() };
        if (uv.Length < 6 || uv.Length % 2 != 0 || vertices.Length < uv.Length) throw Bad("网格 UV 与顶点数据不匹配。");
        int at = 0;
        float Next() => at < vertices.Length ? vertices[at++] : throw Bad("加权网格的顶点数据不完整。");
        int Index()
        {
            float n = Next();
            if (n != MathF.Truncate(n) || n is < 0 or > 128) throw Bad("网格骨骼编号或权重数量无效。");
            return (int)n;
        }
        for (int i = 0; i < uv.Length; i += 2)
        {
            var v = new RigVertex2D { U = uv[i], V = uv[i + 1] };
            if (vertices.Length == uv.Length)
                v.Weights.Add(new() { Bone = bone, X = Next(), Y = Next(), Weight = 1 });
            else
            {
                int count = Index();
                for (int j = 0; j < count; j++)
                {
                    int b = Index();
                    if (b >= rig.Bones.Count) throw Bad("加权网格引用了不存在的骨骼。");
                    float x = Next(), y = Next(), weight = Next();
                    if (weight is < 0 or > 1) throw Bad("权重超出 0 至 1 的范围。");
                    if (weight > 0) v.Weights.Add(new() { Bone = rig.Bones[b].Name, X = x, Y = y, Weight = weight });
                }
                if (v.Weights.Count > 8)
                {
                    v.Weights = v.Weights.OrderByDescending(w => w.Weight).Take(8).ToList();
                    notes.Add("每个顶点只保留贡献最大的 8 根骨骼，并重新归一化。");
                }
                float total = v.Weights.Sum(w => w.Weight);
                if (total <= 0) throw Bad("加权网格包含零权重顶点。");
                foreach (var weight in v.Weights) weight.Weight /= total;
            }
            mesh.Vertices.Add(v);
        }
        if (at != vertices.Length) throw Bad("网格顶点存在多余数据。");
        return mesh;
    }
}
