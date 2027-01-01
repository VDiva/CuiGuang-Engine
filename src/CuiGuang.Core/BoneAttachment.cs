using System.Numerics;

namespace CuiGuang.Core;

/// <summary>Drives a direct child from the parent's final animated pose. Put
/// equipment under this child so its own local offsets stay editable.</summary>
[ComponentDiscriminator("boneAttachment")]
public sealed class BoneAttachmentComponent : GameComponent
{
    public string Bone { get; set; } = "";
    // Name alone is ambiguous for rigs with unnamed or duplicate joints.
    public int NodeIndex { get; set; } = -1;

    internal void Follow(GameObject child, Matrix4x4 pose)
    {
        if (!Matrix4x4.Decompose(pose, out var scale, out var rotation, out var position) ||
            !float.IsFinite(scale.LengthSquared() + position.LengthSquared() + rotation.LengthSquared())) return;
        child.Position = position;
        child.LocalRotation = rotation;
        child.Scale = scale;
    }
}

public sealed partial class AnimatorComponent
{
    // Sample after IK, before rendering. Scene object order is unrelated to
    // hierarchy order, so relying on the child's Update introduces a frame of lag.
    void DriveAttachments(GameObject owner)
    {
        var children = owner.Children;
        if (children.Count == 0 || root == null) return;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (child.Get<BoneAttachmentComponent>() is not { } link) continue;
            int node = link.NodeIndex;
            if ((uint)node >= root.NodeNames.Length || root.NodeNames[node] != link.Bone)
            {
                if (string.IsNullOrEmpty(link.Bone) || !root.NodesByName.TryGetValue(link.Bone, out node)) continue;
            }
            link.Follow(child, frameNodeWorld[node]);
        }
    }
}
