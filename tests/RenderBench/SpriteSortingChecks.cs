using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

internal static class SpriteSortingChecks
{
    // Test against an independent flat scene. Build complete root-to-leaf
    // paths here so the reference does not depend on the renderer's links.
    readonly record struct Key(int Order, float Depth, int First);

    public static void Run(Renderer gpu, RenderFrame frame)
    {
        frame = frame with { Pipeline = new() { PostProcessing=false } };
        var scene = World.Create(true);
        var env = scene.Objects[1].Add(new EnvironmentComponent { Bloom=0, AmbientOcclusion=0, FogDensity=0 });
        GameObject Group(int layer, GameObject? parent = null)
        {
            var obj = new GameObject("group");
            obj.Add(new SortingGroup2DComponent { SortingOrder=layer });
            scene.AddObject(obj);
            if (parent != null && !scene.Reparent(obj,parent,false)) throw new InvalidOperationException("Group parent");
            return obj;
        }
        var left = Group(1);
        var right = Group(1);
        var inner = Group(2, left);
        var deep = Group(-4, inner);
        GameObject?[] parents = [inner,right,null,left,deep];
        var sprites = new GameObject[192];
        for (int i=0; i<sprites.Length; i++)
        {
            var obj = sprites[i] = new GameObject("sprite")
            {
                Position = new((i%8-3.5f)*.39f,((i/8)%6-2.5f)*.42f,(i%3)*.02f)
            };
            obj.Add(new SpriteRendererComponent { Width=.57f, Height=.58f, SortingOrder=i%7-2,
                Tint=new((i%11)/10f,(i%17)/16f,(i%5)/4f,.39f) });
            if (i%3 == 0) obj.Add(new SortingGroup2DComponent { SortingOrder=i%4 });
            scene.AddObject(obj);
            if (!scene.Reparent(obj,parents[i%parents.Length],false)) throw new InvalidOperationException("Sprite parent");
        }
        var sign = new GameObject("billboard");
        sign.Add(new BillboardComponent { SortingOrder=1, Tint=new(1,.25f,.3f,.4f) });
        scene.AddObject(sign);

        byte[] Compare(string label)
        {
            var reference = World.Create(true);
            reference.Objects[1].Add(new EnvironmentComponent
                { Instancing=false, Bloom=0, AmbientOcclusion=0, FogDensity=0 });
            var first = new Dictionary<GameObject,int>();
            var rows = new List<(List<Key> Path,GameObject Copy)>();
            float Depth(GameObject owner) => -Vector3.Transform(owner.WorldPosition,frame.View).Z;
            foreach (var obj in scene.Objects)
            {
                if (!obj.ActiveInHierarchy) continue;
                var sprite = obj.Get<SpriteRendererComponent>();
                var board = obj.Get<BillboardComponent>();
                if (sprite == null && board == null) continue;
                var path = new List<Key>();
                for (var p = obj; p != null; p = p.Parent)
                {
                    if (p.Get<SortingGroup2DComponent>() is not { } group) continue;
                    first.TryAdd(p,rows.Count);
                    path.Insert(0,new(group.SortingOrder,Depth(p),first[p]));
                }
                path.Add(new(sprite?.SortingOrder ?? board!.SortingOrder,Depth(obj),rows.Count));
                var copy = new GameObject("flat") { Position=obj.WorldPosition };
                if (sprite != null) copy.Add(new SpriteRendererComponent
                    { Width=sprite.Width,Height=sprite.Height,Tint=sprite.Tint });
                else copy.Add(new BillboardComponent { Tint=board!.Tint });
                rows.Add((path,copy));
            }
            rows.Sort(static (a,b) =>
            {
                for (int i=0; i<Math.Min(a.Path.Count,b.Path.Count); i++)
                {
                    var x = a.Path[i];
                    var y = b.Path[i];
                    int cmp = x.Order.CompareTo(y.Order);
                    if (cmp == 0) cmp = y.Depth.CompareTo(x.Depth);
                    if (cmp == 0) cmp = x.First.CompareTo(y.First);
                    if (cmp != 0) return cmp;
                }
                return a.Path.Count.CompareTo(b.Path.Count);
            });
            for (int i=0; i<rows.Count; i++)
            {
                var copy = rows[i].Copy;
                if (copy.Get<SpriteRendererComponent>() is {} sprite) sprite.SortingOrder = i;
                else copy.Get<BillboardComponent>()!.SortingOrder = i;
                reference.AddObject(copy);
            }
            var expected = gpu.Render(reference,frame).ToArray();
            for (int repeat=0; repeat<2; repeat++)
                if (!gpu.Render(scene,frame).AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException($"Sprite group order differs from flat order at {label}, pass {repeat}");
            return expected;
        }
        var original = Compare("nested groups and ties");
        long bytes = long.MaxValue;
        for (int i=0; i<4; i++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            gpu.Render(scene,frame);
            bytes = Math.Min(bytes,GC.GetAllocatedBytesForCurrentThread()-start);
        }
        if (bytes != 0) throw new InvalidOperationException($"Warm sorting group allocated {bytes} bytes");
        left.Get<SortingGroup2DComponent>()!.SortingOrder = -7;
        if (original.AsSpan().SequenceEqual(Compare("changed ancestor order")))
            throw new InvalidOperationException("Sprite group edit did not change any pixels");
        left.Get<SortingGroup2DComponent>()!.SortingOrder = 1;
        left.Position = new(0,0,.5f);
        Compare("changed group depth");
        left.Position = Vector3.Zero;
        inner.Get<SortingGroup2DComponent>()!.Enabled = false;
        Compare("disabled group");
        inner.Components[0] = new SortingGroup2DComponent { SortingOrder=5 };
        if (!scene.Reparent(deep,right,false)) throw new InvalidOperationException("Reparent");
        Compare("replaced component and reparented subgroup");
        int a = scene.Objects.IndexOf(sprites[0]), b = scene.Objects.IndexOf(sprites[1]);
        (scene.Objects[a],scene.Objects[b]) = (scene.Objects[b],scene.Objects[a]);
        Compare("changed first submission of tied groups");
        sprites[0].Position += Vector3.UnitX * 100;
        sprites[2].Enabled = false;
        Compare("removed and culled members");
        env.Instancing = false;
        Compare("independent draws");
        Console.WriteLine($"PASS nested sprite order, edits, culling, mixed billboard and warmAllocBytes={bytes}");
    }
}
