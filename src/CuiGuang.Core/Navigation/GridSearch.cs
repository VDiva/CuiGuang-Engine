using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

public sealed partial class NavAgentComponent
{
    internal readonly record struct Block(float Left, float Right, float Back, float Front)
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

    // Keep only the numeric inputs of an expensive failed search. A retry
    // still resolves live colliders, including direct edits and moving parents.
    sealed class FailedSearch
    {
        public Vector3 Start, Goal, Min, Max;
        public float Cell, Stop;
        public bool Windowed;
        public Block[] Blocks = [];
        public int Count;
    }

    // Scratch is local to the scene and shared only by synchronous grid queries.
    // No live object or published route is retained by the search.
    internal sealed class GridSearch
    {
        readonly List<Block> obstacles = [], wide = [], nearby = [];
        List<Block>? startRegion;
        readonly Dictionary<int, List<Block>> bands = [];
        readonly Stack<List<Block>> reusableRows = [];
        readonly List<Vector3> raw = [];
        (int Slot, float Priority)[] open = [];
        int pending;
        float startZ, bandSize;
        int Band(float z) => (int)Math.Clamp(MathF.Floor((z - startZ) / bandSize), -100000, 100000);

        public int Detour(NavAgentComponent nav, ObstacleIndex candidates, GameObject agent,
            GameObject? target, Vector3 goal, Queue<Vector3> path, bool retry = false)
        {
            float cell = Math.Clamp(nav.CellSize, .15f, 5);
            var line = new Corridor(nav, agent, target);
            var failed = nav.failedSearch;
            if (retry && failed != null && failed.Start == line.Start && failed.Goal == goal &&
                failed.Cell == cell && failed.Stop == nav.StopDistance)
            {
                // Every edge tested was inside the final, monotonically grown
                // window. A full scan ends window growth and must stay full.
                if (failed.Windowed) candidates.CollectWindow(line, failed.Min, failed.Max, obstacles);
                else candidates.Collect(nav, agent, target, obstacles);
                if (CollectionsMarshal.AsSpan(obstacles).SequenceEqual(failed.Blocks.AsSpan(0, failed.Count))) return 0;
            }
            nav.failedSearch = null;
            startZ = line.Start.Z;
            bandSize = cell * 4;
            int expanded = Search(line, candidates, goal, cell, nav.StopDistance, nav.SmoothPath, path,
                out var min, out var max, out bool local);
            if (path.Count == 0 && expanded >= 64 && obstacles.Count is > 0 and <= 128)
            {
                failed ??= new();
                failed.Start = line.Start;
                failed.Goal = goal;
                failed.Cell = cell;
                failed.Stop = nav.StopDistance;
                failed.Min = min;
                failed.Max = max;
                failed.Windowed = local;
                failed.Count = obstacles.Count;
                if (failed.Blocks.Length < obstacles.Count) failed.Blocks = new Block[obstacles.Count];
                obstacles.CopyTo(failed.Blocks);
                nav.failedSearch = failed;
            }
            return expanded;
        }

        bool Gather(in Corridor line, ObstacleIndex candidates, Vector3 min, Vector3 max)
        {
            bool local = candidates.CollectWindow(line, min, max, obstacles);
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
            return local;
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

        // All eight steps and their two corner tests stay inside this 3x3
        // neighborhood. Filter once per expansion, keeping the original exact
        // segment test for anything that can touch it, including thin walls.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void GatherNearby(Vector3 low, Vector3 high)
        {
            nearby.Clear();
            Filter(bands.Count == 0 ? obstacles : wide, low, high);
            if (bands.Count == 0) return;
            int last = Band(high.Z);
            for (int row = Band(low.Z); row <= last; row++)
                if (bands.TryGetValue(row, out var blocks)) Filter(blocks, low, high);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Filter(List<Block> blocks, Vector3 low, Vector3 high)
        {
            foreach (ref readonly var b in CollectionsMarshal.AsSpan(blocks))
            {
                if (high.X <= b.Left || low.X >= b.Right || high.Z <= b.Back || low.Z >= b.Front) continue;
                nearby.Add(b);
            }
        }

        // One slot replaces separate cost, predecessor and closed dictionaries.
        // The original budget allows at most 4095 discovered nodes + 8 neighbors,
        // so an 8192-slot table always has room. Stamps avoid clearing per agent.
        const int BudgetSide = 64, Budget = BudgetSide * BudgetSide, Mask = 2 * Budget - 1;
        struct Node
        {
            // A move changes either coordinate by at most one. Even the
            // longest chain is bounded by Budget, and Parent by Mask.
            public short X, Z;
            public float Cost;
            public uint Stamp;
            public ushort Parent;
            public bool Closed;
        }
        Node[] nodes = [];
        uint stamp;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int Slot(int x, int z)
        {
            // Adjacent X coordinates share cache lines. Step by an odd
            // number on collisions to avoid walking along a populated row.
            int index = (x + z * 91) & Mask;
            while (nodes[index].Stamp == stamp && (nodes[index].X != x || nodes[index].Z != z))
                index = (index + 257) & Mask;
            return index;
        }

        // Same four-child heap and strict priority comparisons as PriorityQueue.
        // Specializing the two hot operations avoids cold generic queue code
        // during the first wave of searches. Equal priorities keep their order.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Push(int slot, float priority)
        {
            // Costs and distances are nonnegative. Match Single.CompareTo
            // for a malformed input once, before the heap comparisons.
            if (float.IsNaN(priority)) priority = float.NegativeInfinity;
            if (pending == open.Length) Array.Resize(ref open, Math.Max(128, pending*2));
            int i = pending++;
            while (i > 0)
            {
                int parent = (i - 1) >> 2;
                if (priority >= open[parent].Priority) break;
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
                    if (open[child].Priority < open[best].Priority) best = child;
                if (tail.Priority <= open[best].Priority) break;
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

        // A wall separates the start and goal. Can A* even reach
        // either end before exhausting its discovery budget? On the start
        // side count cells reachable by walking sideways on the start row
        // and then away from the wall, at most 63 + 32 steps. With no other
        // blockers even the central 64x64 cells suffice. Along such a path
        // frontier priority g+h increases by at most 2 per step (cost 1 and change
        // in distance <= 1). Until the budget is reached, some such cell
        // must still be open, even if A* explores outside that rectangle.
        // Walking around an end costs at least the transverse displacement.
        // Use a loose bound of 3 per step and guard cells for rounding.
        bool BeyondBudget(in Corridor line, ObstacleIndex candidates, bool local, Vector3 goal, float cell, float stop)
        {
            var start = line.Start;
            if (!(cell >= .15f && cell <= 5 && stop >= 0 && start.Y == goal.Y &&
                Math.Max(Math.Abs(start.X), Math.Abs(start.Z)) < 16384 &&
                Math.Max(Math.Abs(goal.X), Math.Abs(goal.Z)) < 16384)) return false;
            float distance = Vector3.Distance(start, goal);
            if (!(distance <= 256 * cell)) return false;
            float reach = distance + (3 * (BudgetSide + BudgetSide / 2) + 4) * cell;
            float clearance = stop + 2 * cell;
            // Keep the goal's stopping disk and the final short segment
            // strictly on the other side. Reject starts inside a blocker.
            foreach (var wall in obstacles)
            {
                if (!(wall.Right - wall.Left >= .05f * cell && wall.Front - wall.Back >= .05f * cell))
                    continue;
                bool acrossZ = wall.Left < start.X - reach && wall.Right > start.X + reach &&
                    ((start.Z < wall.Back && goal.Z > wall.Front + clearance) ||
                     (start.Z > wall.Front && goal.Z < wall.Back - clearance));
                bool acrossX = wall.Back < start.Z - reach && wall.Front > start.Z + reach &&
                    ((start.X < wall.Left && goal.X > wall.Right + clearance) ||
                     (start.X > wall.Right && goal.X < wall.Left - clearance));
                if (!acrossX && !acrossZ) continue;
                if (!local && obstacles.Count == 1) return true;

                // The initial search window can omit obstacles behind us. Verify
                // the whole start region without changing the normal A* window.
                var extent = new Vector3(BudgetSide * cell);
                var low = start - extent;
                var high = start + extent;
                var blocks = obstacles;
                if (local)
                {
                    blocks = startRegion ??= [];
                    candidates.CollectWindow(line, low, high, blocks);
                }
                if (blocks.Count == 0 || (blocks.Count == 1 && blocks[0] == wall)) return true;
                return HasStartSpace(blocks, wall, start, cell, acrossZ);
            }
            return false;
        }

        // Each column ends before its nearest blocker. Columns behind a
        // blocked start-row cell are disconnected from this one-turn path.
        // Overestimating a blocker only falls back to the regular search.
        static bool HasStartSpace(List<Block> blocks, in Block wall, Vector3 start, float cell, bool acrossZ)
        {
            const int center = BudgetSide - 1;
            const int steps = center + BudgetSide / 2;
            Span<int> heights = stackalloc int[2 * center + 1];
            heights.Fill(BudgetSide);
            float lateral = acrossZ ? start.X : start.Z;
            float origin = acrossZ ? start.Z : start.X;
            bool negative = origin < (acrossZ ? wall.Back : wall.Left);
            foreach (var block in blocks)
            {
                if (block == wall) continue;
                float a = acrossZ ? block.Left : block.Back;
                float b = acrossZ ? block.Right : block.Front;
                float lo = acrossZ ? block.Back : block.Left;
                float hi = acrossZ ? block.Front : block.Right;
                if (!(a <= b && lo <= hi)) return false;
                // Round outwards with room for position rounding at the
                // world coordinate and cell size limits of BeyondBudget.
                float pad = .1f * cell;
                if (negative ? lo > origin + pad : hi < origin - pad) continue;
                float distance = negative ? origin - hi : lo - origin;
                if (distance > center * cell + pad) continue;
                int count = (int)Math.Clamp((distance - pad) / cell, 0, BudgetSide);
                // Mark both endpoints of a crossed horizontal edge. A thin
                // obstacle can cut the start row between two grid points.
                int first = (int)Math.Clamp(MathF.Floor((a - lateral - pad) / cell), -center, center + 1);
                int last = (int)Math.Clamp(MathF.Ceiling((b - lateral + pad) / cell), -center - 1, center);
                for (int x = first; x <= last; ++x)
                    heights[center + x] = Math.Min(heights[center + x], count);
            }
            int free = heights[center];
            if (free == 0) return false;
            for (int sign = -1; sign <= 1; sign += 2)
                for (int x = 1; x <= center; ++x)
                {
                    int count = heights[center + sign * x];
                    if (count == 0) break;
                    free += Math.Min(count, steps + 1 - x);
                    if (free >= Budget) return true;
                }
            return false;
        }

        // Searches are infrequent but bursty. Optimize the first blocked query
        // without waiting for the runtime to tier up on a later replan.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int Search(in Corridor line, ObstacleIndex candidates, Vector3 goal, float cell, float stop, bool smooth, Queue<Vector3> path,
            out Vector3 min, out Vector3 max, out bool local)
        {
            var start = line.Start;
            var margin = new Vector3(Math.Max(8, 16 * cell));
            min = Vector3.Min(start, goal) - margin;
            max = Vector3.Max(start, goal) + margin;
            local = Gather(line, candidates, min, max);
            if (obstacles.Count > 0 && BeyondBudget(line, candidates, local, goal, cell, stop))
                return 0;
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
                // Cover the whole neighborhood, including both corner checks.
                // Never shrink this window. String pulling can later join any
                // two previously visited points, including the exact goal.
                if (local)
                {
                    var low = Pos(node.X - 1, node.Z - 1);
                    var high = Pos(node.X + 1, node.Z + 1);
                    if (low.X < min.X || low.Z < min.Z || high.X > max.X || high.Z > max.Z)
                    {
                        min = Vector3.Min(min, low - margin);
                        max = Vector3.Max(max, high + margin);
                        local = Gather(line, candidates, min, max);
                    }
                }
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
                var close = obstacles;
                var lower = Pos(node.X - 1, node.Z - 1);
                var upper = Pos(node.X + 1, node.Z + 1);
                bool nearObstacle;
                if (obstacles.Count == 1)
                {
                    var block = obstacles[0];
                    nearObstacle = upper.Z > block.Back && lower.Z < block.Front &&
                                   upper.X > block.Left && lower.X < block.Right;
                }
                else
                {
                    GatherNearby(lower, upper);
                    close = nearby;
                    nearObstacle = close.Count != 0;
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
                        bool blocked = false;
                        foreach (ref readonly var block in CollectionsMarshal.AsSpan(close))
                        {
                            if (block.Cuts(here, point) || (dx != 0 && dz != 0 &&
                                (block.Cuts(here, Pos(x, node.Z)) || block.Cuts(here, Pos(node.X, z)))))
                            {
                                blocked = true;
                                break;
                            }
                        }
                        if (blocked) continue;
                    }
                    if (next.Stamp != stamp)
                    {
                        next = new Node { X = (short)x, Z = (short)z, Stamp = stamp };
                        count++;
                    }
                    next.Parent = (ushort)current;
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
