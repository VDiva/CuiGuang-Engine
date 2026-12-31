using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

static class FrameBench
{
    public static void Run(Action<string, Action, int> measure)
    {
        var rigs = new (GameObject Root, GameObject Tip)[512];
        for (int i = 0; i < rigs.Length; i++)
        {
            var root = new GameObject("root");
            var tip = root;
            for (int j = 0; j < 4; j++)
                tip = new GameObject("joint") { Parent = tip, Position = Vector3.UnitY };
            rigs[i] = (root, tip);
        }
        measure("Hierarchy 512 moving rigs", () =>
        {
            foreach (var (root, tip) in rigs)
            {
                root.Position += Vector3.UnitX;
                if (tip.WorldPosition != root.Position + Vector3.UnitY * 4)
                    throw new InvalidOperationException("Stale child position");
            }
        }, 240);
        measure("Hierarchy 512 activation changes", () =>
        {
            foreach (var (root, tip) in rigs)
            {
                root.Enabled = !root.Enabled;
                if (tip.ActiveInHierarchy != root.Enabled)
                    throw new InvalidOperationException("Stale child activation");
            }
        }, 240);

        var scene = new Scene();
        var terrain = new GameObject("columns");
        var map = terrain.Add(new TilemapComponent { SolidLayer = 0 });
        map.Resize(96, 64);
        scene.AddObject(terrain);
        for (int x = 0; x < map.Width; x += 2)
        {
            for (int y = 0; y < map.Height; y++) map.SetTile(x, y, 0);
            var box = new GameObject("box") { Position = new(x + .5f, map.Height + .5f, 0) };
            box.Add(new Rigidbody2DComponent());
            box.Add(new Collider2DComponent());
            scene.AddObject(box);
        }
        using (var play = new PlaySession(scene))
        {
            play.Start();
            measure("Physics2D 3072 tile runs + 48 bodies", () => play.Step(Time.fixedDeltaTime), 240);
            if (scene.Objects.Count(o => o.Get<Rigidbody2DComponent>()?.Grounded == true) != 48)
                throw new InvalidOperationException("Missing tile contacts");
            for (int i = 1; i < scene.Objects.Count; i++) scene.Objects[i].Enabled = false;
            measure("Physics2D 3072 static tile runs", () => play.Step(Time.fixedDeltaTime), 240);
        }

        var fx = new Scene();
        for (int i = 0; i < 16; i++)
        {
            var emitter = new GameObject("helix") { Position = new(i, 0, 0) };
            emitter.Add(new ParticlesComponent { Graph = FxPresets.Create(6) });
            fx.AddObject(emitter);
        }
        var particles = new SceneParticles();
        measure("Particles 16 helix emitters", () => particles.Step(fx, 1f / 60), 240);
        if (!particles.Items.Any(p => p.Tail.HasValue))
            throw new InvalidOperationException("Missing helix trails");
    }
}
