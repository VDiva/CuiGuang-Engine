using CuiGuang.Core;
using System.Numerics;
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
        // A segment must clear the complete inflated box, including corners and sub-cell walls.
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

        bool Clear(Vec a, Vec b)
        {
            foreach (var block in obstacles)
                if (block.Intersects(a,b)) return false;
            return true;
        }
        if (Clear(from,to)) return new(PathStatus.Success,[from,to],Vec.Distance(from,to),0);
        if (!Clear(from,from)) return new(PathStatus.Unreachable,[],0,0);
        if (!options.AllowPartialPath && !Clear(to,to)) return new(PathStatus.Unreachable,[],0,0);
        int budget = options.MaxExpandedNodes > 0 ? options.MaxExpandedNodes : 4096;
        int visited = 0;
        var open = new PriorityQueue<Cell,float>();
        var closed = new HashSet<Cell>();
        var cost = new Dictionary<Cell,float> { [default] = 0 };
        var prior = new Dictionary<Cell,Cell>();
        Vec Position(Cell cell) => from + grid.CellSize * new Vec(cell.X,cell.Y,cell.Z);
        Cell best = default;
        float remaining = Vec.Distance(from,to);
        bool complete = false;
        open.Enqueue(default,remaining);
        while (visited < budget && open.TryDequeue(out var cell,out _))
        {
            cancel.ThrowIfCancellationRequested();
            if (!closed.Add(cell)) continue;
            visited++;
            var a = Position(cell);
            float distance = Vec.Distance(a,to);
            if (distance < remaining) { best = cell; remaining = distance; }
            if (distance <= grid.CellSize && Clear(a,to)) { best = cell; complete = true; break; }
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!volume && (axis == 1 ? dy : dz) != 0) continue;
                int n = dx*dx + dy*dy + dz*dz;
                if (n == 0 || (!options.AllowDiagonal && n != 1)) continue;
                var next = new Cell(cell.X + dx,cell.Y + dy,cell.Z + dz);
                if (closed.Contains(next)) continue;
                float nextCost = cost[cell] + grid.CellSize * MathF.Sqrt(n);
                if (cost.TryGetValue(next,out float old) && nextCost >= old) continue;
                var b = Position(next);
                if (!Clear(a,b)) continue;
                cost[next] = nextCost;
                prior[next] = cell;
                open.Enqueue(next,nextCost + Vec.Distance(b,to));
            }
        }
        if (!complete && (!options.AllowPartialPath || best == default))
            return new(PathStatus.Unreachable,[],0,visited);

        // String pulling uses the same swept segment test as A*, never a cell-center shortcut.
        var path = new List<Vec>();
        if (complete) path.Add(to);
        for (var cursor = best; cursor != default; cursor = prior[cursor])
            if (path.Count == 0 || Position(cursor) != path[^1]) path.Add(Position(cursor));
        var waypoints = new List<Vector3> { from };
        float length = 0;
        int last = path.Count - 1;
        while (last >= 0)
        {
            var next = last;
            while (next > 0 && Clear(from,path[next-1])) next--;
            length += Vec.Distance(from,path[next]);
            from = path[next];
            waypoints.Add(from);
            last = next - 1;
        }
        return new(complete ? PathStatus.Success : PathStatus.PartialPath,waypoints.ToArray(),length,visited);
    }
}
