using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;

static class OverlapBoxTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static readonly PhysicsHit Sentinel = new(null, null, null, new(-17), new(99), -1, default);

    // Use the original array API as the reference. Apply optional exclusions
    // using an independent scene view, preserving object and component order.
    static PhysicsHit[] Expected(Scene scene, OverlapBoxRequest q)
    {
        if (q.Ignore != null)
        {
            var view = new Scene();
            foreach (var obj in scene.Objects)
            {
                GameObject? node = obj;
                while (node != null && node != q.Ignore) node = node.Parent;
                if (node == null) view.Objects.Add(obj);
            }
            scene = view;
        }
        return Physics.OverlapBox(scene, q.Center, q.HalfExtents, q.Orientation, q.LayerMask, q.HitTriggers);
    }

    static void Compare(Scene scene, OverlapBoxRequest[] queries, int capacity)
    {
        var outputs = Enumerable.Repeat(Sentinel, capacity * queries.Length + 1).ToArray();
        var ranges = new OverlapRange[queries.Length + 1];
        ranges[^1] = new(-1,-2,-3);
        int written = Physics.OverlapBoxBatch(scene, queries, outputs, capacity, ranges);
        int total = 0;
        for (int i = 0; i < queries.Length; i++)
        {
            var q = queries[i];
            var expected = Expected(scene,q);
            int count = Math.Min(capacity,expected.Length);
            var r = ranges[i];
            Check(r == new OverlapRange(i*capacity,count,expected.Length) &&
                r.Truncated == (count < expected.Length), $"Overlap range {i}");
            Check(outputs.AsSpan(r.Start,r.Count).SequenceEqual(expected.AsSpan(0,count)), $"Overlap order {i}");
            for (int j = count; j < capacity; j++) Check(outputs[r.Start+j] == Sentinel, "Overlap slot overrun");
            if (q.Ignore == null)
            {
                var buffer = Enumerable.Repeat(Sentinel,capacity+1).ToArray();
                int n = Physics.OverlapBox(scene,q.Center,q.HalfExtents,q.Orientation,
                    buffer.AsSpan(0,capacity),q.LayerMask,q.HitTriggers);
                Check(n == count && buffer.AsSpan(0,n).SequenceEqual(expected.AsSpan(0,count)) &&
                    buffer[n] == Sentinel, "Single overlap buffer");
            }
            total += count;
        }
        Check(total == written && outputs[^1] == Sentinel && ranges[^1] == new OverlapRange(-1,-2,-3),
            "Overlap count or output overrun");
    }

    public static void Run()
    {
        var scene = new Scene();
        var parent = new GameObject("root");
        var obj = new GameObject("part") { Layer = 31 };
        var first = obj.Add(new ColliderComponent { Size = Vector3.One });
        var second = obj.Add(new ColliderComponent { Size = Vector3.One, Trigger = true });
        var ball = new GameObject("sphere") { Position = Vector3.UnitX };
        var sphere = ball.Add(new ColliderComponent { Size = Vector3.One, Shape = CollisionShape.Sphere });
        OverlapBoxRequest q = new(Vector3.Zero, new(.5f), Quaternion.Identity);
        OverlapBoxRequest[] queries = [
            q, q with { LayerMask = int.MinValue, HitTriggers = false }, q with { Ignore = parent },
            q with { Ignore = obj }, q with { Ignore = ball }, q with { LayerMask = 0 },
            new(new(1000), Vector3.One, default), new(default, new(-1,0,1),new(0,0,0,3)),
            new(new(1,0,0), new(.5f), default), new(new(1.001f,0,0), new(.5f),default),
            new(Vector3.Zero,new(float.NaN),default), new(Vector3.Zero,new(float.PositiveInfinity),default),
            new(new(999),Vector3.One,new(0,float.PositiveInfinity,0,0))
        ];
        Compare(scene,[],1);
        Compare(scene,queries,2);
        scene.AddObject(parent);
        scene.AddObject(obj);
        scene.AddObject(ball);
        Check(scene.Reparent(obj,parent,false), "Parent overlap object");
        var full = Expected(scene,q);
        Check(full.Length == 3 && full[0].Collider == first && full[1].Collider == second &&
            full[2].Collider == sphere && full[2].Distance == 1 && full[2].Normal == Vector3.UnitX &&
            full[2].Point == Vector3.UnitX, "Sphere tangent or compound overlap");
        foreach (int capacity in new[] { 0,1,2,4 }) Compare(scene,queries,capacity);
        Compare(scene,[q],1);
        scene.Objects.Reverse();
        Compare(scene,queries,4);
        second.Trigger = false;
        first.Enabled = false;
        parent.Enabled = false;
        Compare(scene,queries,4);
        parent.Enabled = true;
        obj.Components[0] = new ColliderComponent { Shape = CollisionShape.Cylinder, Size = new(2,7,1) };
        sphere.Center = new(0,1,0);
        sphere.Shape = CollisionShape.Capsule;
        parent.Scale = new(-2,.3f,4);
        parent.Rotation = new(16,7,43);
        obj.Rotation = new(-27,60,82);
        Compare(scene,queries,4);
        var random = new Random(791);
        Vector3 Next() => new(random.NextSingle()-.5f,random.NextSingle()-.5f,random.NextSingle()-.5f);
        var randomQueries = new List<OverlapBoxRequest>();
        for (int i=0;i<64;i++)
        {
            var item = new GameObject("shape") { Position=Next()*15, Rotation=Next()*360, Scale=Next()*6 };
            item.Add(new ColliderComponent { Shape=(CollisionShape)(i%6), Size=Next()*8, Trigger=i%7==0 });
            scene.AddObject(item);
            randomQueries.Add(new(item.WorldPosition,Next()*6,Quaternion.CreateFromYawPitchRoll(i,2*i,3*i),HitTriggers:i%2==0));
        }
        Compare(scene,randomQueries.ToArray(),6);
        parent.Position = new(0,1,1);
        scene.Objects.Remove(ball);
        Compare(scene,randomQueries.ToArray(),64);

        var hits = Enumerable.Repeat(Sentinel,4).ToArray();
        OverlapRange[] ranges = [new(8,9,10),default];
        Check(Physics.OverlapBoxBatch([q,q],hits,2,ranges) == 0 && ranges[0] == default &&
            ranges[1] == new OverlapRange(2,0,0) && hits[0] == Sentinel, "Overlap outside play");
        try { Physics.OverlapBoxBatch(scene,[q,q],hits,int.MaxValue,ranges); throw new InvalidOperationException("Overflow"); }
        catch (ArgumentException) { }
        try { Physics.OverlapBoxBatch(scene,[q],hits,-1,ranges); throw new InvalidOperationException("Negative capacity"); }
        catch (ArgumentOutOfRangeException) { }
        try { Physics.OverlapBoxBatch(scene,[q],hits,1,[]); throw new InvalidOperationException("Short ranges"); }
        catch (ArgumentException) { }

        var small = new Scene();
        var moving = new GameObject("moving");
        moving.Add(new ColliderComponent { Static=true });
        small.AddObject(moving);
        using var game = new PlaySession(small);
        game.Start();
        Check(Physics.OverlapBoxBatch([q,q],hits,2,ranges) == 2 && hits[0].Object == moving &&
            Physics.OverlapBox(default,new(.5f),default,hits) == 1, "Current scene overlap");
        moving.Position = new(10,0,0);
        Check(Physics.OverlapBoxBatch([q,q],hits,2,ranges) == 0 && ranges[0].Count == 0 &&
            ranges[1].TotalCount == 0 && hits[0].Object == moving, "Reused output and moved owner");
        Console.WriteLine("PASS  Ordered overlap buffers, indexed boxes, truncation, count-only mode, edits and transforms");
    }
}
