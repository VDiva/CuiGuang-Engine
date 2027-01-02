using System.Diagnostics;
using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

// Run in Release, once with CUIGUANG_MANAGED=1 and once with the native DLL.
Console.WriteLine($"Simulation backend = {NativeEngine.Backend}");
Console.WriteLine($"Simulation runtime = {Environment.Version}");
if (args.Contains("--require-native") && !NativeEngine.Enabled)
    throw new InvalidOperationException("Missing native library");
// The regression suite itself creates several physics worlds. Run this
// explicit startup probe before the suite has warmed the compiler and solver.
if (args.Contains("--crowd-cold"))
{
    FrameBudgetBench.ColdCrowd(args.Contains("--prewarm-3d"), args.Contains("--prewarm-dynamics"));
    return;
}
PhysicsTests.Run();
CrowdTests.Run();
SpatialBench.Check();
NavigationRefreshBench.Check();
AnimationTests.Run();
FrameBudgetBench.Check();
UiProjectionBench.Check();
VirtualListChecks.Run();
Console.WriteLine("PASS simulation correctness");
if (args.Contains("--check")) return;
if (args.Contains("--ui-virtual"))
{
    VirtualListChecks.Measure();
    return;
}
if (args.Contains("--crowd-stages"))
{
    FrameBudgetBench.Crowd(stages: true);
    NavigationRefreshBench.Run(stages: true);
    return;
}
if (args.Contains("--replan"))
{
    NavigationRefreshBench.Run();
    return;
}
if (args.Contains("--ui-projection"))
{
    UiProjectionBench.Run();
    return;
}

static void Measure(string name, Action action, int frames, int warmup = 100)
{
    for (int i = 0; i < warmup; i++) action();
    var times = new double[frames];
    var allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < frames; i++)
    {
        long now = Stopwatch.GetTimestamp();
        action();
        times[i] = Stopwatch.GetElapsedTime(now).TotalMilliseconds;
    }
    allocated = (GC.GetAllocatedBytesForCurrentThread() - allocated) / frames;
    Array.Sort(times);
    Console.WriteLine($"{name} n={frames} median={times[frames / 2]:F3}ms p95={times[(int)(frames * .95)]:F3}ms alloc={allocated}B/step");
}

if (args.Contains("--obstacles"))
{
    SpatialBench.Obstacles();
    return;
}
if (args.Contains("--tiles-long"))
{
    SpatialBench.TilesLong();
    return;
}
if (args.Contains("--crowd-repeat"))
{
    // Recreate every scene, but keep the process and runtime compilation
    // state alive. Keep the first round visible alongside the warmed rounds.
    for (int round = 1; round <= 3; round++)
    {
        Console.WriteLine($"Round {round}");
        FrameBudgetBench.Crowd();
    }
    return;
}
if (args.Contains("--crowd-long"))
{
    FrameBudgetBench.Crowd();
    return;
}

if (args.Contains("--ui-list"))
{
    FrameBudgetBench.LongList();
    return;
}

if (args.Contains("--crowd"))
{
    // Measure the initial straight paths separately from periodic path replanning.
    foreach (var (count, spacing) in new[] { (128, 2f), (512, 2f), (1024, 2f), (512, .6f) })
    {
        var crowd = new Scene();
        crowd.AddObject(new GameObject("goal") { Position = new(0, 0, 200) });
        for (int j = 0; j < count; j++)
        {
            var npc = new GameObject("agent") { Position = new((j % 32 - 16) * spacing, 0, j / 32 * spacing) };
            npc.Add(new NavAgentComponent { Target = "goal" });
            crowd.AddObject(npc);
        }
        using var play = new PlaySession(crowd);
        play.Start();
        Measure($"Crowd {count} spacing={spacing}", () => play.Step(1f / 60), 48, warmup: 18);
        if (crowd.Objects[1].Position.Z <= 0) throw new InvalidOperationException("Crowd did not advance");
    }
    return;
}

if (args.Contains("--frame"))
{
    // The short hierarchy steps can still be running tier-0 code after 100 iterations.
    FrameBench.Run(static (name, action, frames) => Measure(name, action, frames, warmup: 600));
    return;
}

// Full Step, including input, transform updates, collision resolution and terrain.
var scene = new Scene();
void Add(Vector3 position, bool moving)
{
    var obj = new GameObject("box") { Position = position };
    obj.Add(new ColliderComponent { Static = !moving, Size = Vector3.One });
    if (moving) obj.Add(new RigidBodyComponent { Drag = 0 });
    scene.Objects.Add(obj);
}
for (int i = 0; i < 4096; i++) Add(new(i % 64, 0, i / 64), false);
for (int i = 0; i < 256; i++) Add(new(i % 16 * 4, 1, i / 16 * 4), true);
using (var game = new PlaySession(scene))
{
    game.Start();
    Measure("Physics 4096 static + 256 moving", () => game.Step(Time.fixedDeltaTime), 240);
    if (scene.Objects.Count(o => o.Get<RigidBodyComponent>()?.Grounded == true) != 256)
        throw new InvalidOperationException("Missing ground contacts");
    game.Paused = true;
    Measure("Paused idle 4352 objects", () => game.Step(Time.fixedDeltaTime), 240);
}

// A long corridor shares one sweep interval. Only the moving boxes can make contacts.
scene = new Scene();
for (int i = 0; i < 2048; i++) Add(new(0, 0, i * 2), false);
for (int i = 0; i < 32; i++) Add(new(0, 1, i * 128), true);
using (var game = new PlaySession(scene))
{
    game.Start();
    Measure("Physics corridor 2048 static + 32 moving", () => game.Step(Time.fixedDeltaTime), 240);
    if (scene.Objects.Count(o => o.Get<RigidBodyComponent>()?.Grounded == true) != 32)
        throw new InvalidOperationException("Missing corridor ground contacts");
}

// CPU work on the producer thread before a DirectFrames submission. No GPU or readback.
scene = new Scene();
var template = World.Primitive("立方体");
template.Add(new MeshRendererComponent());
template.Add(new LodGroupComponent());
template.Add(new ColliderComponent { Static = true });
template.MaterialSlots[0] = new MaterialSlot { Roughness = .6f };
for (int i = 0; i < 4096; i++)
{
    var obj = template.Clone();
    obj.Position = new(i % 64, 0, i / 64);
    scene.Objects.Add(obj);
}
var shot = new RenderSnapshot();
// Allow tiered compilation to settle before timing these short captures.
Measure("Render snapshot 4096 mesh owners", () =>
{
    var slot = scene.Objects[0].MaterialSlots[0];
    slot.Roughness = slot.Roughness >= .95f ? .6f : slot.Roughness + .001f;
    shot.Capture(scene);
}, 240, warmup: 640);
if (shot.Scene.Objects.Count != scene.Objects.Count ||
    shot.Scene.Objects[0].MaterialSlots[0].Roughness != scene.Objects[0].MaterialSlots[0].Roughness)
    throw new InvalidOperationException("Stale render snapshot");

// Spawn early in Update, then return the object to the pool between frames.
scene = new Scene();
var pooled = new GameObject("pooled");
scene.Objects.Add(new GameObject("spawner") { Components = { new Spawn(scene, pooled) } });
for (int i = 0; i < 4096; i++)
    scene.Objects.Add(new GameObject("box") { Components = { new MeshRendererComponent() } });
scene.Start();
Measure("Scene update 4096 objects + spawn", () =>
{
    scene.Update(Time.fixedDeltaTime);
    if (scene.Objects[^1] != pooled) throw new InvalidOperationException("Missing spawned object");
    scene.Objects.RemoveAt(scene.Objects.Count - 1);
    scene.NotifyStructureChanged();
}, 240);

// Parse once. Timings include pose evaluation and deformation.
var temp = Directory.CreateTempSubdirectory("cg-animation-");
try
{
    var model = ModelLoader.Load(AnimationTests.Model(temp.FullName, 10000),
        _ => (new byte[] { 255, 255, 255, 255 }, 1, 1));
    var animator = model.Get<AnimatorComponent>()!;
    animator.Start(model);
    animator.Update(model,.1f);
    var frozen=model.Clone();
    var snapshot=frozen.Meshes[0].Vertices.ToArray();
    var buffer=model.Meshes[0].Vertices;
    animator.Update(model,.15f);
    if(buffer==model.Meshes[0].Vertices || snapshot.SequenceEqual(model.Meshes[0].Vertices) ||
        !frozen.Meshes[0].Vertices.SequenceEqual(snapshot))
        throw new InvalidOperationException("Animation buffer reuse or clone isolation failed");
    Measure("Animation 30k skinned + 30k rigid", () => animator.Update(model, Time.fixedDeltaTime), 240);
    if (model.Meshes[0].Vertices.Length != 30000 || model.Meshes[0].Vertices[^1].Position.X <= 0)
        throw new InvalidOperationException("Animation did not advance");
    animator.Loop = false;
    animator.Update(model, 2);
    var pose = model.Meshes.ToArray();
    Measure("Animation clamped 60k", () => animator.Update(model, Time.fixedDeltaTime), 240);
    if (!model.Meshes.SequenceEqual(pose)) throw new InvalidOperationException("Unexpected GPU re-upload");
}
finally { temp.Delete(true); }

sealed class Spawn(Scene scene, GameObject pooled) : Component
{
    public override void Update(GameObject owner, float dt) => scene.AddObject(pooled);
}
