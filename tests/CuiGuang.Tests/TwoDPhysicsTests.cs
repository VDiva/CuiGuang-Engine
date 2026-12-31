using System.Numerics;
using CuiGuang;
using CuiGuang.Core;

internal static class TwoDPhysicsTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    internal static void Run()
    {
        var scene = new Scene();
        GameObject Box(float x, float y)
        {
            var box = new GameObject("box") { Position = new(x, y, 0) };
            box.Add(new Collider2DComponent());
            scene.AddObject(box);
            return box;
        }
        var wall = Box(0, 0);
        for (int i = 1; i <= 64; i++) Box(.01f * i, i * 2);
        var sensor = Box(.8f, 0);
        var trigger = sensor.Get<Collider2DComponent>()!;
        trigger.Trigger = true;
        using var game = new PlaySession(scene);
        game.Start();
        int enter = 0, stay = 0, exit = 0;
        game.ContactEntered2D += (a, b, t) => { if (a == wall && b == sensor && t) enter++; };
        game.ContactStayed2D += (a, b, t) => { if (a == wall && b == sensor && t) stay++; };
        game.ContactExited2D += (a, b, t) => { if (a == wall && b == sensor && t) exit++; };
        game.Step(Time.fixedDeltaTime);
        game.Step(Time.fixedDeltaTime);
        trigger.Trigger = false;
        game.Step(Time.fixedDeltaTime);
        Check((enter, stay, exit) == (1, 1, 1), "Static triggers survive skipped ranges and exit on a static-only frame");

        sensor.Enabled = false;
        var mover = Box(.75f, 0);
        var body = mover.Add(new Rigidbody2DComponent { GravityScale = 0 });
        var child = Box(2, 0);
        Check(scene.Reparent(child, mover, false), "Attach sensor target");
        var probe = Box(3.9f, 0);
        probe.Get<Collider2DComponent>()!.Trigger = true;
        int childHits = 0;
        game.ContactEntered2D += (a, b, t) => { if (a == probe && b == child && t) childHits++; };
        game.Step(Time.fixedDeltaTime);
        Check(mover.Position.X == 1 && childHits == 1, "A parent's collision correction updates a later child contact");

        body.Velocity = new(-300, 0);
        game.Step(Time.fixedDeltaTime);
        Check(mover.Position.X == 1 && body.Velocity == Vector2.Zero, "Fast 2D movement resolves against a stationary wall");
        Console.WriteLine("PASS  2D static sweep / trigger lifetime / parent correction / substeps");
    }
}
