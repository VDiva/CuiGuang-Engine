using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Core;

public readonly record struct Particle(Vector3 Position, Vector3 Speed, float Age, float Life, float Size, string Color)
{
    public int Layer { get; init; } = -1;
    public Vector3? Tail { get; init; }
    public float Opacity { get; init; } = 1;
    public float DisplaySize => Layer >= 0 ? Size : Size * (1 - Age / Life);
}

/// <summary>World-space particle simulation shared by the game and editor viewports.</summary>
public sealed class SceneParticles
{
    const int Capacity = 16384;
    readonly List<Particle> particles = [];
    // The public particle and WPF brush lookup use #RRGGBB. Reuse the exact
    // sampled RGB across emitters, including graphs edited during playback.
    readonly Dictionary<uint, string> graphColors = [];
    // Fractional emission belongs to one live component. Deleted emitters can be collected.
    sealed class Emission { public float Remainder, Time; public PlayKit.Effects.FxGraph? Graph; }
    readonly ConditionalWeakTable<ParticlesComponent,Emission> emitters = new();

    public IReadOnlyList<Particle> Items { get; }
    public SceneParticles() => Items = particles.AsReadOnly();

    public void Reset()
    {
        particles.Clear();
        emitters.Clear();
        graphColors.Clear();
    }

    string GraphColor(uint rgb)
    {
        if (graphColors.TryGetValue(rgb, out var text)) return text;
        // Bound the lifetime cost of changing gradients in an editor preview.
        if (graphColors.Count >= 8192) graphColors.Clear();
        return graphColors[rgb] = $"#{rgb:X6}";
    }

    public void Burst(Vector3 position) => Spawn(position,40,4.6f,.72f,6,"#FFE399");

    void Spawn(Vector3 position, int count, float speed, float life, float size, string color)
    {
        count = Math.Min(count,Capacity - particles.Count);
        life = Math.Clamp(life,.02f,60);
        size = Math.Clamp(size,.1f,120);
        for (int i=0; i<count; i++)
        {
            static float R() => Random.Shared.NextSingle();
            var velocity = new Vector3(R()-.5f,R(),R()-.5f) * speed;
            particles.Add(new(position,velocity,0,life,size,color ?? "#FFFFFF"));
        }
    }

    public void Step(Scene scene, float dt, GameObject? only = null)
    {
        if (dt <= 0 || !float.IsFinite(dt)) return;
        // Graph particles are resampled. Drop a contiguous tail in one pass,
        // keeping the swap order below for interleaved legacy emitters.
        int keep = particles.Count;
        while (keep > 0 && particles[keep - 1].Layer >= 0) keep--;
        if (keep < particles.Count) particles.RemoveRange(keep, particles.Count - keep);
        for (int i=particles.Count-1; i>=0; i--)
        {
            var p = particles[i];
            if (p.Layer >= 0 || p.Age + dt >= p.Life)
            {
                particles[i] = particles[^1];
                particles.RemoveAt(particles.Count-1);
            }
            else particles[i] = p with { Age=p.Age+dt, Position=p.Position+p.Speed*dt, Speed=p.Speed-Vector3.UnitY*dt };
        }
        if (only != null) Emit(only,dt);
        else foreach (var obj in scene.Objects) Emit(obj,dt);
    }

    void Emit(GameObject obj, float dt)
    {
        if (obj.Get<ParticlesComponent>() is not {} emitter || !obj.ActiveInHierarchy) return;
        var state = emitters.GetValue(emitter,static _ => new Emission());
        if (emitter.Graph is {} graph)
        {
            if (state.Graph != graph) { state.Graph = graph; state.Time = 0; }
            state.Time += dt;
            if (emitter.Loop) state.Time %= graph.Duration;
            var world = obj.World;
            int previousLayer = -1;
            Vector3 previous = default;
            foreach (var p in PlayKit.Effects.FxSampler.At(graph, state.Time))
            {
                if (particles.Count >= Capacity) break;
                var position = Vector3.Transform(p.Position(),world);
                // The trail uses the same update stack as the head, even on a nonlinear path.
                Vector3? tail = p.Output.Style switch
                {
                    FxStyle.Streak => Vector3.Transform(p.Position(p.Output.Tail),world),
                    FxStyle.Ribbon when previousLayer == p.Layer => previous,
                    _ => null
                };
                particles.Add(new(position, Vector3.TransformNormal(p.Velocity,world),
                    p.Age,p.Lifetime,p.Radius * 10,GraphColor(p.Color)) { Layer=p.Layer, Opacity=p.Opacity, Tail=tail });
                previousLayer = p.Layer;
                previous = position;
            }
            return;
        }
        state.Graph = null;
        float emit = state.Remainder + Math.Clamp(emitter.Rate,0,10000) * dt;
        if (!float.IsFinite(emit)) return;
        state.Remainder = emit - MathF.Floor(emit);
        if (emit >= 1 && particles.Count < Capacity)
            Spawn(obj.WorldPosition,(int)Math.Min(emit,Capacity),emitter.Speed,emitter.Lifetime,emitter.Size,emitter.Color);
    }
}
