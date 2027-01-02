using CuiGuang.Core;
using CuiGuang.Core.PhysicsEngine;
using System.Numerics;

static class RaycastAllTests
{
    static readonly PhysicsHit Sentinel = new(null,null,null,new(-17),new(99),-1,default);
    static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    static Scene WithoutHierarchy(Scene scene, GameObject? ignore)
    {
        if (ignore == null) return scene;
        var source = new Scene();
        foreach (var obj in scene.Objects)
        {
            GameObject? node = obj;
            while (node != null && node != ignore) node = node.Parent;
            if (node == null) source.Objects.Add(obj);
        }
        return source;
    }

    static void Compare(Scene scene, RaycastRequest[] requests, int capacity)
    {
        var hits = Enumerable.Repeat(Sentinel, requests.Length*capacity+1).ToArray();
        var ranges = new OverlapRange[requests.Length+1];
        ranges[^1] = new(-1,-2,-3);
        int written = Physics.RaycastAllBatch(scene, requests, hits, capacity, ranges);
        int total = 0;
        for (int i = 0; i < requests.Length; i++)
        {
            var q = requests[i];
            var source = WithoutHierarchy(scene, q.Ignore);
            var expected = Physics.RaycastAll(source, q.Origin, q.Direction, q.MaxDistance, q.LayerMask, q.HitTriggers);
            var count = Math.Min(capacity, expected.Length);
            var range = ranges[i];
            Check(range == new OverlapRange(i*capacity,count,expected.Length) && range.Truncated == (count<expected.Length),
                $"RaycastAll range at {i}");
            Check(hits.AsSpan(range.Start,count).SequenceEqual(expected.AsSpan(0,count)), $"RaycastAll batch prefix at {i}");
            for (int j = count; j < capacity; j++) Check(hits[range.Start+j] == Sentinel, "Unused output was modified");
            var buffer = Enumerable.Repeat(Sentinel,capacity+1).ToArray();
            int n = Physics.RaycastAll(source,q.Origin,q.Direction,buffer.AsSpan(0,capacity),
                q.MaxDistance,q.LayerMask,q.HitTriggers);
            Check(n==count && buffer.AsSpan(0,count).SequenceEqual(expected.AsSpan(0,count)) && buffer[n]==Sentinel,
                $"RaycastAll single prefix at {i}");
            total += count;
        }
        Check(written==total && hits[^1]==Sentinel && ranges[^1]==new OverlapRange(-1,-2,-3), "RaycastAll total or overrun");
    }

    static void CurvedTargets()
    {
        var scene = new Scene();
        GameObject Ball(Vector3 position)
        {
            var obj = new GameObject("sphere") { Position = position };
            obj.Add(new ColliderComponent { Shape = CollisionShape.Sphere, Size = Vector3.One });
            scene.AddObject(obj);
            return obj;
        }
        void Verify(params RaycastRequest[] rays)
        {
            Compare(scene, rays, 0);
            Compare(scene, rays, 2);
            Compare(scene, rays, 32);
            var sweeps = rays.Select((q, i) => new SphereCastRequest(q.Origin, i % 3 * .25f,
                q.Direction, q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore)).ToArray();
            var nearest = new PhysicsHit[rays.Length];
            var contacts = new PhysicsHit[rays.Length];
            int hits = Physics.RaycastBatch(scene, rays, nearest);
            int swept = Physics.SphereCastBatch(scene, sweeps, contacts);
            for (int i = 0; i < rays.Length; i++)
            {
                var q = rays[i];
                if (Physics.Raycast(WithoutHierarchy(scene, q.Ignore), q.Origin, q.Direction, out var hit,
                    q.MaxDistance, q.LayerMask, q.HitTriggers)) hits--;
                if (Physics.SphereCast(scene, q.Origin, sweeps[i].Radius, q.Direction, out var contact,
                    q.MaxDistance, q.LayerMask, q.HitTriggers, q.Ignore)) swept--;
                Check(nearest[i] == hit && contacts[i] == contact, $"Curved target contact at {i}");
            }
            Check(hits == 0 && swept == 0, "Curved target count");
        }

        var remote = Ball(new(3,0,100_000));
        Ball(new(-80,0,0));
        // In single precision the square of the axial distance absorbs
        // 3²-0.5². The original quadratic reports a hit outside a tight AABB.
        var far = new RaycastRequest(default, Vector3.UnitZ, 100_000);
        Check(Physics.RaycastAll(scene, far.Origin, far.Direction, far.MaxDistance) is [{ Object: var obj }]
            && obj == remote, "Float cancellation reference");
        Verify(far, far with { MaxDistance = MathF.BitDecrement(100_000) },
            far with { Direction = Vector3.UnitZ * 5 }, far with { Direction = -Vector3.UnitZ });
        Verify(far with { MaxDistance = float.PositiveInfinity }, far with { Origin = new(3,0,200_000),
            Direction = -Vector3.UnitZ });
        var infiniteFar = far with { MaxDistance = float.PositiveInfinity };
        Verify(infiniteFar, infiniteFar with { Direction = -Vector3.UnitZ },
            infiniteFar with { Origin = new(-.5f,0,0) });
        // The unbounded ray must keep its cancellation hit even when all
        // three finite trees miss the sphere by a wide margin.
        var offAxis = far with { Direction = new(1,1,0), MaxDistance = 1 };
        Verify(offAxis, far with { MaxDistance = float.PositiveInfinity },
            offAxis with { MaxDistance = 10 }, offAxis with { MaxDistance = 200_000 });

        var first = Ball(new(0,0,4));
        first.Layer = 31;
        for (int i = 0; i < 18; i++)
            first.Add(new ColliderComponent { Shape = CollisionShape.Sphere, Trigger = i % 2 == 0 });
        var forward = new RaycastRequest(default, Vector3.UnitZ * 3, 4);
        var tangent = forward with { Origin = new(.5f,0,0) };
        RaycastRequest[] shortRays = [forward, tangent, tangent with { MaxDistance = MathF.BitDecrement(4) },
            tangent with { Origin = new(MathF.BitIncrement(.5f),0,0) }, forward with { LayerMask = 1 },
            forward with { LayerMask = int.MinValue, HitTriggers = false }, forward with { Ignore = first },
            new(new(0,0,4),Vector3.UnitY,0), new(new(0,0,8),-Vector3.UnitZ,4),
            new(new(0,0,8),Vector3.UnitZ,4), new(default, new(0,0,2e-9f), 4),
            new(default, new(0,0,1e-10f), 4), new(default, new(float.NaN), 4)];
        Verify(shortRays);
        Check(scene.Reparent(first, remote, false), "Sphere parent");
        remote.Position = new(0,0,-4);
        remote.Scale = new(-.5f,2,1);
        remote.Rotation = new(0,12,0);
        first.Get<ColliderComponent>()!.Center = new(1,0,0);
        scene.Objects.Reverse();
        Verify(shortRays);

        // Non-finite quadratic values are observable in the scalar API.
        // Keep them, including the NaN-distance retry in nearest-hit queries.
        Verify(forward, forward with { Origin = new(0,0,-2e19f) },
            forward with { Origin = new(float.NaN,0,0) });
        Ball(new(0,0,2e19f));
        Verify(shortRays);

        var shapes = new[] { CollisionShape.Sphere, CollisionShape.Capsule, CollisionShape.Cylinder, CollisionShape.Box };
        var diagonal = new Vector3(.5f,-1,.5f);
        foreach (var shape in shapes)
        {
            scene = new Scene();
            var parent = new GameObject("rotated parent");
            scene.AddObject(parent);
            var near = Ball(new(0,0,4));
            var col = near.Get<ColliderComponent>()!;
            col.Shape = shape;
            col.Size = new(1,2,1);
            var farTarget = Ball(new(0,0,90));
            farTarget.Layer = 31;
            farTarget.Get<ColliderComponent>()!.Shape = shape;
            for (int i = 0; i < 19; i++)
                farTarget.Add(new ColliderComponent { Shape = shape, Trigger = true, Size = Vector3.One });

            // Each root includes a layer or trigger mask missing from the
            // other. Alternate singleton and multi-level bounded/unbounded trees.
            var unlimited = forward with { MaxDistance = float.PositiveInfinity, LayerMask = int.MinValue };
            var limited = forward with { LayerMask = 1, HitTriggers = false };
            Check(Physics.RaycastAll(scene, default, Vector3.UnitZ, float.PositiveInfinity, int.MinValue).Length == 20,
                "Unlimited trigger reference");
            Verify(unlimited, unlimited with { Origin = new(.5f,0,0) },
                unlimited with { HitTriggers = false }, unlimited with { Ignore = farTarget },
                unlimited with { Direction = -unlimited.Direction }, unlimited with { LayerMask = 1 });
            // A displaced origin or a different direction alone may hit.
            var skew = unlimited with { Direction = diagonal };
            Verify([..Enumerable.Repeat(skew,15), unlimited]);
            Verify([..Enumerable.Repeat(skew,15), skew with { Origin = farTarget.Position - diagonal*30 }]);
            Verify(skew, skew with { Origin = new(float.NaN,0,0) }, skew with { Origin = new(1e15f) });
            Verify(skew, skew with { MaxDistance = float.MaxValue });
            // The cylinder end-cap division can overflow for a subnormal Y.
            // Compare the original result even if its distance is infinite.
            var cap = unlimited with { Origin = new(-10,10,90), Direction = new(1,-1e-40f,0) };
            Verify(cap,cap with { Direction = -cap.Direction });
            Verify(unlimited, limited);
            Verify(limited, unlimited, limited, unlimited, limited, unlimited, limited, unlimited, limited, unlimited);
            Verify([unlimited, ..shortRays, limited, unlimited with { Ignore = farTarget }]);
            Verify([limited, ..Enumerable.Repeat(unlimited,15)]);
            Verify([..Enumerable.Repeat(limited,15), unlimited]);
            // The long ray is the only finite query reaching layer 31.
            // Include both sides of a partition boundary and the infinite tail.
            var longer = unlimited with { MaxDistance = 200 };
            // Large ranges still preserve axial, grazing and off-axis hits.
            // Moving both objects and origins together must not affect culling.
            var pattern = Enumerable.Range(0,16).Select(i => longer with
            {
                Origin = new((i-8)*.125f, 0, 0),
                Direction = i%3 == 1 ? new Vector3(.001f,0,1) : Vector3.UnitZ
            }).ToArray();
            Verify(pattern);
            Verify(pattern.Select(q => q with { Direction = Vector3.UnitX, MaxDistance = 50_000 }).ToArray());
            var shift = new Vector3(3_000_000,-1_000_000,2_000_000);
            farTarget.Position += shift;
            Verify(pattern.Select(q => q with { Origin = q.Origin + shift, MaxDistance = 100_000 }).ToArray());
            farTarget.Position -= shift;
            // The last ray of each batch is the only one aimed at layer 31.
            // Exercise both direction spread and displaced origins.
            var parallel = longer with { Direction = diagonal };
            // The off-axis target is skipped only for bounded rays. Mix
            // multiple trees and a reordered unbounded tail, including the
            // very large finite distances that need the same fallback.
            var diagonalGroup = Enumerable.Range(0,15).Select(i => parallel with
            {
                MaxDistance = i < 5 ? 5 : i < 10 ? 25 : 200
            }).ToArray();
            Verify([unlimited, ..diagonalGroup]);
            // Only the finite prefix hits. The reverse case above has
            // only the infinite suffix hitting. Neither may cull the other.
            Verify([skew, ..Enumerable.Repeat(longer, 15)]);
            Verify([skew, limited, longer, longer with { MaxDistance = 12 }, skew with { Direction = -diagonal }]);
            Verify([cap, ..diagonalGroup, cap with { Direction = -cap.Direction }]);
            Verify([..diagonalGroup, skew with { Origin = farTarget.Position - diagonal*40 }]);
            Verify([..diagonalGroup, skew, unlimited with { Direction = -Vector3.UnitZ,
                Origin = farTarget.Position + Vector3.UnitZ*10 }]);
            Verify([..diagonalGroup, unlimited with { MaxDistance = float.MaxValue }]);
            Verify([..diagonalGroup[..7], unlimited with { HitTriggers = false },
                unlimited with { Ignore = farTarget }, unlimited with { MaxDistance = 1.01e16f },
                ..diagonalGroup[7..], unlimited, unlimited with { LayerMask = 1 },
                unlimited with { Origin = new(-6000,0,90), Direction = Vector3.UnitX }]);
            var angled = parallel with { Direction = diagonal + .65f * Vector3.UnitX };
            farTarget.Position = angled.Direction * 100;
            Verify([..Enumerable.Repeat(parallel,15), angled]);
            Verify([..Enumerable.Repeat(parallel,15), parallel with { Origin = new(65,0,0) }]);
            Verify(parallel, angled with { MaxDistance = float.PositiveInfinity },
                angled with { Origin = new(float.NaN,0,0) });
            farTarget.Position = diagonal * 64;
            Verify(parallel, parallel with { Origin = diagonal*96, Direction = -diagonal },
                parallel with { Direction = -diagonal }, parallel with { Direction = diagonal*7 },
                parallel with { Origin = new(.5f,0,0) }, parallel with { MaxDistance = 0 });
            farTarget.Position = new(0,0,90);
            Verify(longer, longer with { Origin = new(0,100,90), Direction = -Vector3.UnitY },
                longer with { Origin = new(50,0,90), Direction = -Vector3.UnitX },
                longer with { Origin = new(-100,0,90), Direction = new(1,1e-29f,0) },
                longer with { Origin = new(.5f,0,-80), Direction = new(0,0,7) });
            Verify(longer with { Origin = new(1e16f,0,0) }, longer,
                longer with { Origin = new(-1e16f,0,0) }, unlimited);
            var edge = limited with { MaxDistance = 8 };
            Verify([longer, ..Enumerable.Repeat(limited,15)]);
            Verify(limited, longer, unlimited, edge, edge with { MaxDistance = MathF.BitIncrement(8) },
                limited with { MaxDistance = 0 }, longer with { HitTriggers = false },
                limited with { MaxDistance = .0001f }, limited with { MaxDistance = .002f },
                unlimited with { LayerMask = 1, HitTriggers = false });
            // Each finite group can be a singleton. Check pool capacity,
            // request indices and the masks on the last two roots.
            var tiers = Enumerable.Range(0,24).Select(i => limited with
            {
                MaxDistance = MathF.ScaleB(.001f, 2*i),
                LayerMask = i%3 == 0 ? int.MinValue : 1, HitTriggers = i%2 == 0
            }).Reverse().ToArray();
            Verify([unlimited, ..tiers, longer]);
            Verify(tangent, tangent with { Origin = new(MathF.BitDecrement(.5f),0,0) },
                tangent with { Origin = new(MathF.BitIncrement(.5f),0,0) },
                new(new(.5f,6,4), -Vector3.UnitY,8), new(new(0,6,4),new(1e-4f,-1,0),8),
                new(new(0,0,4),Vector3.UnitY,0), new(new(0,1,4),-Vector3.UnitY,0),
                new(new(-8,0,4),new(1,1e-30f,0),10));

            Check(scene.Reparent(near,parent,false), "Curved parent");
            parent.Scale = new(-1.5f,.4f,2);
            parent.Rotation = new(22,17,-9);
            near.Rotation = new(32,-31,12);
            col.Center = new(.2f,-.3f,.1f);
            col.Size = new(-2,4,.25f);
            var at = Vector3.Transform(col.Center,near.World);
            var aimed = new RaycastRequest(at-Vector3.UnitX*6,Vector3.UnitX,12);
            Verify(aimed, unlimited, aimed with { Ignore = parent }, aimed with { MaxDistance = 0 }, longer);
            var oblique = new RaycastRequest(at-diagonal*50,diagonal,200);
            Verify(oblique, oblique with { Ignore = parent }, oblique with { Origin = oblique.Origin + Vector3.UnitY });
            var unbounded = oblique with { MaxDistance = float.PositiveInfinity };
            Verify(unbounded, unbounded with { Ignore = parent }, unbounded with { Origin = at });
            col.Size = default;
            Verify(aimed, unlimited, aimed with { Origin = at });
            farTarget.Position = new(0,0,2e19f);
            Verify(aimed, limited, unlimited, new(new(0,0,-2e19f),Vector3.UnitZ,10),
                new(new(float.NaN),Vector3.UnitX,1), new(default,Vector3.UnitY,float.MaxValue));
        }

        scene = new Scene();
        for (int i = 0; i < 24; i++)
        {
            var item = Ball(diagonal * (20 + i%3 * 10));
            item.Get<ColliderComponent>()!.Shape = shapes[i%shapes.Length];
        }
        Ball(new(45,-5,21));
        var mixed = new RaycastRequest(default, diagonal, 200);
        Check(Physics.RaycastAll(scene, default, diagonal, 200).Length == 24, "Diagonal reference");
        var side = Vector3.Normalize(new Vector3(1,0,-1));
        var parallelRays = new[] { mixed, mixed with { Origin = side*.5f },
            mixed with { Origin = side*MathF.BitIncrement(.5f) },
            mixed with { Origin = side*MathF.BitDecrement(.5f) }, mixed with { Origin = side*.95f } };
        Verify(parallelRays);
        var infinite = parallelRays.Select(q => q with { MaxDistance = float.PositiveInfinity }).ToArray();
        Verify(infinite);
        scene.Objects.Reverse();
        Verify(infinite);
        Verify(parallelRays);
    }

    public static void Run()
    {
        CurvedTargets();
        var scene = new Scene();
        var parent = new GameObject("parent");
        var primary = new RaycastRequest(Vector3.Zero, Vector3.UnitZ*2);
        RaycastRequest[] requests = [
            primary, primary with { LayerMask=int.MinValue }, primary with { HitTriggers=false },
            primary with { Ignore=parent }, primary with { LayerMask=0 }, primary with { MaxDistance=0 },
            new(default,default), new(default,new(float.NaN)), new(default,new(float.PositiveInfinity)),
            new(default,Vector3.UnitZ,-1), new(default,Vector3.UnitZ,float.NaN), new(new(500,0,0),Vector3.UnitZ),
            new(new(0,0,8),-Vector3.UnitZ), new(new(0,0,2),Vector3.UnitZ,0),
            new(new(.5f,0,0),Vector3.UnitZ,1.5f), new(default,Vector3.UnitZ,1.4999f)
        ];
        Compare(scene,[],1);
        Compare(scene,requests,2);
        scene.AddObject(parent);
        var objects = new GameObject[56];
        for (int i=0;i<objects.Length;i++)
        {
            // Deliberately add far objects first and enough ties to enter
            // the non-stable partitioning part of the platform sorter.
            var obj = objects[i] = new GameObject($"object{i}") { Position=new(0,0,i<40?8:12), Layer=i%3==0?31:0 };
            obj.Add(new ColliderComponent { Trigger=i%4==0, Shape=(CollisionShape)(i%4) });
            if (i%3==0) obj.Add(new ColliderComponent());
            scene.AddObject(obj);
            if (i%5==0) Check(scene.Reparent(obj,parent,false),"RaycastAll reparent");
        }
        var close = new GameObject("nearest") { Position=new(0,0,2) };
        var closest = close.Add(new ColliderComponent());
        scene.AddObject(close);
        var expected = Physics.RaycastAll(scene,Vector3.Zero,Vector3.UnitZ);
        Check(expected.Length>64 && expected[0].Collider==closest && expected[0].Distance==1.5f &&
            expected[0].Normal==-Vector3.UnitZ && expected[0].Point==new Vector3(0,0,1.5f), "Nearest hit added last");
        PhysicsHit[] zero = Physics.RaycastAll(scene, Vector3.Zero, Vector3.UnitZ, default);
        Check(zero.Length==0, "Legacy default distance overload");
        foreach(int size in new[]{0,1,3,16,17,64,95}) Compare(scene,requests,size);
        Compare(scene,[primary],2);
        scene.Objects.Reverse();
        Compare(scene,requests,7);
        parent.Enabled=false;
        closest.Enabled=false;
        objects[2].Components[0] = new ColliderComponent { Shape=CollisionShape.StaticMesh, Trigger=true };
        Compare(scene,requests,95);
        parent.Enabled=true;
        parent.Rotation=new(12,27,-5);
        parent.Scale=new(-2,.5f,3);
        closest.Enabled=true;
        closest.Center=new(0,0,17);
        var mesh=objects[2];
        mesh.Meshes.Add(new Mesh([
            new(new(-2,-2,1),Vector3.UnitZ,Vector4.One,default),
            new(new(2,-2,1),Vector3.UnitZ,Vector4.One,default),
            new(new(0,2,1),Vector3.UnitZ,Vector4.One,default),
            new(new(0,0,3),Vector3.UnitZ,Vector4.One,default)
        ], [0,1,2, 0,2,3, 1,3,2, 0,3,1],new Material("tetra")));
        mesh.Add(new ColliderComponent { Shape=CollisionShape.ConvexHull });
        var random = new Random(190);
        Vector3 Next() => new(random.NextSingle()-.5f,random.NextSingle()-.5f,random.NextSingle()-.5f);
        var rays = requests.ToList();
        for (int i=0;i<96;i++)
        {
            var start = Next()*12;
            var target = objects[i%objects.Length].WorldPosition;
            rays.Add(new(start,target-start,(target-start).Length()+1,HitTriggers:i%3!=0));
        }
        Compare(scene,rays.ToArray(),8);
        Compare(scene,rays.ToArray(),96);
        scene.Objects.Remove(mesh);
        Compare(scene,requests,4);

        var hits=Enumerable.Repeat(Sentinel,4).ToArray();
        OverlapRange[] ranges=[new(5,8,10),default];
        Check(Physics.RaycastAllBatch([primary,primary],hits,2,ranges)==0 && ranges[0]==default &&
            ranges[1]==new OverlapRange(2,0,0) && Physics.RaycastAll(default(Vector3),Vector3.UnitZ,hits)==0 &&
            hits[0]==Sentinel,"Outside play");
        try { Physics.RaycastAllBatch(scene,[primary],hits,1,[]); throw new InvalidOperationException("Missing range"); }
        catch(ArgumentException) { }
        try { Physics.RaycastAllBatch(scene,[primary],hits,-1,ranges); throw new InvalidOperationException("Negative capacity"); }
        catch(ArgumentOutOfRangeException) { }
        try { Physics.RaycastAllBatch(scene,[primary,primary],hits,int.MaxValue,ranges); throw new InvalidOperationException("Overflow"); }
        catch(ArgumentException) { }

        var simple=new Scene();
        var live=new GameObject("live") { Position=Vector3.UnitZ };
        live.Add(new ColliderComponent { Static=true });
        simple.AddObject(live);
        using var game=new PlaySession(simple);
        game.Start();
        Check(Physics.RaycastAllBatch([primary,primary],hits,2,ranges)==2 && hits[2].Object==live &&
            Physics.RaycastAll(Vector3.Zero,Vector3.UnitZ,hits)==1,"Active scene");
        live.Position=Vector3.UnitX*2;
        Check(Physics.RaycastAllBatch([primary,primary],hits,2,ranges)==0 && ranges[0].TotalCount==0 &&
            ranges[1].Count==0 && hits[0].Object==live,"Moved target and reused outputs");
        Console.WriteLine("PASS  RaycastAll sphere bounds, tangencies, ordering, spills, ties, prefixes, live filters, hierarchy, shapes and buffers");
    }
}
