using System.Text.Json.Serialization;

namespace CuiGuang.Core;

[JsonConverter(typeof(JsonStringEnumConverter<RenderPath>))]
public enum RenderPath { Forward, Deferred }

[JsonConverter(typeof(JsonStringEnumConverter<RenderPerformance>))]
public enum RenderPerformance { Quality, Balanced, Performance, High60 }

/// <summary>3D material filtering. Atlases, HUD and post processing keep their own samplers.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaterialFiltering>))]
public enum MaterialFiltering { Trilinear, Anisotropic4, Anisotropic8, Anisotropic16 }

/// <summary>Project-level shading and quality defaults. Values are persisted by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RenderPipelinePreset>))]
public enum RenderPipelinePreset { BuiltIn, URP, HDRP, Toon }

/// <summary>GPU budget for native game views. RenderScale remains the upper limit.</summary>
public sealed record DynamicResolutionSettings(int TargetFps = 60, float MinimumScale = .75f)
{
    /// <summary>Use measured GPU P90 with headroom and smaller steps. False keeps the original policy.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdaptiveBudget { get; init; }
}

/// <summary>Desktop pipeline settings shared by the editor viewport and Windows player.</summary>
public sealed record RenderPipelineAsset
{
    public RenderPipelinePreset Preset { get; }
    public RenderPath Path { get; init; } = RenderPath.Forward;
    public RenderPerformance PerformanceMode { get; init; }
    /// <summary>Internal resolution as a fraction of output resolution. HUD and editor tools stay native.</summary>
    public float RenderScale { get; init; } = 1;
    /// <summary>Progressively upload large 3D material maps. Budget excludes first-use previews.</summary>
    public bool StreamMaterialMips { get; init; }
    public int MipUploadKiB { get; init; }=4096;
    /// <summary>Accumulate scaled High60 frames on the display grid when temporal AA and HDR particles are enabled.</summary>
    public bool TemporalUpscale { get; init; }
    /// <summary>Reproject validated screen-space reflection hits in High60 temporal views.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TemporalReflections { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DynamicResolutionSettings? DynamicResolution { get; init; }
    public bool WaterReflections { get; init; } = true;
    public bool Weather { get; init; } = true;
    public bool PostProcessing { get; init; } = true;
    public bool LightTiles { get; init; } = true;
    public MaterialFiltering Filtering { get; init; }
    public bool SmoothCutouts { get; init; }
    public bool HdrParticles { get; init; }
    public bool ContactShadows { get; init; }
    /// <summary>Use centred 256² local shadow views for lights with a small projected footprint.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdaptiveLocalShadows { get; init; }
    /// <summary>Share lighting across matching interior samples on the 4× MSAA deferred path.</summary>
    public bool AdaptiveShading { get; init; }
    /// <summary>Broaden unresolved specular lobes using the shaded normal's screen-space variance.</summary>
    public bool SpecularAA { get; init; }

    public RenderPipelineAsset() : this(RenderPipelinePreset.BuiltIn) { }

    // Apply the preset first, then let JSON supply any individual overrides. Older
    // files without a Preset retain the original path and feature switches.
    [JsonConstructor]
    public RenderPipelineAsset(RenderPipelinePreset preset)
    {
        Preset = preset;
        Path = preset == RenderPipelinePreset.HDRP ? RenderPath.Deferred : RenderPath.Forward;
        WaterReflections = preset is RenderPipelinePreset.BuiltIn or RenderPipelinePreset.HDRP;
        Filtering = preset switch
        {
            RenderPipelinePreset.HDRP => MaterialFiltering.Anisotropic8,
            RenderPipelinePreset.Toon => MaterialFiltering.Anisotropic4,
            _ => MaterialFiltering.Trilinear
        };
        SmoothCutouts = preset == RenderPipelinePreset.HDRP;
        SpecularAA = preset == RenderPipelinePreset.HDRP;
        HdrParticles = preset == RenderPipelinePreset.HDRP;
        Validate();
    }

    public static RenderPipelineAsset ForPreset(RenderPipelinePreset preset) => new(preset);

    public void Validate()
    {
        if (!Enum.IsDefined(Preset)) throw new InvalidDataException("请选择有效的渲染管线。");
        if (!Enum.IsDefined(Path)) throw new InvalidDataException("渲染路径应为前向渲染或延迟渲染。");
        if (!Enum.IsDefined(PerformanceMode)) throw new InvalidDataException("请选择有效的帧率与画质档位。");
        if (!float.IsFinite(RenderScale) || RenderScale is < .5f or > 1)
            throw new InvalidDataException("渲染比例应为 50% 到 100%。");
        if (DynamicResolution is { } dynamic)
        {
            if (dynamic.TargetFps is not (30 or 60 or 90 or 120))
                throw new InvalidDataException("动态分辨率的目标帧率应为 30、60、90 或 120。");
            if (!float.IsFinite(dynamic.MinimumScale) || dynamic.MinimumScale < .5f || dynamic.MinimumScale > RenderScale)
                throw new InvalidDataException("动态分辨率的下限应在 50% 与渲染比例之间。");
        }
        if (!Enum.IsDefined(Filtering)) throw new InvalidDataException("不支持此材质过滤模式。");
    }
}
