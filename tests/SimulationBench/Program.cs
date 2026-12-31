using System.Diagnostics;
using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

// Run in Release, once with CUIGUANG_MANAGED=1 and once with the native DLL.
Console.WriteLine($"Simulation backend = {NativeEngine.Backend}");
if (args.Contains("--require-native") && !NativeEngine.Enabled)
    throw new InvalidOperationException("Missing native library");
PhysicsTests.Run();
AnimationTests.Run();
Console.WriteLine("PASS simulation correctness");
if (args.Contains("--check")) return;

static void Measure(string name, Action action, int frames)
{
    for (int i = 0; i < 100; i++) action();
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
}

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
