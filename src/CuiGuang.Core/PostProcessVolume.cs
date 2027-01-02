using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>Immutable look shared by volumes, scripts and render snapshots. Exposure is in stops.</summary>
public sealed record PostProcessProfile
{
    public float Exposure { get; init; }
    public bool AutoExposure { get; init; }
    public float MinExposure { get; init; } = -4;
    public float MaxExposure { get; init; } = 4;
    public float AdaptationSpeed { get; init; } = 2;
    public float AdaptationDownSpeed { get; init; }
    public float ExposureLowPercent { get; init; }
    public float ExposureHighPercent { get; init; } = 100;
    public float MeterCenterWeight { get; init; }
    public float LocalExposure { get; init; }
    public float Saturation { get; init; } = 1;
    public float Contrast { get; init; } = 1;
    public float Temperature { get; init; }
    public Vector3 ColorFilter { get; init; } = Vector3.One;
    public float Vignette { get; init; } = 1;
    public float Bloom { get; init; } = 1;
    public float BloomThreshold { get; init; } = 1;
    public float BloomScatter { get; init; } = .6f;
    public Vector3 BloomTint { get; init; } = Vector3.One;
    public float AmbientOcclusion { get; init; } = 1;
    public float Reflections { get; init; }
    public float FogDensity { get; init; } = 1;
    public Vector3 FogTint { get; init; } = Vector3.One;
    public float FocusDistance { get; init; } = 6;
    public float Aperture { get; init; }
    public bool Fxaa { get; init; }
    public bool TemporalAA { get; init; }
    /// <summary>Scale history contribution for scenes with rapidly moving fine detail.</summary>
    public float TemporalHistory { get; init; } = 1;
    public float Sharpen { get; init; }
    public float MotionBlur { get; init; }
    public float FilmGrain { get; init; }
    public float ChromaticAberration { get; init; }
    public Vector3 ShadowsTint { get; init; } = Vector3.One;
    public Vector3 MidtonesTint { get; init; } = Vector3.One;
    public Vector3 HighlightsTint { get; init; } = Vector3.One;
    public string LutPath { get; init; } = "";
    public float LutStrength { get; init; } = 1;

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, IncludeFields = true, PropertyNameCaseInsensitive = true
    };

    public static PostProcessProfile Load(string path)
    {
        using var file = GameFiles.OpenRead(path);
        return Read(file);
    }

    internal static PostProcessProfile Read(Stream file)
    {
        if (file.Length > 65536) throw new InvalidDataException("后处理配置超过 64 KB。");
        return JsonSerializer.Deserialize<PostProcessProfile>(file, Options)
            ?? throw new InvalidDataException("后处理配置无效。");
    }

    public void Save(string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

/// <summary>Box distance and fade are in local units. Higher priorities blend last.</summary>
public sealed class PostProcessVolumeComponent : Component
{
    public bool IsGlobal { get; set; } = true;
    public Vector3 Size { get; set; } = new(10);
    public float BlendDistance { get; set; } = 2;
    public float Weight { get; set; } = 1;
    public int Priority { get; set; }
    public string ProfilePath { get; set; } = "";
    public PostProcessProfile Profile { get; set => field = value ?? new(); } = new();
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureMap? ColorLut { get; private set; }

    internal void CopyLook(PostProcessVolumeComponent other)
    {
        ProfilePath = other.ProfilePath;
        Profile = other.Profile;
        ColorLut = other.ColorLut;
    }

    // Expose scalar fields to the native inspector. Editing a linked look makes
    // a local copy so another volume using the same asset is never mutated.
    void Local(PostProcessProfile profile)
    {
        if (profile.LutPath != Profile.LutPath) ColorLut = null;
        Profile = profile;
        ProfilePath = "";
    }

    [JsonIgnore] public float Exposure { get => Profile.Exposure; set => Local(Profile with { Exposure = value }); }
    [JsonIgnore] public bool AutoExposure { get => Profile.AutoExposure; set => Local(Profile with { AutoExposure = value }); }
    [JsonIgnore] public float MinExposure { get => Profile.MinExposure; set => Local(Profile with { MinExposure = value }); }
    [JsonIgnore] public float MaxExposure { get => Profile.MaxExposure; set => Local(Profile with { MaxExposure = value }); }
    [JsonIgnore] public float AdaptationSpeed { get => Profile.AdaptationSpeed; set => Local(Profile with { AdaptationSpeed = value }); }
    [JsonIgnore] public float AdaptationDownSpeed { get => Profile.AdaptationDownSpeed; set => Local(Profile with { AdaptationDownSpeed = value }); }
    [JsonIgnore] public float ExposureLowPercent { get => Profile.ExposureLowPercent; set => Local(Profile with { ExposureLowPercent = value }); }
    [JsonIgnore] public float ExposureHighPercent { get => Profile.ExposureHighPercent; set => Local(Profile with { ExposureHighPercent = value }); }
    [JsonIgnore] public float MeterCenterWeight { get => Profile.MeterCenterWeight; set => Local(Profile with { MeterCenterWeight = value }); }
    [JsonIgnore] public float LocalExposure { get => Profile.LocalExposure; set => Local(Profile with { LocalExposure = value }); }
    [JsonIgnore] public float Saturation { get => Profile.Saturation; set => Local(Profile with { Saturation = value }); }
    [JsonIgnore] public float Contrast { get => Profile.Contrast; set => Local(Profile with { Contrast = value }); }
    [JsonIgnore] public float Temperature { get => Profile.Temperature; set => Local(Profile with { Temperature = value }); }
    [JsonIgnore] public Vector3 ColorFilter { get => Profile.ColorFilter; set => Local(Profile with { ColorFilter = value }); }
    [JsonIgnore] public float Vignette { get => Profile.Vignette; set => Local(Profile with { Vignette = value }); }
    [JsonIgnore] public float Bloom { get => Profile.Bloom; set => Local(Profile with { Bloom = value }); }
    [JsonIgnore] public float BloomThreshold { get => Profile.BloomThreshold; set => Local(Profile with { BloomThreshold = value }); }
    [JsonIgnore] public float BloomScatter { get => Profile.BloomScatter; set => Local(Profile with { BloomScatter = value }); }
    [JsonIgnore] public Vector3 BloomTint { get => Profile.BloomTint; set => Local(Profile with { BloomTint = value }); }
    [JsonIgnore] public float AmbientOcclusion { get => Profile.AmbientOcclusion; set => Local(Profile with { AmbientOcclusion = value }); }
    [JsonIgnore] public float Reflections { get => Profile.Reflections; set => Local(Profile with { Reflections = value }); }
    [JsonIgnore] public float FogDensity { get => Profile.FogDensity; set => Local(Profile with { FogDensity = value }); }
    [JsonIgnore] public Vector3 FogTint { get => Profile.FogTint; set => Local(Profile with { FogTint = value }); }
    [JsonIgnore] public float FocusDistance { get => Profile.FocusDistance; set => Local(Profile with { FocusDistance = value }); }
    [JsonIgnore] public float Aperture { get => Profile.Aperture; set => Local(Profile with { Aperture = value }); }
    [JsonIgnore] public bool Fxaa { get => Profile.Fxaa; set => Local(Profile with { Fxaa = value }); }
    [JsonIgnore] public bool TemporalAA { get => Profile.TemporalAA; set => Local(Profile with { TemporalAA = value }); }
    [JsonIgnore] public float TemporalHistory { get => Profile.TemporalHistory; set => Local(Profile with { TemporalHistory = value }); }
    [JsonIgnore] public float Sharpen { get => Profile.Sharpen; set => Local(Profile with { Sharpen = value }); }
    [JsonIgnore] public float MotionBlur { get => Profile.MotionBlur; set => Local(Profile with { MotionBlur = value }); }
    [JsonIgnore] public float FilmGrain { get => Profile.FilmGrain; set => Local(Profile with { FilmGrain = value }); }
    [JsonIgnore] public float ChromaticAberration { get => Profile.ChromaticAberration; set => Local(Profile with { ChromaticAberration = value }); }
    [JsonIgnore] public Vector3 ShadowsTint { get => Profile.ShadowsTint; set => Local(Profile with { ShadowsTint = value }); }
    [JsonIgnore] public Vector3 MidtonesTint { get => Profile.MidtonesTint; set => Local(Profile with { MidtonesTint = value }); }
    [JsonIgnore] public Vector3 HighlightsTint { get => Profile.HighlightsTint; set => Local(Profile with { HighlightsTint = value }); }
    [JsonIgnore] public string LutPath { get => Profile.LutPath; set => Local(Profile with { LutPath = value }); }
    [JsonIgnore] public float LutStrength { get => Profile.LutStrength; set => Local(Profile with { LutStrength = value }); }

    public float Influence(Matrix4x4 world, Vector3 cameraPosition)
    {
        float weight = float.IsFinite(Weight) ? Math.Clamp(Weight, 0, 1) : 0;
        if (!Enabled || weight == 0) return 0;
        if (IsGlobal) return weight;
        if (!Matrix4x4.Invert(world, out var inverse)) return 0;
        Vector3 outside = Vector3.Abs(Vector3.Transform(cameraPosition, inverse)) - Vector3.Abs(Size) * .5f;
        float distance = Vector3.Max(outside, Vector3.Zero).Length();
        if (distance == 0) return weight;
        if (!(BlendDistance > 0) || !float.IsFinite(distance) || !float.IsFinite(BlendDistance)) return 0;
        float t = Math.Clamp(1-distance/BlendDistance, 0, 1);
        return weight*t*t*(3-2*t);
    }

    internal static string AssetPath(string name, string extension)
    {
        string path = name.Replace('\\','/').Trim();
        if (!path.StartsWith("Assets/", StringComparison.Ordinal)) path = "Assets/" + path;
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || !RuntimeAssets.IsRuntimePath(path))
            throw new InvalidDataException($"请指定 Assets/ 下的 {extension} 文件。");
        return path;
    }

    /// <summary>Resolves both files atomically. A standalone scene retains its embedded look.</summary>
    public void RefreshProfile(string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(ProfilePath) && string.IsNullOrWhiteSpace(Profile.LutPath))
        {
            ColorLut = null;
            return;
        }
        if (string.IsNullOrWhiteSpace(projectRoot)) throw new InvalidDataException("请先打开后处理配置所在的项目。");
        var root = Path.GetFullPath(projectRoot);
        var profile = Profile;
        if (!string.IsNullOrWhiteSpace(ProfilePath))
        {
            using var stream = RuntimeAssets.OpenStream(root, AssetPath(ProfilePath,".cgvolume"));
            profile = PostProcessProfile.Read(stream);
        }
        TextureMap? lut = null;
        if (!string.IsNullOrWhiteSpace(profile.LutPath))
        {
            using var stream = RuntimeAssets.OpenStream(root, AssetPath(profile.LutPath,".cube"));
            lut = ReadCube(stream, profile.LutPath);
        }
        Profile = profile;
        ColorLut = lut;
    }

    // The .cube order is red fastest, green second, blue slowest. Store a
    // horizontal strip of blue slices for trilinear sampling with two 2D taps.
    static TextureMap ReadCube(Stream stream, string name)
    {
        if (stream.Length > 16*1024*1024) throw new InvalidDataException("调色表超过 16 MB。");
        using var input = new StreamReader(stream);
        int size = 0, count = 0;
        byte[] data = [];
        static InvalidDataException Invalid() => new("需要 2–64 阶、输入范围 0–1 的三维 .cube 调色表。");
        static float Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            && float.IsFinite(v) ? v : throw Invalid();
        while (input.ReadLine() is { } line)
        {
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0] == "TITLE") continue;
            if (parts[0] == "LUT_3D_SIZE")
            {
                if (size != 0 || parts.Length != 2 || !int.TryParse(parts[1],out size) || size is < 2 or > 64)
                    throw Invalid();
                data = new byte[size*size*size*4];
                continue;
            }
            if (parts[0] is "DOMAIN_MIN" or "DOMAIN_MAX")
            {
                float expected = parts[0] == "DOMAIN_MIN" ? 0 : 1;
                if (parts.Length != 4 || parts.Skip(1).Any(s => Number(s) != expected)) throw Invalid();
                continue;
            }
            if (parts.Length != 3 || count >= size*size*size) throw Invalid();
            int index = (count%size + (count/size%size)*size*size + (count/(size*size))*size)*4;
            for (int i=0; i<3; i++) data[index+2-i] = (byte)MathF.Round(Math.Clamp(Number(parts[i]),0,1)*255);
            data[index+3] = 255;
            count++;
        }
        if (size == 0 || count != size*size*size) throw Invalid();
        return new TextureMap(name, size*size, size, data);
    }

    public override void Update(GameObject owner, float dt) { }
}
