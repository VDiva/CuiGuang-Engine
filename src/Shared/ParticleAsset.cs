using System.IO;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Editor;

internal static class ParticleAsset
{
    public static void Apply(string path, GameObject target)
    {
        // Keep the complete graph in the scene. Scalar fields describe the first
        // output for compatibility with scenes opened by earlier editors.
        var graph = FxGraph.Load(path);
        var output = graph.Layers.FirstOrDefault(layer => layer.Draw.Enabled)?.Draw
            ?? throw new InvalidDataException("请先在特效中启用一个渲染节点。");
        var life = graph.Layers[output.From].Life;
        var motion = graph.Layers[life.From].Move;
        var source = graph.Layers[motion.From].Emit;
        var particles = target.Components.OfType<ParticlesComponent>().FirstOrDefault()
            ?? target.Add(new ParticlesComponent());
        particles.Enabled = true;
        particles.Graph = graph;
        particles.Rate = source.Rate;
        particles.Lifetime = source.Lifetime;
        particles.Speed = source.Speed;
        particles.Size = output.Scale * life.Size.Max() * 10;
        particles.Color = life.Start;
    }
}
