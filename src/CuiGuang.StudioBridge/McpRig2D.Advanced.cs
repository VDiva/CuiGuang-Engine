using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal void RefreshMcpRigAssets() => ResourceDatabase().Refresh();
}

static partial class Program
{
    sealed partial class Viewport
    {
        static RigSlot2D RigSlot(Rig2D rig, McpInput input)
        {
            string name = input.Text("slot", 64);
            return rig.Slots.Find(s => s.Name == name)
                ?? throw new InvalidDataException("找不到指定附件，请用 rig2d_get 确认名称。");
        }

        static string[] RigBoneNames(Rig2D rig, McpInput input)
        {
            var names = RigField<string[]>(input, "bones");
            if (names.Length is < 1 or > 128 || names.Any(n => rig.BoneIndex(n) < 0) ||
                names.Distinct().Count() != names.Length)
                throw new InvalidDataException("请提供 1 至 128 根已有且不重复的骨骼名称。");
            return names;
        }

        static string[] BindRig(Rig2D rig, McpInput input)
        {
            input.Only("path", "ifVersion", "slot", "bones", "prefix", "count", "axis",
                "columns", "rows", "influences", "falloff", "rebuild");
            var slot = RigSlot(rig, input);
            string[] generated = [];
            if (input.Has("prefix"))
            {
                if (input.Has("bones")) throw new InvalidDataException("自动建骨时请省略 bones。");
                string axis = input.Has("axis") ? input.Text("axis") : "auto";
                if (axis == "humanoid" && input.Has("count"))
                    throw new InvalidDataException("正面人形使用固定骨骼数，请省略 count。");
                generated = rig.AutoRig(slot, input.Text("prefix", 40), input.Has("count") ? input.Number("count") : 3, axis);
            }
            else if (input.Has("axis") || input.Has("count"))
                throw new InvalidDataException("自动建骨时请指定 prefix。");
            if (input.Flag("rebuild", false)) slot.Mesh = null;
            else if (slot.Mesh != null && (input.Has("columns") || input.Has("rows")))
                throw new InvalidDataException("重设网格分段会丢弃已有几何，请指定 rebuild=true。");
            rig.AutoBind(slot, input.Has("bones") ? RigBoneNames(rig, input) : generated,
                input.Has("columns") ? input.Number("columns") : 8, input.Has("rows") ? input.Number("rows") : 6,
                input.Has("influences") ? input.Number("influences") : 4, input.Float("falloff", 2, .1f, 8));
            return generated;
        }

        static object ReadRigWeights(Rig2D rig, McpInput input)
        {
            input.Only("path", "slot", "offset", "limit", "setup", "clip", "time");
            var slot = RigSlot(rig, input);
            var mesh = slot.Mesh ?? throw new InvalidDataException("请先通过 rig2d_bind 创建蒙皮网格。");
            int offset = input.Has("offset") ? input.Number("offset") : 0;
            int limit = input.Has("limit") ? input.Number("limit") : 50;
            if (offset < 0 || limit is < 1 or > 200)
                throw new InvalidDataException("offset 必须非负，limit 必须为 1 至 200。");
            var (clip, time) = RigSampleTime(rig, input, defaultSetup: true);
            var bind = mesh.Deform(rig, rig.Pose(null, 0));
            var pose = clip == null ? bind : mesh.Deform(rig, rig.Pose(clip, time));
            var vertices = mesh.Vertices.Skip(offset).Take(limit).Select((v, i) =>
            {
                int index = offset + i;
                return new
                {
                    index, u = v.U, v = v.V,
                    x = bind[index].X, y = bind[index].Y, posedX = pose[index].X, posedY = pose[index].Y,
                    weights = v.Weights.Select(w => new { bone = w.Bone, weight = w.Weight })
                };
            });
            return new { version = rig.Revision, slot = slot.Name, clip = clip?.Name, time, offset, total = bind.Length, vertices };
        }

        static int[] PaintRig(Rig2D rig, McpInput input)
        {
            input.Only("path", "ifVersion", "slot", "strokes");
            var slot = RigSlot(rig, input);
            if (!input.Data.TryGetProperty("strokes", out var strokes) || strokes.ValueKind != JsonValueKind.Array
                || strokes.GetArrayLength() is < 1 or > 64)
                throw new InvalidDataException("请提供 1 至 64 笔 strokes。");
            var counts = new List<int>();
            foreach (var item in strokes.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("每一笔都应为对象。");
                var stroke = new McpInput(item);
                stroke.Only("bone", "x", "y", "radius", "strength");
                if (!stroke.Has("x") || !stroke.Has("y") || !stroke.Has("radius") || !stroke.Has("strength"))
                    throw new InvalidDataException("每一笔均需指定 bone、x、y、radius 和 strength。");
                counts.Add(rig.PaintWeights(slot, stroke.Text("bone", 64),
                    stroke.Float("x", 0, -1e7f, 1e7f), stroke.Float("y", 0, -1e7f, 1e7f),
                    stroke.Float("radius", 0, .01f, 32768), stroke.Float("strength", 0, -1, 1)));
            }
            return counts.ToArray();
        }

        static void EditRigIk(Rig2D rig, McpInput input)
        {
            string action = input.Text("action");
            if (action == "add")
            {
                if (input.Has("constraint"))
                {
                    input.Only("path", "ifVersion", "action", "constraint");
                    rig.Ik.Add(RigField<RigIk2D>(input, "constraint"));
                    return;
                }
                input.Only("path", "ifVersion", "action", "tip", "length", "bendPositive", "mix");
                var created = rig.AddIk(input.Text("tip", 64), input.Has("length") ? input.Number("length") : 2,
                    input.Flag("bendPositive", true));
                created.Mix = input.Float("mix", 1, 0, 1);
                return;
            }
            string name = input.Text("name", 64);
            var ik = rig.Ik.Find(c => c.Name == name) ?? throw new InvalidDataException("找不到指定 IK 约束。");
            if (action == "remove")
            {
                input.Only("path", "ifVersion", "action", "name");
                rig.Ik.Remove(ik); // The target may have other users or authored animation.
                return;
            }
            input.Only("path", "ifVersion", "action", "name", "target", "mix", "bendPositive");
            if (action != "edit" || !(input.Has("mix") || input.Has("bendPositive") || input.Has("target")))
                throw new InvalidDataException("修改 IK 时请指定 action=edit 并提供 target、mix 或 bendPositive。");
            if (input.Has("target")) ik.Target = input.Text("target", 64);
            ik.Mix = input.Float("mix", ik.Mix, 0, 1);
            ik.BendPositive = input.Flag("bendPositive", ik.BendPositive);
        }

        static void AnimateRig(Rig2D rig, McpInput input)
        {
            string name = input.Text("name", 64);
            if (input.Has("preset"))
            {
                input.Only("path", "ifVersion", "name", "preset", "bones", "duration", "amplitude");
                rig.GenerateMotion(RigBoneNames(rig, input), name, input.Text("preset"),
                    input.Float("duration", 1, .05f, 300), input.Float("amplitude", 20, -3600, 3600));
                return;
            }
            input.Only("path", "ifVersion", "name", "duration", "loop", "keys");
            var keys = RigField<List<RigKey2D>>(input, "keys");
            var changed = new HashSet<(string, float)>();
            if (keys.Count is < 1 or > 4096 || keys.Any(k => k == null || !changed.Add((k.Bone, k.Time))))
                throw new InvalidDataException("请提供 1 至 4096 个关键帧，同一骨骼同一时刻只能有一帧。");
            var clip = rig.Clips.Find(c => c.Name == name);
            if (clip == null) rig.Clips.Add(clip = new RigClip2D { Name = name });
            clip.Duration = input.Float("duration", clip.Duration, .05f, 300);
            clip.Loop = input.Flag("loop", clip.Loop);
            clip.Keys.RemoveAll(k => changed.Contains((k.Bone, k.Time)));
            clip.Keys.AddRange(keys);
        }

        string SpinePath(McpInput input)
        {
            string path = McpProjectPath(doc.ProjectRoot, input.Text("spine", 1024));
            if (Path.GetExtension(path).ToLowerInvariant() is not (".json" or ".spine"))
                throw new InvalidDataException("请选择 Assets 内的 Spine JSON 或 .spine 工程。");
            return path;
        }

        Rig2D ImportSpine(McpInput input, out string[] warnings)
        {
            input.Only("path", "spine", "images");
            string root = doc.ProjectRoot, source = SpinePath(input);
            if (!File.Exists(source)) throw new FileNotFoundException("找不到指定 Spine 文件。");
            string? images = null;
            if (input.Has("images"))
            {
                string relative = input.Text("images", 1024);
                images = relative.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                    ? ProjectDatabase.Inside(root, Path.Combine(root, "Assets")) : McpProjectPath(root, relative);
                if (!Directory.Exists(images)) throw new DirectoryNotFoundException("找不到指定贴图目录。");
            }
            string[] notes = [];
            var rig = RigSta(() => source.EndsWith(".spine", StringComparison.OrdinalIgnoreCase)
                ? RigSpineProject.Import(root, source, out notes, images)
                : RigSpine.Import(root, source, out notes, images));
            warnings = notes;
            return rig;
        }

        object ExportSpine(Rig2D rig, McpInput input)
        {
            string root = doc.ProjectRoot, target = SpinePath(input);
            bool native = target.EndsWith(".spine", StringComparison.OrdinalIgnoreCase);
            if (native) input.Only("path", "ifVersion", "spine");
            else input.Only("path", "ifVersion", "spine", "spine43");
            CheckNewRigAsset(target);
            string json = native ? Path.ChangeExtension(target, ".json") : target;
            if (native) CheckNewRigAsset(json);
            CheckNewRigAsset(Path.ChangeExtension(target, ".images"));
            CheckRigTextures(rig);
            bool spine43 = input.Flag("spine43", false);
            try
            {
                string[] warnings = RigSta(() => native
                    ? RigSpineProject.Export(rig, root, target)
                    : RigSpine.Export(rig, root, target, spine43));
                return new { version = rig.Revision, spine = Path.GetRelativePath(root, target).Replace('\\', '/'), warnings };
            }
            finally
            {
                // The native converter may retain valid JSON and PNGs on failure.
                if (File.Exists(json))
                {
                    doc.RefreshMcpRigAssets();
                    Reply(new { kind = "modelSaved", projectRoot = root });
                }
            }
        }
    }
}
