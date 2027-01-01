using System.Numerics;

namespace CuiGuang.Core;

internal sealed class SkinAttributes(Vector3[] positions, Vector3[]? normals, int[]? joints, Vector4[]? weights, int boneCount,
    int[]? extraJoints = null, Vector4[]? extraWeights = null)
{
    public readonly Vector3[] Positions = positions;
    public readonly Vector3[]? Normals = normals;
    public readonly int[]? Joints = joints;
    public readonly Vector4[]? Weights = weights;
    public readonly int[]? ExtraJoints = extraJoints;
    public readonly Vector4[]? ExtraWeights = extraWeights;
    // The D3D stream stores a second block only for meshes with extra influences.
    public bool CpuOnly { get; init; }
    public bool GpuReady => !CpuOnly && Normals != null && (ExtraWeights == null || ExtraJoints != null);
    readonly record struct JointBounds(int Index, Vector3 Center, Vector3 Extents);
    readonly JointBounds[] bounds = BuildBounds(positions, joints, weights, boneCount, extraJoints, extraWeights);

    static JointBounds[] BuildBounds(Vector3[] positions, int[]? joints, Vector4[]? weights, int boneCount,
        int[]? extraJoints, Vector4[]? extraWeights)
    {
        var min = new Vector3[boneCount + 1];
        var max = new Vector3[boneCount + 1];
        Array.Fill(min, new Vector3(float.MaxValue));
        Array.Fill(max, new Vector3(float.MinValue));
        for (int i = 0; i < positions.Length; i++)
        {
            bool weighted = false;
            if (boneCount > 0)
            {
                for (int j = 0; j < (extraWeights == null ? 4 : 8); j++)
                {
                    int id = (j < 4 ? joints : extraJoints)![4 * i + (j & 3)];
                    if ((uint)id >= (uint)boneCount || !((j < 4 ? weights : extraWeights)![i][j & 3] > 0)) continue;
                    weighted = true;
                    min[id] = Vector3.Min(min[id], positions[i]);
                    max[id] = Vector3.Max(max[id], positions[i]);
                }
            }
            // The last slot follows the mesh node for unweighted or rigid vertices.
            if (!weighted)
            {
                min[boneCount] = Vector3.Min(min[boneCount], positions[i]);
                max[boneCount] = Vector3.Max(max[boneCount], positions[i]);
            }
        }
        List<JointBounds> bounds = [];
        for (int i = 0; i < min.Length; i++)
            if (min[i].X <= max[i].X)
                bounds.Add(new(i, (min[i] + max[i]) * .5f, (max[i] - min[i]) * .5f));
        return bounds.ToArray();
    }

    // Positive normalized skin weights keep the final vertex inside the union's AABB.
    // Transform each active joint box directly to world space, including shear and reflections.
    public void IncludeBounds(SkinPose pose, in Matrix4x4 world, ref Vector3 min, ref Vector3 max)
    {
        foreach (ref readonly var b in bounds.AsSpan())
        {
            var m = (b.Index < pose.Bones.Length ? pose.Bones[b.Index] : pose.NodeTransform) * world;
            var center = Vector3.Transform(b.Center, m);
            var extents = Vector3.Abs(new Vector3(m.M11, m.M12, m.M13)) * b.Extents.X
                + Vector3.Abs(new Vector3(m.M21, m.M22, m.M23)) * b.Extents.Y
                + Vector3.Abs(new Vector3(m.M31, m.M32, m.M33)) * b.Extents.Z;
            min = Vector3.Min(min, center - extents);
            max = Vector3.Max(max, center + extents);
        }
    }
}
