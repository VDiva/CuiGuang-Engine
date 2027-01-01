using System.Text.Json;
using CuiGuang.Core;

internal static class ResolutionTests
{
    public static void Run()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        var fixedScale = JsonSerializer.Deserialize<RenderPipelineAsset>("{}")!;
        Check(fixedScale.DynamicResolution == null, "Old project should not change resolution");
        var asset = fixedScale with { DynamicResolution = new(60, .72f) };
        asset.Validate();
        Check(JsonSerializer.Deserialize<RenderPipelineAsset>(JsonSerializer.Serialize(asset)) == asset,
            "Resolution settings round trip");
        foreach (var invalid in new DynamicResolutionSettings[]
                 { new(-1), new(60, float.NaN), new(60,.4f), new(60,.95f) })
        {
            try
            {
                (asset with { RenderScale = .9f, DynamicResolution = invalid }).Validate();
                throw new Exception("Invalid resolution accepted");
            }
            catch (InvalidDataException) { }
        }

        var control = new ResolutionController();
        int frame = 0;
        float Sample(double ms) => control.Update(asset, ++frame, frame - 1, ms);
        Check(Sample(99) == 1 && Sample(99) == 1, "Consumed sample from previous view");
        for (int i = 0; i < 5; i++) Check(Sample(20) == 1, "Dropped scale too early");
        for (int i = 0; i < 12; i++)
            Check(control.Update(asset, frame, frame - 1, 20) == 1, "Counted a stale query twice");
        Check(Sample(double.NaN) == 1 && Sample(20) == .85f, "Missing GPU overload response");
        for (int i = 0; i < 31; i++) Check(Sample(50) == .85f, "Resize cooldown");
        for (int i = 0; i < 100; i++) Sample(50);
        Check(Sample(50) == .72f, "Minimum render scale");
        for (int i = 0; i < 89; i++) Check(Sample(5) == .72f, "Recovered too early");
        Check(Sample(5) == .75f, "Single-tier recovery");
        for (int i = 0; i < 300; i++) Sample(5);
        Check(Sample(5) == 1, "Did not restore maximum");
        asset = asset with { RenderScale = .8f };
        Check(Sample(50) == .8f, "Manual scale change");
        Check(control.Update(fixedScale, frame, frame - 1, 99) == 1, "Disable dynamic resolution");
        Console.WriteLine("PASS  Dynamic resolution / stale samples / cooldown / bounds / recovery");
    }
}
