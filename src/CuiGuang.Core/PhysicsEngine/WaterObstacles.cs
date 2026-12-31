using System.Numerics;

namespace CuiGuang.Core;

// Local no-through flow approximation. Each solid cutting the surface diverts
// the incoming current around its sides, leaving a slower region downstream.
internal sealed class WaterObstacles
{
    readonly struct Solid
    {
        public readonly GameObject Owner;
        public readonly Physics.Bounds Box;
        public readonly Vector2 Velocity, Half, Axis;
        public readonly Vector3 MeshOffset;
        public readonly float Reach;
        public readonly CollisionShape Shape;

        public Solid(GameObject owner, ColliderComponent collider)
        {
            Owner = owner;
            Box = Physics.Bounds.From(owner, collider);
            var velocity = Physics.MovableBody(owner)?.Velocity ?? default;
            Velocity = new(velocity.X, velocity.Z);
            // Tilted or sheared primitives and hulls use their broad-phase envelope.
            Shape = Box.Sphere ? CollisionShape.Sphere : CollisionShape.Box;
            Half = new(Box.Half.X, Box.Half.Z);
            Axis = Vector2.UnitX;
            var w = owner.World;
            if (collider.Shape is CollisionShape.Box or CollisionShape.Cylinder or CollisionShape.Capsule &&
                Math.Abs(w.M12)+Math.Abs(w.M32)+Math.Abs(w.M21)+Math.Abs(w.M23) < .0001f)
            {
                var x = new Vector2(w.M11,w.M13);
                var z = new Vector2(w.M31,w.M33);
                float lx = x.Length(), lz = z.Length();
                if (lx > .0001f && lz > .0001f && Math.Abs(Vector2.Dot(x,z)) < .0001f*lx*lz)
                {
                    Shape = collider.Shape;
                    Axis = x/lx;
                    Half = Vector2.Max(new(.0001f), new Vector2(lx,lz) *
                        Vector2.Abs(new(collider.Size.X,collider.Size.Z)) * .5f);
                }
            }
            Reach = Math.Clamp(Math.Max(Half.X, Half.Y)*3.5f, .3f, 5);
            if (collider.Shape == CollisionShape.StaticMesh)
            {
                Shape = collider.Shape;
                MeshOffset = collider.Center;
                // The combined width of all islands is not a bank's influence radius.
                Reach = Math.Min(Reach,1.5f);
            }
        }

        // Static meshes are triangle surfaces, often combining both banks,
        // a submerged bed and several disconnected islands. Slice only the
        // nearby indexed triangle blocks across the local water level.
        public bool Waterline(Vector3 eye, out Vector2 separation)
        {
            separation = default;
            var world = Owner.World;
            if (!Matrix4x4.Invert(world, out var inverse)) return false;
            var center = Vector3.Transform(eye,inverse)-MeshOffset;
            var extent = (Vector3.Abs(new Vector3(inverse.M11,inverse.M12,inverse.M13)) +
                          Vector3.Abs(new Vector3(inverse.M31,inverse.M32,inverse.M33))) * Reach + new Vector3(.0001f);
            var lo = center-extent;
            var hi = center+extent;
            float best = Reach*Reach;
            foreach (var mesh in Owner.Meshes)
            {
                var boxes = World.MeshBounds(mesh);
                if (!Overlaps(boxes[0],lo,hi)) continue;
                var v = mesh.Vertices;
                var ix = mesh.Indices;
                foreach (ref readonly var block in boxes.AsSpan(1))
                {
                    if (!Overlaps(block,lo,hi)) continue;
                    for(int i=block.Start;i+2<block.End;i+=3)
                    {
                        var a = Vector3.TransformNormal(v[ix[i]].Position-center,world);
                        var b = Vector3.TransformNormal(v[ix[i+1]].Position-center,world);
                        var c = Vector3.TransformNormal(v[ix[i+2]].Position-center,world);
                        // Isolate the vertex on the opposite side of the plane.
                        if ((a.Y>0)==(b.Y>0))
                        {
                            if ((a.Y>0)==(c.Y>0)) continue;
                            (a,c) = (c,a);
                        }
                        else if ((a.Y>0)==(c.Y>0)) (a,b) = (b,a);
                        var start = Cut(a,b);
                        var segment = Cut(a,c)-start;
                        float t = -Vector2.Dot(start,segment)/Math.Max(1e-12f,segment.LengthSquared());
                        var point = start + segment*Math.Clamp(t,0,1);
                        if (point.LengthSquared() >= best) continue;
                        best = point.LengthSquared();
                        separation = -point;
                    }
                }
            }
            return best < Reach*Reach;

            static Vector2 Cut(Vector3 a, Vector3 b)
            {
                var p = a + (b-a)*(a.Y/(a.Y-b.Y));
                return new(p.X,p.Z);
            }
            static bool Overlaps(in World.PickBox box, Vector3 lo, Vector3 hi) =>
                box.Min.X<=hi.X && box.Min.Y<=hi.Y && box.Min.Z<=hi.Z &&
                box.Max.X>=lo.X && box.Max.Y>=lo.Y && box.Max.Z>=lo.Z;
        }
    }

    struct Query(Vector3 position, WaterSample sample, float strength, Physics? physics, GameObject? body)
    {
        Vector2 correction;
        float weight;
        bool blocked;

        public void Include(in Solid obstacle, in WaterFlow.Volume water)
        {
            var owner = obstacle.Owner;
            var box = obstacle.Box;
            if (blocked || owner == body || owner == sample.Owner ||
                physics != null && (!physics.GetLayerCollision(owner.Layer, sample.Owner.Layer) ||
                    body != null && !physics.GetLayerCollision(owner.Layer, body.Layer))) return;

            var offset = new Vector2(position.X-box.Center.X, position.Z-box.Center.Z);
            float maxDistance = obstacle.Half.Length() + obstacle.Reach;
            if (offset.LengthSquared() >= maxDistance*maxDistance) return;
            var x = obstacle.Axis;
            var z = new Vector2(-x.Y,x.X);
            var local = new Vector2(Vector2.Dot(offset,x), Vector2.Dot(offset,z));
            var half = obstacle.Half;
            float radius = Math.Max(half.X,half.Y);
            var edge = Vector2.Clamp(local,-half,half);
            Vector2 closest;
            if (obstacle.Shape == CollisionShape.StaticMesh)
            {
                if (!obstacle.Waterline(position with {Y = sample.SurfaceY}, out var delta)) return;
                closest = offset-delta;
            }
            else closest = obstacle.Shape == CollisionShape.Box
                ? x*edge.X + z*edge.Y : offset*(radius/Math.Max(radius,offset.Length()));
            // Test the waterline at the obstacle itself. Dry banks and solids
            // above a nearby trough must not disturb a neighbouring water cell.
            var point = box.Center + new Vector3(closest.X,0,closest.Y);
            if (!water.Surface(point, out float level, out _, out _)) return;
            float y = Math.Abs(box.Center.Y-level);
            if (y >= box.Half.Y) return;
            Vector2 normal, split = default;
            float distance;
            if (obstacle.Shape is CollisionShape.Box or CollisionShape.StaticMesh)
            {
                var separation = offset-closest;
                distance = separation.Length();
                if (distance <= .00001f) { blocked = true; return; }
                normal = separation/distance;
                // The pressure gradient along a flat upstream face points
                // toward its nearest end. Keep it tangent at the corners.
                if (obstacle.Shape == CollisionShape.Box)
                {
                    var radial = x*(edge.X/half.X) + z*(edge.Y/half.Y);
                    split = radial - normal*Vector2.Dot(radial,normal);
                }
            }
            else
            {
                if (obstacle.Shape is CollisionShape.Sphere or CollisionShape.Capsule)
                {
                    radius = Math.Min(radius, box.Half.Y);
                    float cap = Math.Max(0,y-(box.Half.Y-radius));
                    radius = MathF.Sqrt(Math.Max(0,radius*radius-cap*cap));
                }
                float length = offset.Length();
                distance = length-radius;
                if (distance <= .00001f) { blocked = true; return; }
                normal = offset/length;
            }
            if (distance >= obstacle.Reach) return;
            var relative = new Vector2(sample.Velocity.X,sample.Velocity.Z)-obstacle.Velocity;
            float speed = relative.Length();
            if (speed <= .0001f) return;
            float across = Vector2.Dot(relative,normal);
            var tangent = relative - normal*across;
            // Fade smoothly into the free current. The wake persists farther
            // than the upstream bow. Bound the response in overlapping wakes.
            float t = Math.Min(1,distance/obstacle.Reach*(across > 0 ? 1 : 1.38f));
            float amount = Math.Min(1,strength*(1-t)*(1-t));
            correction += (tangent*.28f - normal*across - split*(.92f*across))*amount;
            weight += amount;
        }

        public readonly WaterSample Result()
        {
            var planar = new Vector2(sample.Velocity.X,sample.Velocity.Z);
            planar = blocked ? planar*Math.Max(0,1-strength) : planar + correction/Math.Max(1,weight);
            return sample with { Velocity = new(planar.X, sample.Velocity.Y, planar.Y) };
        }
    }

    // Script probes can run between scene edits or outside play. Inspect the
    // current transforms directly, never the previous physics tick's index.
    public static WaterSample Sample(Scene scene, Vector3 position, WaterSample sample, in WaterFlow.Volume water)
    {
        var physics = PlaySession.Current is { } game && game.Scene == scene ? game.Physics : null;
        var query = new Query(position, sample, water.Flow.Interaction, physics, null);
        foreach (var obj in scene.Objects)
            if (obj != sample.Owner && obj.Components.Count != 0 && obj.ActiveInHierarchy)
                foreach (var component in obj.Components)
                    if (component is ColliderComponent { Enabled:true, Trigger:false } collider)
                        query.Include(new Solid(obj, collider), water);
        return query.Result();
    }

    // Build once per fixed step before updating velocities. Keep oversized
    // shapes in a separate list so long seawalls cannot exhaust the grid.
    readonly Dictionary<(int X,int Z),int> heads = [];
    readonly List<(int Index, int Next)> links = [];
    readonly List<Solid> solids = [];
    readonly List<Solid> large = [];
    static int Cell(float m) => (int)Math.Clamp(MathF.Floor(m/6),-100000000,100000000);

    public void Build(Scene scene)
    {
        foreach (var owner in scene.Objects)
        {
            if (owner.Components.Count == 0 || !owner.ActiveInHierarchy) continue;
            foreach (var component in owner.Components)
            {
                if (component is not ColliderComponent { Enabled:true, Trigger:false } collider) continue;
                var solid = new Solid(owner, collider);
                var p = solid.Box.Center;
                float extent = solid.Half.Length()+solid.Reach;
                if (extent > 9) { large.Add(solid); continue; }
                int id = solids.Count;
                solids.Add(solid);
                int x1 = Cell(p.X+extent), z1 = Cell(p.Z+extent);
                for(int z=Cell(p.Z-extent);z<=z1;z++)
                for(int x=Cell(p.X-extent);x<=x1;x++)
                {
                    links.Add((id,heads.GetValueOrDefault((x,z))));
                    heads[(x,z)] = links.Count;
                }
            }
        }
    }

    public WaterSample At(Physics physics, GameObject body, Vector3 position, WaterSample sample, in WaterFlow.Volume water)
    {
        var query = new Query(position, sample, water.Flow.Interaction, physics, body);
        for(int n=heads.GetValueOrDefault((Cell(position.X),Cell(position.Z))); n!=0;)
        {
            var link = links[n-1];
            query.Include(solids[link.Index],water);
            n = link.Next;
        }
        foreach (var obstacle in large) query.Include(obstacle,water);
        return query.Result();
    }

    public void Clear()
    {
        heads.Clear(); links.Clear(); solids.Clear(); large.Clear();
    }
}
