using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

public sealed partial class Physics2D
{
    // Preserve the full sweep order including the sort's equal-key behavior:
    // dropping far-off runs before sorting can change the solver's tie order.
    const int ChunkSize = 32;
    readonly record struct TileBatch(GameObject Owner, int Order, int At, Collider2DComponent Collider,
        ReadOnlyMemory<(Vector2 Center, Vector2 Size)> Runs, int Revision, float Size, Matrix4x4 World, GameObject? Parent);
    readonly List<TileBatch> terrain = [];

    struct Extent
    {
        public Vector2 Min, Max;
        public static Extent Empty => new() { Min = new(float.PositiveInfinity), Max = new(float.NegativeInfinity) };

        public void Include(in Shape shape)
        {
            var center = shape.Center;
            Min = Vector2.Min(Min, center - shape.Extents);
            Max = Vector2.Max(Max, center + shape.Extents);
        }

        public void IncludeBody(ReadOnlySpan<Shape> items, int index)
        {
            // A correction moves every collider on this owner. Its shapes
            // are contiguous in the original, unsorted scene order.
            var owner = items[index].Owner;
            while (index > 0 && items[index-1].Owner == owner) index--;
            for (; index < items.Length && items[index].Owner == owner; index++) Include(items[index]);
        }

        public readonly bool Overlaps(Extent other)
        {
            // Conservative margin for the contact tolerance and rounding of
            // large coordinates. The solver retains its exact original test.
            var margin = Vector2.Max(Vector2.Abs(Min), Vector2.Abs(Max)) * 1e-6f + new Vector2(.0001f);
            return !(Max.X + margin.X < other.Min.X || Min.X - margin.X > other.Max.X ||
                Max.Y + margin.Y < other.Min.Y || Min.Y - margin.Y > other.Max.Y);
        }
    }

    struct SweepChunk
    {
        public Extent Area;
        public bool HasActor;
    }

    sealed class TileSweep
    {
        public readonly List<TileBatch> Sources = [];
        public readonly List<Shape> Combined = [];
        public (float Left,int Index,int Next)[] Order = [];
        public SweepChunk[] Chunks = [];
        // Shapes outside the maps are sampled live every step, including
        // ordinary static colliders. Keep both directions of the mapping.
        public (int Source,int Sorted)[] ActorSlots = [];
        public int[] LiveIndex = [];
        public int Count;
        public Extent Terrain;
        public bool Sorted;

        public bool Matches(List<TileBatch> maps) =>
            CollectionsMarshal.AsSpan(Sources).SequenceEqual(CollectionsMarshal.AsSpan(maps));

        public void ReleaseActors(List<TileBatch> maps)
        {
            if (!Matches(maps))
            {
                Sources.Clear();
                Combined.Clear();
                Count = 0;
                Sorted = false;
            }
            else
            {
                // Keep storage and valid static geometry, not removed owners.
                for (int i = 0; i < Count; i++) Combined[ActorSlots[i].Source] = default;
            }
        }

        // Retain the old permutation only if each comparison (including
        // equality) still has the same sign. This also handles horizontal
        // movement inside the gap between two successive tile columns.
        public void MoveKey(int actor, float left, int count, bool active)
        {
            if (!Sorted) return;
            int i = ActorSlots[actor].Sorted;
            if ((Order[i].Next == i) != active) { Sorted = false; return; }
            float old = Order[i].Left;
            if (old == left) return;
            if ((i > 0 && old.CompareTo(Order[i-1].Left) != left.CompareTo(Order[i-1].Left)) ||
                (i+1 < count && old.CompareTo(Order[i+1].Left) != left.CompareTo(Order[i+1].Left)))
                Sorted = false;
            else Order[i].Left = left;
        }
    }
    TileSweep? tileSweep;
    internal int LastTileChunksSkipped { get; private set; }
    internal int TileOrderBuilds { get; private set; }

    static bool Stationary(GameObject owner)
    {
        for (var p = owner.Parent; p != null; p = p.Parent)
            if (p.Get<Rigidbody2DComponent>() != null) return false;
        return true;
    }

    // Children can move as a side effect of a collision with their parent.
    bool IndependentShapes()
    {
        foreach (ref readonly var actor in CollectionsMarshal.AsSpan(shapes))
            if (actor.Owner.Parent != null) return false;
        return true;
    }

    // A lone root body which is outside every map for the entire step cannot
    // create contacts. An exit callback could teleport it, so require no prior
    // contacts. Reproduce the integrator's rounding at each substep.
    bool MissesTerrain(TileSweep cache, int substeps, float dt)
    {
        if (previous.Count != 0 || shapes.Count != 1 || moving.Count != 1) return false;
        var actor = shapes[0];
        if (actor.Owner.Parent != null || actor.Body == null) return false;
        var origin = actor.Owner.WorldPosition;
        var pos = new Vector2(origin.X,origin.Y);
        var delta = actor.Body.Velocity * (dt / substeps);
        var area = Extent.Empty;
        for (int i = 0; i < substeps; i++)
        {
            pos += delta;
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) return false;
            var center = pos + actor.Offset;
            area.Min = Vector2.Min(area.Min, center - actor.Extents);
            area.Max = Vector2.Max(area.Max, center + actor.Extents);
        }
        return !cache.Terrain.Overlaps(area);
    }

    TileSweep PrepareTerrain(int runCount)
    {
        var cache = tileSweep ??= new TileSweep();
        var actors = CollectionsMarshal.AsSpan(shapes);
        if (cache.Count != actors.Length || !cache.Matches(terrain))
        {
            cache.Sorted = false;
            cache.Sources.Clear();
            cache.Sources.AddRange(terrain);
            cache.Count = actors.Length;
            cache.Combined.Clear();
            cache.Combined.EnsureCapacity(runCount+actors.Length);
            if (cache.ActorSlots.Length < actors.Length) cache.ActorSlots = new (int,int)[actors.Length];
            cache.Terrain = Extent.Empty;
            int next = 0;
            foreach (ref readonly var map in CollectionsMarshal.AsSpan(terrain))
            {
                // At counts only non-deferred shapes. Insert each map in its
                // original component order, even with several maps per owner.
                while (next < map.At)
                {
                    cache.ActorSlots[next++].Source = cache.Combined.Count;
                    cache.Combined.Add(default);
                }
                int start = cache.Combined.Count;
                Add(cache.Combined,map.Owner,map.Order,null,map.Collider,map.Runs.Span,map.Size);
                foreach (ref readonly var run in CollectionsMarshal.AsSpan(cache.Combined)[start..])
                    cache.Terrain.Include(run);
            }
            while (next < actors.Length)
            {
                cache.ActorSlots[next++].Source = cache.Combined.Count;
                cache.Combined.Add(default);
            }
            int total = cache.Combined.Count;
            if (cache.Order.Length < total) cache.Order = new (float,int,int)[total];
            if (cache.LiveIndex.Length < total) cache.LiveIndex = new int[total];
            else Array.Clear(cache.LiveIndex,0,total);
            for (int i = 0; i < actors.Length; i++) cache.LiveIndex[cache.ActorSlots[i].Source] = i+1;
            int chunks = (total + ChunkSize - 1) / ChunkSize;
            if (cache.Chunks.Length < chunks) cache.Chunks = new SweepChunk[chunks];
        }
        var items = CollectionsMarshal.AsSpan(cache.Combined);
        for (int i = 0; i < actors.Length; i++) items[cache.ActorSlots[i].Source] = actors[i];
        return cache;
    }

    void FindTerrainContacts(Physics physics, TileSweep cache)
    {
        var items = CollectionsMarshal.AsSpan(cache.Combined);
        var actors = CollectionsMarshal.AsSpan(shapes);
        var bounds = Extent.Empty;
        for (int i = 0; i < actors.Length; i++)
        {
            ref readonly var actor = ref actors[i];
            bool active = actor.Body != null || actor.Trigger;
            if (active) bounds.Include(actor);
            cache.MoveKey(i,actor.Center.X - actor.Extents.X,items.Length,active);
        }
        if (actors.Length == 1 && !cache.Terrain.Overlaps(bounds)) return;
        var order = cache.Order.AsSpan(0,items.Length);
        var blocks = cache.Chunks.AsSpan(0,(items.Length+ChunkSize-1)/ChunkSize);
        if (!cache.Sorted)
        {
            SortSweep(items,order,true);
            TileOrderBuilds++;
            for (int offset = 0; offset < order.Length; offset += ChunkSize)
            {
                var chunk = new SweepChunk { Area = Extent.Empty };
                int end = Math.Min(order.Length,offset+ChunkSize);
                for (int i = offset; i < end; i++)
                {
                    int index = order[i].Index;
                    ref readonly var shape = ref items[index];
                    int slot = cache.LiveIndex[index];
                    if (slot > 0)
                    {
                        chunk.HasActor = true;
                        cache.ActorSlots[slot-1].Sorted = i;
                    }
                    else chunk.Area.Include(shape);
                }
                blocks[offset/ChunkSize] = chunk;
            }
            cache.Sorted = true;
        }
        SolveContacts(physics,items,order,blocks,bounds);
    }
}
