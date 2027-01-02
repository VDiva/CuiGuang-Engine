using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

public sealed partial class NavAgentComponent
{
    // Used by path planning and by each proposed motion segment. Keep vertical
    // rejection, floor tolerance and horizontal inflation identical in both.
    internal readonly struct Corridor
    {
        readonly GameObject agent;
        readonly GameObject? target;
        readonly float feet, head;
        public readonly Vector3 Start;
        public readonly float Padding;

        public Corridor(NavAgentComponent nav, GameObject agent, GameObject? target)
        {
            this.agent = agent;
            this.target = target;
            Start = agent.WorldPosition;
            float radius = Math.Max(0, nav.Radius);
            Padding = radius + 1e-4f;
            feet = Start.Y;
            head = feet + Math.Max(.2f, radius * 2);
            if (agent.Get<ColliderComponent>() is { } collider)
            {
                var body = Physics.Bounds.From(agent, collider);
                feet = body.Center.Y - body.Half.Y;
                head = body.Center.Y + body.Half.Y;
            }
        }

        public bool TryBlock(in Obstacle entry, out Block block)
        {
            block = default;
            var owner = entry.Owner;
            if (owner == agent || owner == target) return false;
            var bounds = entry.Movable == null || entry.Tracked ? entry.Bounds : Physics.Bounds.From(owner, entry.Movable);
            float top = bounds.Center.Y + bounds.Half.Y;
            if (top <= feet + .05f || bounds.Center.Y - bounds.Half.Y >= head) return false;
            if (top <= Start.Y + .05f && Math.Abs(Start.X - bounds.Center.X) < bounds.Half.X &&
                Math.Abs(Start.Z - bounds.Center.Z) < bounds.Half.Z) return false;
            var half = bounds.Half + new Vector3(Padding);
            block = new(bounds.Center.X - half.X, bounds.Center.X + half.X,
                bounds.Center.Z - half.Z, bounds.Center.Z + half.Z);
            return true;
        }
    }

    internal record struct Obstacle(GameObject Owner, Physics.Bounds Bounds, ColliderComponent? Movable)
    {
        public bool Tracked;
    }

    // Built once for a contiguous group of agents. The scene's public component
    // lists can change without notice, so candidate membership never crosses
    // an arbitrary callback or a frame boundary.
    internal sealed class ObstacleIndex
    {
        const int GridThreshold = 32;
        const float Cell = 8;
        readonly List<Obstacle> entries = [];
        readonly Dictionary<(int X,int Z), int> buckets = [];
        readonly List<(int Index,int Next)> links = [];
        readonly List<int> unbounded = [];
        // The common one-box mover stores its slot directly. Only siblings
        // require extra links. Nested movers share the same slot and bounds.
        readonly Dictionary<GameObject, (int Slot, int Next)> moving = new(ReferenceEqualityComparer.Instance);
        readonly List<(int Slot, int Next)> additional = [];
        readonly List<(int Index, (int x,int z) Lo, (int x,int z) Hi)> carried = [];
        bool trackAgents;
        (int x,int z) firstCell, lastCell;
        bool hasExtent, indexed;
        uint[] seen = [];
        uint query;
        public int Count => entries.Count;

        public void Clear()
        {
            entries.Clear();
            buckets.Clear();
            links.Clear();
            unbounded.Clear();
            moving.Clear();
            additional.Clear();
            carried.Clear();
            trackAgents = false;
            hasExtent = indexed = false;
        }

        static bool CanMove(GameObject owner)
        {
            for (GameObject? p = owner; p != null; p = p.Parent)
                if (p.Get<NavAgentComponent>() != null) return true;
            return false;
        }

        static bool Cells(Vector3 min, Vector3 max, int limit, out (int x,int z) lo, out (int x,int z) hi)
        {
            lo = hi = default;
            // Huge/nonfinite transforms take the exact linear path. Pad the
            // broad phase for rounding at bucket edges at large coordinates.
            if (!(MathF.Max(MathF.Abs(min.X),MathF.Abs(max.X)) < 1_000_000 &&
                MathF.Max(MathF.Abs(min.Z),MathF.Abs(max.Z)) < 1_000_000)) return false;
            lo = ((int)MathF.Floor((min.X-.25f)/Cell), (int)MathF.Floor((min.Z-.25f)/Cell));
            hi = ((int)MathF.Floor((max.X+.25f)/Cell), (int)MathF.Floor((max.Z+.25f)/Cell));
            return (long)(hi.x-lo.x+1)*(hi.z-lo.z+1) <= limit;
        }

        void Register(GameObject mover)
        {
            ref var head = ref CollectionsMarshal.GetValueRefOrAddDefault(moving, mover, out bool exists);
            if (exists) additional.Add(head);
            head = (carried.Count, exists ? additional.Count : 0);
        }

        // Every agent ancestor can move this collider independently in one
        // step. Bound the number of links for deeply nested agent chains.
        bool RegisterMovers(GameObject owner)
        {
            if (owner.Parent == null) { Register(owner); return true; }
            GameObject? first = null;
            int count = 0;
            for (GameObject? p = owner; p != null; p = p.Parent)
            {
                if (p.Get<NavAgentComponent>() == null) continue;
                if (++count > 8) return false;
                first ??= p;
            }
            if (first == null) return false;
            Register(first);
            if (count > 1)
                for (var p = first.Parent; p != null; p = p.Parent)
                    if (p.Get<NavAgentComponent>() != null) Register(p);
            return true;
        }

        public void Build(Scene scene) => Build(scene, false);

        public void Build(Scene scene, bool trackAgents)
        {
            Clear();
            this.trackAgents = trackAgents;
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            bool fixedBounds = true;
            foreach (var obj in scene.Objects)
            {
                if (obj.Components.Count == 1 && obj.Components[0] is not ColliderComponent) continue;
                if (obj.Get<ColliderComponent>() is not { Trigger: false } collider || !obj.ActiveInHierarchy ||
                    (!collider.Static && obj.Get<RigidBodyComponent>() != null)) continue;
                // Earlier agents can change the position of their children.
                if (CanMove(obj))
                {
                    entries.Add(new(obj, default, collider));
                    fixedBounds = false;
                    continue;
                }
                var bounds = Physics.Bounds.From(obj, collider);
                entries.Add(new(obj, bounds, null));
                var low = bounds.Center - bounds.Half;
                var high = bounds.Center + bounds.Half;
                // Min/Max can hide a NaN. Only reject entire groups when
                // every horizontal extent satisfies the grid's limits.
                fixedBounds &= low.X > -1_000_000 && low.Z > -1_000_000 &&
                    high.X < 1_000_000 && high.Z < 1_000_000;
                min = Vector3.Min(min, low);
                max = Vector3.Max(max, high);
            }
            hasExtent = entries.Count >= GridThreshold && fixedBounds &&
                Cells(min, max, int.MaxValue, out firstCell, out lastCell);
        }

        // A distant group may never intersect a route during this update.
        // Keep the original index and unbounded list for local searches.
        void EnsureBuckets()
        {
            if (indexed) return;
            indexed = true;
            var items = CollectionsMarshal.AsSpan(entries);
            for (int i = 0; i < items.Length; i++)
            {
                ref var obstacle = ref items[i];
                var b = obstacle.Bounds;
                if (obstacle.Movable is { } collider)
                {
                    // Only the shared agent loop reports every movement.
                    if (!trackAgents)
                    {
                        unbounded.Add(i);
                        continue;
                    }
                    b = Physics.Bounds.From(obstacle.Owner, collider);
                }
                if (!Cells(b.Center-b.Half, b.Center+b.Half, 16, out var lo, out var hi))
                {
                    unbounded.Add(i);
                    continue;
                }
                if (obstacle.Movable != null)
                {
                    if (!RegisterMovers(obstacle.Owner))
                    {
                        unbounded.Add(i);
                        continue;
                    }
                    carried.Add((i, lo, hi));
                    obstacle.Bounds = b;
                    obstacle.Tracked = true;
                }
                Link(i, lo, hi);
            }
        }

        void Link(int i, (int x,int z) lo, (int x,int z) hi)
        {
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.z; z <= hi.z; z++)
            {
                ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(buckets, (x,z), out _);
                links.Add((i, head));
                head = links.Count;
            }
        }

        public void Moved(GameObject owner)
        {
            if (moving.Count == 0 || !moving.TryGetValue(owner, out var head)) return;
            var slots = CollectionsMarshal.AsSpan(carried);
            var items = CollectionsMarshal.AsSpan(entries);
            while (true)
            {
                ref var previous = ref slots[head.Slot];
                ref var obstacle = ref items[previous.Index];
                if (obstacle.Tracked)
                {
                    // Refresh even for motion within the same cells. Multiple
                    // ancestors can arrive here before another agent queries.
                    var b = Physics.Bounds.From(obstacle.Owner, obstacle.Movable!);
                    obstacle.Bounds = b;
                    if (!Cells(b.Center-b.Half, b.Center+b.Half, 16, out var lo, out var hi))
                    {
                        obstacle.Tracked = false;
                        unbounded.Add(previous.Index);
                    }
                    else if (lo.x < previous.Lo.x || lo.z < previous.Lo.z ||
                        hi.x > previous.Hi.x || hi.z > previous.Hi.z)
                    {
                        // Old links are conservative. Window queries deduplicate.
                        previous.Lo = lo;
                        previous.Hi = hi;
                        Link(previous.Index, lo, hi);
                    }
                }
                if (head.Next == 0) return;
                head = additional[head.Next - 1];
            }
        }

        public bool Blocked(NavAgentComponent nav, GameObject agent, GameObject? target, Vector3 end)
        {
            if (entries.Count == 0) return false;
            var line = new Corridor(nav, agent, target);
            var padding = new Vector3(line.Padding);
            if (entries.Count < GridThreshold || !Cells(Vector3.Min(line.Start,end)-padding,
                Vector3.Max(line.Start,end)+padding, 256, out var lo, out var hi))
            {
                foreach (ref readonly var item in CollectionsMarshal.AsSpan(entries))
                    if (line.TryBlock(item,out var block) && block.Cuts(line.Start,end)) return true;
                return false;
            }
            if (hasExtent && (hi.x < firstCell.x || hi.z < firstCell.z ||
                lo.x > lastCell.x || lo.z > lastCell.z)) return false;
            EnsureBuckets();
            foreach (int i in unbounded)
                if (line.TryBlock(entries[i],out var block) && block.Cuts(line.Start,end)) return true;
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.z; z <= hi.z; z++)
            {
                int head = buckets.GetValueOrDefault((x,z));
                while (head != 0)
                {
                    var link = links[head-1];
                    if (line.TryBlock(entries[link.Index],out var block) && block.Cuts(line.Start,end)) return true;
                    head = link.Next;
                }
            }
            return false;
        }

        internal void Collect(NavAgentComponent nav, GameObject agent, GameObject? target, List<Block> blocks)
            => Collect(new Corridor(nav, agent, target), blocks);

        void Collect(in Corridor line, List<Block> blocks)
        {
            blocks.Clear();
            foreach (ref readonly var item in CollectionsMarshal.AsSpan(entries))
                if (line.TryBlock(item,out var block)) blocks.Add(block);
        }

        // Search expands this window before testing any edge outside it. All
        // results are boolean intersections, so bucket order is immaterial.
        // Returning false means a complete scan, no further expansion needed.
        internal bool CollectWindow(in Corridor line, Vector3 min, Vector3 max, List<Block> blocks)
        {
            var pad = new Vector3(line.Padding);
            if (entries.Count < GridThreshold || !Cells(min-pad, max+pad, 256, out var lo, out var hi))
            {
                Collect(line, blocks);
                return false;
            }
            blocks.Clear();
            EnsureBuckets();
            if (seen.Length < entries.Count) seen = new uint[entries.Capacity];
            if (++query == 0) { Array.Clear(seen); query = 1; }
            foreach (int i in unbounded)
            {
                seen[i] = query;
                if (line.TryBlock(entries[i], out var block)) blocks.Add(block);
            }
            for (int x = lo.x; x <= hi.x; x++)
            for (int z = lo.z; z <= hi.z; z++)
            {
                int head = buckets.GetValueOrDefault((x,z));
                while (head != 0)
                {
                    var (i, next) = links[head-1];
                    head = next;
                    if (seen[i] == query) continue;
                    seen[i] = query;
                    if (line.TryBlock(entries[i], out var block)) blocks.Add(block);
                }
            }
            return true;
        }
    }
}
