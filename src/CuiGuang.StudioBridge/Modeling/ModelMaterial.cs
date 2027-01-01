using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Editor;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// These encoded PNG/JPEG buffers are immutable. Editing a map replaces its
// record, allowing history and slots to share even very large images.
internal sealed record ModelTexture(string Name, byte[] Data)
{
    public static ModelTexture Load(string path)
    {
        if (new FileInfo(path).Length > 128L << 20) throw new InvalidDataException("贴图不能大于 128 MiB。");
        var bytes = File.ReadAllBytes(path);
        var image = new SharpGLTF.Memory.MemoryImage(bytes);
        if ((!image.IsPng && !image.IsJpg) || Core.ImageDecoder.Decode(bytes, out _, out _, 128, resize: true) == null)
            throw new InvalidDataException("请选择有效的 PNG 或 JPEG 贴图。");
        return new(Path.GetFileName(path), bytes);
    }

    public static ModelTexture? Encode(Core.TextureMap? map)
    {
        if (map == null) return null;
        if (!map.Valid || map.Radiance) throw new InvalidDataException("材质需要有效的普通颜色或数据贴图。");
        var image = BitmapSource.Create(map.Width, map.Height, 96, 96, PixelFormats.Bgra32, null, map.Bgra, map.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var data = new MemoryStream();
        encoder.Save(data);
        return new(map.Name, data.ToArray());
    }
}

internal sealed record ModelMaterial(string Name, Vector4 BaseColor, float Metallic = 0, float Roughness = .65f,
    ModelTexture? Albedo = null, ModelTexture? Normal = null, ModelTexture? MetallicRoughness = null,
    ModelTexture? Occlusion = null, bool DoubleSided = false, AlphaMode Alpha = AlphaMode.OPAQUE,
    float AlphaCutoff = .5f, float NormalScale = 1, float OcclusionStrength = 1, float Emission = 0,
    Core.ToonSettings? Toon = null, SurfacePaint? Paint = null)
{
    public static ModelMaterial Default { get; } = new("默认材质", new(.48f, .55f, .62f, 1));

    public static Vector4 ParseColor(string hex)
    {
        if (!ColorPicker.TryParse(hex, true, out var color)) throw new InvalidDataException("请输入 #RRGGBB 或 #AARRGGBB。");
        return new(color.ScR, color.ScG, color.ScB, color.ScA);
    }

    public static string Hex(Vector4 color)
    {
        var c = Color.FromScRgb(color.W, color.X, color.Y, color.Z);
        return $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    // Project materials can have many slots and live graph connections. Import
    // the resolved first surface as a portable snapshot for a single GLB slot.
    public static ModelMaterial FromAsset(string path, string? projectRoot)
    {
        var asset = Path.GetExtension(path).Equals(".cgmi", StringComparison.OrdinalIgnoreCase)
            ? Core.MaterialInstanceAsset.Load(path).Resolve(projectRoot == null ? null : Core.ProjectDatabase.Open(projectRoot))
            : Core.MaterialAsset.Load(path);
        var slot = asset.Slots.OrderBy(pair => pair.Key).FirstOrDefault().Value ?? new Core.MaterialSlot();
        var tint = Vector4.Clamp(slot.Tint ?? asset.Tint, Vector4.Zero, Vector4.One);
        var color = ParseColor(ColorPicker.Hex(tint, true));
        var orm = ModelTexture.Encode(slot.Orm);
        var alpha = slot.AlphaMode switch
        {
            Core.MaterialAlphaMode.Mask => AlphaMode.MASK,
            Core.MaterialAlphaMode.Blend => AlphaMode.BLEND,
            Core.MaterialAlphaMode.Auto when tint.W < 1 => AlphaMode.BLEND,
            _ => AlphaMode.OPAQUE
        };
        return new(Path.GetFileNameWithoutExtension(path), color,
            Math.Max(0, slot.Metallic >= 0 ? slot.Metallic : asset.Metallic),
            slot.Roughness >= 0 ? slot.Roughness : asset.Roughness >= 0 ? asset.Roughness : .65f,
            ModelTexture.Encode(slot.Albedo), ModelTexture.Encode(slot.Normal), orm, orm,
            slot.DoubleSided == true, alpha, slot.AlphaCutoff, slot.NormalStrength,
            Emission: Math.Clamp(slot.Emission, 0, 16), Toon: slot.Toon);
    }

    public IEnumerable<ModelTexture> Textures()
    {
        if (Albedo != null) yield return Albedo;
        if (Normal != null) yield return Normal;
        if (MetallicRoughness != null) yield return MetallicRoughness;
        if (Occlusion != null) yield return Occlusion;
    }

    public void Validate()
    {
        static bool Unit(float v) => v is >= 0 and <= 1;
        if (string.IsNullOrWhiteSpace(Name) || !Unit(Metallic) || !Unit(Roughness) || !Unit(OcclusionStrength)
            || !Unit(BaseColor.X) || !Unit(BaseColor.Y) || !Unit(BaseColor.Z) || !Unit(BaseColor.W)
            || !float.IsFinite(NormalScale) || !float.IsFinite(AlphaCutoff) || AlphaCutoff < 0
            || !(Emission is >= 0 and <= 16) || !Enum.IsDefined(Alpha) || Toon?.IsValid() == false)
            throw new InvalidDataException("材质名称、颜色或表面参数无效。");
    }
}

internal sealed partial class ModelDocument
{
    public const int MaxMaterials = 256;
    public List<ModelMaterial> Materials { get; set; } = [ModelMaterial.Default];
    public List<int> FaceMaterials { get; set; } = [];

    void CheckMaterials()
    {
        if (Materials.Count is 0 or > MaxMaterials || FaceMaterials.Count != FaceCount ||
            FaceMaterials.Any(i => (uint)i >= Materials.Count))
            throw new InvalidDataException("材质槽数量或面材质索引无效。");
        foreach (var material in Materials) material.Validate();
        foreach(var m in Materials)
            if(m.Paint is {} p && (p.Resolution is not (512 or 1024 or 2048 or 4096 or 8192) || p.Layers.Length is <1 or >16 || p.Layers.Any(l=>l.Dabs.Length>60000 || l.Blend is <0 or >2 ||
                l.Opacity is <0 or >1 || l.Dabs.Any(d=>!float.IsFinite(d.UV.LengthSquared()) || d.Radius is <=0 or >.25f || d.Channel is <0 or >5 || d.Opacity is <0 or >1 ||
                d.Metallic is <0 or >1 || d.Rough is <0 or >1 || d.Relief is <-2 or >2 || !float.IsFinite(d.Rgb.LengthSquared())))))
                throw new InvalidDataException("绘制图层数据无效。");
        if (Materials.SelectMany(m => m.Textures()).Distinct().Sum(t => t.Data.LongLength) > 128L << 20)
            throw new InvalidDataException("模型贴图总量超过 128 MiB。");
    }

    public int AddMaterial(ModelMaterial material)
    {
        if (Materials.Count >= MaxMaterials) throw new InvalidOperationException($"最多支持 {MaxMaterials} 个材质槽。");
        material.Validate();
        Materials.Add(material);
        return Materials.Count - 1;
    }

    public void AssignMaterial(int slot, int face = -1, bool part = false)
    {
        if ((uint)slot >= Materials.Count) throw new InvalidOperationException("请选择有效的材质槽。");
        if (face == -1)
        {
            for (int i = 0; i < FaceCount; i++) FaceMaterials[i] = slot;
        }
        else foreach (var f in part ? PartFaces(face) : FaceGroup(face)) FaceMaterials[f] = slot;
    }

    public void RemoveMaterial(int slot)
    {
        if ((uint)slot >= Materials.Count || Materials.Count <= 1)
            throw new InvalidOperationException("至少需要保留一个材质槽。");
        Materials.RemoveAt(slot);
        for (int i = 0; i < FaceCount; i++)
        {
            if (FaceMaterials[i] == slot) FaceMaterials[i] = 0;
            else if (FaceMaterials[i] > slot) FaceMaterials[i]--;
        }
    }
}
