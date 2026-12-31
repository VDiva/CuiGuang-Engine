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

    // Group consecutive colliders to preserve the order in which contacts fire.
    // A group can only grow during a substep. Rebuild after each integration.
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
    }

    [DllImport(NativeEngine.Library, EntryPoint = "cg_next_overlap", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int NextOverlap(Physics.Bounds* bounds, int count, int candidate, int start, Group* groups, int width);

    internal sealed class Broadphase
    {
        Group[] groups = [];
        bool grouped;

        // On .NET 8 a NaN passed through successive Vector3.Min/Max calls can
        // erase earlier finite extrema. Keep the ordered scan in that substep.
        static bool CanGroup(Physics.Bounds b) =>
            float.IsFinite(b.Center.LengthSquared() + b.Half.LengthSquared());

        internal bool Prepare(List<Physics.Bounds> bounds, int activeCount)
        {
            grouped = false;
            // Tiny scenes are cheaper in the managed loop. With few movers a
            // direct native scan is cheaper than building a spatial index.
            if (!NativeEngine.Enabled || bounds.Count < 32 || activeCount == 0 ||
                sizeof(Physics.Bounds) != 28 || sizeof(Group) != 36) return false;
            if (bounds.Count < 128 || activeCount < 8) return true;
            int count = (bounds.Count - 1) / GroupSize + 1;
            if (groups.Length < count) groups = new Group[count];
            for (int i = 0; i < bounds.Count; i++)
            {
                var body = bounds[i];
                if (!CanGroup(body)) return true;
                if ((i % GroupSize) == 0) groups[i / GroupSize] = new Group(body);
                else groups[i / GroupSize].Include(body);
            }
            grouped = true;
            return true;
        }

        internal int Next(List<Physics.Bounds> bounds, int candidate, int start)
        {
            fixed (Physics.Bounds* p = CollectionsMarshal.AsSpan(bounds))
            fixed (Group* g = groups)
                return NextOverlap(p, bounds.Count, candidate, start, grouped ? g : null, GroupSize);
        }

        internal void Moved(int index, Physics.Bounds bounds)
        {
            if (!grouped) return;
            if (CanGroup(bounds)) groups[index / GroupSize].Include(bounds);
            else grouped = false;
        }
    }
}
