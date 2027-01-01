using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // Structural changes have their own snapshots. On either side of such a
    // change the index is stable, but the restored GameObject can be a clone.
    // Keep its session identity instead of retaining the object and its tree.
    sealed record NameState(int Index, object Identity, string Name, int Selection, long Revision)
        : HistoryEntry(Selection, Revision);
    sealed record TransformState(LocalValues[] Values, int Selection, long Revision, bool Continuous = false)
        : HistoryEntry(Selection, Revision)
    {
        public bool Matches(ReadOnlySpan<int> ids, bool ui)
        {
            if (!Continuous || Values.Length != ids.Length) return false;
            for (int i = 0; i < ids.Length; i++)
                if (Values[i].Index != ids[i] || Values[i].Anchor.HasValue != ui) return false;
            return true;
        }
    }

    readonly record struct LocalValues(int Index, object Identity, Vector3 Position, Vector3 Rotation,
        Quaternion Orientation, Vector3 Scale, bool Enabled, Vector2? Anchor)
    {
        public void Apply(GameObject node)
        {
            node.Position = Position;
            node.Scale = Scale;
            node.Enabled = Enabled;
            if (node.Rotation != Rotation || node.LocalRotation != Orientation)
            {
                // Keep typed Euler angles (including full turns), but avoid an
                // Euler round trip for rotations originally set by a quaternion.
                if (GameObject.FromEulerDegrees(Rotation) == Orientation) node.Rotation = Rotation;
                else node.LocalRotation = Orientation;
            }
            if (Anchor.HasValue) node.Get<RectTransformComponent>()!.AnchoredPosition = Anchor.Value;
        }
    }

    GameObject HistoryNode(int index, object identity)
    {
        if ((uint)index >= Scene.Objects.Count || ViewId(Scene.Objects[index]) != identity)
            throw new InvalidOperationException("场景对象已改变，无法还原编辑。");
        return Scene.Objects[index];
    }

    LocalValues ReadLocal(int index, bool ui)
    {
        var node = Scene.Objects[index];
        Vector2? anchor = null;
        if (ui) anchor = node.Get<RectTransformComponent>()?.AnchoredPosition ??
            throw new InvalidOperationException("控件已改变，无法还原锚点。");
        return new(index, ViewId(node), node.Position, node.Rotation, node.LocalRotation, node.Scale, node.Enabled, anchor);
    }

    TransformState CaptureTransforms(ReadOnlySpan<int> ids, bool ui = false, bool continuous = false)
    {
        var values = new LocalValues[ids.Length];
        for (int i = 0; i < ids.Length; i++) values[i] = ReadLocal(ids[i], ui);
        return new(values, Selected, revision, continuous);
    }

    // Read the inverse on undo/redo, after the last sample of a continuous edit.
    // Check every target before writing any part of a multi-object change.
    HistoryEntry SwapFields(HistoryEntry entry)
    {
        if (entry is NameState rename)
        {
            var node = HistoryNode(rename.Index, rename.Identity);
            var inverse = new NameState(rename.Index, rename.Identity, node.Name, Selected, revision);
            node.Name = rename.Name;
            return inverse;
        }
        var values = ((TransformState)entry).Values;
        var current = new LocalValues[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            ref readonly var item = ref values[i];
            HistoryNode(item.Index, item.Identity);
            current[i] = ReadLocal(item.Index, item.Anchor.HasValue);
        }
        foreach (ref readonly var item in values.AsSpan()) item.Apply(Scene.Objects[item.Index]);
        return new TransformState(current, Selected, revision);
    }
}
