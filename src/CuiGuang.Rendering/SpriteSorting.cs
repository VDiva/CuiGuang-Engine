using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Each enabled group contributes one sort key, followed by the child's own key.
    // A shared prefix keeps a subtree contiguous, even when another group's children
    // have interleaved local orders. Ties use first submission, never object hashes.
    readonly record struct SpriteSort(int Order,float Depth,int First)
    {
        public int Compare(SpriteSort b)
        {
            int order = Order.CompareTo(b.Order);
            if (order != 0) return order;
            int depth = b.Depth.CompareTo(Depth);
            return depth != 0 ? depth : First.CompareTo(b.First);
        }
    }
    readonly Dictionary<GameObject,SpriteSort[]> _spriteGroups = new();
    readonly Dictionary<int,SpriteSort[]> _groupOrder = new();
    readonly List<(GameObject Owner, int Order)> _parents2D = [];

    void AddSpriteGroup(GameObject owner, int index, Matrix4x4 view)
    {
        _parents2D.Clear();
        SpriteSort[] path = [];
        for (var p = owner; p != null; p = p.Parent)
        {
            if (_spriteGroups.TryGetValue(p,out var known)) { path = known; break; }
            if (p.Get<SortingGroup2DComponent>() is { } group) _parents2D.Add((p,group.SortingOrder));
        }
        for (int i = _parents2D.Count-1; i >= 0; --i)
        {
            var (p,order) = _parents2D[i];
            float depth = -Vector3.Transform(p.WorldPosition,view).Z;
            path = [..path,new SpriteSort(order,depth,index)];
            _spriteGroups[p] = path;
        }
        if (path.Length != 0) _groupOrder[index] = path;
    }

    int CompareSpriteGroups((int Index,float Depth,int Layer) a,(int Index,float Depth,int Layer) b)
    {
        var left = _groupOrder.GetValueOrDefault(a.Index);
        var right = _groupOrder.GetValueOrDefault(b.Index);
        int m = left?.Length ?? 0, n = right?.Length ?? 0;
        int i = 0;
        while (i < m && i < n)
        {
            int compare = left![i].Compare(right![i]);
            if (compare != 0) return compare;
            ++i;
        }
        var x = i < m ? left![i] : new SpriteSort(a.Layer,a.Depth,a.Index);
        var y = i < n ? right![i] : new SpriteSort(b.Layer,b.Depth,b.Index);
        return x.Compare(y);
    }
}
