using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal void SaveMcpRig(string file, Rig2D rig, string? expectedRevision)
    {
        var db = ResourceDatabase();
        if (expectedRevision != null && ResourceFiles.ReadId(file) is { } id &&
            db.Find(id) is { } owner && owner != db.At(file))
            throw new InvalidDataException("资源标识冲突，请检查 .meta 文件。");
        rig.Save(file, overwrite: expectedRevision != null, expectedRevision: expectedRevision);
        if (db.RefreshFile(file) is not { IsFolder: false })
            throw new IOException("骨骼资源已写入，但未建立索引。请检查资源目录。");
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        // A pipe client may bypass the MCP schema. Do not turn an omitted time
        // into a key at zero or silently replace an animation with an empty one.
        static readonly JsonSerializerOptions RigInput = new(Rig2D.Json)
        {
            RespectNullableAnnotations = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers =
                {
                    type =>
                    {
                        foreach (var property in type.Properties)
                            if (property.Name is "bones" or "slots" or "clips" or "name" or "bone" or "duration" or "keys" or "time"
                                or "vertices" or "triangles" or "weights" or "u" or "v" or "weight" or "target"
                                || type.Type == typeof(RigWeight2D) && property.Name is "x" or "y")
                                property.IsRequired = true;
                    }
                }
            }
        };

        static T RigField<T>(McpInput input, string field) where T : class
        {
            if (!input.Has(field)) throw new InvalidDataException($"请提供参数 {field}。");
            try
            {
                return input.Data.GetProperty(field).Deserialize<T>(RigInput)
                    ?? throw new InvalidDataException($"参数 {field} 不能为空。");
            }
            catch (JsonException e) { throw new InvalidDataException($"参数 {field} 格式无效。{e.Message}", e); }
        }

        static void EditRig(Rig2D rig, McpInput input)
        {
            input.Only("path", "ifVersion", "bones", "slots", "ik", "clips", "clip", "keepMeshPose");
            if (!input.Has("bones") && !input.Has("slots") && !input.Has("ik") && !input.Has("clips") && !input.Has("clip"))
                throw new InvalidDataException("请提供 bones、slots、ik、clips 或 clip。");
            if (input.Has("clip") && input.Has("clips"))
                throw new InvalidDataException("只能指定单个 clip 或全部 clips。");
            if (input.Has("keepMeshPose") && (!input.Has("bones") || input.Has("slots")))
                throw new InvalidDataException("使用 keepMeshPose 时请指定 bones 并省略 slots。");
            var bind = input.Flag("keepMeshPose", false) ? rig.BindMatrices() : null;
            if (input.Has("bones")) rig.Bones = RigField<List<RigBone2D>>(input, "bones");
            if (input.Has("slots")) rig.Slots = RigField<List<RigSlot2D>>(input, "slots");
            if (input.Has("ik")) rig.Ik = RigField<List<RigIk2D>>(input, "ik");
            if (input.Has("clips")) rig.Clips = RigField<List<RigClip2D>>(input, "clips");
            if (input.Has("clip"))
            {
                var clip = RigField<RigClip2D>(input, "clip");
                int index = rig.Clips.FindIndex(c => c.Name == clip.Name);
                if (index < 0) rig.Clips.Add(clip);
                else rig.Clips[index] = clip;
            }
            if (bind != null)
            {
                rig.Validate();
                rig.PreserveMeshPose(bind);
            }
        }

        void CheckRigTextures(Rig2D rig)
        {
            foreach (var texture in rig.Slots.Where(s => s.Shape == "image").Select(s => s.Texture)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var file = McpProjectPath(doc.ProjectRoot, texture);
                if (!file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                    throw new InvalidDataException($"请使用当前项目中的 PNG 贴图。{texture}");
            }
        }

        static void CheckNewRigAsset(string file)
        {
            if (!Directory.Exists(Path.GetDirectoryName(file))) throw new DirectoryNotFoundException("目标文件夹不存在。");
            if (Path.Exists(file) || Path.Exists(file + ".meta"))
                throw new IOException("同名资源或元数据已存在，请使用新文件名。");
        }

        object McpRig2D(string tool, McpInput input)
        {
            string path = input.Text("path", 1024).Replace('\\', '/');
            string file = McpProjectPath(doc.ProjectRoot, path);
            if (!file.EndsWith(".cgrig2d", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 .cgrig2d 骨骼资源。");
            Rig2D rig;
            string? expected = null;
            string[] warnings = [], generatedBones = [];
            int[] painted = [];
            if (tool == "rig2d_create")
            {
                input.Only("path", "template", "rig");
                CheckNewRigAsset(file);
                if (input.Has("rig") && input.Has("template")) throw new InvalidDataException("只能指定 rig 或 template。");
                rig = input.Has("rig") ? RigField<Rig2D>(input, "rig")
                    : (input.Has("template") ? input.Text("template") : "demo") switch
                    {
                        "demo" => Rig2D.Sample(),
                        "blank" => Rig2D.Blank(),
                        _ => throw new InvalidDataException("template 请选择 demo 或 blank。")
                    };
            }
            else if (tool == "rig2d_spine_import")
            {
                CheckNewRigAsset(file);
                rig = ImportSpine(input, out warnings);
            }
            else
            {
                rig = Rig2D.Load(file);
                switch (tool)
                {
                    case "rig2d_get":
                        input.Only("path", "summary");
                        return Report(!input.Flag("summary", false));
                    case "rig2d_pose":
                    case "rig2d_capture":
                        return SampleRig(rig, input, tool == "rig2d_capture");
                    case "rig2d_weights":
                        return ReadRigWeights(rig, input);
                }
                expected = input.Text("ifVersion");
                if (expected != rig.Revision) throw new InvalidOperationException("骨骼资源已更改，请先调用 rig2d_get 重新读取。");
                switch (tool)
                {
                    case "rig2d_update": EditRig(rig, input); break;
                    case "rig2d_bind": generatedBones = BindRig(rig, input); break;
                    case "rig2d_weight": painted = PaintRig(rig, input); break;
                    case "rig2d_ik": EditRigIk(rig, input); break;
                    case "rig2d_animate": AnimateRig(rig, input); break;
                    case "rig2d_spine_export": return ExportSpine(rig, input);
                    default: throw new InvalidDataException("未知的骨骼操作。");
                }
            }

            // Only the newly loaded copy changes until the whole rig passes validation.
            rig.Validate();
            CheckRigTextures(rig);
            doc.SaveMcpRig(file, rig, expected);
            Reply(new { kind = "modelSaved", projectRoot = doc.ProjectRoot });
            dirty = auxDirty = true;
            return Report(false);

            object Report(bool includeRig) => new
            {
                path, version = rig.Revision, bones = rig.Bones.Select(b => b.Name), slotCount = rig.Slots.Count,
                slots = rig.Slots.Select(s => s.Name),
                meshes = rig.Slots.Where(s => s.Mesh != null).Select(s => new
                    { slot = s.Name, vertices = s.Mesh!.Vertices.Count, triangles = s.Mesh.Triangles.Length / 3 }),
                ik = JsonSerializer.SerializeToElement(rig.Ik, Rig2D.Json), generatedBones, painted, warnings,
                clips = rig.Clips.Select(c => new { name = c.Name, duration = c.Duration, loop = c.Loop, keys = c.Keys.Count }),
                rig = includeRig ? JsonSerializer.SerializeToElement(rig, Rig2D.Json) : (JsonElement?)null
            };
        }

        static (RigClip2D? Clip, float Time) RigSampleTime(Rig2D rig, McpInput input, bool defaultSetup = false)
        {
            bool setup = input.Flag("setup", defaultSetup && !input.Has("clip") && !input.Has("time"));
            if (setup && (input.Has("clip") || input.Has("time")))
                throw new InvalidDataException("预览绑定姿势时请省略 clip 和 time。");
            string name = input.Has("clip") ? input.Text("clip", 64) : rig.Clips[0].Name;
            RigClip2D? clip = setup ? null : rig.Clips.Find(c => c.Name == name)
                ?? throw new InvalidDataException("找不到指定动作，请用 rig2d_get 确认名称。");
            return (clip, input.Float("time", 0, 0, clip?.Duration ?? 0));
        }

        // The viewport's D3D thread is MTA. Isolate WPF image work on an STA.
        static T RigSta<T>(Func<T> work)
        {
            T result = default!;
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { result = work(); }
                catch (Exception e) { error = e; }
            }) { Name = "Rig2D MCP" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            // MCP reports GetBaseException(). Keep the converter's explanation
            // of any recoverable JSON and PNGs if native verification failed.
            if (error != null) throw new InvalidDataException(error.Message);
            return result;
        }

        object SampleRig(Rig2D rig, McpInput input, bool capture)
        {
            if (capture) input.Only("path", "clip", "time", "setup", "showBones");
            else input.Only("path", "clip", "time", "setup");
            var (clip, time) = RigSampleTime(rig, input);
            if (capture)
            {
                CheckRigTextures(rig);
                bool showBones = input.Flag("showBones", false);
                string root = doc.ProjectRoot;
                return new { png = RigSta(() => Rig2DPreview.Png(rig, root, clip, time, showBones)) };
            }
            var pose = rig.Pose(clip, time);
            var bones = rig.Bones.Select((bone, i) =>
            {
                var head = pose[i].Translation;
                var tail = Vector2.Transform(new Vector2(bone.Length, 0), pose[i]);
                return new { name = bone.Name, head = new[] { head.X, head.Y }, tail = new[] { tail.X, tail.Y } };
            });
            return new { version = rig.Revision, clip = clip?.Name, time, bones };
        }
    }
}
