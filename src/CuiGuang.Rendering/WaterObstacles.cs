using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>World-space waterline masks. One cache belongs to each simulation patch.</summary>
internal sealed class WaterObstacles
{
    // Render snapshots can alternate GameObject instances. Meshes are immutable
    // and shared, so a moving actor need not invalidate the terrain or buildings.
    readonly record struct Key(Mesh Mesh, Matrix4x4 World);
    readonly record struct Sample(int Index, float Height, bool Solid);
    readonly record struct Bottom(int Index, float Height);
    readonly record struct Mask(Sample[] Shore, Bottom[] Bed);
    Dictionary<Key, Mask> previous = new(), current = new();
    const float BedRange = 3;
    Vector2 origin;
    float cell, minimum, maximum;
    int size;
    float[] levels = [];
    // World-space top of the solid or contiguous dry bank. A missing surface
    // has no height, including cells outside a river ribbon.
    internal float[] Top { get; private set; } = [];
    // Nearest submerged surface within BedRange metres of the local still
    // water level. A bed sample on its own never blocks the horizontal flow.
    internal float[] Bed { get; private set; } = [];
    internal readonly record struct Floater(Vector3 Position,Vector3 Velocity,float Radius,float Wake);
    internal readonly List<Floater> Floaters = [];
    readonly List<int> touched = [];
    readonly List<Sample> samples = [];
    readonly List<Bottom> bottom = [];
    struct Column
    {
        public bool Visited, Edge, Included;
        public int Above, Below;
        public float NearestAbove, EdgeTop, NearestBelow;
    }
    Column[] columns = [];

    public bool Rasterize(Scene scene, GameObject water, Vector2 origin, float cell, int size,
        float[] levels, byte[] solid)
    {
        Array.Clear(solid);
        Floaters.Clear();
        if (Top.Length != size*size) Top = new float[size*size];
        Array.Fill(Top,float.NegativeInfinity);
        if (Bed.Length != size*size) Bed = new float[size*size];
        Array.Fill(Bed,float.NegativeInfinity);
        (previous,current) = (current,previous);
        current.Clear();
        if (this.levels != levels || this.size != size || this.origin != origin || this.cell != cell)
        {
            previous.Clear();
            this.origin = origin;
            this.cell = cell;
            this.size = size;
            this.levels = levels;
            if (columns.Length != size*size) columns = new Column[size*size];
            minimum = float.PositiveInfinity;
            maximum = float.NegativeInfinity;
            foreach (float y in levels)
            {
                if (!float.IsFinite(y)) continue;
                minimum = Math.Min(minimum,y);
                maximum = Math.Max(maximum,y);
            }
        }
        if (minimum > maximum) return false;
        foreach (var obj in scene.Objects)
        {
            if (obj == water || !obj.ActiveInHierarchy || !scene.WaterLayersInteract(water.Layer,obj.Layer) ||
                obj.Source is "水流" or "world.precipitation" or
                "world.clouds" or "world.bolt" || obj.Get<WaterFlowComponent>() != null) continue;
            bool collider = false, visible = true, floating = false;
            foreach (var component in obj.Components)
            {
                if (component is MeshRendererComponent { Enabled:false }) visible = false;
                if (component is WaterFloatComponent { Enabled:true, WaterIdentity:not 0 } prop)
                {
                    floating = true;
                    if (prop.WaterIdentity==water.RenderIdentity && prop.Wake>0)
                        Floaters.Add(new(obj.WorldPosition,prop.RelativeVelocity,prop.Radius,prop.Wake));
                }
                if (component is not ColliderComponent shape) continue;
                collider = true;
                if (!shape.Enabled || shape.Trigger) continue;
                if (obj.Meshes.Count > 0 && shape.Shape is CollisionShape.StaticMesh or CollisionShape.ConvexHull)
                {
                    var matrix = Matrix4x4.CreateTranslation(shape.Center) * obj.World;
                    foreach (var mesh in obj.Meshes) Stamp(mesh,matrix,solid);
                }
                else Primitive(obj,shape,solid);
            }
            // A declared collider takes precedence over the decorative meshes.
            // Trigger-only and disabled colliders never block the simulation.
            // Thin, moving props use a continuous footprint instead of changing
            // whole solid cells when a ribbon drifts by a fraction of a pixel.
            if (collider || !visible || floating) continue;
            for (int i=0; i<obj.Meshes.Count; i++)
            {
                var mesh = obj.Meshes[i];
                var slot = obj.MaterialSlots.GetValueOrDefault(i);
                var model = slot?.Surface is { Model: not SurfaceModel.Inherit } surface ?
                    surface.Model : (SurfaceModel)mesh.Material.Kind;
                if (model is SurfaceModel.Water or SurfaceModel.Foliage or SurfaceModel.Distant ||
                    (int)model == 17 || (slot?.Tint ?? obj.Tint).W <= .001f) continue;
                Stamp(mesh,obj.World,solid);
            }
        }
        previous.Clear();
        return solid.AsSpan().Contains((byte)1);
    }

    void Primitive(GameObject obj, ColliderComponent shape, byte[] solid)
    {
        var m = obj.World;
        var center = Vector3.Transform(shape.Center,m);
        Vector3 scale = new(new Vector3(m.M11,m.M12,m.M13).Length(),
                            new Vector3(m.M21,m.M22,m.M23).Length(),
                            new Vector3(m.M31,m.M32,m.M33).Length());
        var half = Vector3.Abs(shape.Size)*.5f*scale;
        float radius = Math.Max(half.X,half.Z);
        if (shape.Shape == CollisionShape.Sphere) radius = Math.Max(radius,half.Y);
        if (shape.Shape == CollisionShape.Capsule) radius = Math.Min(radius,half.Y);
        float bound = shape.Shape == CollisionShape.Sphere ? radius :
            shape.Shape == CollisionShape.Cylinder ? MathF.Sqrt(radius*radius+half.Y*half.Y) : half.Length();
        if (center.Y-bound > maximum || center.Y+bound < minimum-BedRange) return;
        int firstX = Math.Max(0,(int)MathF.Ceiling((center.X-bound-origin.X)/cell));
        int lastX = Math.Min(size-1,(int)MathF.Floor((center.X+bound-origin.X)/cell));
        int firstZ = Math.Max(0,(int)MathF.Ceiling((center.Z-bound-origin.Y)/cell));
        int lastZ = Math.Min(size-1,(int)MathF.Floor((center.Z+bound-origin.Y)/cell));
        if (firstX > lastX || firstZ > lastZ || !Matrix4x4.Invert(m,out var inverse)) return;
        var up = Vector3.TransformNormal(Vector3.UnitY,inverse)*scale;
        var axisY = new Vector3(m.M21,m.M22,m.M23)/scale.Y;
        static float Exit(float position, float extent, float direction) =>
            Math.Abs(direction) < 1e-8f ? float.PositiveInfinity :
            (MathF.CopySign(extent,direction)-position)/direction;
        for (int z=firstZ; z<=lastZ; z++)
        for (int x=firstX; x<=lastX; x++)
        {
            int k = z*size+x;
            if (!float.IsFinite(levels[k])) continue;
            var p = new Vector3(origin.X+x*cell,levels[k],origin.Y+z*cell)-center;
            var local = Vector3.TransformNormal(p,inverse)*scale;
            var a = Vector3.Abs(local);
            float outside = Math.Max(0,a.Y-(half.Y-radius));
            bool hit = shape.Shape switch
            {
                CollisionShape.Sphere => p.LengthSquared() <= radius*radius,
                CollisionShape.Cylinder => a.Y <= half.Y && a.X*a.X+a.Z*a.Z <= radius*radius,
                CollisionShape.Capsule => a.X*a.X+a.Z*a.Z+outside*outside <= radius*radius,
                _ => a.X <= half.X && a.Y <= half.Y && a.Z <= half.Z
            };
            if (!hit)
            {
                // A vertical line through a wet cell may still cross a
                // submerged rock. Distances along up are world metres.
                float t = SubmergedTop(shape.Shape,half,radius,local,up,p,axisY);
                if (t < 0 && t >= -BedRange) Bed[k] = Math.Max(Bed[k],levels[k]+t);
                continue;
            }
            solid[k] = 1;
            float top = shape.Shape switch
            {
                CollisionShape.Sphere => center.Y+MathF.Sqrt(Math.Max(0,radius*radius-p.X*p.X-p.Z*p.Z)),
                CollisionShape.Cylinder => center.Y+Math.Abs(up.Y)*half.Y+radius*MathF.Sqrt(up.X*up.X+up.Z*up.Z),
                CollisionShape.Capsule => center.Y+Math.Abs(up.Y)*(half.Y-radius)+radius,
                _ => levels[k]+Math.Min(Exit(local.Y,half.Y,up.Y),
                    Math.Min(Exit(local.X,half.X,up.X),Exit(local.Z,half.Z,up.Z)))
            };
            Top[k] = Math.Max(Top[k],top);
        }
    }

    static float SubmergedTop(CollisionShape shape, Vector3 half, float radius,
        Vector3 local, Vector3 up, Vector3 worldDelta, Vector3 axisY)
    {
        static float Ball(Vector3 p,float r)
        {
            float d = r*r-p.X*p.X-p.Z*p.Z;
            return d < 0 ? float.NegativeInfinity : MathF.Sqrt(d)-p.Y;
        }
        if (shape == CollisionShape.Sphere) return Ball(worldDelta,radius);
        float enter = float.NegativeInfinity, exit = float.PositiveInfinity;
        bool Clip(float p,float d,float h)
        {
            if (Math.Abs(d)<1e-8f) return Math.Abs(p)<=h;
            float a=(-h-p)/d,b=(h-p)/d;
            enter=Math.Max(enter,Math.Min(a,b));
            exit=Math.Min(exit,Math.Max(a,b));
            return exit>=enter;
        }
        if (shape is not (CollisionShape.Cylinder or CollisionShape.Capsule))
            return Clip(local.X,up.X,half.X) && Clip(local.Y,up.Y,half.Y) && Clip(local.Z,up.Z,half.Z)
                ? exit : float.NegativeInfinity;

        float axis = shape == CollisionShape.Capsule ? half.Y-radius : half.Y;
        float top = float.NegativeInfinity;
        if (shape == CollisionShape.Capsule)
        {
            var offset = axis*axisY;
            top = Math.Max(Ball(worldDelta-offset,radius),Ball(worldDelta+offset,radius));
        }
        if (!Clip(local.Y,up.Y,axis)) return top;
        float aa = up.X*up.X+up.Z*up.Z;
        float bb = up.X*local.X+up.Z*local.Z;
        float cc = local.X*local.X+local.Z*local.Z-radius*radius;
        if (aa < 1e-12f) return cc<=0 ? Math.Max(top,exit) : top;
        float disc = bb*bb-aa*cc;
        if (disc < 0) return top;
        float root = MathF.Sqrt(disc);
        enter = Math.Max(enter,(-bb-root)/aa);
        exit = Math.Min(exit,(-bb+root)/aa);
        return exit >= enter ? Math.Max(top,exit) : top;
    }

    void Stamp(Mesh mesh, Matrix4x4 world, byte[] solid)
    {
        if (mesh.Indices.Length < 3 || mesh.Skin != null) return;
        var key = new Key(mesh,world);
        if (current.ContainsKey(key)) return;
        if (!previous.TryGetValue(key,out var mask)) mask = Slice(mesh,world);
        current.Add(key,mask);
        foreach (var sample in mask.Shore)
        {
            if (sample.Solid) solid[sample.Index] = 1;
            Top[sample.Index] = Math.Max(Top[sample.Index],sample.Height);
        }
        foreach (var sample in mask.Bed)
            Bed[sample.Index] = Math.Max(Bed[sample.Index],sample.Height);
    }

    Mask Slice(Mesh mesh, Matrix4x4 world)
    {
        var boxes = World.MeshBounds(mesh);
        var grid = world * Matrix4x4.CreateTranslation(-origin.X,0,-origin.Y) *
                   Matrix4x4.CreateScale(1/cell,1,1/cell);
        var axisX = Vector3.Abs(new Vector3(grid.M11,grid.M12,grid.M13));
        var axisY = Vector3.Abs(new Vector3(grid.M21,grid.M22,grid.M23));
        var axisZ = Vector3.Abs(new Vector3(grid.M31,grid.M32,grid.M33));
        bool Outside(in World.PickBox box, bool testHeight)
        {
            var center = Vector3.Transform((box.Min+box.Max)*.5f,grid);
            var h = (box.Max-box.Min)*.5f;
            var extent = axisX*h.X + axisY*h.Y + axisZ*h.Z;
            return center.X+extent.X < -.5f || center.X-extent.X > size-.5f ||
                   center.Z+extent.Z < -.5f || center.Z-extent.Z > size-.5f ||
                   testHeight && (center.Y-extent.Y > maximum || center.Y+extent.Y < minimum-BedRange);
        }
        if (Outside(boxes[0],true)) return new([],[]);
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        touched.Clear();
        // Reuse the picking hierarchy when a camera patch moves. Only reject
        // batches by XZ here: caps above and below water still fill a hull.
        foreach (ref readonly var box in boxes.AsSpan(1))
        {
            if (Outside(box,false)) continue;
            for (int i=box.Start; i+2<box.End; i+=3)
                Triangle(Vector3.Transform(vertices[indices[i]].Position,grid),
                         Vector3.Transform(vertices[indices[i+1]].Position,grid),
                         Vector3.Transform(vertices[indices[i+2]].Position,grid));
        }
        samples.Clear();
        bottom.Clear();
        foreach (int k in touched)
        {
            ref var c = ref columns[k];
            if (float.IsFinite(c.NearestBelow)) bottom.Add(new(k,c.NearestBelow));
            // Signed crossings cancel a closed roof above water and a separate
            // submerged bed below it, even if both use the same batched mesh.
            if (c.Edge || c.Above != 0 && c.Below != 0 && Math.Sign(c.Above) != Math.Sign(c.Below))
            {
                c.Included = true;
                float top = c.Edge ? Math.Min(c.EdgeTop,c.NearestAbove) : c.NearestAbove;
                samples.Add(new(k,top,true));
            }
        }
        ExtendBank();
        foreach (int k in touched) columns[k] = default;
        return new(samples.ToArray(),bottom.ToArray());
    }

    // Open terrain has no bottom intersection. Follow the above-water slope
    // inwards from actual shoreline crossings without widening the solid mask.
    // A separate deck above a pier must not become the top of the bank.
    void ExtendBank()
    {
        void Visit(int k,float from)
        {
            ref var next = ref columns[k];
            if (next.Included || next.Above == 0 || Math.Abs(next.NearestAbove-from) > 4*cell) return;
            next.Included = true;
            samples.Add(new(k,next.NearestAbove,false));
        }
        int start = 0;
        for (int step=0; step*cell < .9f && start < samples.Count; ++step)
        {
            int end = samples.Count;
            for (; start<end; ++start)
            {
                var sample = samples[start];
                int k = sample.Index;
                if (sample.Solid && !columns[k].Edge) continue;
                if (k%size > 0) Visit(k-1,sample.Height);
                if (k%size < size-1) Visit(k+1,sample.Height);
                if (k >= size) Visit(k-size,sample.Height);
                if (k < columns.Length-size) Visit(k+size,sample.Height);
            }
        }
    }

    void Triangle(Vector3 a, Vector3 b, Vector3 c)
    {
        var lo = Vector3.Min(a,Vector3.Min(b,c));
        var hi = Vector3.Max(a,Vector3.Max(b,c));
        if (hi.X < -.5f || hi.Z < -.5f || lo.X > size-.5f || lo.Z > size-.5f) return;
        int x0 = Math.Max(0,(int)MathF.Floor(lo.X+.5f)), x1 = Math.Min(size-1,(int)MathF.Floor(hi.X+.5f));
        int z0 = Math.Max(0,(int)MathF.Floor(lo.Z+.5f)), z1 = Math.Min(size-1,(int)MathF.Floor(hi.Z+.5f));
        // Vertical ray tests fill closed hulls; the waterline segment also
        // catches open terrain, thin seawalls and edge-on triangles.
        var ab = b-a;
        var ac = c-a;
        float det = ab.X*ac.Z-ab.Z*ac.X;
        // Height change over half a cell diagonal, in grid XZ units. This
        // retains the rise of an edge-on wall without lifting a shallow sand
        // slope to the height of its most distant vertex.
        float rise = Math.Abs(det) < 1e-10f ? float.PositiveInfinity :
            new Vector2(ab.Y*ac.Z-ab.Z*ac.Y,ab.X*ac.Y-ab.Y*ac.X).Length()*(.707107f/Math.Abs(det));
        int sign = det > 0 ? 1 : -1;
        var low = a; var mid = b; var high = c;
        if (low.Y > mid.Y) (low,mid) = (mid,low);
        if (mid.Y > high.Y) (mid,high) = (high,mid);
        if (low.Y > mid.Y) (low,mid) = (mid,low);
        for (int z=z0; z<=z1; ++z)
        for (int x=x0; x<=x1; ++x)
        {
            int k = z*size+x;
            float y = levels[k];
            if (!float.IsFinite(y)) continue;
            ref var column = ref columns[k];
            if (!column.Visited)
            {
                column.Visited = true;
                column.NearestAbove = float.PositiveInfinity;
                column.NearestBelow = float.NegativeInfinity;
                column.EdgeTop = float.NegativeInfinity;
                touched.Add(k);
            }
            if (low.Y <= y && high.Y >= y && high.Y > low.Y)
            {
                var start = low+(high-low)*((y-low.Y)/(high.Y-low.Y));
                var end = y < mid.Y || mid.Y == high.Y
                    ? low+(mid-low)*((y-low.Y)/(mid.Y-low.Y))
                    : mid+(high-mid)*((y-mid.Y)/(high.Y-mid.Y));
                var d = new Vector2(end.X-start.X,end.Z-start.Z);
                var q = new Vector2(x-start.X,z-start.Z);
                float t = Math.Clamp(Vector2.Dot(q,d)/Math.Max(1e-12f,d.LengthSquared()),0,1);
                if ((q-d*t).LengthSquared() <= .5f)
                {
                    column.Edge = true;
                    column.EdgeTop = Math.Max(column.EdgeTop,Math.Min(high.Y,y+rise));
                }
            }
            if (Math.Abs(det) <= 1e-10f) continue;
            float u = ((x-a.X)*ac.Z-(z-a.Z)*ac.X)/det;
            float v = ((z-a.Z)*ab.X-(x-a.X)*ab.Z)/det;
            if (u < 0 || v < 0 || u+v > 1) continue;
            float height = a.Y+ab.Y*u+ac.Y*v;
            if (height > y)
            {
                column.Above += sign;
                column.NearestAbove = Math.Min(column.NearestAbove,height);
            }
            else if (height < y)
            {
                column.Below += sign;
                if (height >= y-BedRange) column.NearestBelow = Math.Max(column.NearestBelow,height);
            }
        }
    }
}
