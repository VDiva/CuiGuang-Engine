using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

// No marshalled arrays or retained pointers. The C# side owns the lifetime of
// each input, allocation, and immutable output mesh (including render snapshots).
internal static unsafe class NativeSimulation
{
    [DllImport(NativeEngine.Library, EntryPoint = "cg_skin", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int Skin(Vertex* source, Vector3* positions, Vector3* normals, int* joints, Vector4* weights,
        Matrix4x4* transform, Matrix4x4* bones, int boneCount, Vertex* destination, int count);

    internal static bool TrySkin(Vertex[] source, Vector3[] positions, Vector3[]? normals, int[]? joints,
        Vector4[]? weights, Matrix4x4 transform, Matrix4x4[] bones, Vertex[] destination)
    {
        int n = source.Length;
        if (!NativeEngine.Enabled || n == 0 || sizeof(Vertex) != 48 || sizeof(Vector3) != 12 ||
            sizeof(Matrix4x4) != 64 || positions.Length != n || destination.Length != n ||
            ReferenceEquals(source, destination) || normals != null && normals.Length != n ||
            bones.Length != 0 && (joints?.LongLength != n * 4L || weights?.Length != n)) return false;
        fixed (Vertex* src = source, dst = destination)
        fixed (Vector3* p = positions, normal = normals)
        fixed (int* joint = joints)
        fixed (Vector4* weight = weights)
        fixed (Matrix4x4* palette = bones)
            return Skin(src, p, normal, joint, weight, &transform, palette, bones.Length, dst, n) == 1;
    }

    // Explicit blittable FFI structs (no CLR bool fields).
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct BroadphasePair
    {
        public readonly int A;
        public readonly int B;
    }

    [DllImport(NativeEngine.Library, EntryPoint = "cg_broadphase_pairs", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int BroadphasePairsNative(Physics.Bounds* bounds, uint count, byte* activeFlags,
        BroadphasePair* outPairs, uint maxPairs);

    static bool sapSupported = true;

    /// <summary>
    /// Runs the Rust Sweep-and-Prune batch broadphase in a single FFI call.
    /// Automatically grows <paramref name="pairs"/> if more overlaps are found than current capacity.
    /// </summary>
    internal static bool TryBroadphasePairs(List<Physics.Bounds> bounds, ReadOnlySpan<byte> activeFlags,
        ref BroadphasePair[] pairs, out int pairCount)
    {
        pairCount = 0;
        if (!NativeEngine.Enabled || !sapSupported || bounds.Count < 2 ||
            sizeof(Physics.Bounds) != 28 || sizeof(BroadphasePair) != 8)
            return false;
        if (!activeFlags.IsEmpty && activeFlags.Length < bounds.Count) return false;
        if (pairs.Length < 64) pairs = new BroadphasePair[Math.Max(256, bounds.Count)];

        try
        {
            fixed (Physics.Bounds* b = CollectionsMarshal.AsSpan(bounds))
            fixed (byte* f = activeFlags)
            {
                int found;
                fixed (BroadphasePair* o = pairs)
                    found = BroadphasePairsNative(b, (uint)bounds.Count, activeFlags.IsEmpty ? null : f, o, (uint)pairs.Length);
                if (found < 0) return false;
                if (found > pairs.Length)
                {
                    pairs = new BroadphasePair[Math.Max(found, pairs.Length * 2)];
                    fixed (BroadphasePair* o = pairs)
                        found = BroadphasePairsNative(b, (uint)bounds.Count, activeFlags.IsEmpty ? null : f, o, (uint)pairs.Length);
                    if (found < 0 || found > pairs.Length) return false;
                }
                pairCount = found;
                return true;
            }
        }
        catch (EntryPointNotFoundException)
        {
            sapSupported = false;
            return false;
        }
    }

    // Spatial BVH mesh raycast FFI bindings (flat caller-owned buffers).
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct BvhNode
    {
        public readonly Vector3 Min;
        public readonly uint FirstOrLeft;
        public readonly Vector3 Max;
        public readonly uint Count;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BvhPickQuery
    {
        public Vector3 Origin;
        public Vector3 Direction;
        public float Near;
        public float Closest;
        public Matrix4x4 Inverse;
        public Vector3 Normal;
    }

    [DllImport(NativeEngine.Library, EntryPoint = "cg_build_bvh", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int BuildBvhNative(Vertex* vertices, uint vertexCount, int* indices, uint indexCount,
        BvhNode* outNodes, uint maxNodes, uint* outTriOrder, uint maxTris);

    [DllImport(NativeEngine.Library, EntryPoint = "cg_pick_bvh", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int PickBvhNative(Vertex* vertices, uint vertexCount, int* indices, uint indexCount,
        uint* triOrder, uint triCount, BvhNode* nodes, uint nodeCount, BvhPickQuery* query);

    static bool bvhSupported = true;

    internal static bool TryBuildBvh(Vertex[] vertices, int[] indices, out BvhNode[] nodes, out uint[] triOrder)
    {
        nodes = [];
        triOrder = [];
        int triCount = indices.Length / 3;
        if (!NativeEngine.Enabled || !bvhSupported || triCount == 0 || vertices.Length == 0 ||
            sizeof(Vertex) != 48 || sizeof(BvhNode) != 32)
            return false;
        try
        {
            int maxNodes = Math.Max(1, triCount * 2);
            var nodeBuf = new BvhNode[maxNodes];
            var orderBuf = new uint[triCount];
            int count;
            fixed (Vertex* v = vertices)
            fixed (int* idx = indices)
            fixed (BvhNode* n = nodeBuf)
            fixed (uint* o = orderBuf)
                count = BuildBvhNative(v, (uint)vertices.Length, idx, (uint)indices.Length, n, (uint)maxNodes, o, (uint)triCount);
            if (count <= 0) return false;
            if (count > maxNodes)
            {
                nodeBuf = new BvhNode[count];
                fixed (Vertex* v = vertices)
                fixed (int* idx = indices)
                fixed (BvhNode* n = nodeBuf)
                fixed (uint* o = orderBuf)
                    count = BuildBvhNative(v, (uint)vertices.Length, idx, (uint)indices.Length, n, (uint)count, o, (uint)triCount);
                if (count <= 0 || count > nodeBuf.Length) return false;
            }
            if (count != nodeBuf.Length) Array.Resize(ref nodeBuf, count);
            nodes = nodeBuf;
            triOrder = orderBuf;
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            bvhSupported = false;
            return false;
        }
    }

    internal static bool TryPickBvh(Vertex[] vertices, int[] indices, uint[] triOrder, BvhNode[] nodes, ref BvhPickQuery query)
    {
        if (!NativeEngine.Enabled || !bvhSupported || nodes.Length == 0 || triOrder.Length == 0 ||
            sizeof(Vertex) != 48 || sizeof(BvhNode) != 32 || sizeof(BvhPickQuery) != 108)
            return false;
        try
        {
            fixed (Vertex* v = vertices)
            fixed (int* idx = indices)
            fixed (uint* o = triOrder)
            fixed (BvhNode* n = nodes)
            fixed (BvhPickQuery* q = &query)
                return PickBvhNative(v, (uint)vertices.Length, idx, (uint)indices.Length,
                    o, (uint)triOrder.Length, n, (uint)nodes.Length, q) == 1;
        }
        catch (EntryPointNotFoundException)
        {
            bvhSupported = false;
            return false;
        }
    }

    // Legacy single-pair broadphase kept for ABI compatibility and targeted follow-up queries.
    const int GroupSize = 16;
    [StructLayout(LayoutKind.Sequential)]
    internal struct Group
    {
        Vector3 low, high, maxHalf;
        internal Group(Physics.Bounds bounds)
        {
            low = high = bounds.Center;
            maxHalf = bounds.Half;
        }
        internal void Include(Physics.Bounds bounds)
        {
            low = Vector3.Min(low, bounds.Center);
            high = Vector3.Max(high, bounds.Center);
            maxHalf = Vector3.Max(maxHalf, bounds.Half);
        }

        internal readonly bool CanSkip(in Physics.Bounds candidate)
        {
            // As in cg_next_overlap, compare center distances and radii separately
            // so rounding at large world coordinates cannot hide a touching pair.
            var distance = Vector3.Max(low - candidate.Center, candidate.Center - high);
            var radius = maxHalf + candidate.Half;
            return distance.X > radius.X || distance.Y > radius.Y || distance.Z > radius.Z;
        }
    }

    [DllImport(NativeEngine.Library, EntryPoint = "cg_next_overlap", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int NextOverlap(Physics.Bounds* bounds, int count, int candidate, int start, Group* groups, int width);

    internal sealed class Broadphase
    {
        Group[] groups = [];
        bool grouped;
        BroadphasePair[] pairs = [];

        // On .NET 8 a NaN passed through successive Vector3.Min/Max calls can
        // erase earlier finite extrema. Keep the ordered scan in that substep.
        static bool CanGroup(Physics.Bounds b) =>
            float.IsFinite(b.Center.LengthSquared() + b.Half.LengthSquared());

        internal bool QueryPairs(List<Physics.Bounds> bounds, ReadOnlySpan<byte> activeFlags,
            out ReadOnlySpan<BroadphasePair> results)
        {
            if (TryBroadphasePairs(bounds, activeFlags, ref pairs, out int count))
            {
                grouped = false;
                results = pairs.AsSpan(0, count);
                return true;
            }
            results = default;
            return false;
        }

        internal bool Prepare(List<Physics.Bounds> bounds, int activeCount)
        {
            grouped = false;
            // Tiny scenes are cheaper in the managed loop. With few movers a
            // direct native scan is cheaper than building a spatial index.
            if (!NativeEngine.Enabled || bounds.Count < 32 || activeCount == 0 ||
                sizeof(Physics.Bounds) != 28 || sizeof(Group) != 36) return false;
            PrepareGroups(bounds, activeCount);
            return true;
        }

        // Rebuild after integration. During resolution corrections only extend
        // these ranges, keeping the original collider and callback order.
        internal void PrepareGroups(List<Physics.Bounds> bounds, int activeCount)
        {
            grouped = false;
            if (bounds.Count < 128 || activeCount < 8) return;
            int count = (bounds.Count - 1) / GroupSize + 1;
            if (groups.Length < count) groups = new Group[count];
            for (int i = 0; i < bounds.Count; i++)
            {
                var body = bounds[i];
                if (!CanGroup(body)) return;
                if ((i % GroupSize) == 0) groups[i / GroupSize] = new Group(body);
                else groups[i / GroupSize].Include(body);
            }
            grouped = true;
        }

        // A contact can move either body. Read the latest bounds on each
        // resumption and never hold a span across a collision callback.
        internal int NextManaged(List<Physics.Bounds> bounds, int candidate, int start)
        {
            var items = CollectionsMarshal.AsSpan(bounds);
            ref readonly var a = ref items[candidate];
            int index = start;
            while (index < items.Length)
            {
                int end = items.Length;
                if (grouped)
                {
                    int group = index / GroupSize;
                    end = Math.Min(end, (group + 1) * GroupSize);
                    if (groups[group].CanSkip(a))
                    {
                        index = end;
                        continue;
                    }
                }
                for (; index < end; index++)
                {
                    if (index == candidate) continue;
                    ref readonly var b = ref items[index];
                    var gap = Vector3.Abs(a.Center - b.Center) - (a.Half + b.Half);
                    if (gap.X > 0 || gap.Y > 0 || gap.Z > 0) continue;
                    return index;
                }
            }
            return items.Length;
        }

        internal int Next(List<Physics.Bounds> bounds, int candidate, int start)
        {
            fixed (Physics.Bounds* p = CollectionsMarshal.AsSpan(bounds))
            fixed (Group* g = groups)
                return NextOverlap(p, bounds.Count, candidate, start, grouped ? g : null, GroupSize);
        }

        internal void Moved(int index, in Physics.Bounds bounds)
        {
            if (!grouped) return;
            if (CanGroup(bounds)) groups[index / GroupSize].Include(bounds);
            else grouped = false;
        }
    }
}
