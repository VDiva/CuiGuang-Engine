using System.Diagnostics;
using System.Text;

namespace CuiGuang.StudioBridge.Modeling;

// Only FBX exchange needs Blender. The workbench edits its own mesh, rig and clips.
internal static class BlenderExchange
{
    const string Script = """
        import bpy, sys

        source, target = sys.argv[sys.argv.index("--") + 1:]
        bpy.ops.wm.read_factory_settings(use_empty=True)
        if source.lower().endswith(".fbx"):
            importer = bpy.ops.wm.fbx_import if hasattr(bpy.ops.wm, "fbx_import") else bpy.ops.import_scene.fbx
            loaded = importer(filepath=source, use_anim=True, anim_offset=0.0)
        else:
            # glTF's optional bone display mesh would be exported as geometry in FBX.
            loaded = bpy.ops.import_scene.gltf(filepath=source, disable_bone_shape=True)
        if "FINISHED" not in loaded or not any(o.type == "MESH" for o in bpy.context.scene.objects):
            raise RuntimeError("No mesh in input model")

        if target.endswith(".glb"):
            saved = bpy.ops.export_scene.gltf(
                filepath=target, export_format="GLB", export_apply=False,
                export_skins=True, export_morph=True, export_animations=True,
                export_animation_mode="ACTIONS", export_frame_range=False)
        else:
            saved = bpy.ops.export_scene.fbx(
                filepath=target, object_types={"MESH", "ARMATURE", "EMPTY"},
                add_leaf_bones=False, use_mesh_modifiers=False,
                bake_anim=bool(bpy.data.actions), bake_anim_use_all_actions=True,
                bake_anim_use_nla_strips=False, bake_anim_simplify_factor=0.0,
                path_mode="COPY", embed_textures=True)
        if "FINISHED" not in saved:
            raise RuntimeError("Model export failed")
        """;

    static string Find()
    {
        string parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        if (Directory.Exists(parent))
        {
            var exe = Directory.EnumerateDirectories(parent, "Blender *")
                .OrderByDescending(dir => Version.TryParse(Path.GetFileName(dir)["Blender ".Length..], out var v) ? v : null)
                .Select(dir => Path.Combine(dir, "blender.exe")).FirstOrDefault(File.Exists);
            if (exe != null) return exe;
        }
        throw new FileNotFoundException("FBX 转换需要安装 Blender（建议 5.3）。也可以直接使用 GLB。");
    }

    public static void Open(string source)
    {
        source = Path.GetFullPath(source);
        if (!Path.GetExtension(source).Equals(".glb", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请先导出为 GLB。");
        if (!File.Exists(source)) throw new FileNotFoundException("找不到模型文件。", source);
        string blender = Find();
        const string import = """
            import bpy, sys
            bpy.ops.wm.read_factory_settings(use_empty=True)
            bpy.ops.import_scene.gltf(filepath=sys.argv[-1], disable_bone_shape=True)
            """;
        using var process = Process.Start(new ProcessStartInfo(blender)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(blender)!,
            ArgumentList = { "--factory-startup", "--disable-autoexec", "--python-expr", import, "--", source }
        }) ?? throw new IOException("无法启动 Blender。");
    }

    public static void Convert(string source, string target)
    {
        source = Path.GetFullPath(source);
        target = Path.GetFullPath(target);
        string ext = Path.GetExtension(target).ToLowerInvariant();
        if ((Path.GetExtension(source).ToLowerInvariant(), ext) is not ((".glb", ".fbx") or (".fbx", ".glb")))
            throw new ArgumentException("仅支持 FBX 与 GLB 互转。");
        if (!File.Exists(source)) throw new FileNotFoundException("找不到模型文件。", source);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("目标已存在，请另选文件名。");
        if (!Directory.Exists(Path.GetDirectoryName(target))) throw new DirectoryNotFoundException("目标文件夹不存在。");

        string blender = Find();
        var temp = Directory.CreateTempSubdirectory("CuiGuang-Model-");
        try
        {
            string script = Path.Combine(temp.FullName, "exchange.py");
            string output = Path.Combine(temp.FullName, "model" + ext);
            File.WriteAllText(script, Script, new UTF8Encoding(false));
            var start = new ProcessStartInfo(blender)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = temp.FullName,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                ArgumentList = { "--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "5",
                    "--python", script, "--", source, output }
            };
            using var process = Process.Start(start) ?? throw new IOException("无法启动 Blender。");
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(180_000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                throw new TimeoutException("Blender 转换超过三分钟。");
            }
            if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
            {
                string log = stdout.Result + "\n" + stderr.Result;
                throw new InvalidDataException("Blender 模型转换失败。\n" + log[Math.Max(0, log.Length - 1500)..]);
            }
            // The destination may have appeared while Blender was running.
            File.Move(output, target, overwrite: false);
        }
        finally
        {
            try { temp.Delete(recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
