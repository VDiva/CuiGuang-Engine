using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class TilemapComponent
{
    // Rows are packed in their original Y/X order. A local occupancy edit
    // needs only the affected rows and at most one overlapping tail copy.
    sealed class SolidRows(int layer, int height)
    {
        public readonly int Layer = layer;
        public readonly int[] Offsets = new int[height+1];
        public (Vector2 Center,Vector2 Size)[] Runs = [];
        public (Vector2 Center,Vector2 Size)[]? Snapshot;
        public int First, End = height;

        public void Invalidate(int row)
        {
            First = Math.Min(First,row);
            End = Math.Max(End,row+1);
            Snapshot = null;
        }
    }

    SolidRows? collision;
    internal int CollisionRevision { get; private set; }

    internal void ClearCollisionCache()
    {
        collision = null;
        terrainCollider = null;
    }

    // Editor overlays may retain their snapshot. The simulation reads the
    // packed live range directly and verifies its revision before reuse.
    internal (Vector2 Center, Vector2 Size)[] SolidRuns()
    {
        var live = CollisionRuns();
        return collision!.Snapshot ??= live.ToArray();
    }

    internal ReadOnlyMemory<(Vector2 Center, Vector2 Size)> CollisionRuns()
    {
        if (collision?.Layer != SolidLayer) collision = new(SolidLayer,height);
        var cache = collision;
        var offsets = cache.Offsets;
        if (cache.First >= cache.End) return cache.Runs.AsMemory(0,offsets[height]);

        int from = offsets[cache.First], tail = offsets[cache.End];
        int count = from;
        for (int row = cache.First; row < cache.End; row++)
        {
            int start = (SolidLayer * height + row) * width;
            bool previous = false;
            for (int x = 0; x < width; x++)
            {
                bool solid = tiles[start+x] >= 0;
                if (solid && !previous) count++;
                previous = solid;
            }
        }
        int delta = count - tail;
        int total = offsets[height] + delta;
        if (total > cache.Runs.Length)
            Array.Resize(ref cache.Runs, Math.Max(total,cache.Runs.Length + cache.Runs.Length/2));
        if (delta != 0 && cache.End < height)
        {
            Array.Copy(cache.Runs,tail,cache.Runs,count,offsets[height]-tail);
            for (int row = cache.End+1; row <= height; row++) offsets[row] += delta;
        }
        for (int row = cache.First; row < cache.End; row++)
        {
            int start = (SolidLayer * height + row) * width;
            int x = 0;
            while (x < width)
            {
                if (tiles[start+x] < 0) { x++; continue; }
                int left = x++;
                while (x < width && tiles[start+x] >= 0) x++;
                cache.Runs[from++] = (new((left+x)*.5f,row+.5f),new(x-left,1));
            }
            offsets[row+1] = from;
        }
        cache.First = height;
        cache.End = 0;
        CollisionRevision++;
        return cache.Runs.AsMemory(0,total);
    }
}
