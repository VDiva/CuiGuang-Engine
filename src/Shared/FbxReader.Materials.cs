using System.Numerics;
using SharpGLTF.Schema2;
using Ufbx.NET;

namespace CuiGuang.Modeling;

internal sealed partial class FbxReader
{
    Material Surface(UfbxMaterial source)
    {
        if (materials.TryGetValue(source, out var existing)) return existing;
        var surface = model.CreateMaterial(Name(source.Name));
        surface.InitializePBRMetallicRoughness();
        materials.Add(source, surface);
        var pbr = source.Pbr;
        float Factor(string key, double fallback) => (float)Math.Clamp(
            UfbxEvaluate.FindProp(source.Props, key, out var prop) ? prop.ValueReal : fallback, 0, 1);

        MaterialChannel Channel(string key, string property, UfbxTexture? texture)
        {
            var channel = surface.FindChannel(key)!.Value;
            texture ??= UfbxEvaluate.FindPropTexture(source, property);
            if (texture != null && Texture(texture) is { } image) channel.SetTexture(0, image);
            return channel;
        }
        var albedo = Channel("BaseColor", "DiffuseColor", pbr.BaseColor.Texture);
        var tint = pbr.BaseColor.HasValue ? V(pbr.BaseColor.ValueVec3) : Vector3.One;
        var alpha = Factor("Opacity", pbr.Opacity.HasValue ? pbr.Opacity.ValueReal : 1);
        albedo.Color = new Vector4(Vector3.Clamp(tint, Vector3.Zero, Vector3.One), alpha);
        surface.Alpha = UfbxEvaluate.FindProp(source.Props, "cuiguangAlphaMode", out var mode)
            ? mode.ValueInt switch { 1 => AlphaMode.MASK, 2 => AlphaMode.BLEND, _ => AlphaMode.OPAQUE }
            : alpha < 1 ? AlphaMode.BLEND : AlphaMode.OPAQUE;
        surface.DoubleSided = Factor("cuiguangDoubleSided", 0) != 0;
        surface.AlphaCutoff = Factor("cuiguangAlphaCutoff", .5);
        var mr = Channel("MetallicRoughness", "Roughness", pbr.Roughness.Texture ?? pbr.Metalness.Texture);
        mr.SetFactor("RoughnessFactor", Factor("Roughness", pbr.Roughness.HasValue ? pbr.Roughness.ValueReal : .65));
        mr.SetFactor("MetallicFactor", Factor("Metalness", pbr.Metalness.ValueReal));
        var normal = Channel("Normal", "NormalMap", pbr.NormalMap.Texture);
        if (normal.Texture != null) normal.SetFactor("NormalScale",
            (float)(source.Fbx.BumpFactor.HasValue ? source.Fbx.BumpFactor.ValueReal : 1));
        var ao = Channel("Occlusion", "AmbientOcclusion", pbr.AmbientOcclusion.Texture);
        if (ao.Texture != null) ao.SetFactor("OcclusionStrength", Factor("AmbientOcclusion", 1));
        var emission = Channel("Emissive", "EmissiveColor", pbr.EmissionColor.Texture);
        var light = V(pbr.EmissionColor.ValueVec3);
        if (pbr.EmissionFactor.HasValue) light *= (float)pbr.EmissionFactor.ValueReal;
        float strength = Math.Max(1, Math.Max(light.X, Math.Max(light.Y, light.Z)));
        emission.Color = new Vector4(Vector3.Max(light / strength, Vector3.Zero), 1);
        if (strength > 1) emission.SetFactor("EmissiveStrength", strength);
        if (UfbxEvaluate.FindProp(source.Props, "cuiguangMaterial", out var native) && native.Type == UfbxPropType.Blob)
        {
            if (native.ValueBlob is not { Length: > 0 } data || native.ValueInt != data.Length ||
                (geometryLeft -= data.Length) < 0)
                throw new InvalidDataException("FBX 内嵌材质无效或模型超过 128 MiB。");
            Core.EmbeddedMaterial.Write(surface, data);
            if (UfbxEvaluate.FindProp(source.Props, "cuiguangSourceId", out var guid) &&
                guid.Type == UfbxPropType.Blob && guid.ValueBlob is { Length: 16 } bytes &&
                UfbxEvaluate.FindProp(source.Props, "cuiguangSourceSlot", out var slot) &&
                slot.ValueInt is >= 0 and <= int.MaxValue)
                Core.EmbeddedMaterial.WriteSource(surface, new Guid(bytes), (int)slot.ValueInt);
        }
        return surface;
    }

    Image? Texture(UfbxTexture source)
    {
        if (images.TryGetValue(source, out var cached)) return cached;
        var data = source.Content;
        if (data is not { Length: > 0 }) data = source.Video?.Content;
        if (data is not { Length: > 0 }) data = LocalImage(Name(source.RelativeFilename));
        if (data is not { Length: > 0 }) data = LocalImage(Path.GetFileName(Name(source.Filename)));
        if (data is not { Length: > 0 }) return images[source] = null;
        var content = new SharpGLTF.Memory.MemoryImage(data);
        if (!content.IsPng && !content.IsJpg)
            throw new InvalidDataException("请将 FBX 中的贴图转换为 PNG 或 JPEG。");
        var image = model.CreateImage(Name(source.Name));
        image.Content = data;
        return images[source] = image;
    }

    byte[]? LocalImage(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || Path.IsPathRooted(file) || file.Contains(':') ||
            file.Split('/', '\\').Contains("..")) return null;
        string path = Path.GetFullPath(file, directory);
        var relative = Path.GetRelativePath(directory, path);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] == "..") return null;
        if (!File.Exists(path)) return null;
        for (string? part = path; part != null && part != directory; part = Path.GetDirectoryName(part))
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("FBX 不能引用链接文件或目录。");
        using var input = File.OpenRead(path);
        if ((bytesLeft -= input.Length) < 0) throw new InvalidDataException("FBX 和外部贴图超过 128 MiB。");
        var bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        dependencies?.Add(path);
        return bytes;
    }
}
