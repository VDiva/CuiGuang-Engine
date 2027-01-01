using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

public sealed partial class NavAgentComponent
{
    readonly record struct Block(float Left, float Right, float Back, float Front)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Cuts(Vector3 a, Vector3 b)
        {
            if (Math.Max(a.X, b.X) <= Left || Math.Min(a.X, b.X) >= Right ||
                Math.Max(a.Z, b.Z) <= Back || Math.Min(a.Z, b.Z) >= Front) return false;
            if (a.X == b.X || a.Z == b.Z) return true;
            float x0 = (Left - a.X) / (b.X - a.X), x1 = (Right - a.X) / (b.X - a.X);
            float z0 = (Back - a.Z) / (b.Z - a.Z), z1 = (Front - a.Z) / (b.Z - a.Z);
            return Math.Max(Math.Min(x0, x1), Math.Min(z0, z1)) < Math.Min(Math.Max(x0, x1), Math.Max(z0, z1));
        }
    }

    // Scratch is local to the scene and shared only by synchronous grid queries.
    // No live object or published route is retained by the search.
    internal sealed class GridSearch
    {
        readonly List<Block> obstacles = [], wide = [];
        readonly Dictionary<int, List<Block>> bands = [];
        readonly Stack<List<Block>> reusableRows = [];
        readonly List<Vector3> raw = [];
        (int Slot, float Priority)[] open = [];
        int pending;
        float startZ, bandSize;
        int Band(float z) => (int)Math.Clamp(MathF.Floor((z - startZ) / bandSize), -100000, 100000);

        public int Plan(NavAgentComponent nav, List<GameObject> candidates, GameObject agent,
            GameObject? target, Vector3 goal, Queue<Vector3> path)
        {
            var start = agent.WorldPosition;
            float cell = Math.Clamp(nav.CellSize, .15f, 5);
            float radius = Math.Max(0, nav.Radius);
            float feet = start.Y, head = start.Y + Math.Max(.2f, radius * 2);
            if (agent.Get<ColliderComponent>() is { } agentCollider)
            {
                var body = Physics.Bounds.From(agent, agentCollider);
                feet = body.Center.Y - body.Half.Y; head = body.Center.Y + body.Half.Y;
            }
            obstacles.Clear();
            bool blocked = false;
            const float eps = 1e-4f;
            foreach (var obj in candidates)
            {
                if (obj == agent || obj == target || obj.Components.Count == 0 || !obj.ActiveInHierarchy ||
                    obj.Get<ColliderComponent>() is not { Trigger: false } collider ||
                    (!collider.Static && obj.Get<RigidBodyComponent>() != null)) continue;
                var b = Physics.Bounds.From(obj, collider);
                float top = b.Center.Y + b.Half.Y;
                if (top <= feet + .05f || b.Center.Y - b.Half.Y >= head) continue;
                if (top <= start.Y + .05f && Math.Abs(start.X - b.Center.X) < b.Half.X &&
                    Math.Abs(start.Z - b.Center.Z) < b.Half.Z) continue;
                var half = b.Half + new Vector3(radius + eps);
                var block = new Block(b.Center.X - half.X, b.Center.X + half.X, b.Center.Z - half.Z, b.Center.Z + half.Z);
                blocked |= block.Cuts(start, goal);
                obstacles.Add(block);
            }

            if (!blocked)
            {
                path.Enqueue(goal);
                return 0;
            }

            startZ = start.Z;
            bandSize = cell * 4;
            foreach (var row in bands.Values) { row.Clear(); reusableRows.Push(row); }
            bands.Clear();
            wide.Clear();
            if (obstacles.Count > 64)
            {
                foreach (var block in obstacles)
                {
                    int low = Band(block.Back), high = Band(block.Front);
                    if (high - low > 16) { wide.Add(block); continue; }
                    for (int row = low; row <= high; row++)
                    {
                        if (!bands.TryGetValue(row, out var rowBlocks))
                            bands.Add(row, rowBlocks = reusableRows.TryPop(out var available) ? available : []);
                        rowBlocks.Add(block);
                    }
                }
            }
            return Search(start, goal, cell, nav.StopDistance, nav.SmoothPath, path);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool Clear(Vector3 a, Vector3 b) =>
            obstacles.Count == 1 ? !obstacles[0].Cuts(a, b) : ClearMany(a, b);

        bool ClearMany(Vector3 a, Vector3 b)
        {
            foreach (var block in bands.Count == 0 ? obstacles : wide)
                if (block.Cuts(a, b)) return false;
            if (bands.Count != 0)
            {
                int first = Band(a.Z), last = Band(b.Z);
                for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
                    if (bands.TryGetValue(i, out var row))
                        foreach (var block in row)
                            if (block.Cuts(a, b)) return false;
            }
            return true;
        }

        // One slot replaces separate cost, predecessor and closed dictionaries.
        // The original budget allows at most 4095 discovered nodes + 8 neighbors,
        // so an 8192-slot table always has room. Stamps avoid clearing per agent.
        const int Budget = 4096, Mask = 2 * Budget - 1;
        struct Node
        {
            public int X, Z, Parent;
            public float Cost;
            public uint Stamp;
            public bool Closed;
        }
        Node[] nodes = [];
        uint stamp;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int Slot(int x, int z)
        {
            int index = unchecked(x * 101 + z * 3271) & Mask;
            while (nodes[index].Stamp == stamp && (nodes[index].X != x || nodes[index].Z != z))
                index = (index + 1) & Mask;
            return index;
        }

        // Same four-child heap and strict priority comparisons as PriorityQueue.
        // Specializing the two hot operations avoids cold generic queue code
        // during the first wave of searches. Equal priorities keep their order.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Push(int slot, float priority)
        {
            if (pending == open.Length) Array.Resize(ref open, Math.Max(128, pending*2));
            int i = pending++;
            while (i > 0)
            {
                int parent = (i - 1) >> 2;
                if (priority.CompareTo(open[parent].Priority) >= 0) break;
                open[i] = open[parent];
                i = parent;
            }
            open[i] = (slot, priority);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int Pop()
        {
            int result = open[0].Slot;
            var tail = open[--pending];
            int i = 0;
            while (true)
            {
                int best = (i << 2) + 1;
                if (best >= pending) break;
                int limit = Math.Min(pending, best + 4);
                for (int child = best + 1; child < limit; child++)
                    if (open[child].Priority.CompareTo(open[best].Priority) < 0) best = child;
                if (tail.Priority.CompareTo(open[best].Priority) <= 0) break;
                open[i] = open[best];
                i = best;
            }
            open[i] = tail;
            return result;
        }

        const float DiagCost = 1.41421356f;
        static readonly (int dx, int dz, float stepCost)[] Offsets =
        [
            (1, 0, 1f), (-1, 0, 1f), (0, 1, 1f), (0, -1, 1f),
            (1, 1, DiagCost), (1, -1, DiagCost), (-1, 1, DiagCost), (-1, -1, DiagCost)
        ];

        // Searches are infrequent but bursty. Optimize the first blocked query
        // without waiting for the runtime to tier up on a later replan.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int Search(Vector3 start, Vector3 goal, float cell, float stop, bool smooth, Queue<Vector3> path)
        {
            if (nodes.Length == 0) nodes = new Node[Mask + 1];
            if (++stamp == 0) { Array.Clear(nodes); stamp = 1; }
            nodes[0] = new Node { Stamp = stamp };
            pending = 0;
            Push(0, 0f);
            int count = 1, expanded = 0;
            Vector3 Pos(int x, int z) => start + new Vector3(x * cell, 0, z * cell);
            while (pending > 0 && count < Budget)
            {
                int current = Pop();
                ref var node = ref nodes[current];
                if (node.Closed) continue;
                node.Closed = true;
                expanded++;
                var here = Pos(node.X, node.Z);
                float remaining = Vector3.Distance(here, goal);
                if (remaining <= stop || (remaining < .9f * cell && Clear(here, goal)))
                {
                    raw.Clear();
                    for (int i = current; i != 0; i = nodes[i].Parent) raw.Add(Pos(nodes[i].X, nodes[i].Z));
                    raw.Reverse();
                    if (remaining > stop) raw.Add(goal);
                    Emit(start, smooth, path);
                    return expanded;
                }

                // The full 3x3 neighborhood can often be rejected with one
                // bounds check before testing its diagonal and corner segments.
                bool nearObstacle = true;
                if (obstacles.Count == 1)
                {
                    var block = obstacles[0];
                    nearObstacle = start.Z + (node.Z + 1) * cell > block.Back && start.Z + (node.Z - 1) * cell < block.Front &&
                                   start.X + (node.X + 1) * cell > block.Left && start.X + (node.X - 1) * cell < block.Right;
                }
                foreach (var (dx, dz, stepCost) in Offsets)
                {
                    int x = node.X + dx, z = node.Z + dz;
                    int index = Slot(x, z);
                    ref var next = ref nodes[index];
                    float tentative = node.Cost + stepCost;
                    if (next.Stamp == stamp && next.Cost <= tentative) continue;
                    var point = Pos(x, z);
                    if (nearObstacle)
                    {
                        if (!Clear(here, point)) continue;
                        if (dx != 0 && dz != 0 && (!Clear(here, Pos(x, node.Z)) || !Clear(here, Pos(node.X, z)))) continue;
                    }
                    if (next.Stamp != stamp)
                    {
                        next = new Node { X = x, Z = z, Stamp = stamp };
                        count++;
                    }
                    next.Parent = current;
                    next.Cost = tentative;
                    Push(index, tentative + Vector3.Distance(point, goal) / cell);
                }
            }
            return expanded;
        }

        void Emit(Vector3 anchor, bool smooth, Queue<Vector3> path)
        {
            for (int i = 0; i < raw.Count; i++)
            {
                if (smooth)
                    for (int j = raw.Count - 1; j > i; j--)
                        if (Clear(anchor, raw[j])) { i = j; break; }
                path.Enqueue(anchor = raw[i]);
            }
        }
    }
}
