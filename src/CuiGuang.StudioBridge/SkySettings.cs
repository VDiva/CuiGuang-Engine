using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    void SelectSkySettings()
    {
        var sun = World.FindPrimaryLight(Scene)
            ?? throw new InvalidOperationException("场景中没有启用的平行光。请先添加或启用平行光，再设置天空。");
        // Selecting an existing component must preserve disabled settings and the redo stack.
        if (sun.GetComponent<EnvironmentComponent>() == null)
        {
            var before = Capture(true);
            Add(sun, "Environment");
            Commit(before);
        }
        Selected = Scene.Objects.IndexOf(sun);
    }

    void SetPanorama(JsonElement data, GameObject target)
    {
        if (!data.TryGetProperty("id", out _) || data.TryGetProperty("ids", out _) ||
            !data.TryGetProperty("index", out var slot) || slot.ValueKind != JsonValueKind.Number || !slot.TryGetInt32(out int index) ||
            (uint)index >= target.Components.Count || target.Components[index] is not EnvironmentComponent environment)
            throw new InvalidOperationException("请选择单个场景环境组件，再设置天空贴图。");

        bool single = data.TryGetProperty("path", out var path);
        bool faces = data.TryGetProperty("paths", out var paths);
        if (single == faces || single && path.ValueKind != JsonValueKind.String ||
            faces && (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() != 6 ||
                paths.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.GetString()))))
            throw new InvalidDataException("请选择一张全景图或六张天空盒贴图。");

        // Only an explicit empty string clears a map. A missing/cancelled input is never a clear.
        bool clear = single && path.GetString() == "";
        if (clear && environment.Panorama == null) return;
        if (!clear && target != World.FindPrimaryLight(Scene))
            throw new InvalidOperationException("只有主平行光上的场景环境会生效。请在主平行光上导入天空贴图。");

        // Decode every source before mutating the scene or claiming an undo slot.
        var panorama = clear ? null : single ? ReadSkyTexture(path.GetString()!, resize: true) :
            SkyboxFaces.Convert(paths.EnumerateArray().Select(p => p.GetString()!).ToArray(), p => ReadSkyTexture(p, resize: false));
        var before = Capture(true);
        environment.Panorama = panorama;
        Selected = Scene.Objects.IndexOf(target);
        Commit(before);
    }

    internal static TextureMap ReadSkyTexture(string path, bool resize)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".hdr" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff"))
            throw new InvalidDataException("天空贴图支持 HDR、PNG、JPEG、BMP 和 TIFF。");
        string name = Path.GetFileName(path);
        if (ext == ".hdr")
        {
            using var stream = File.OpenRead(path);
            return RadiancePanorama.Read(stream, name);
        }
        // Do not downscale faces individually. The converter checks the original side lengths.
        var pixels = ImageDecoder.Decode(File.ReadAllBytes(path), out int width, out int height, resize: resize)
            ?? throw new InvalidDataException(resize ? $"无法读取天空贴图「{name}」。请检查文件格式和图片尺寸。" :
                $"无法读取天空盒贴图「{name}」。请检查文件格式，单面最大 4096 × 4096。");
        return new TextureMap(name, width, height, pixels);
    }

    // Camera and light edits can change the sky warnings on a different node.
    public IEnumerable<int> EnvironmentIds()
    {
        for (int i = 0; i < Scene.Objects.Count; i++)
            if (Scene.Objects[i].GetComponent<EnvironmentComponent>() != null) yield return i;
    }
}
