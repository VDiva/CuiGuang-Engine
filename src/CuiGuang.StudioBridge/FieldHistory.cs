using System.Numerics;
using System.Reflection;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // Structural changes have their own snapshots. On either side of such a
    // change the index is stable, but the restored GameObject can be a clone.
    // Keep its session identity instead of retaining the object and its tree.
    sealed record NameState(int Index, object Identity, string Name, int Selection, long Revision)
        : HistoryEntry(Selection, Revision);
    sealed record LayerState(int Index, object Identity, int Layer, int Selection, long Revision)
        : HistoryEntry(Selection, Revision);
    sealed record FieldState(int Index, object Identity, int Slot, PropertyInfo Property, object Value,
        int Selection, long Revision) : HistoryEntry(Selection, Revision);

    // Only isolated value properties can be replayed without invalidating a
    // different inspector, changing a link, or creating a reference target.
    // New properties and scripts continue to take the transactional snapshot.
    bool TryEditField(int index, GameObject owner, JsonElement data)
    {
        int slot = data.GetProperty("index").GetInt32();
        if ((uint)slot >= owner.Components.Count) return false;
        var component = owner.Components[slot];
        string name = data.GetProperty("name").GetString() ?? "";
        bool isolated = component switch
        {
            MeshRendererComponent => name is "ReceiveShadows" or "CastShadows" or "Enabled",
            LightComponent => name is "Intensity" or "Range" or "CastShadows" or "InnerAngle" or "OuterAngle",
            CameraComponent => name is "FieldOfView" or "NearPlane" or "FarPlane" or "Orthographic" or "OrthographicSize",
            RigidBodyComponent => name is "Gravity" or "Drag" or "Mass",
            ColliderComponent => name is "Trigger" or "Static" or "Bounce",
            RotateComponent => name == "DegreesPerSecond",
            _ => false
        };
        if (!isolated || component.GetType().GetProperty(name) is not { CanWrite: true } property ||
            !property.PropertyType.IsValueType) return false;
        var before = new FieldState(index, ViewId(owner), slot, property, property.GetValue(component)!, Selected, revision);
        // The same setter validates and normalizes edits as on the snapshot path.
        // Each allowlisted setter either succeeds or throws before changing state.
        SetProperty(owner, [owner], data);
        Commit(before);
        Selected = index;
        return true;
    }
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
        if (entry is LayerState layer)
        {
            var owner = HistoryNode(layer.Index, layer.Identity);
            var inverse = layer with { Layer = owner.Layer, Selection = Selected, Revision = revision };
            owner.Layer = layer.Layer;
            affected = [layer.Index];
            return inverse;
        }
        if (entry is FieldState field)
        {
            var owner = HistoryNode(field.Index, field.Identity);
            if ((uint)field.Slot >= owner.Components.Count ||
                owner.Components[field.Slot].GetType() != field.Property.ReflectedType)
                throw new InvalidOperationException("组件已改变，无法还原编辑。");
            var component = owner.Components[field.Slot];
            var inverse = field with { Value = field.Property.GetValue(component)!, Selection = Selected, Revision = revision };
            field.Property.SetValue(component, field.Value);
            affected = [field.Index];
            return inverse;
        }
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
        // A toggle can change the active camera/light and environment hints.
        // Keep the full response for that case, group edits and all renames
        // (the latter also change labels in other objects' reference fields).
        if (values.Length == 1 && current[0].Enabled == values[0].Enabled)
            affected = [values[0].Index];
        return new TransformState(current, Selected, revision);
    }
}
