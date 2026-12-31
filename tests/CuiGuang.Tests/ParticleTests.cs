using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

internal static class ParticleTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        var graph = new FxGraph();
        var layer = graph.Add("trail", FxStyle.Ribbon);
        layer.Emit.Burst = 2;
        layer.Emit.Rate = 0;
        layer.Life.Start = "#010003";
        layer.Life.End = "#03fe07";
        layer.Life.ColorMix = [.5f, .5f, .5f, .5f, .5f];
        var first = new GameObject("first") { Components = { new ParticlesComponent { Graph = graph } } };
        var second = first.Clone();
        second.Position = Vector3.UnitX;
        var legacy = new GameObject("legacy")
        {
            Components = { new ParticlesComponent { Rate = 4, Color = "#80442211" } }
        };
        var scene = new Scene { Objects = { first, legacy, second } };
        var particles = new SceneParticles();
        var items = particles.Items;
        particles.Step(scene, .25f);
        var color = items[0].Color;
        Check(items.Count == 5 && color == "#027F05" && ReferenceEquals(color, items[4].Color) &&
            items[2] is { Layer: -1, Color: "#80442211" }, "Graph RGB reuse and legacy ARGB in emitter order");
        Check(items[0].Tail == null && items[1].Tail == items[0].Position &&
            items[3].Tail == null && items[4].Tail == items[3].Position, "Ribbon tails remain local to each emitter");

        particles.Burst(Vector3.Zero);
        layer.Life.Start = layer.Life.End = "#00ab01";
        particles.Step(scene, .25f);
        Check(items.Count == 46 && items.Count(p => p.Color == "#FFE399") == 40 &&
            items.Count(p => p.Color == "#00AB01") == 2 && ReferenceEquals(items[^1].Color, color),
            "Live edits recolor only the edited graph and preserve existing bursts");
        particles.Reset();
        particles.Step(scene, .25f, second);
        Check(items.Count == 2 && items[0].Age == .25f && items[0].Color == color,
            "Single-emitter preview restarts after reset");
        Console.WriteLine("PASS  Graph particle colors / live edits / mixed emitters / ribbon tails");
    }
}
