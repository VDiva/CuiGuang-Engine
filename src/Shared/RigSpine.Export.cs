using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal static partial class RigSpine
{
    static readonly JsonSerializerOptions Output = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static string[] Export(Rig2D rig, string projectRoot, string jsonPath, bool spine43 = false)
    {
        rig.Validate();
        string root = Path.GetFullPath(projectRoot);
        string file = JsonPath(root, jsonPath);
        string folder = Path.GetDirectoryName(file)!;
        string images = AssetPath(root, Path.ChangeExtension(file, ".images"));
        foreach (string target in new[] { file, images })
            if (Path.Exists(target) || Path.Exists(target + ".meta"))
                throw Bad($"导出不会覆盖已有文件，请换一个名称。占用路径为 {target}。");

        var notes = new HashSet<string>();
        var bones = new List<object>();
        string? common = null;
        if (rig.Bones.Count(b => b.Parent.Length == 0) > 1)
        {
            if (rig.Bones.Count == 128) throw Bad("多根骨架需要预留一个公共根骨的位置。");
            common = "root";
            for (int i = 2; rig.BoneIndex(common) >= 0; i++) common = "root" + i;
            bones.Add(new { name = common });
            notes.Add($"已为多根骨架添加公共根骨 {common}。");
        }
        var indices = new Dictionary<string, int>();
        foreach (var b in rig.Bones)
        {
            indices.Add(b.Name, bones.Count);
            bones.Add(new
            {
                name = b.Name, parent = b.Parent.Length == 0 ? common : b.Parent, length = b.Length,
                x = b.X, y = b.Y, rotation = b.Rotation, scaleX = b.ScaleX, scaleY = b.ScaleY
            });
        }

        // Prepare everything off to the side. Directory.Move and File.Move refuse
        // an existing destination even if another export wins the race.
        Directory.CreateDirectory(folder);
        string stage = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        string temp = stage + ".json.tmp";
        string current = stage;
        var textures = new Dictionary<string, (string Name, int W, int H)>(StringComparer.OrdinalIgnoreCase);
        var created = new List<string>();
        Directory.CreateDirectory(stage);
        try
        {
            var attachments = new Dictionary<string, object>();
            var slots = new List<object>();
            foreach (var slot in rig.Slots)
            {
                string source = slot.Shape == "image" ? AssetPath(root, Path.Combine(root, slot.Texture)) :
                    slot.Mesh == null ? slot.Shape : "rect";
                if (!textures.TryGetValue(source, out var image))
                {
                    string name = $"tex{textures.Count + 1:D4}";
                    string output = Path.Combine(stage, name + ".png");
                    created.Add(name + ".png");
                    if (slot.Shape == "image")
                    {
                        var size = InspectPng(source);
                        image = (name, size.Width, size.Height);
                        File.Copy(source, output);
                    }
                    else
                    {
                        int pixels = source == "rect" ? 32 : 256;
                        image = (name, pixels, pixels);
                        WriteShape(output, source, pixels);
                        notes.Add("基础图形已转换为带插槽颜色的白色 PNG。");
                    }
                    textures.Add(source, image);
                }
                slots.Add(new { name = slot.Name, bone = slot.Bone, color = slot.Color[1..] + "FF", attachment = image.Name });
                object attachment = slot.Mesh is { } mesh
                    ? MeshData(mesh, slot.Bone, indices, image)
                    : new
                    {
                        type = "region", path = image.Name, x = slot.X, y = slot.Y, rotation = slot.Rotation,
                        width = image.W, height = image.H, scaleX = slot.Width / image.W, scaleY = slot.Height / image.H
                    };
                attachments.Add(slot.Name, new Dictionary<string, object> { [image.Name] = attachment });
            }

            var data = new Dictionary<string, object>
            {
                ["skeleton"] = new { spine = spine43 ? "4.3.26" : "4.2.40", images = "./" + Path.GetFileName(images) + "/" },
                ["bones"] = bones, ["slots"] = slots, ["skins"] = new[] { new { name = "default", attachments } },
                ["animations"] = rig.Clips.ToDictionary(c => c.Name, c => AnimationData(c, rig.Bones[0].Name))
            };
            if (rig.Ik.Count > 0)
                data[spine43 ? "constraints" : "ik"] = rig.Ik.Select((ik, index) => new
                {
                    type = spine43 ? "ik" : null, name = ik.Name, order = spine43 ? (int?)null : index,
                    bones = ik.Bones, target = ik.Target, mix = ik.Mix, bendPositive = ik.BendPositive
                });
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, data, Output);
                if (output.Length > Limit) throw Bad("导出文件超出 16 MiB，请减少网格或动画数量。");
            }
            Directory.Move(stage, images);
            current = images;
            File.Move(temp, file);
        }
        catch
        {
            // Never recursively remove files that another process may have added.
            File.Delete(temp);
            foreach (string generated in created)
                File.Delete(ProjectDatabase.Inside(current, Path.Combine(current, generated)));
            if (!Directory.EnumerateFileSystemEntries(current).Any()) Directory.Delete(current);
            throw;
        }
        if (rig.Clips.Exists(c => !c.Loop)) notes.Add("Spine 的循环由播放器控制，单次播放需要在播放器中设置。");
        return notes.ToArray();
    }

    // Only the PNG encoder is needed. Avoid WPF UI/dispatcher objects so this also works on MCP worker threads.
    static void WriteShape(string output, string shape, int pixels)
    {
        byte[] bgra = new byte[pixels * pixels * 4];
        Array.Fill(bgra, (byte)255);
        if (shape != "rect")
            for (int y = 0; y < pixels; y++)
                for (int x = 0; x < pixels; x++)
                {
                    float dx = Math.Abs(x + .5f - pixels * .5f), dy = y + .5f - pixels * .5f;
                    float edge = shape == "triangle" ? (y + .5f) * .5f - dx : pixels * .5f - MathF.Sqrt(dx * dx + dy * dy);
                    bgra[(y * pixels + x) * 4 + 3] = (byte)(Math.Clamp(edge + .5f, 0, 1) * 255);
                }
        var bitmap = BitmapSource.Create(pixels, pixels, 96, 96, PixelFormats.Bgra32, null, bgra, pixels * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        encoder.Save(stream);
    }

    // Spine stores boundary vertices first. Walk edges shared by exactly one
    // triangle, then remap triangle indices without disturbing interior UVs.
    static object MeshData(RigMesh2D mesh, string bone, Dictionary<string, int> indices, (string Name, int W, int H) image)
    {
        var counts = new Dictionary<(int A, int B), int>();
        var triangles = mesh.Triangles;
        var vertices = mesh.Vertices;
        for (int t = 0; t < triangles.Length; t += 3)
            for (int e = 0; e < 3; e++)
            {
                int a = triangles[t + e], b = triangles[t + (e + 1) % 3];
                var edge = a < b ? (a, b) : (b, a);
                counts[edge] = counts.GetValueOrDefault(edge) + 1;
            }

        var neighbors = new Dictionary<int, List<int>>();
        void Connect(int a, int b)
        {
            if (!neighbors.TryGetValue(a, out var list)) neighbors[a] = list = [];
            list.Add(b);
        }
        foreach (var ((a, b), count) in counts)
        {
            if (count > 2) throw Bad("网格存在三个或更多三角形共享一条边。");
            if (count == 1) { Connect(a, b); Connect(b, a); }
        }
        int hull = neighbors.Count;
        if (hull < 3 || neighbors.Values.Any(v => v.Count != 2)) throw Bad("Spine 网格需要闭合的外轮廓。");
        var order = new List<int>(vertices.Count);
        int start = neighbors.Keys.Min(), prev = -1, current = start;
        double area = 0;
        do
        {
            order.Add(current);
            var pair = neighbors[current];
            int next = pair[0] != prev ? pair[0] : pair[1];
            var a = vertices[current];
            var b = vertices[next];
            area += a.U * b.V - a.V * b.U;
            prev = current;
            current = next;
        } while (current != start);
        if (order.Count != hull || area == 0) throw Bad("Spine 网格需要单一、无孔且 UV 面积不为零的轮廓。");
        if (area < 0) order.Reverse(1, hull - 1);
        order.AddRange(Enumerable.Range(0, vertices.Count).Where(i => !neighbors.ContainsKey(i)));
        int[] remap = new int[vertices.Count];
        bool weighted = vertices.Any(v => v.Weights.Count != 1 || v.Weights[0].Bone != bone);
        var points = new List<float>();
        var uvs = new List<float>();
        for (int i = 0; i < order.Count; i++)
        {
            int original = order[i];
            remap[original] = i;
            var vertex = vertices[original];
            uvs.Add(vertex.U);
            uvs.Add(vertex.V);
            if (weighted) points.Add(vertex.Weights.Count);
            // The official editor requires a consistent ordering of influences
            // across vertices, even when the dominant bone changes.
            foreach (var w in vertex.Weights.OrderBy(w => indices[w.Bone]))
            {
                if (weighted) points.Add(indices[w.Bone]);
                points.Add(w.X);
                points.Add(w.Y);
                if (weighted) points.Add(w.Weight);
            }
        }
        return new
        {
            type = "mesh", path = image.Name, uvs, triangles = triangles.Select(i => remap[i]), vertices = points, hull,
            edges = counts.Keys.SelectMany(p => new[] { remap[p.A] * 2, remap[p.B] * 2 }),
            width = image.W, height = image.H
        };
    }
}
