using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AlphaMode = SharpGLTF.Schema2.AlphaMode;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelView
{
    readonly Dictionary<GeometryModel3D, (int Slot, List<int> Faces)> batches = [];
    readonly Dictionary<ModelMaterial, Material> previews = [];
    readonly Dictionary<ModelTexture, TexturePreview> textures = [];
    bool showingWeights;
    int textureLimit;

    static readonly Material WeightPaint = MakeWeightPaint();
    static Material MakeWeightPaint()
    {
        var paint = new DiffuseMaterial(new LinearGradientBrush
        {
            MappingMode=BrushMappingMode.Absolute, StartPoint=new(0,0), EndPoint=new(1,0),
            GradientStops = { new(Colors.DarkSlateBlue,0),new(Colors.DeepSkyBlue,.22),new(Colors.MediumSpringGreen,.5),
                new(Colors.Gold,.75),new(Colors.OrangeRed,1) }
        });
        paint.Freeze();
        return paint;
    }

    // Keep only visible previews. A change to the tint or gloss does not
    // re-decode the image or rebuild the triangles, even during playback.
    public void RefreshMaterials()
    {
        if (doc == null) return;
        if (EngineActive)
        {
            // Slider/color-picker gestures restore the document before GPU submission.
            pendingMaterials=[..doc.Materials];
            RequestFrame();
            return;
        }
        var materials = doc.Materials;
        var active = batches.Values.Where(_ => !showingWeights).Select(b => materials[b.Slot]).ToHashSet();
        var maps = active.Select(m => m.Albedo).OfType<ModelTexture>().ToHashSet();
        // Bound the decoded pixel budget even with 256 independently mapped slots.
        int limit = active.Count <= 16 ? 1024 : active.Count <= 64 ? 512 : 256;
        if (limit != textureLimit)
        {
            textureLimit = limit;
            previews.Clear();
            textures.Clear();
        }
        foreach (var key in previews.Keys)
            if (!active.Contains(key)) previews.Remove(key);
        foreach (var key in textures.Keys)
            if (!maps.Contains(key)) textures.Remove(key);

        foreach (var (shape, batch) in batches)
        {
            // Leave the back selectable for modelling even on one-sided assets.
            var paint = showingWeights ? WeightPaint : Preview(materials[batch.Slot]);
            shape.Material = shape.BackMaterial = paint;
        }
        // WPF writes depth for transparent geometry, so draw it after opaque surfaces.
        var ordered = batches.OrderBy(pair => !showingWeights && materials[pair.Value.Slot].Alpha != AlphaMode.OPAQUE)
            .Select(pair => pair.Key).ToArray();
        if (solids.Children.SequenceEqual(ordered)) return;
        solids.Children.Clear();
        foreach (var shape in ordered) solids.Children.Add(shape);
    }

    Material Preview(ModelMaterial source)
    {
        if (previews.TryGetValue(source, out var existing)) return existing;
        Brush brush = Brushes.White;
        if (source.Albedo is {} map)
        {
            if (!textures.TryGetValue(map, out var image))
                textures[map] = image = new TexturePreview(map, textureLimit);
            brush = image.BrushFor(source);
        }
        var color = source.BaseColor;
        float opacity = source.Alpha switch
        {
            AlphaMode.BLEND => color.W,
            AlphaMode.MASK when color.W < source.AlphaCutoff => 0,
            _ => 1
        };
        // WPF has a Blinn-Phong lighting model. Approximate the PBR controls
        // with a tinted specular lobe and reduce diffuse on polished metals.
        var tint = new Vector3(color.X, color.Y, color.Z);
        Color Linear(Vector3 c) => Color.FromScRgb(opacity, c.X, c.Y, c.Z);
        float metal = source.Metallic, gloss = 1 - source.Roughness;
        var diffuse = Linear(tint * (1 - metal * (.38f + .32f * gloss)));
        var highlight = Linear(Vector3.Lerp(new(.055f), tint * .85f, metal) * (.05f + .95f * gloss * gloss));
        var result = new MaterialGroup();
        result.Children.Add(new DiffuseMaterial(brush) { Color = diffuse, AmbientColor = diffuse });
        result.Children.Add(new SpecularMaterial(brush, 4 + 124 * gloss * gloss * gloss) { Color = highlight });
        if (source.Emission > 0)
            result.Children.Add(new EmissiveMaterial(brush)
                { Color = Linear(Vector3.Min(Vector3.One, tint * source.Emission)) });
        result.Freeze();
        return previews[source] = result;
    }

    sealed class TexturePreview
    {
        readonly byte[]? pixels;
        readonly int width, height;
        int cutoff;
        ImageBrush? brush;

        public TexturePreview(ModelTexture texture, int size)
        {
            pixels = Core.ImageDecoder.Decode(texture.Data, out width, out height, size, resize:true);
        }

        public Brush BrushFor(ModelMaterial source)
        {
            if (pixels == null) return Brushes.White;
            int threshold = source.Alpha switch
            {
                AlphaMode.BLEND => -1,
                AlphaMode.MASK when source.BaseColor.W > 0 =>
                    (int)MathF.Ceiling(255 * Math.Min(1, source.AlphaCutoff / source.BaseColor.W)),
                _ => 0
            };
            if (brush != null && cutoff == threshold) return brush;
            cutoff = threshold;
            var data = pixels;
            if (cutoff > 0)
            {
                data = (byte[])pixels.Clone();
                for (int i=3; i<data.Length; i+=4)
                    data[i] = data[i] < cutoff ? (byte)0 : (byte)255;
            }
            var format = cutoff == 0 ? PixelFormats.Bgr32 : PixelFormats.Bgra32;
            var image = BitmapSource.Create(width, height, 96, 96, format, null, data, width * 4);
            brush = new ImageBrush(image)
            {
                ViewportUnits = BrushMappingMode.Absolute, Viewport = new(0, 0, 1, 1),
                TileMode = TileMode.Tile, Stretch = Stretch.Fill
            };
            brush.Freeze();
            return brush;
        }
    }
}
