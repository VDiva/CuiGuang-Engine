using System.Numerics;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // A draw's index is its submission position. A group's index is its first
    // visible draw, which distinguishes siblings with identical order and depth.
    readonly record struct SpriteSort(int Order, float Depth, int Index, int Parent = 0)
    {
        public static int Compare(SpriteSort a, SpriteSort b)
        {
            int order = a.Order.CompareTo(b.Order);
            if (order != 0) return order;
            int depth = b.Depth.CompareTo(a.Depth);
            return depth != 0 ? depth : a.Index.CompareTo(b.Index);
        }
    }

    // Index zero denotes the space outside any group. Each group stores one
    // link to its parent instead of copying the entire path for every child.
    readonly record struct SpriteGroup(SpriteSort Key, int Level);
    readonly Dictionary<GameObject,int> _spriteGroups = new();
    readonly List<(GameObject Owner, int Order)> _parents2D = [];
    readonly List<SpriteSort> _drawOrder = [];
    SpriteGroup[] _groupNodes = new SpriteGroup[1];
    int _groupCount;
    Comparison<SpriteSort>? _compareGroups;

    void BeginSpriteSort()
    {
        _spriteGroups.Clear();
        _parents2D.Clear();
        _groupCount = 1;
        _drawOrder.Clear();
    }

    int SpriteGroupFor(GameObject owner, int index, in Matrix4x4 view)
    {
        _parents2D.Clear();
        int parent = 0;
        for (var p = owner; p != null; p = p.Parent)
        {
            if (_spriteGroups.TryGetValue(p, out parent)) break;
            if (p.Get<SortingGroup2DComponent>() is { } group) _parents2D.Add((p,group.SortingOrder));
        }
        for (int i = _parents2D.Count-1; i >= 0; --i)
        {
            var (p,order) = _parents2D[i];
            float depth = -Vector3.Transform(p.WorldPosition,view).Z;
            if (_groupCount == _groupNodes.Length) Array.Resize(ref _groupNodes, Math.Max(32,_groupCount*2));
            _groupNodes[_groupCount] = new(new(order,depth,index,parent), _groupNodes[parent].Level+1);
            parent = _groupCount++;
            _spriteGroups.Add(p,parent);
        }
        return parent;
    }

    int CompareSpriteGroups(SpriteSort a, SpriteSort b)
    {
        // Align both paths, then compare the children immediately below their
        // common ancestor. A direct member may compete with an entire subgroup.
        if (a.Parent != b.Parent)
        {
            var nodes = _groupNodes;
            int delta = nodes[a.Parent].Level - nodes[b.Parent].Level;
            for (; delta > 0; --delta) a = nodes[a.Parent].Key;
            for (; delta < 0; ++delta) b = nodes[b.Parent].Key;
            while (a.Parent != b.Parent)
            {
                a = nodes[a.Parent].Key;
                b = nodes[b.Parent].Key;
            }
        }
        return SpriteSort.Compare(a,b);
    }

    // Cache only numeric sort inputs and the permutation. Both links and keys
    // are rebuilt from the live hierarchy each frame. Bound history to 640 KiB.
    const int SpriteHistoryLimit = 16384;
    readonly List<SpriteGroup> _lastGroups = [];
    readonly List<SpriteSort> _lastSpriteKeys = [];
    readonly List<int> _lastSpriteOrder = [];

    bool SortSpriteKeys(Span<SpriteSort> order)
    {
        bool reordered = OrderSpriteKeys(order);
        if (_mixSpriteNormals && _instancing)
            ShareSpriteNormals(order,CollectionsMarshal.AsSpan(_transparent));
        return reordered;
    }

    // The permutation is final but still refers to the original commands.
    // Adjacent flat or unlit sprites can share a texture binding. The shader
    // still needs the original lighting mode, including on singleton draws.
    // Distinct maps always start separate runs, without reordering any sprite.
    static void ShareSpriteNormals(ReadOnlySpan<SpriteSort> order, Span<DrawCommand> draws)
    {
        int start = 0;
        while (start < order.Length)
        {
            ref readonly var head = ref draws[order[start].Index];
            if (!IsAtlasSprite(head)) { start++; continue; }
            int receiver = -1;
            int end = start;
            for (; end < order.Length; ++end)
            {
                ref readonly var draw = ref draws[order[end].Index];
                if (!IsAtlasSprite(draw) || draw.Albedo != head.Albedo) break;
                if (draw.Normal != null) { receiver = order[end].Index; break; }
            }
            if (receiver >= 0)
                for (end = start; end < order.Length; ++end)
                {
                    ref var draw = ref draws[order[end].Index];
                    if (!IsAtlasSprite(draw) || draw.Albedo != head.Albedo) break;
                    if (draw.Normal != null) { receiver = order[end].Index; continue; }
                    ref readonly var source = ref draws[receiver];
                    var data = draw.Data;
                    if (data.Swell.Y <= .5f) data.Swell.Y = -1;
                    data.ObjectFlags.Z = source.Data.ObjectFlags.Z;
                    draw = draw with { Normal=source.Normal, Data=data };
                }
            start = end;
        }
    }

    bool OrderSpriteKeys(Span<SpriteSort> order)
    {
        Comparison<SpriteSort> compare = _groupCount == 1 ? SpriteSort.Compare : _compareGroups ??= CompareSpriteGroups;
        int i = 1;
        while (i < order.Length && compare(order[i-1],order[i]) <= 0) ++i;
        if (i == order.Length) return false;
        if (_groupCount == 1 || _groupCount > SpriteHistoryLimit || order.Length is < 128 or > SpriteHistoryLimit)
        {
            order.Sort(compare);
            return true;
        }

        var groups = _groupNodes.AsSpan(0,_groupCount);
        if (_lastSpriteOrder.Count == order.Length && order.SequenceEqual(CollectionsMarshal.AsSpan(_lastSpriteKeys)) &&
            groups.SequenceEqual(CollectionsMarshal.AsSpan(_lastGroups)))
        {
            for (int j=0; j<order.Length; j++) order[j] = order[j] with { Index = _lastSpriteOrder[j] };
            return true;
        }
        _lastSpriteOrder.Clear();
        _lastGroups.Clear();
        _lastSpriteKeys.Clear();
        // Avoid List's doubling policy overshooting the history ceiling when
        // switching between two large views of slightly different sizes.
        if (_lastGroups.Capacity < groups.Length)
            _lastGroups.Capacity = Math.Min(SpriteHistoryLimit, _groupNodes.Length);
        if (_lastSpriteKeys.Capacity < order.Length)
            _lastSpriteOrder.Capacity = _lastSpriteKeys.Capacity = Math.Min(SpriteHistoryLimit, _drawOrder.Capacity);
        _lastGroups.AddRange(groups);
        _lastSpriteKeys.AddRange(order);
        order.Sort(compare);
        foreach (var key in order) _lastSpriteOrder.Add(key.Index);
        return true;
    }
}
