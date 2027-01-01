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
            var bounds = entry.Movable == null ? entry.Bounds : Physics.Bounds.From(owner, entry.Movable);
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

    internal readonly record struct Obstacle(GameObject Owner, Physics.Bounds Bounds, ColliderComponent? Movable);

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
        uint[] seen = [];
        uint query;
        public int Count => entries.Count;

        public void Clear()
        {
            entries.Clear();
            buckets.Clear();
            links.Clear();
            unbounded.Clear();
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

        public void Build(Scene scene)
        {
            Clear();
            foreach (var obj in scene.Objects)
            {
                if (obj.Get<ColliderComponent>() is not { Trigger: false } collider || !obj.ActiveInHierarchy ||
                    (!collider.Static && obj.Get<RigidBodyComponent>() != null)) continue;
                // Earlier agents can change the position of their children.
                entries.Add(CanMove(obj) ? new(obj, default, collider) : new(obj, Physics.Bounds.From(obj, collider), null));
            }
            if (entries.Count < GridThreshold) return;
            for (int i = 0; i < entries.Count; i++)
            {
                var obstacle = entries[i];
                var b = obstacle.Bounds;
                if (obstacle.Movable != null || !Cells(b.Center-b.Half, b.Center+b.Half, 16, out var lo, out var hi))
                {
                    unbounded.Add(i);
                    continue;
                }
                for (int x = lo.x; x <= hi.x; x++)
                for (int z = lo.z; z <= hi.z; z++)
                {
                    ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(buckets, (x,z), out _);
                    links.Add((i, head));
                    head = links.Count;
                }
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
            foreach (int i in unbounded)
                if (line.TryBlock(entries[i], out var block)) blocks.Add(block);
            if (seen.Length < entries.Count) seen = new uint[entries.Capacity];
            if (++query == 0) { Array.Clear(seen); query = 1; }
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
