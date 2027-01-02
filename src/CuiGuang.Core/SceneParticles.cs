using System.Numerics;
using System.Runtime.CompilerServices;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Core;

public readonly record struct Particle(Vector3 Position, Vector3 Speed, float Age, float Life, float Size, string Color)
{
    public int Layer { get; init; } = -1;
    /// <summary>Scene layer of the emitter, independent of the graph's output layer.</summary>
    public int SourceLayer { get; init; }
    public Vector3? Tail { get; init; }
    public float Opacity { get; init; } = 1;
    public float DisplaySize => Layer >= 0 ? Size : Size * (1 - Age / Life);
    // Keep the shared output by reference. Neither the texture nor the material
    // parameters are copied for each live particle.
    public FxOutput? Output { get; init; }
    public float EmissionGain { get; init; } = 1;
    public int Seed { get; init; }
    public int FrameIndex => Output?.Frame(Age, Age / Life) ?? 0;
    public Vector3 PlaneX { get; init; }
    public Vector3 PlaneZ { get; init; }
    internal ParticleTrajectory? Trajectory { get; init; }

    internal Particle Evaluate()
    {
        if (Trajectory is not {} motion) return this;
        if(motion.Emission is {} emission)return emission.Evaluate(this,motion);
        return this with
        {
            Position = motion.At(this, Age),
            Tail = motion.Tail < 0 ? null : motion.At(this, Math.Max(0, Age - motion.Tail)),
            Trajectory = null
        };
    }
}

// One immutable descriptor per dense output. For supported paths, Position in
// the internal upload list holds the birth position. CPU readers evaluate the
// same integral on demand, so gameplay never depends on a GPU readback.
internal sealed record ParticleTrajectory(Vector3 Force, float Drag, float Curl, Vector4 Speed, float LastSpeed, float Tail)
{
    internal FxMotion? Field { get; init; }
    internal ParticleEmission? Emission { get; init; }
    internal Matrix4x4 World { get; init; }
    internal Matrix4x4 Inverse { get; init; }
    public static ParticleTrajectory? Create(in FxParticle p, Matrix4x4 world)
    {
        if (p.Output.Style is FxStyle.Ribbon or FxStyle.Beam or FxStyle.Fluid || p.Motion.Updates.Count != 0 ||
            p.Motion.Collision!=FxCollision.None ||
            p.Motion.Interaction!=FxInteraction.None || p.Output.ProjectDistance>0 || p.Curve.Shapes.ContainsKey(FxChannel.Speed) ||
            p.Curve.SpeedTimes != null || p.Curve.Speed.Length != 5 || p.Curve.Easing != FxEasing.Linear) return null;
        var keys = p.Curve.Speed;
        var inverse = Matrix4x4.Identity;
        bool warp = p.Motion.Field!=FxField.None || p.Motion.Targets!=null;
        if(warp && !Matrix4x4.Invert(world,out inverse))return null;
        return new(Vector3.TransformNormal(new Vector3(p.Motion.Wind, p.Motion.Gravity, 0), world),
            p.Motion.Drag, p.Motion.Curl, new(keys[0], keys[1], keys[2], keys[3]), keys[4],
            p.Output.Style is FxStyle.Streak or FxStyle.Lightning ? p.Output.Tail : -1)
            {Field=warp ? p.Motion.Snapshot() : null,World=world,Inverse=inverse};
    }

    public Vector3 At(in Particle p, float t)
    {
        float d = Drag < .001f ? t : (1 - MathF.Exp(-Drag * t)) / Drag;
        float inertia = Drag < .001f ? t*t*.5f : (t-d)/Drag;
        float travel = 0;
        for (int i=0; i<4; i++)
        {
            float span = Math.Clamp(t / p.Life - i*.25f, 0, .25f);
            float next = i == 3 ? LastSpeed : Speed[i + 1];
            travel += span * (Speed[i] + 2*span*(next-Speed[i]));
        }
        travel *= p.Life;
        var position = p.Position + p.Speed * (Drag < .001f ? travel : (1-MathF.Exp(-Drag*travel))/Drag) + Force * inertia;
        if (Curl != 0)
            position += (p.PlaneX*MathF.Sin(p.Seed+4*t) + p.PlaneZ*MathF.Cos(p.Seed-4*t))*Math.Min(1,t*3)*Curl;
        if(Field!=null)
            position=Vector3.Transform(Field.Warp(Vector3.Transform(position,Inverse),t,t/p.Life,p.Seed),World);
        return position;
    }
}

/// <summary>World-space particle simulation shared by the game and editor viewports.</summary>
public sealed partial class SceneParticles
{
    public const int Capacity = 16384;
    readonly List<Particle> particles = [];
    readonly FxStats sampleStats = new();
    internal FxStats PreviewStats => sampleStats;
    internal IReadOnlyList<Particle> DrawItems => particles;
    sealed class EvaluatedList(List<Particle> data) : IReadOnlyList<Particle>
    {
        public int Count => data.Count;
        public Particle this[int index] => data[index].Evaluate();
        public IEnumerator<Particle> GetEnumerator()
        {
            foreach (var item in data) yield return item.Evaluate();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    // The public particle and WPF brush lookup use #RRGGBB. Reuse the exact
    // sampled RGB across emitters, including graphs edited during playback.
    readonly Dictionary<uint, string> graphColors = [];
    // Fractional emission belongs to one live component. Deleted emitters can be collected.
    sealed class Emission
    {
        public float Remainder, Time;
        public FxGraph? Graph;
        public Dictionary<(int Layer,int Id),Vector3>? PreviousAir,CurrentAir;
    }
    readonly ConditionalWeakTable<ParticlesComponent,Emission> emitters = new();

    public IReadOnlyList<Particle> Items { get; }
    public bool BudgetExceeded { get; private set; }
    public FxQuality Quality { get; set; } = FxQuality.High;
    public int LodCulled { get; private set; }
    public SceneParticles() => Items = new EvaluatedList(particles);

    // The direct-present worker must not read a live editor collection. Pixels
    // are immutable, like scene textures. Copy the changing material settings
    // once per output run, not once per particle.
    internal void CaptureFrame(SceneParticles? source)
    {
        particles.Clear();
        if (source == null) return;
        Quality=source.Quality;
        LodCulled=source.LodCulled;
        FxOutput? previous = null, copy = null;
        foreach (var particle in source.particles)
        {
            if (previous != particle.Output)
            {
                previous = particle.Output;
                copy = previous?.Copy();
            }
            particles.Add(particle with { Output = copy });
        }
    }

    public void Reset()
    {
        particles.Clear();
        emitters.Clear();
        graphColors.Clear();
        LodCulled=0;
        BudgetExceeded = false;
    }

    string GraphColor(uint rgb)
    {
        if (graphColors.TryGetValue(rgb, out var text)) return text;
        // Bound the lifetime cost of changing gradients in an editor preview.
        if (graphColors.Count >= 8192) graphColors.Clear();
        return graphColors[rgb] = $"#{rgb:X6}";
    }

    public void Burst(Vector3 position) => Spawn(position,40,4.6f,.72f,6,"#FFE399");

    void Spawn(Vector3 position, int count, float speed, float life, float size, string color, int sourceLayer = 0)
    {
        if (count > Capacity - particles.Count) BudgetExceeded = true;
        count = Math.Min(count,Capacity - particles.Count);
        life = Math.Clamp(life,.02f,60);
        size = Math.Clamp(size,.1f,120);
        for (int i=0; i<count; i++)
        {
            static float R() => Random.Shared.NextSingle();
            var velocity = new Vector3(R()-.5f,R(),R()-.5f) * speed;
            particles.Add(new(position,velocity,0,life,size,color ?? "#FFFFFF"){SourceLayer=sourceLayer});
        }
    }

    public void Step(Scene scene, float dt, GameObject? only = null)
    {
        if (dt <= 0 || !float.IsFinite(dt)) return;
        LodCulled=0;
        BudgetExceeded = false;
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
        if (only != null) Emit(scene,only,dt);
        else foreach (var obj in scene.Objects) Emit(scene,obj,dt);
    }

    void Emit(Scene scene, GameObject obj, float dt)
    {
        if (obj.Get<ParticlesComponent>() is not {} emitter || !obj.ActiveInHierarchy) return;
        var state = emitters.GetValue(emitter,static _ => new Emission());
        if (emitter.Graph is {} graph)
        {
            if (state.Graph != graph) { state.Graph = graph; state.Time = 0; state.CurrentAir?.Clear(); }
            state.Time += dt;
            if (emitter.Loop && state.Time>=graph.Duration)
            {
                state.Time %= graph.Duration;
                state.CurrentAir?.Clear();
            }
            (state.PreviousAir,state.CurrentAir)=(state.CurrentAir,state.PreviousAir);
            state.CurrentAir?.Clear();
            Sample(graph, state.Time, obj.World, obj.Layer,scene,obj,state,dt);
            return;
        }
        state.Graph = null;
        float emit = state.Remainder + Math.Clamp(emitter.Rate,0,10000) * dt;
        if (!float.IsFinite(emit)) return;
        state.Remainder = emit - MathF.Floor(emit);
        if (emit >= 1)
            Spawn(obj.WorldPosition,(int)Math.Min(emit,Capacity),emitter.Speed,emitter.Lifetime,emitter.Size,emitter.Color,obj.Layer);
    }

    /// <summary>Replace the visible set with an exact seek, including frame zero. No simulation step required.</summary>
    public void Preview(FxGraph graph, float seconds, Matrix4x4? world = null, Scene? scene=null, GameObject? owner=null)
    {
        particles.Clear();
        emitters.Clear();
        BudgetExceeded = false;
        LodCulled=0;
        Sample(graph, seconds, world ?? owner?.World ?? Matrix4x4.Identity,owner?.Layer??0,scene,owner);
    }

    void Sample(FxGraph graph, float seconds, Matrix4x4 root, int sourceLayer,Scene? scene, GameObject? owner,
                Emission? live=null,float dt=0)
    {
        sampleStats.Reset();
        if(seconds<0 || seconds>graph.Duration || !float.IsFinite(seconds))return;
        List<(int Layer,int Start,int Count,FxMotion Motion)>? interactions=null;
        CollisionBatch? surfaces=null;
        int surfaceMask=0;
        for(int layer=0;layer<graph.Layers.Count;layer++)
        {
            if(!graph.Layers[layer].Draw.Enabled)continue;
            long started=System.Diagnostics.Stopwatch.GetTimestamp();
            var source=graph.Layers[graph.SourceOf(layer)].Emit;
            bool sceneHit=source.ParentOutput>=0 && source.Trigger==FxTrigger.SceneHit;
            if(sceneHit && scene==null)continue;
            AirFlowComponent? air=null;
            // Live, freely drifting particles integrate the current local velocity.
            // Exact timeline seeks and impact events retain the birth-velocity path.
            var move=graph.Layers[layer].Move;
            if(live!=null && scene!=null && !sceneHit && move.WindInfluence>0 &&
                move.Collision==FxCollision.None && graph.Layers[layer].Draw.ProjectDistance==0)
                foreach(var candidate in scene.Objects)
                    if(candidate.Get<AirFlowComponent>() is { Enabled:true,HasVelocity:true } region && candidate.ActiveInHierarchy)
                    {
                        air=region;
                        break;
                    }
            using var hits=sceneHit ? SceneHits(graph,layer,source,seconds,root,scene!,owner).GetEnumerator() : null;
            var samples=sceneHit ? default : new FxSampler.LayerSamples(graph,layer,seconds,sampleStats);
            int start=particles.Count;
            bool full=false;
            FxMotion? motion=null;
            ParticleTrajectory? trajectory=null;
            var world=root;
            var anchor=root;
            Vector3 previous=default,x=default,z=default,beam=default;
            while(true)
            {
                FxParticle p;
                if(hits!=null)
                {
                    if(!hits.MoveNext())break;
                    p=hits.Current.Particle;
                }
                else if(!samples.TryNext(out p))break;
                if(particles.Count>=Capacity)
                {
                    BudgetExceeded=true;
                    full=true;
                    break;
                }
                if(motion==null)
                {
                    motion=p.Motion;
                    anchor=world=AnchorWorld(source,scene,owner,root);
                    x=Vector3.TransformNormal(Vector3.UnitX,world);
                    z=Vector3.TransformNormal(Vector3.UnitZ,world);
                    if(p.Output.Style==FxStyle.Beam)
                        beam=Find(scene,p.Output.BeamTarget)?.WorldPosition ??
                            Vector3.Transform(new Vector3(p.Output.BeamX,p.Output.BeamY,p.Output.BeamZ),world);
                    if(air==null && !sceneHit && !HasMotionHistory && sampleStats.Requested[layer]>=64)
                    {
                        trajectory=ParticleTrajectory.Create(p,world);
                        if(trajectory!=null && ParticleEmission.Supported(graph,layer) && Matrix4x4.Invert(world,out _))
                        {
                            sampleStats.Live[layer]=Math.Min(sampleStats.Requested[layer],FxSampler.PerOutputLimit);
                            ReserveSlots(graph,p,seconds,trajectory,sourceLayer,x,z);
                            break;
                        }
                    }
                }
                if(!KeepAtQuality(Quality,p.Output,p.Id)) { LodCulled++;continue; }
                if(HasMotionHistory || hits!=null)
                {
                    world=hits!=null ? hits.Current.Impact : ResolveBirthWorld(p,anchor);
                    x=Vector3.TransformNormal(Vector3.UnitX,world);
                    z=Vector3.TransformNormal(Vector3.UnitZ,world);
                }
                if(motion.WindInfluence!=0 && air==null || motion.CurrentInfluence!=0)
                    p=EnvironmentVelocity(p,world,scene,seconds-p.Age,air==null);
                var position = Vector3.Transform(trajectory == null ? p.Position() : p.Origin,world);
                var planeX=x; var planeZ=z;
                // The trail uses the same update stack as the head, even on a nonlinear path.
                Vector3? tail = trajectory != null ? null : p.Output.Style switch
                {
                    FxStyle.Streak or FxStyle.Lightning => Vector3.Transform(p.Position(p.Output.Tail),world),
                    FxStyle.Ribbon when particles.Count>start => previous,
                    FxStyle.Beam => beam,
                    _ => null
                };
                var velocity=Vector3.TransformNormal(p.Velocity,world);
                if(air!=null)
                {
                    var key=(layer,p.Id);
                    var offset=live!.PreviousAir?.GetValueOrDefault(key)??default;
                    var at=position+offset;
                    if(!air.TryGetVelocity(at,out var drift)) drift=WindField.Sample(scene!,at,seconds);
                    drift*=motion.WindInfluence;
                    offset+=drift*Math.Min(p.Age,dt);
                    if(offset!=default) (live.CurrentAir??=new())[key]=offset;
                    position+=offset;
                    velocity+=drift;
                    if(tail.HasValue && p.Output.Style is FxStyle.Streak or FxStyle.Lightning)
                        tail+=offset-drift*Math.Min(p.Output.Tail,p.Age);
                }
                if(scene!=null && (motion.Collision!=FxCollision.None || p.Output.ProjectDistance>0))
                {
                    if(surfaces==null || surfaceMask!=motion.CollisionMask)
                        surfaces=CollisionScene(scene,owner,surfaceMask=motion.CollisionMask,particleSurfaces ??= new());
                    if(!ResolveCollision(p,world,surfaces,ref position,ref planeX,ref planeZ,ref velocity,ref tail))continue;
                }
                particles.Add(new(position, velocity,
                    p.Age,p.Lifetime,p.Radius * 10,GraphColor(p.Color))
                {
                    Layer=p.Layer, SourceLayer=sourceLayer, Opacity=p.Opacity, Tail=tail, Output=p.Output, Seed=p.Id, PlaneX=planeX, PlaneZ=planeZ,
                    EmissionGain=1+p.Output.Emission*p.EmissionScale, Trajectory=trajectory
                });
                previous = position;
            }
            sampleStats.Milliseconds[layer]=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if(motion!=null && particles.Count-start>=2 &&
                (motion.Interaction!=FxInteraction.None || particles[start].Output?.Style==FxStyle.Fluid))
                (interactions??=[]).Add((layer,start,particles.Count-start,motion));
            if(full)break;
        }
        surfaces?.Clear();
        // Charge the neighbour pass to its own output after all layers are sampled.
        if(interactions==null)return;
        foreach(var entry in interactions)
        {
            long begin=System.Diagnostics.Stopwatch.GetTimestamp();
            Interact(entry.Start,entry.Count,entry.Motion);
            sampleStats.Milliseconds[entry.Layer]+=System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
        }
    }
}
