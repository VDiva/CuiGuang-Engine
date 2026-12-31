using System.Text.Json.Serialization;

namespace CuiGuang.Core;

[JsonConverter(typeof(JsonStringEnumConverter<RenderPath>))]
public enum RenderPath { Forward, Deferred }

/// <summary>Project-level shading and quality defaults. Values are persisted by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RenderPipelinePreset>))]
public enum RenderPipelinePreset { BuiltIn, URP, HDRP, Toon }

/// <summary>Desktop pipeline settings shared by the editor viewport and Windows player.</summary>
public sealed record RenderPipelineAsset
{
    public RenderPipelinePreset Preset { get; }
    public RenderPath Path { get; init; } = RenderPath.Forward;
    public bool WaterReflections { get; init; } = true;
    public bool Weather { get; init; } = true;
    public bool PostProcessing { get; init; } = true;
    public bool LightTiles { get; init; } = true;

    public RenderPipelineAsset() : this(RenderPipelinePreset.BuiltIn) { }

    // Apply the preset first, then let JSON supply any individual overrides. Older
    // files without a Preset retain the original path and feature switches.
    [JsonConstructor]
    public RenderPipelineAsset(RenderPipelinePreset preset)
    {
        Preset = preset;
        Path = preset == RenderPipelinePreset.HDRP ? RenderPath.Deferred : RenderPath.Forward;
        WaterReflections = preset is RenderPipelinePreset.BuiltIn or RenderPipelinePreset.HDRP;
        Validate();
    }

    public static RenderPipelineAsset ForPreset(RenderPipelinePreset preset) => new(preset);

    public void Validate()
    {
        if (!Enum.IsDefined(Preset)) throw new InvalidDataException("请选择有效的渲染管线。");
        if (!Enum.IsDefined(Path)) throw new InvalidDataException("渲染路径应为前向渲染或延迟渲染。");
    }
}
