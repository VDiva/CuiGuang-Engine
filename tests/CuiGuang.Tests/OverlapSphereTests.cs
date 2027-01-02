using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;

static class OverlapSphereTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static readonly PhysicsHit Sentinel = new(null,null,null,new(-17),new(99),-1,default);

    static void Compare(Scene scene, OverlapSphereRequest[] requests, int capacity)
    {
        var hits = Enumerable.Repeat(Sentinel,capacity*requests.Length+1).ToArray();
        var ranges = new OverlapRange[requests.Length+1];
        ranges[^1] = new(-1, -2, -3);
        int written = Physics.OverlapSphereBatch(scene,requests,hits,capacity,ranges);
        int expectedCount = 0;
        for (int i=0;i<requests.Length;i++)
        {
            var q = requests[i];
            var source = scene;
            if (q.Ignore != null)
            {
                source = new Scene();
                foreach (var obj in scene.Objects)
                {
                    GameObject? node = obj;
                    while (node != null && node != q.Ignore) node = node.Parent;
                    if (node == null) source.Objects.Add(obj);
                }
            }
            var expected = Physics.OverlapSphere(source,q.Center,q.Radius,q.LayerMask,q.HitTriggers);
            int limit = Math.Min(expected.Length,capacity);
            expectedCount += limit;
            var range = ranges[i];
            Check(range == new OverlapRange(i*capacity,limit,expected.Length) &&
                range.Truncated == (expected.Length>capacity), $"Sphere range {i}");
            Check(hits.AsSpan(range.Start,limit).SequenceEqual(expected.AsSpan(0,limit)), $"Sphere field or order {i}");
            for (int j=limit;j<capacity;j++) Check(hits[range.Start+j] == Sentinel, "Sphere segment overrun");
            var direct = Enumerable.Repeat(Sentinel,capacity+1).ToArray();
            int count = Physics.OverlapSphere(source,q.Center,q.Radius,direct.AsSpan(0,capacity),q.LayerMask,q.HitTriggers);
            Check(count == limit && direct.AsSpan(0,count).SequenceEqual(expected.AsSpan(0,count)) &&
                direct[count] == Sentinel, "Single sphere buffer or overrun");
        }
        Check(written == expectedCount && ranges[^1] == new OverlapRange(-1,-2,-3) && hits[^1] == Sentinel,
            "Batch sphere count or overrun");
    }

    public static void Run()
    {
        var scene = new Scene();
        var parent = new GameObject("root");
        var part = new GameObject("box") { Layer=31 };
        var first = part.Add(new ColliderComponent());
        var second = part.Add(new ColliderComponent { Trigger=true });
        var ball = new GameObject("ball") { Position=Vector3.UnitX };
        var sphere = ball.Add(new ColliderComponent { Shape=CollisionShape.Sphere });
        OverlapSphereRequest q = new(default,.5f);
        OverlapSphereRequest[] requests = [
            q, q with { HitTriggers=false }, q with { LayerMask=int.MinValue }, q with { LayerMask=0 },
            q with { Ignore=parent }, q with { Ignore=part }, q with { Ignore=ball },
            new(default,0), new(Vector3.UnitX,0), new(default,.49999f), new(default,-1),
            new(default,float.NaN), new(default,float.PositiveInfinity), new(new(1000,0,0),.75f),
            new(new(float.NaN),.5f), new(new(4,1,3),2)
        ];
        Compare(scene,[],0);
        Compare(scene,requests,1);
        scene.AddObject(parent);
        scene.AddObject(part);
        scene.AddObject(ball);
        Check(scene.Reparent(part,parent,false), "Sphere query hierarchy");
        var actual = Physics.OverlapSphere(scene,Vector3.Zero,.5f);
        PhysicsHit[] noLayers = Physics.OverlapSphere(scene,Vector3.Zero,.5f,default);
        Check(noLayers.Length == 0, "Default literal still selects the existing mask overload");
        Check(actual.Length == 3 && actual[0].Collider == first && actual[1].Collider == second &&
            actual[2].Collider == sphere && actual[2].Distance == .5f && actual[2].Point == new Vector3(.5f,0,0) &&
            actual[2].Normal == -Vector3.UnitX, "Compound ordering and tangent sphere contact");
        Check(actual[0].Point == Vector3.Zero && actual[0].Distance == 0 && actual[0].Normal == Vector3.UnitY,
            "Box containment normal");
        var inside = Physics.OverlapSphere(scene,Vector3.UnitX,0);
        Check(inside.Length == 1 && inside[0].Point == Vector3.UnitX && inside[0].Distance == 0 &&
            inside[0].Normal == Vector3.UnitY, "Zero-radius concentric sphere");
        foreach (int capacity in new[]{0,1,2,4}) Compare(scene,requests,capacity);
        Compare(scene,[q],1);
        scene.Objects.Reverse();
        Compare(scene,requests,4);
        first.Enabled = false;
        second.Trigger = false;
        parent.Enabled = false;
        Compare(scene,requests,4);
        parent.Enabled = true;
        part.Components[0] = new ColliderComponent { Shape=CollisionShape.Cylinder, Size=new(3,1,3) };
        parent.Scale = new(-2,.3f,4);
        parent.Rotation = new(16,7,43);
        part.Rotation = new(-27,60,82);
        sphere.Shape = CollisionShape.StaticMesh;
        sphere.Center = new(0,2,0);
        Compare(scene,requests,4);

        var random = new Random(391);
        Vector3 Next() => new(random.NextSingle()-.5f,random.NextSingle()-.5f,random.NextSingle()-.5f);
        var mixed = new List<OverlapSphereRequest>();
        for (int i=0;i<80;i++)
        {
            var obj = new GameObject("shape") { Position=Next()*12, Rotation=Next()*360, Scale=Next()*5, Layer=i%4 };
            obj.Add(new ColliderComponent { Shape=(CollisionShape)(i%6), Size=Next()*5, Center=Next(), Trigger=i%7==0 });
            scene.AddObject(obj);
            if (i%5==0) Check(scene.Reparent(obj,parent,false), "Transformed sphere test");
            mixed.Add(new(obj.WorldPosition+Next(),i*.04f,i%3==0 ? 1 << obj.Layer : -1,i%2!=0));
        }
        Compare(scene,mixed.ToArray(),6);
        parent.Position = new(2,1,3);
        scene.Objects.Remove(ball);
        Compare(scene,mixed.ToArray(),85);

        var hits = Enumerable.Repeat(Sentinel,4).ToArray();
        OverlapRange[] ranges = [new(4,5,6),default];
        Check(Physics.OverlapSphereBatch([q,q],hits,2,ranges) == 0 && ranges[0] == default &&
            ranges[1] == new OverlapRange(2,0,0) && hits[0] == Sentinel, "Sphere batch outside play");
        try { Physics.OverlapSphereBatch(scene,[q,q],hits,int.MaxValue,ranges); throw new InvalidOperationException("Overflow"); }
        catch (ArgumentException) { }
        try { Physics.OverlapSphereBatch(scene,[q],hits,-1,ranges); throw new InvalidOperationException("Negative capacity"); }
        catch (ArgumentOutOfRangeException) { }
        try { Physics.OverlapSphereBatch(scene,[q],hits,1,[]); throw new InvalidOperationException("Missing ranges"); }
        catch (ArgumentException) { }

        var simple = new Scene();
        var owner = new GameObject("moving");
        owner.Add(new ColliderComponent { Static=true });
        simple.AddObject(owner);
        using var play = new PlaySession(simple);
        play.Start();
        Check(Physics.OverlapSphereBatch([q,q],hits,2,ranges) == 2 && hits[0].Object == owner &&
            Physics.OverlapSphere(Vector3.Zero,.5f,hits) == 1, "Current scene sphere overlaps");
        owner.Position = new(15,0,0);
        Check(Physics.OverlapSphereBatch([q,q],hits,2,ranges) == 0 && ranges[0].TotalCount == 0 &&
            ranges[1].Count == 0 && hits[0].Object == owner, "Reused outputs and live sphere movement");
        Console.WriteLine("PASS  Sphere overlap order, contact fields, buffers, edits, transforms and truncated ranges");
    }
}
