using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;

static class TwoDChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
    }

    public static void Run(string folder, List<string> logs)
    {
        string path = Path.Combine(folder, "SpriteEvents.cs");
        File.WriteAllText(path, """
            public class SpriteEvents : Behaviour
            {
                void OnCollisionEnter2D(Collision2D hit) => Debug.Log("land:" + hit.Other.Name + ":" + hit.Collider.Terrain.SolidLayer);
                void OnTriggerEnter2D(Collider2DComponent other) => Debug.Log(other.Owner.Name + ":" + other.Shape);
                void OnTriggerStay2D() => Debug.Log("stay2D");
                void OnTriggerExit2D(GameObject other) => Debug.Log("left:" + other.Name);
            }
            """);
        var compiled = GameCompiler.Compile([path]);
        Check(compiled.Assembly != null, string.Join(" / ", compiled.Issues.Select(issue => issue.Message)));
        using var scripts = new ScriptLibrary(compiled.Assembly!);
        var scene = World.Create(empty: true);
        var owner = new GameObject("sprite") { Position = new(1.5f, 3, 7) };
        var animation = owner.Add(new SpriteRendererComponent
        {
            Texture = "Assets/atlas.png", AtlasColumns = 3, FrameSequence = "2:0.05,0:0.2,1:0.1", Loop = false
        });
        owner.Add(new Rigidbody2DComponent());
        owner.Add(new Collider2DComponent { Shape = CollisionShape2D.Circle });
        owner.Add(new ScriptComponent { ClassName = "SpriteEvents" });
        scene.AddObject(owner);
        var tiles = new GameObject("map");
        var map = tiles.Add(new TilemapComponent { AtlasColumns = 4, Tiles = "0,1,2/3,-1,-1|-1,2", SolidLayer = 0 });
        scene.AddObject(tiles);
        var sensor = new GameObject("sensor") { Position = new(1.5f, 3, -2), Rotation = new(0, 0, 25) };
        sensor.Add(new Collider2DComponent { Trigger = true, Shape = CollisionShape2D.Circle, Offset = new(9, 0) });
        sensor.Add(new Collider2DComponent { Trigger = true, Size = new(1, .3f) });
        scene.AddObject(sensor);
        Check(map.Width == 3 && map.Height == 2 && map.Layers == 2 && map.GetTile(1, 0, 1) == 2, "map layout");
        map.Resize(6, 4, 3);
        map.SetTile(5, 3, 2, 2);
        Check(map.GetTile(1, 0, 1) == 2 && map.GetTile(3, 1, 2) == -1, "map resize preserves old layers");
        var clone = (TilemapComponent)map.Clone();
        clone.Clear();
        Check(map.GetTile(5, 3, 2) == 2, "clone tile storage");
        Check(World.Pick(scene, new(5.5f, 3.5f, 20), -Vector3.UnitZ) == tiles &&
            World.Pick(scene, new(1.5f, 3, 20), -Vector3.UnitZ) == owner, "2D editor picking");
        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        animation.Update(owner, .06f);
        Check(animation.CurrentFrame == 0 && snapshot.Scene.Objects.Single(o => o.Name == "sprite")
            .Get<SpriteRendererComponent>()!.CurrentFrame == 2, "variable frames and render snapshot");
        animation.Update(owner, .12f);
        Check(animation.CurrentFrame == 0, "long frame");
        animation.Update(owner, .2f);
        Check(animation.CurrentFrame == 1 && !animation.Playing, "animation stops at final frame");
        animation.Play(true);
        string file = Path.Combine(folder, "sprites.cgs");
        SceneFile.Save(scene, file);
        foreach (bool bepu in new[] { false, true })
        {
            logs.Clear();
            var loaded = SceneFile.Load(file);
            var hero = loaded.Objects.Single(o => o.Name == "sprite");
            var body = hero.Get<Rigidbody2DComponent>()!;
            Check(loaded.Objects.Single(o => o.Name == "map").Get<TilemapComponent>()!.GetTile(5, 3, 2) == 2 &&
                hero.Get<SpriteRendererComponent>() is { CurrentFrame: 2, Texture: "Assets/atlas.png" }, "scene round-trip");
            using var game = new PlaySession(loaded);
            game.Start(scripts);
            game.Physics.UseBepu3D = bepu;
            int contact3D = 0, contact2D = 0;
            game.ContactEntered += (a, b, trigger) => contact3D++;
            game.ContactEntered2D += (a, b, trigger) => { if (a == hero) contact2D++; };
            for (int step = 0; step < 100; step++) game.Step(Time.fixedDeltaTime);
            Check(body.Grounded && Math.Abs(hero.Position.Y - 1.5f) < .001f && hero.Position.Z == 7,
                "XY terrain and independent Z");
            Check(contact3D == 0 && contact2D == 2 && logs.Contains("sensor:Box") && logs.Contains("stay2D") &&
                logs.Contains("left:sensor") && logs.Count(item => item == "land:map:0") == 1,
                $"separate 2D contact events: {string.Join(',', logs)}");
            body.AddImpulse(new(0, 5));
            game.Step(Time.fixedDeltaTime);
            Check(!body.Grounded && hero.Position.Y > 1.5f, "2D impulse");
        }
        Console.WriteLine("PASS  sprite animation, editing, tile layers, scene round-trip, XY physics and 2D script contacts");
    }
}
