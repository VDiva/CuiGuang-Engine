using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

internal enum TextileKind { Plush, Weave, Leather, Yarn, Knit, Terry }

internal static partial class ModelTextile
{
    // Colour variants share the same two portable maps. The optional height
    // field is local to the editor, used by the fibre geometry sampler.
    sealed record Finish(ModelTexture Color, ModelTexture Normal, float Roughness, float[]? Heights = null);
    static readonly Lazy<Finish> Plush = new(() => Bake(TextileKind.Plush, "短绒", .92f, 1.85f));
    static readonly Lazy<Finish> Weave = new(() => Bake(TextileKind.Weave, "织布", .86f, 1.6f));
    static readonly Lazy<Finish> Leather = new(() => Bake(TextileKind.Leather, "皮革", .62f, 1.2f));

    static Finish Get(TextileKind kind) => kind switch
    {
        TextileKind.Plush => Plush.Value,
        TextileKind.Weave => Weave.Value,
        TextileKind.Leather => Leather.Value,
        TextileKind.Yarn => Yarn.Value,
        TextileKind.Knit => Knit.Value,
        TextileKind.Terry => Terry.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static ModelMaterial Apply(ModelMaterial material, TextileKind kind)
    {
        var finish = Get(kind);
        var next = material with
        {
            Albedo = finish.Color, Normal = finish.Normal,
            MetallicRoughness = null, Metallic = 0, Roughness = finish.Roughness
        };
        if (material.Paint is { } paint)
        {
            var layers = paint with
            {
                Color = finish.Color, Normal = finish.Normal,
                Orm = null, Metal = 0, Rough = finish.Roughness
            };
            next = layers.Render(next);
        }
        return material.ApplyEdits(next).WithFiberScatter(kind switch
        {
            TextileKind.Terry => .83f,
            TextileKind.Knit => .7f,
            TextileKind.Yarn => .58f,
            _ => 0
        });
    }

    const int Size = 256;
    static int At(int x, int y) => (y & (Size - 1)) * Size + (x & (Size - 1));

    static Finish Bake(TextileKind kind, string name, float roughness, float relief)
    {
        var random = new Random(709);
        var grain = new byte[Size * Size];
        random.NextBytes(grain);
        var height = new float[grain.Length];
        float Noise(float x, float y, int step)
        {
            int i = (int)MathF.Floor(x / step) * step, j = (int)MathF.Floor(y / step) * step;
            float u = (x - i) / step, v = (y - j) / step;
            return float.Lerp(float.Lerp(grain[At(i, j)], grain[At(i + step, j)], u),
                float.Lerp(grain[At(i, j + step)], grain[At(i + step, j + step)], u), v) / 255;
        }

        if (kind == TextileKind.Plush)
        {
            // Adjacent fibres follow the same slowly turning nap. Keep the
            // highest strand at crossings and taper both ends into the pile.
            for (int strand = 0; strand < 1710; strand++)
            {
                float x = random.NextSingle() * Size, y = random.NextSingle() * Size;
                float direction = (strand & 1) * MathF.PI;
                float angle = MathF.Tau * (Noise(x, y, 16) + (random.NextSingle() - .5f) * .42f) + direction;
                float curl = (random.NextSingle() - .5f) * .43f;
                float radius = 1.6f + .95f * random.NextSingle(), peak = .74f + .26f * random.NextSingle();
                int steps = random.Next(20, 46);
                for (int s = 0; s < steps; s++)
                {
                    float crown = peak * Math.Min(1, Math.Min(s, steps - s) * .2f);
                    for (int j = (int)MathF.Ceiling(y - radius); j <= y + radius; j++)
                    for (int i = (int)MathF.Ceiling(x - radius); i <= x + radius; i++)
                    {
                        float d = ((x - i) * (x - i) + (y - j) * (y - j)) / (radius * radius);
                        int k = At(i, j);
                        height[k] = MathF.Max(height[k], crown * (1 - d));
                    }
                    angle += .1f * MathF.Sin(MathF.Tau * Noise(x, y, 16) + direction - angle) + curl;
                    var (sin, cos) = MathF.SinCos(angle);
                    x += .7f * cos;
                    y += .7f * sin;
                }
            }
        }
        else
        {
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int k = At(x, y);
                float u = x + 2 * Noise(x, y, 8), v = y + 2 * Noise(y, x, 8);
                if (kind == TextileKind.Weave)
                {
                    // Alternating warp and weft pass above each other.
                    const float frequency = MathF.Tau * 24 / Size;
                    float a = MathF.Cos(u * frequency), b = MathF.Cos(v * frequency);
                    float over = .4f * a * b;
                    height[k] = .28f + .55f * MathF.Max(MathF.Abs(a) * (.6f + over),
                        MathF.Abs(b) * (.6f - over)) + .12f * grain[k] / 255;
                }
                else
                {
                    float crease = MathF.Abs(2 * Noise(u, v, 4) - 1);
                    height[k] = .36f + .25f * Math.Min(1, crease * 4) + .34f * Noise(u, v, 2);
                }
            }
        }

        var color = new byte[grain.Length * 4];
        var normal = new byte[color.Length];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            int k = At(x, y), p = k * 4;
            float h = height[k];
            byte shade = SurfacePaint.Unit((kind==TextileKind.Plush ? .722f+.273f*h : .51f+.5f*h) + .05f * grain[k] / 255);
            color[p] = color[p + 1] = color[p + 2] = shade;
            var n = Vector3.Normalize(new Vector3(
                (height[At(x - 1, y)] - height[At(x + 1, y)]) * relief,
                (height[At(x, y - 1)] - height[At(x, y + 1)]) * relief, 1));
            normal[p] = SurfacePaint.Unit(.5f + .5f * n.Z);
            normal[p + 1] = SurfacePaint.Unit(.5f + .5f * n.Y);
            normal[p + 2] = SurfacePaint.Unit(.5f + .5f * n.X);
            color[p + 3] = normal[p + 3] = 255;
        }
        return new(ModelTexture.Encode(new(name + " · 底色", Size, Size, color))!,
            ModelTexture.Encode(new(name + " · 法线", Size, Size, normal))!, roughness);
    }
}
