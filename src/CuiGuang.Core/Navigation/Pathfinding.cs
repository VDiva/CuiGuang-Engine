using CuiGuang.Core;
using System.Numerics;
using System.Runtime.CompilerServices;
using Vec = System.Numerics.Vector3;

namespace CuiGuang.Core.Navigation;

public enum GridPlane : byte { XZ, XY }
public enum MovementDomain : byte { Ground, Air }
public enum PathStatus : byte { Success, PartialPath, StartOutOfBounds, EndOutOfBounds, Unreachable, InvalidGrid, Canceled }
public struct PathOptions
{
    public MovementDomain Domain;
    public bool AllowDiagonal, AllowPartialPath;
    public int MaxExpandedNodes;
    public float FlightAltitudeOffset;
    public static PathOptions Default => new() { AllowDiagonal = true, MaxExpandedNodes = 4096 };
    public static PathOptions DefaultFlying(float flightAltitudeOffset = 0) =>
        Default with { Domain = MovementDomain.Air, FlightAltitudeOffset = flightAltitudeOffset };
}
public readonly record struct PathQuery(Vector3 Start, Vector3 End, PathOptions Options)
{
    public PathQuery(Vector3 start, Vector3 end) : this(start,end,PathOptions.Default) { }
}
public readonly record struct PathResult(PathStatus Status, Vector3[] Waypoints, float TotalCost, int VisitedNodes)
{
    public bool IsSuccess => Status is PathStatus.Success or PathStatus.PartialPath;
    public int WaypointCount => Waypoints?.Length ?? 0;
}

/// <summary>Game-thread snapshot. Worker searches never enumerate the live scene.</summary>
public sealed class PathGrid
{
    internal readonly record struct Obstacle(Vec Min, Vec Max)
    {
        // All moves from one cell end between low and high. Compare with the
        // furthest possible step on each axis using the same rounded division
        // as Intersects. An endpoint alone can round to a different side of a
        // very thin wall. Leave equality and non-finite geometry to the slab test.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MayReach(Vec origin, Vec low, Vec high)
        {
            for (int i = 0; i < 3; i++)
            {
                float a = origin[i];
                if (high[i] < Min[i] && (high[i] == a || (Min[i] - a) / (high[i] - a) > 1)) return false;
                if (low[i] > Max[i] && (low[i] == a || (Max[i] - a) / (low[i] - a) > 1)) return false;
            }
            return true;
        }

        // A segment must clear the complete inflated box, including corners and sub-cell walls.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Intersects(Vec a, Vec b)
        {
            float enter = 0, leave = 1;
            for (int i = 0; i < 3; i++)
            {
                float delta = b[i] - a[i];
                if (delta == 0)
                {
                    if (a[i] < Min[i] || a[i] > Max[i]) return false;
                    continue;
                }
                float lo = (Min[i] - a[i]) / delta, hi = (Max[i] - a[i]) / delta;
                enter = Math.Max(enter,Math.Min(lo,hi));
                leave = Math.Min(leave,Math.Max(lo,hi));
                if (leave < enter) return false;
            }
            return true;
        }
    }
    internal readonly Obstacle[] Blocks;
    public float CellSize { get; }
    public GridPlane Plane { get; }
    public float Radius { get; }

    public PathGrid(Scene scene, float cellSize = .5f, float radius = .2f, GridPlane plane = GridPlane.XZ)
    {
        if (!float.IsFinite(cellSize) || cellSize <= 0 || !float.IsFinite(radius) || radius < 0)
            throw new ArgumentOutOfRangeException(nameof(cellSize));
        CellSize = cellSize;
        Plane = plane;
        Radius = radius;
        var blocks = new List<Obstacle>();
        foreach (var item in scene.Objects)
        {
            if (!item.ActiveInHierarchy) continue;
            foreach (var component in item.Components)
            {
                if (component is not ColliderComponent { Enabled:true, Trigger:false } collider ||
                    (!collider.Static && item.Get<RigidBodyComponent>() != null)) continue;
                var bounds = Physics.Bounds.From(item, collider);
                blocks.Add(new(bounds.Center - bounds.Half, bounds.Center + bounds.Half));
            }
        }
        Blocks = blocks.ToArray();
    }
}

public static class PathfindingSystem
{
    public static PathGrid DefaultGrid => new(PlaySession.Current?.Scene ?? throw new InvalidOperationException("需要运行中的场景。"));
    public static PathResult FindPathSync(Vector3 start, Vector3 end) => FindPathSync(DefaultGrid,new(start,end));
    public static PathResult FindPathSync(Vector3 start, Vector3 end, PathOptions options) =>
        FindPathSync(DefaultGrid,new(start,end,options));
    public static PathResult FindPathSync(PathGrid grid, in PathQuery query) => Solve(grid,query,false,default);
    public static PathResult FindFlightPathSync(Vector3 start, Vector3 end, float altitudeOffset = 0) =>
        FindPathSync(start,end,PathOptions.DefaultFlying(altitudeOffset));
    public static PathResult FindFlightPath3DSync(Vector3 start, Vector3 end) =>
        Solve(DefaultGrid,new(start,end,PathOptions.DefaultFlying()),true,default);
    public static Task<PathResult> FindPathAsync(Vector3 start, Vector3 end, CancellationToken cancellationToken = default) =>
        FindPathAsync(DefaultGrid,new(start,end),cancellationToken);
    public static Task<PathResult> FindPathAsync(PathGrid grid, PathQuery query, CancellationToken cancellationToken = default) =>
        Task.Run(() => Solve(grid,query,false,cancellationToken),cancellationToken);
    public static Task<PathResult> FindFlightPathAsync(Vector3 start, Vector3 end, float altitudeOffset = 0,
        CancellationToken cancellationToken = default) =>
        FindPathAsync(DefaultGrid,new(start,end,PathOptions.DefaultFlying(altitudeOffset)),cancellationToken);
    public static Task<PathResult> FindFlightPath3DAsync(Vector3 start, Vector3 end, CancellationToken cancellationToken = default)
    {
        var grid = DefaultGrid;
        return Task.Run(() => Solve(grid,new(start,end,PathOptions.DefaultFlying()),true,cancellationToken),cancellationToken);
    }
    public static Task<PathResult[]> FindPathsBatchAsync(PathGrid grid, IReadOnlyList<PathQuery> queries,
        CancellationToken cancellationToken = default)
    {
        var input = queries.ToArray();
        return Task.Run(() =>
        {
            var results = new PathResult[input.Length];
            Parallel.For(0,input.Length,new ParallelOptions { CancellationToken = cancellationToken },
                i => results[i] = Solve(grid,input[i],false,cancellationToken));
            return results;
        },cancellationToken);
    }
    public static PathStatus FindPathSync(PathGrid grid, in PathQuery query, List<Vector3> points,
        out float cost, out int visited)
    {
        var result = FindPathSync(grid,query);
        points.Clear();
        points.AddRange(result.Waypoints);
        cost = result.TotalCost;
        visited = result.VisitedNodes;
        return result.Status;
    }

    readonly record struct Cell(int X, int Y, int Z);

    struct Visit
    {
        public Cell Key, Previous;
        public float Cost;
        public ushort Stamp;
        public bool Closed;
    }

    // Contains only value-type payloads. No scenes, snapshots or returned paths.
    sealed class Search
    {
        (Cell Slot, float Priority)[] open = [];
        int pending;
        public bool HasPending => pending != 0;

        // As in GridSearch, specialize the four-child heap to avoid cold
        // generic queue code. Keep PriorityQueue's strict comparisons for
        // ties. Store cells, not table indices, so resizing can't break paths.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Push(Cell slot, float priority)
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
        public Cell Pop()
        {
            Cell result = open[0].Slot;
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

        // Costs, predecessors and closed flags share one entry. The table
        // stays at most half full. An odd probe step visits all slots in a
        // power-of-two table, including when different floors hash together.
        Visit[] entries = new Visit[128];
        public ushort Stamp = 1;
        int count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref Visit Find(Cell key)
        {
            int mask = entries.Length - 1;
            int i = unchecked(key.X + key.Y * 4237 + key.Z * 91) & mask;
            while (entries[i].Stamp == Stamp &&
                (entries[i].Key.X != key.X || entries[i].Key.Y != key.Y || entries[i].Key.Z != key.Z))
                i = (i + 257) & mask;
            return ref entries[i];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Record(ref Visit entry, Cell key, Cell previous, float cost)
        {
            if (entry.Stamp != Stamp) count++;
            entry = new() { Stamp = Stamp, Key = key, Previous = previous, Cost = cost };
            if (count == entries.Length / 2) Grow();
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Grow()
        {
            var old = entries;
            entries = new Visit[old.Length * 2];
            foreach (ref readonly var entry in old.AsSpan())
                if (entry.Stamp == Stamp) Find(entry.Key) = entry;
        }

        // Large searches still honor the requested node budget, but leave no
        // oversized arrays in the worker cache. Normal resets clear only the
        // heap count and advance the stamp, clearing the table once per wrap.
        public bool TryReset()
        {
            if (entries.Length > 8192 || open.Length > 4096) return false;
            pending = 0;
            Stamp = unchecked((ushort)(Stamp + 1));
            if (Stamp == 0)
            {
                Array.Clear(entries);
                Stamp = 1;
            }
            count = 0;
            return true;
        }
    }

    // Solve runs synchronously even for worker jobs. Check out the scratch
    // exclusively and return it in finally, including on cancellation.
    [ThreadStatic] static Search? spare;

    // A single cold batch can perform millions of these tests.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void GatherNearby(List<PathGrid.Obstacle> obstacles, List<PathGrid.Obstacle> nearby, Vec origin, Vec low, Vec high)
    {
        nearby.Clear();
        foreach (var block in obstacles)
            if (block.MayReach(origin, low, high)) nearby.Add(block);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static bool Clear(Vec a, Vec b, List<PathGrid.Obstacle> blocks)
    {
        foreach (var block in blocks)
            if (block.Intersects(a,b)) return false;
        return true;
    }

    static PathResult Solve(PathGrid grid, PathQuery query, bool volume, CancellationToken cancel)
    {
        Vec from = query.Start, to = query.End;
        var options = query.Options;
        int axis = grid.Plane == GridPlane.XZ ? 1 : 2;
        if (!volume)
        {
            if (options.Domain == MovementDomain.Air) from[axis] += options.FlightAltitudeOffset;
            to[axis] = from[axis];
        }
        if (!float.IsFinite(Vec.DistanceSquared(from,to))) return new(PathStatus.InvalidGrid,[],0,0);
        var margin = new Vec(grid.Radius);
        var obstacles = new List<PathGrid.Obstacle>();
        foreach (var obstacle in grid.Blocks)
        {
            if (!volume && (obstacle.Max[axis] <= from[axis] - margin[axis] ||
                obstacle.Min[axis] > from[axis] + margin[axis])) continue;
            if (!volume && axis == 1 && options.Domain == MovementDomain.Ground && obstacle.Max.Y <= from.Y + .001f)
                continue;
            obstacles.Add(new(obstacle.Min - margin,obstacle.Max + margin));
        }

        if (Clear(from,to,obstacles)) return new(PathStatus.Success,[from,to],Vec.Distance(from,to),0);
        if (!Clear(from,from,obstacles)) return new(PathStatus.Unreachable,[],0,0);
        if (!options.AllowPartialPath && !Clear(to,to,obstacles)) return new(PathStatus.Unreachable,[],0,0);
        return Detour(grid,from,to,options,axis,volume,obstacles,cancel);
    }

    static PathResult Detour(PathGrid grid, Vec from, Vec to, PathOptions options, int axis, bool volume,
        List<PathGrid.Obstacle> obstacles, CancellationToken cancel)
    {
        var scratch = spare ?? new Search();
        spare = null;
        try
        {
            return SearchPath(grid,from,to,options,axis,volume,obstacles,cancel,scratch);
        }
        finally
        {
            if (scratch.TryReset()) spare = scratch;
        }
    }

    // Keep direct routes out of the up-front compilation cost of A*.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static PathResult SearchPath(PathGrid grid, Vec from, Vec to, PathOptions options, int axis, bool volume,
        List<PathGrid.Obstacle> obstacles, CancellationToken cancel, Search scratch)
    {
        // Scratch belongs to this query. Concurrent requests can share the
        // same snapshot and use different altitudes and movement domains.
        List<PathGrid.Obstacle>? nearby = obstacles.Count >= 16 &&
            obstacles.TrueForAll(static b => float.IsFinite(b.Min.LengthSquared()) &&
                float.IsFinite(b.Max.LengthSquared()) && Vec.Min(b.Min,b.Max) == b.Min) ? [] : null;
        int budget = options.MaxExpandedNodes > 0 ? options.MaxExpandedNodes : 4096;
        int visited = 0;
        int maxY = !volume && axis == 1 ? 0 : 1;
        int maxZ = !volume && axis == 2 ? 0 : 1;
        scratch.Record(ref scratch.Find(default),default,default,0);
        Vec Position(Cell cell) => from + grid.CellSize * new Vec(cell.X,cell.Y,cell.Z);
        Cell best = default;
        float remaining = Vec.Distance(from,to);
        bool complete = false;
        scratch.Push(default,remaining);
        while (visited < budget && scratch.HasPending)
        {
            cancel.ThrowIfCancellationRequested();
            var cell = scratch.Pop();
            ref var current = ref scratch.Find(cell);
            if (current.Closed) continue;
            current.Closed = true;
            float currentCost = current.Cost;
            visited++;
            var a = Position(cell);
            float distance = Vec.Distance(a,to);
            if (distance < remaining) { best = cell; remaining = distance; }
            if (distance <= grid.CellSize && Clear(a,to,obstacles)) { best = cell; complete = true; break; }
            var steps = obstacles;
            if (nearby != null)
            {
                var low = Position(new Cell(cell.X - 1,cell.Y - 1,cell.Z - 1));
                var high = Position(new Cell(cell.X + 1,cell.Y + 1,cell.Z + 1));
                if (float.IsFinite(low.LengthSquared()) && float.IsFinite(high.LengthSquared()))
                {
                    GatherNearby(obstacles,nearby,a,low,high);
                    steps = nearby;
                }
            }
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -maxY; dy <= maxY; dy++)
            for (int dz = -maxZ; dz <= maxZ; dz++)
            {
                int n = dx*dx + dy*dy + dz*dz;
                if (n == 0 || (!options.AllowDiagonal && n != 1)) continue;
                var next = new Cell(cell.X + dx,cell.Y + dy,cell.Z + dz);
                float nextCost = currentCost + grid.CellSize * MathF.Sqrt(n);
                ref var old = ref scratch.Find(next);
                if (old.Stamp == scratch.Stamp && (old.Closed || nextCost >= old.Cost)) continue;
                var b = Position(next);
                if (!Clear(a,b,steps)) continue;
                scratch.Record(ref old,next,cell,nextCost);
                scratch.Push(next,nextCost + Vec.Distance(b,to));
            }
        }
        if (!complete && (!options.AllowPartialPath || best == default))
            return new(PathStatus.Unreachable,[],0,visited);

        // String pulling uses the same swept segment test as A*, never a cell-center shortcut.
        var path = new List<Vec>();
        if (complete) path.Add(to);
        for (var cursor = best; cursor != default; cursor = scratch.Find(cursor).Previous)
            if (path.Count == 0 || Position(cursor) != path[^1]) path.Add(Position(cursor));
        var waypoints = new List<Vector3> { from };
        float length = 0;
        int last = path.Count - 1;
        while (last >= 0)
        {
            var next = last;
            while (next > 0 && Clear(from,path[next-1],obstacles)) next--;
            length += Vec.Distance(from,path[next]);
            from = path[next];
            waypoints.Add(from);
            last = next - 1;
        }
        return new(complete ? PathStatus.Success : PathStatus.PartialPath,waypoints.ToArray(),length,visited);
    }
}
