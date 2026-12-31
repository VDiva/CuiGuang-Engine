using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

public readonly record struct Particle(Vector3 Position, Vector3 Speed, float Age, float Life, float Size, string Color);

/// <summary>World-space particle simulation shared by the game and editor viewports.</summary>
public sealed class SceneParticles
{
    const int Capacity = 2400;
    readonly List<Particle> particles = [];
    // Fractional emission belongs to one live component. Deleted emitters can be collected.
    sealed class Emission { public float Remainder; }
    readonly ConditionalWeakTable<ParticlesComponent,Emission> emitters = new();

    public IReadOnlyList<Particle> Items { get; }
    public SceneParticles() => Items = particles.AsReadOnly();

    public void Reset()
    {
        particles.Clear();
        emitters.Clear();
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
        for (int i=particles.Count-1; i>=0; i--)
        {
            var p = particles[i];
            if (p.Age + dt >= p.Life)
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
        float emit = state.Remainder + Math.Clamp(emitter.Rate,0,10000) * dt;
        if (!float.IsFinite(emit)) return;
        state.Remainder = emit - MathF.Floor(emit);
        if (emit >= 1 && particles.Count < Capacity)
            Spawn(obj.WorldPosition,(int)Math.Min(emit,Capacity),emitter.Speed,emitter.Lifetime,emitter.Size,emitter.Color);
    }
}
