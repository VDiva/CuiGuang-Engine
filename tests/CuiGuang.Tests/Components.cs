using System.IO.Compression;
using System.Numerics;
using CuiGuang.Core;

internal static class ComponentTests
{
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
