using System.Numerics;
using System.Text.Json.Serialization;
using CuiGuang.Runtime;
using CuiGuang.Studio2D;

namespace CuiGuang.Core;

/// <summary>Plays a Studio2D map using the same fixed-step simulation and pixel renderer as the editor.</summary>
[ComponentDiscriminator("stage2d")]
public sealed class Stage2DComponent : GameComponent
{
    public string Asset { get; set; } = "";
    public int Width { get; set; } = 384;
    public int Height { get; set; } = 216;
    Stage? stage;
    readonly Raster raster = new();
    readonly Simulation actor = new();
    double seconds;

    [JsonIgnore] public Vector2 PlayerPosition => new((float)actor.X, (float)actor.Y);
    [JsonIgnore] public int Collected => actor.Collected.Count;
    [JsonIgnore] public bool Cleared => actor.Cleared;
    [JsonIgnore] public ReadOnlySpan<int> Pixels => raster.Pixels;
    [JsonIgnore] public int FrameWidth => raster.W;
    [JsonIgnore] public int FrameHeight => raster.H;

    public override Component Clone() => new Stage2DComponent { Enabled = Enabled, Asset = Asset, Width = Width, Height = Height };

    public static Stage2DComponent Attach(GameObject owner, ProjectAsset asset)
    {
        if (asset.Extension != ".cg2d" || string.IsNullOrWhiteSpace(asset.Id))
            throw new InvalidDataException("请选择项目内的 .cg2d 资源。");
        using var input = GameFiles.OpenRead(asset.Path);
        _ = Stage.Read(input);
        var component = owner.GetComponent<Stage2DComponent>() ?? owner.Add(new Stage2DComponent());
        component.Asset = asset.Id;
        owner.AssetLinks[".cg2d"] = asset.Id;
        return component;
    }

    public override void Start(GameObject owner)
    {
        if (string.IsNullOrEmpty(Asset)) return;
        using var input = Resources.OpenStream(Asset);
        stage = Stage.Read(input);
        actor.Reset(stage);
        seconds = 0;
        Draw();
    }

    public override void Update(GameObject owner, float dt)
    {
        if (stage == null || dt <= 0) return;
        if (Input.GetKeyDown("R")) actor.Reset(stage);
        if (!actor.Cleared)
            actor.Tick(stage,dt,Math.Sign(Input.GetAxis("Horizontal")),
                Input.GetButtonDown("Jump") || Input.GetKeyDown("W") || Input.GetKeyDown("Up"));
        seconds += dt;
        Draw();
    }

    void Draw()
    {
        var (frame,phase) = stage!.Locate(seconds);
        raster.Resize(Math.Clamp(Width,64,Stage.W), Math.Clamp(Height,48,Stage.H));
        raster.Draw(stage,actor,(int)actor.X,(int)actor.Y-34,seconds,frame,phase,true,false);
    }
}
