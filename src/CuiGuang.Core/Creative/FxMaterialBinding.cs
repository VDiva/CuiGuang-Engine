using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class FxOutput
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ParticleMaterialResponse? MaterialResponse { get; set; }
    SurfaceGraph? linked;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonConverter(typeof(LinkedSurfaceJson))]
    public SurfaceGraph? ParticleGraph
    {
        get => linked;
        set { var program = value?.CompileShader(); linked=value; ParticleProgram=program; }
    }
    [JsonIgnore] internal SurfaceShaderProgram? ParticleProgram { get; private set; }
    public bool BakedOnly {get;set;}
    public float MaterialTimeScale {get;set;}=1;
    public float MaterialX {get;set;}
    public float MaterialY {get;set;}
    public float MaterialZ {get;set;}
    internal void ValidateMaterialControls()
    {
        static bool Ok(float value)=>value is >= -100 and <=100;
        if(!Ok(MaterialX)||!Ok(MaterialY)||!Ok(MaterialZ)||MaterialTimeScale is not (>= -10 and <=10))
            throw new InvalidDataException("特效材质参数超出范围。");
    }
}

// FxGraph does not serialize vector fields by default. Preserve the same layout as .cgmat,
// and only accept graph data. Compiled programs are recreated after validation at load time.
public sealed class LinkedSurfaceJson : JsonConverter<SurfaceGraph>
{
    static readonly JsonSerializerOptions format = new(){IncludeFields=true,MaxDepth=24};
    public override SurfaceGraph? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        => JsonSerializer.Deserialize<SurfaceGraph>(ref reader,format);
    public override void Write(Utf8JsonWriter writer,SurfaceGraph graph,JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer,graph,format);
}

/// <summary>All values are multipliers. Zero variation keeps previous assets unchanged.</summary>
public sealed record ParticleMaterialResponse(float Fade = 0, float SpeedGlow = 0, float ColorVariation = 0, float PulseHz = 0)
{
    public void Validate()
    {
        if (!(Fade is >= 0 and <= 1 && SpeedGlow is >= 0 and <= 4 &&
              ColorVariation is >= 0 and <= 1 && PulseHz is >= 0 and <= 100))
            throw new InvalidDataException("无效的粒子材质响应。");
    }
}

/// <summary>Store a self-contained sample. Source files are read only on explicit bind/refresh, never in a player.</summary>
public static class FxMaterialBinding
{
    public static void Bind(FxOutput output, string fullMaterialPath, string? effectPath = null)
    {
        string path = Path.GetFullPath(fullMaterialPath);
        var source = MaterialAsset.Load(path);
        var slot = source.Slots.GetValueOrDefault(0) ?? source.Slots.OrderBy(p => p.Key).FirstOrDefault().Value;
        var tint = slot?.Tint ?? source.Tint;
        var albedo = slot?.Albedo;
        var glow = slot?.EmissionMap;
        var intensity = Math.Clamp(slot?.Emission ?? 0, 0, 16);
        int width = Math.Clamp(Math.Max(albedo?.Width ?? 1, glow?.Width ?? 1), 1, 512);
        int height = Math.Clamp(Math.Max(albedo?.Height ?? 1, glow?.Height ?? 1), 1, 512);
        var data = new byte[width * height * 4];
        var tiling = slot?.Tiling ?? Vector2.One;
        var offset = slot?.Offset ?? Vector2.Zero;
        static byte Byte(float value) => (byte)Math.Clamp((int)MathF.Round(value * 255), 0, 255);
        static Vector4 Sample(TextureMap map, Vector2 uv)
        {
            int X(float x, int count) => Math.Clamp((int)((x - MathF.Floor(x)) * count), 0, count - 1);
            int p = (X(uv.Y, map.Height) * map.Width + X(uv.X, map.Width)) * 4;
            var b = map.Bgra;
            return new Vector4(b[p + 2], b[p + 1], b[p], b[p + 3]) / 255;
        }
        for (int y = 0, i = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var uv = new Vector2((x + .5f) / width, (y + .5f) / height) * tiling + offset;
            var color = albedo == null ? tint : tint * Sample(albedo, uv);
            float alpha = slot?.AlphaMode switch
            {
                MaterialAlphaMode.Opaque => 1,
                MaterialAlphaMode.Mask => color.W >= slot.AlphaCutoff ? 1 : 0,
                _ => color.W
            };
            if (glow != null && intensity > 0)
                color = (color + Sample(glow, uv) * intensity) / (1 + intensity);
            data[i++] = Byte(color.Z);
            data[i++] = Byte(color.Y);
            data[i++] = Byte(color.X);
            data[i++] = Byte(alpha);
        }
        string reference = string.IsNullOrWhiteSpace(effectPath) ? path :
            Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(effectPath))!, path);
        var response = slot?.Animation?.Particles ?? new ParticleMaterialResponse();
        response = response with { PulseHz = slot?.Animation?.PulseHz ?? 0 };
        response.Validate();
        var graph=source.Graphs.GetValueOrDefault(0);
        // Retain the exact fallback for old, static and non-D3D players.
        output.ParticleGraph=graph?.UsesShader == true ? graph : null;
        output.MaterialPath = reference;
        output.TexturePath = "";
        output.Texture = new FxImage { Width = width, Height = height, Bgra = data };
        output.Emission = intensity;
        output.MaterialResponse = response;
        output.Columns = output.Rows = 1;
        output.Fps = 0;
    }

    public static void Unbind(FxOutput output)
    {
        output.ParticleGraph=null;
        output.BakedOnly=false;
        output.MaterialPath = "";
        output.MaterialResponse = null;
    }

    public static FxParticle Modulate(FxParticle particle, int seed)
    {
        if (particle.Output.MaterialPath.Length == 0 || particle.Output.MaterialResponse is not { } response)
            return particle;
        uint color = particle.Color;
        if (response.ColorVariation > 0)
        {
            uint value = unchecked((uint)(seed * 53 + particle.Layer * 1709 + particle.Id * 4813));
            uint Mod(int shift)
            {
                value = unchecked(value * 1664525 + 1013904223);
                float k = 1 - response.ColorVariation * ((value >> 8) / 16777216f);
                return (uint)MathF.Round(((color >> shift) & 255) * k) << shift;
            }
            color = Mod(16) | Mod(8) | Mod(0);
        }
        float glow = 1 + response.SpeedGlow * Math.Clamp(particle.Velocity.Length() / 10, 0, 1);
        if (response.PulseHz > 0) glow *= .5f + .5f * MathF.Cos(MathF.Tau * particle.Age * response.PulseHz);
        return particle with { Color = color, Opacity = particle.Opacity * (1 - response.Fade * particle.T), EmissionScale = glow };
    }
}
