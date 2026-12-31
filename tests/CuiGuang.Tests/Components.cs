using System.IO.Compression;
using System.Numerics;
using CuiGuang.Core;

internal static class ComponentTests
{
    sealed class Callback(Action<GameObject>? start = null, Action<GameObject>? update = null) : Component
    {
        public override void Start(GameObject owner) => start?.Invoke(owner);
        public override void Update(GameObject owner, float dt) => update?.Invoke(owner);
    }

    internal static void Run(string directory)
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        var path = Path.Combine(directory, "组件.cgs");
        var scene = World.Create(false);
        var actor = scene.Objects.Last();
        actor.Position = new Vector3(1, 3, 4);
        actor.Rotation = new Vector3(2, 0, 6);
        var spin = new RotateComponent { DegreesPerSecond = -90 };
        var bob = new BobComponent { Height = .5f, Speed = MathF.PI, Enabled = false };
        actor.Components.AddRange([spin, bob]);
        SceneFile.Save(scene, path);
        var play = scene.Clone();
        var clone = play.Objects.Last();
        play.Start();
        play.Update(.5f);
        Require(clone.Rotation == new Vector3(2, -45, 6) && clone.Position == actor.Position, "Rotate and disabled bob");
        clone.Components[1].Enabled = true;
        clone.Position = new(1, 5, 4);
        play.Update(.5f);
        Require(clone.Position == new Vector3(1, 5.5f, 4), "Start when enabled");
        clone.Enabled = false;
        play.Update(.5f);
        Require(clone.Rotation.Y == -90 && clone.Position.Y == 5.5f, "Disabled owner");
        clone.Enabled = true;
        play.Update(1f);
        Require(clone.Position.Y == 4.5f, "Hover relative to start position");
        Require(!bob.Enabled && actor.Rotation.Y == 0 && !ReferenceEquals(clone.Components[0], spin), "Clone isolation");

        var loaded = SceneFile.Load(path);
        var copy = loaded.Objects.Last();
        Require(copy.Components is [RotateComponent { DegreesPerSecond: -90 }, BobComponent { Height: .5f, Speed: MathF.PI, Enabled: false }],
            "Polymorphic serialization");
        copy.Components[1].Enabled = true;
        loaded.Start();
        loaded.Update(.5f);
        Require(copy.Position.Y == 3.5f && copy.Rotation.Y == -45, "Loaded components execute");

        var changing = new Scene();
        var events = new List<string>();
        GameObject Trace(string name) => new(name) { Components = { new Callback(
            _ => events.Add("start " + name), _ => events.Add(name)) } };
        var removed = Trace("removed");
        var first = new GameObject("first");
        first.Add(new Callback(start: _ => changing.RemoveObject(removed), update: self =>
        {
            changing.RemoveObject(self);
            changing.AddObject(Trace("spawned"));
        }));
        changing.Objects.AddRange([first, removed, Trace("a"), Trace("b")]);
        changing.Start();
        Require(events.SequenceEqual(["start a", "start b"]), "Start skips removed owners and visits shifted siblings");
        events.Clear();
        var late = new GameObject("late");
        late.Add(new Callback(start: self =>
        {
            self.Components.Clear();
            self.Add(new Callback(update: _ => events.Add("replacement")));
        }, update: _ => events.Add("detached")));
        changing.AddObject(late);
        changing.Update(.1f);
        Require(events.SequenceEqual(["a", "b"]), "Update skips detached components and defers additions");
        events.Clear();
        changing.Update(.1f);
        Require(events.SequenceEqual(["a", "b", "replacement", "start spawned", "spawned"]),
            "New components and objects run on the next frame in scene order");

        // CGS1 objects before components were added have no Components member.
        using (var file = File.Create(path))
        using (var packed = new GZipStream(file, CompressionLevel.Fastest))
        using (var writer = new BinaryWriter(packed))
        {
            writer.Write(0x31534743); writer.Write("Legacy");
            writer.Write(1f); writer.Write(true); writer.Write(2);
            writer.Write("""{"Name":"Main","Source":"camera"}"""); writer.Write(0);
            writer.Write("""{"Name":"Sun","Source":"light"}"""); writer.Write(0);
        }
        Require(SceneFile.Load(path).Objects.All(o => o.Components.Count == 0), "Legacy CGS1 defaults");
        Console.WriteLine("PASS  C# components / activation / clone / persistence / legacy CGS1");
    }
}
