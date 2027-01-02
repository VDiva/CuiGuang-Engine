using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // CheckStaticItems has verified the owner, mesh, style, selection and view
    // for every slot. Only these poses may differ from the preceding queue.
    private readonly int[] movedSlots = new int[32];
    private int movedCount;

    private unsafe bool SameVisibility(in FrameData frame)
    {
        var views = new Views
        {
            Camera = new(frame.ViewProjection), Near = new(frame.LightViewProjection),
            Far = new(frame.FarLightViewProjection)
        };
        // Static views have no LOD, so the eye is irrelevant. Keep the full
        // culling cache intact for the next general pass or a failed patch.
        BoundsInput* bounds = stackalloc BoundsInput[movedCount];
        byte* masks = stackalloc byte[movedCount];
        for (int i = 0; i < movedCount; i++) bounds[i] = _bounds[movedSlots[i]];
        if (NativeEngine.Enabled)
        {
            BoundsInput* cache = stackalloc BoundsInput[movedCount];
            Cull(&views, bounds, cache, masks, (nuint)movedCount, 0);
        }
        else ClassifyManaged(views, new(bounds, movedCount), new(masks, movedCount));
        for (int i = 0; i < movedCount; i++)
            if (masks[i] != _masks[movedSlots[i]]) return false;
        return true;
    }

    private bool TryPatchStaticView(RenderPipelineAsset asset, ref FrameData frame)
    {
        var entries = CollectionsMarshal.AsSpan(_opaqueOrder);
        if (movedCount == 0 || movedCount > movedSlots.Length || _lastSortedCount != entries.Length ||
            !SameVisibility(frame)) return false;

        // Consecutive pose edits can share the inverse until the next sort.
        long sorting = StartMeasure();
        if (!_hasInverseSort)
        {
            for (int i = 0; i < entries.Length; i++) _sortScratch[_sortPermutation[i]] = i;
            _hasInverseSort = true;
        }
        sortTicks += Elapsed(sorting);
        var commands = CollectionsMarshal.AsSpan(_draws);
        Span<(int Main, int Near, int Far)> slots = stackalloc (int, int, int)[movedCount];
        int main = 0, near = 0, far = 0, cursor = 0;
        for (int m = 0; m < movedCount; m++)
        {
            int i = movedSlots[m];
            // Each ordinary, non-LOD item contributes at most one record per pass.
            while (cursor < i)
            {
                int visible = _masks[cursor++];
                main += visible & 1;
                near += (visible >> 1) & 1;
                far += (visible >> 2) & 1;
            }
            int mask = _masks[i];
            int slot = (mask & 1) == 0 ? -1 : _sortScratch[main];
            if (slot >= 0 && commands[entries[slot].Command].DoubleSided != IsDoubleSided(_items[i], _bounds[i].World))
                return false;
            slots[m] = (slot, (mask & 2) == 0 ? -1 : near, (mask & 4) == 0 ? -1 : far);
        }

        bool changedDepth = false;
        for (int m = 0; m < movedCount; m++)
        {
            if (slots[m].Main < 0) continue;
            int i = movedSlots[m];
            ref var entry = ref entries[slots[m].Main];
            ref readonly var world = ref _bounds[i].World;
            var center = Vector3.Transform(_items[i].Mesh.Center, world);
            float depth = -Vector3.Transform(center, staticView).Z;
            changedDepth |= depth != entry.Depth;
            entry = entry with { Depth = depth };
            if (entry.Item >= 0) continue; // shared pose reads directly from _bounds and _items
            ref var command = ref commands[entry.Command];
            var data = command.Data;
            data.World = world;
            data.NormalMatrix = _items[i].Normal;
            command = command with { Data = data, Depth = depth };
        }
        if (changedDepth)
        {
            sorting = StartMeasure();
            bool unchanged = SameDepthOrder(entries, slots);
            foreach (var slot in slots)
                if (slot.Main >= 0) _sortDepths[_sortPermutation[slot.Main]] = entries[slot.Main].Depth;
            if (unchanged) opaqueSortReused = true;
            else ReorderDepths(entries);
            sortTicks += Elapsed(sorting);
        }
        else opaqueSortReused = true;

        long clock = StartMeasure();
        bool track = asset.PerformanceMode == RenderPerformance.High60 && profile == RenderProfile.Standard && !_captureOnly;
        _near.BeginMoves(track);
        _far.BeginMoves(track);
        for (int m = 0; m < movedCount; m++)
        {
            ref readonly var world = ref _bounds[movedSlots[m]].World;
            if (slots[m].Near >= 0) _near.Move(slots[m].Near, world);
            if (slots[m].Far >= 0) _far.Move(slots[m].Far, world);
        }
        candidateTicks += Elapsed(clock);
        frame.SceneFlags.Z = staticSelection;
        shadowCandidates = staticCandidateCount;
        return true;
    }

    // Only edges touching a moved entry can change. Check after applying all
    // poses, so adjacent entries can travel together, including tied groups.
    // Preserving < and == on every edge preserves every depth comparison.
    private bool SameDepthOrder(ReadOnlySpan<OpaqueEntry> entries,
        ReadOnlySpan<(int Main, int Near, int Far)> slots)
    {
        foreach (var slot in slots)
        {
            int i = slot.Main;
            if (i < 0) continue;
            float current = entries[i].Depth, previous = _sortDepths[_sortPermutation[i]];
            if (i > 0 && current.CompareTo(entries[i-1].Depth) != previous.CompareTo(_sortDepths[_sortPermutation[i-1]]))
                return false;
            if (i + 1 < entries.Length && current.CompareTo(entries[i+1].Depth) != previous.CompareTo(_sortDepths[_sortPermutation[i+1]]))
                return false;
        }
        return true;
    }

    // A custom comparer keeps the same Single.CompareTo path as DepthComparer,
    // even for NaNs. The default float sort can move NaNs before partitioning.
    private sealed class SparseDepthComparer : IComparer<float>
    {
        public static readonly SparseDepthComparer Instance = new();

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int Compare(float x, float y) => x.CompareTo(y);
    }

    // A crossing can change the order of *other* equal-depth draws. Replay
    // the original key/value sort in submission order, but sort only depths
    // and old slots. Then move the heavy records once, in permutation cycles.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ReorderDepths(Span<OpaqueEntry> entries)
    {
        var slots = _sortScratch.AsSpan(0, entries.Length);
        _sortDepths.AsSpan(0, entries.Length).Sort(slots, SparseDepthComparer.Instance);
        for (int i = 0; i < entries.Length; i++)
        {
            if (slots[i] == i) continue;
            var saved = entries[i];
            int index = _sortPermutation[i];
            int slot = i;
            while (slots[slot] != i)
            {
                int source = slots[slot];
                entries[slot] = entries[source];
                _sortPermutation[slot] = _sortPermutation[source];
                slots[slot] = slot;
                slot = source;
            }
            entries[slot] = saved;
            _sortPermutation[slot] = index;
            slots[slot] = slot;
        }
        // Reconstruct both tables before the next sparse patch or full replay.
        for (int i = 0; i < entries.Length; i++)
        {
            int submitted = _sortPermutation[i];
            _sortDepths[submitted] = entries[i].Depth;
            slots[submitted] = i;
        }
    }

    private sealed partial class ShadowCascade
    {
        public void BeginMoves(bool track)
        {
            _trackRegion = track && !_dirty;
            _region = default;
        }

        public void Move(int index, in Matrix4x4 world)
        {
            ref var caster = ref CollectionsMarshal.AsSpan(Draws)[index];
            if (caster.World == world) return;
            if (_trackRegion) TrackMove(caster, world);
            caster = caster with { World = world };
            _dirty = true;
        }
    }
}
