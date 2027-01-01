using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    static void WriteMaterials(ModelRoot glb, ModelDocument doc)
    {
        var images = new Dictionary<ModelTexture, Image>();
        foreach (var source in doc.Materials)
        {
            var material = glb.CreateMaterial(source.Name);
            material.InitializePBRMetallicRoughness();
            material.DoubleSided = source.DoubleSided;
            material.Alpha = source.Alpha;
            material.AlphaCutoff = source.AlphaCutoff;
            MaterialChannel Channel(string key, ModelTexture? map)
            {
                var channel = material.FindChannel(key)!.Value;
                if (map == null) return channel;
                if (!images.TryGetValue(map, out var image))
                {
                    image = glb.CreateImage(map.Name);
                    image.Content = map.Data;
                    images.Add(map, image);
                }
                channel.SetTexture(0, image);
                if(source.Engine?.Slots[0] is {} slot && (slot.Tiling!=Vector2.One || slot.Offset!=Vector2.Zero))
                    channel.SetTransform(slot.Offset,slot.Tiling,0,null);
                return channel;
            }
            var color = Channel("BaseColor", source.Albedo);
            color.Color = source.BaseColor;
            var mr = Channel("MetallicRoughness", source.MetallicRoughness);
            mr.SetFactor("MetallicFactor", source.Metallic);
            mr.SetFactor("RoughnessFactor", source.Roughness);
            if (source.Normal != null) Channel("Normal", source.Normal).SetFactor("NormalScale", source.NormalScale);
            if (source.Occlusion != null) Channel("Occlusion", source.Occlusion).SetFactor("OcclusionStrength", source.OcclusionStrength);
            var extras = new JsonObject();
            if (source.Emission > 0)
            {
                var emission = Channel("Emissive", source.Albedo);
                emission.Color = source.BaseColor * Math.Min(1, source.Emission);
                if (source.Emission > 1) emission.SetFactor("EmissiveStrength", source.Emission);
                extras["cuiguangEmission"] = source.Emission;
            }
            if (source.Toon != null) extras["cuiguangToon"] = source.Toon.ToJson();
            if (extras.Count != 0) material.Extras = extras;
            if (source.Source is { } link) Core.EmbeddedMaterial.WriteSource(material, link.Id, link.Slot);
            if (source.Engine is { } asset)
                Core.EmbeddedMaterial.Write(material, Core.EmbeddedMaterial.Encode(asset));
        }
    }

    // Preserve slot order, including materials not currently assigned to faces.
    // Each encoded image is shared across slots, channels and undo snapshots.
    static int[] ReadMaterials(ModelRoot glb, ModelDocument doc, bool needsDefault)
    {
        int count = glb.LogicalMaterials.Count + (needsDefault ? 1 : 0);
        if (count > ModelDocument.MaxMaterials)
            throw new InvalidDataException($"工作台最多支持 {ModelDocument.MaxMaterials} 个材质槽。");
        var uvSets = new int[count];
        if (glb.LogicalMaterials.Count == 0) return uvSets;
        var fallback = doc.Materials[0];
        doc.Materials.Clear();
        var images = new Dictionary<Image, ModelTexture>();
        long remaining = 128L << 20;
        ModelTexture? Read(MaterialChannel? channel)
        {
            if (channel?.Texture is not { } texture) return null;
            var image = texture.PrimaryImage;
            if (image.Content.IsExtendedFormat && texture.FallbackImage != null) image = texture.FallbackImage;
            if (images.TryGetValue(image, out var map)) return map;
            var data = image.Content;
            if (!data.IsPng && !data.IsJpg) throw new InvalidDataException("请将模型贴图转换为 PNG 或 JPEG 格式。");
            if ((remaining -= data.Content.Length) < 0) throw new InvalidDataException("模型贴图超过 128 MiB。");
            var name = string.IsNullOrWhiteSpace(image.Name) ? $"贴图 {image.LogicalIndex+1}" : image.Name;
            return images[image] = new ModelTexture(name, data.Content.ToArray());
        }
        var embedded = new Core.EmbeddedMaterial.Reader();
        foreach (var source in glb.LogicalMaterials)
        {
            var color = source.FindChannel("BaseColor") ?? source.FindChannel("Diffuse");
            var mr = source.FindChannel("MetallicRoughness");
            var normal = source.FindChannel("Normal");
            var ao = source.FindChannel("Occlusion");
            // Use the same single UV set as the player.
            uvSets[source.LogicalIndex] = new[] { color, normal, mr, ao }
                .FirstOrDefault(c => c?.Texture != null)?.TextureCoordinate ?? 0;
            var name = string.IsNullOrWhiteSpace(source.Name) ? $"材质 {source.LogicalIndex+1}" : source.Name;
            if (embedded.Get(source) is { } engine)
            {
                var material = ModelMaterial.FromEngine(name, engine);
                if (Core.EmbeddedMaterial.ReadSource(source) is { } link)
                    material = material with { Source = new(link.Id, link.Slot) };
                doc.Materials.Add(material);
                continue;
            }
            var tint = color?.Color ?? Vector4.One;
            doc.Materials.Add(new(name, tint,
                mr?.GetFactor("MetallicFactor") ?? 0, mr?.GetFactor("RoughnessFactor") ?? .65f,
                Read(color), Read(normal), Read(mr), Read(ao), source.DoubleSided, source.Alpha, source.AlphaCutoff,
                normal?.GetFactor("NormalScale") ?? 1, ao?.GetFactor("OcclusionStrength") ?? 1,
                CuiGuang.Core.ModelLoader.ReadEmission(source, tint), CuiGuang.Core.ModelLoader.ReadToon(source)));
        }
        if (needsDefault) doc.Materials.Add(fallback);
        return uvSets;
    }
}
