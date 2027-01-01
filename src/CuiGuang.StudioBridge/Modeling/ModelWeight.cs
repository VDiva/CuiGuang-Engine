using System.Numerics;

namespace CuiGuang.StudioBridge.Modeling;

// Joint indices fit in one byte (the workbench supports 256 bones). Keep all
// influences inline: topology edits and undo can copy weights by value.
internal readonly record struct ModelWeight
{
    public const int Limit = 8;
    readonly ulong joints;
    readonly Vector4 first, second;
    public int Count { get; }
    public int Joint0 => Joint(0);
    public int Joint1 => Joint(Count > 1 ? 1 : 0);
    public float Weight0 => Weight(0);
    public float Weight1 => Count > 1 ? Weight(1) : 0;
    public int Joint(int index) => (byte)(joints >> (index * 8));
    public float Weight(int index) => index < 4 ? first[index] : second[index - 4];
    public float Influence(int bone)
    {
        for (int i = 0; i < Count; i++) if (Joint(i) == bone) return Weight(i);
        return 0;
    }

    ModelWeight(ulong joints, Vector4 first, Vector4 second, int count)
        => (this.joints, this.first, this.second, Count) = (joints, first, second, count);
    public ModelWeight(int joint0, int joint1, float weight0)
        => this = From([joint0, joint1], [weight0, 1 - weight0]);
    public static ModelWeight Rigid(int joint) => new(checked((byte)joint), Vector4.UnitX, default, 1);

    public static ModelWeight From(ReadOnlySpan<int> ids, ReadOnlySpan<float> weights)
    {
        if (ids.Length != weights.Length) throw new InvalidDataException("骨骼索引与权重数量不符。");
        Span<int> unique = stackalloc int[Math.Min(ids.Length, ModelDocument.MaxBones)];
        Span<float> values = stackalloc float[unique.Length];
        int count = 0;
        for (int i = 0; i < ids.Length; i++)
        {
            if (weights[i] == 0) continue;
            if ((uint)ids[i] >= ModelDocument.MaxBones || !float.IsFinite(weights[i]) || weights[i] < 0)
                throw new InvalidDataException("骨骼索引或权重无效。");
            int slot = unique[..count].IndexOf(ids[i]);
            if (slot >= 0) values[slot] += weights[i];
            else { unique[count] = ids[i]; values[count++] = weights[i]; }
        }
        if (count == 0) throw new InvalidDataException("顶点没有有效的骨骼权重。");
        if (count > Limit)
        {
            values[..count].Sort(unique[..count]);
            values[..count].Reverse();
            unique[..count].Reverse();
            count = Limit;
        }
        float sum = 0;
        for (int i = 0; i < count; i++) sum += values[i];
        if (!float.IsFinite(sum)) throw new InvalidDataException("骨骼权重总和无效。");
        // Avoid changing locked influences or drifting on repeated GLB saves
        // when a normalized tuple sums to 1 ± a few single-precision ulps.
        if (MathF.Abs(sum - 1f) < 5e-7f) sum = 1f;
        Vector4 a = default, b = default;
        ulong packed = 0;
        for (int i = 0; i < count; i++)
        {
            packed |= (ulong)unique[i] << (8 * i);
            if (i < 4) a[i] = values[i] / sum;
            else b[i - 4] = values[i] / sum;
        }
        return new(packed, a, b, count);
    }

    public static ModelWeight Midpoint(ModelWeight a, ModelWeight b)
    {
        if (a == b) return a;
        Span<int> ids = stackalloc int[a.Count + b.Count];
        Span<float> weights = stackalloc float[ids.Length];
        for (int i = 0; i < ids.Length; ++i)
        {
            var w = i < a.Count ? a : b;
            int slot = i < a.Count ? i : i - a.Count;
            ids[i] = w.Joint(slot);
            weights[i] = w.Weight(slot);
        }
        return From(ids, weights);
    }
}
