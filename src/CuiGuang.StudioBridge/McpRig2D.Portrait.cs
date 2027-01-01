using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        static Dictionary<string, float[]>? PortraitCorrections(McpInput input)
        {
            if (!input.Has("joints")) return null;
            var joints = RigField<Dictionary<string, float[]>>(input, "joints");
            var allowed = McpCatalog.PortraitJointNames;
            foreach (var (name, point) in joints)
            {
                if (!allowed.Contains(name)) throw new InvalidDataException($"未知关节「{name}」，请使用 rig2d_recognize 返回的关节名。");
                if (point is not { Length: 2 } || point.Any(v => v is not (>= 0 and <= 4096)))
                    throw new InvalidDataException($"关节「{name}」请使用原图像素坐标 [x,y]。");
            }
            return joints;
        }

        object McpPortrait(McpInput input, bool create)
        {
            if (create) input.Only("image", "background", "joints", "ifImageVersion", "path", "fill");
            else input.Only("image", "background", "joints", "ifImageVersion", "preview");
            string root = doc.ProjectRoot;
            string image = input.Text("image", 1024).Replace('\\', '/');
            string source = McpProjectPath(root, image);
            if (!source.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                throw new InvalidDataException("请用 image 指定当前项目 Assets 下已有的 PNG 立绘。");
            string background = input.Has("background") ? input.Text("background") : "auto";
            if (background is not ("auto" or "keep" or "remove"))
                throw new InvalidDataException("background 请选择 auto、keep 或 remove。");
            var joints = PortraitCorrections(input);
            bool preview = !create && input.Flag("preview", true);
            bool fill = create && input.Flag("fill", true);
            string? destination = null;
            if (create)
            {
                destination = McpProjectPath(root, input.Text("path", 1024));
                if (!destination.EndsWith(".cgrig2d", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请指定新的 .cgrig2d 骨骼资源。");
                CheckNewRigAsset(destination);
                CheckNewRigAsset(Path.ChangeExtension(destination, ".parts"));
            }

            // Hold a read handle across hashing and decoding. Corrections are in the
            // coordinate system of the exact PNG the client saw in the preview.
            using var stream = File.OpenRead(source);
            if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("立绘 PNG 不能超过 32 MiB。");
            string imageVersion = Convert.ToHexString(SHA256.HashData(stream));
            if (input.Has("ifImageVersion") && input.Text("ifImageVersion", 64) != imageVersion)
                throw new InvalidOperationException("立绘已更改，请先调用 rig2d_recognize 重新核对关节。");
            var (analysis, png, built) = RigSta(() =>
            {
                var data = RigPortrait.Analyze(root, source, background, joints);
                return (data, preview ? RigPortrait.Preview(data) : null,
                    destination == null ? null : RigPortrait.Create(root, destination, data, fill));
            });
            var report = new Dictionary<string, object>
            {
                ["image"] = image, ["imageVersion"] = imageVersion, ["background"] = background,
                ["width"] = analysis.Width, ["height"] = analysis.Height, ["method"] = analysis.Method,
                ["confidence"] = analysis.Confidence, ["joints"] = analysis.Joints, ["warnings"] = analysis.Warnings,
                ["correctedJoints"] = joints?.Keys.ToArray() ?? []
            };
            if (destination == null || built == null)
            {
                if (png != null)
                {
                    // The overlay spans the entire image. Read its actual IHDR dimensions
                    // so a vision client can map clicked pixels back to source coordinates.
                    report["previewWidth"] = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
                    report["previewHeight"] = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
                }
                return new { report, png };
            }

            // Create commits textures and the rig together. Never write a second copy.
            doc.RefreshMcpRigAssets();
            Reply(new { kind = "modelSaved", projectRoot = root });
            dirty = auxDirty = true;
            var rig = built.Rig;
            report["path"] = Path.GetRelativePath(root, destination).Replace('\\', '/');
            report["version"] = rig.Revision;
            report["directory"] = built.Directory;
            report["fill"] = fill;
            report["filledPixels"] = built.FilledPixels;
            report["warnings"] = analysis.Warnings.Concat(built.Warnings).Distinct();
            report["bones"] = rig.Bones.Select(b => b.Name);
            report["slotCount"] = rig.Slots.Count;
            report["slots"] = rig.Slots.Select(s => s.Name);
            report["textures"] = rig.Slots.Select(s => s.Texture).Where(t => t != "").Distinct();
            report["meshes"] = rig.Slots.Where(s => s.Mesh != null).Select(s => new
                { slot = s.Name, vertices = s.Mesh!.Vertices.Count, triangles = s.Mesh.Triangles.Length / 3 });
            report["ik"] = JsonSerializer.SerializeToElement(rig.Ik, Rig2D.Json);
            report["clips"] = rig.Clips.Select(c => new { name = c.Name, duration = c.Duration, loop = c.Loop, keys = c.Keys.Count });
            return report;
        }
    }
}
