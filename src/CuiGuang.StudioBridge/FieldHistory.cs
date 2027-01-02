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
    internal readonly record struct BatchItem(int Index, object Identity, int Slot, object Value);
    // A null property denotes an object layer. Slots are recorded separately
    // because repeated colliders can occupy different slots on each object.
    sealed record BatchState(BatchItem[] Items, PropertyInfo? Property, int ActiveAfter, int Selection, long Revision)
        : HistoryEntry(Selection, Revision);
    sealed record LodState(int Index, object Identity, int Slot, LodGroupComponent? Restore,
        int ActiveAfter, int Selection, long Revision) : HistoryEntry(Selection, Revision);

    int[]? restoredGroup;
    bool localFields;
    internal readonly record struct FlagEdit(BatchItem[] Items, PropertyInfo Property);
    FlagEdit? localFlags;

    // Only booleans already accepted by TryEditField are independent. Camera
    // projection changes also require a viewport update, even on undo.
    void TrackFlags(BatchState batch)
    {
        if (batch.Property is { } field && field.PropertyType == typeof(bool) &&
            field.Name is "CastShadows" or "ReceiveShadows" or "Gravity" or "Trigger" or "Static" or "VirtualGeometry")
            localFlags = new(batch.Items, field);
        else if (batch.Property is { Name: "Enabled" } enabled && enabled.ReflectedType == typeof(MeshRendererComponent))
            localFlags = new(batch.Items, enabled);
    }

    void ValidateLocalIds(int[] ids,int active,JsonElement data)
    {
        if (!ids.Contains(active) || ids.Any(i => (uint)i >= Scene.Objects.Count))
            throw new InvalidOperationException("所选对象已改变，请重新选择。");
        if (!data.TryGetProperty("viewKeys",out var keys)) return;
        if (keys.GetArrayLength() != ids.Length)
            throw new InvalidOperationException("所选对象已改变，请重新选择。");
        int i = 0;
        foreach (var key in keys.EnumerateArray())
            if (InspectorKey(Scene.Objects[ids[i++]]) != key.GetInt64())
                throw new InvalidOperationException("场景或所选对象已改变，已取消操作。");
    }

    bool TryLocalEdit(string op,int active,JsonElement data,JsonElement selection,bool multiple)
    {
        if (op is not ("layer" or "reset" or "enabled" or "property")) return false;
        int[] ids;
        if (multiple)
        {
            ids = selection.EnumerateArray().Select(v => v.GetInt32()).Distinct().ToArray();
            if (!data.TryGetProperty("id",out _)) active = ids[0];
            ValidateLocalIds(ids,active,data);
        }
        else
        {
            if (selection.ValueKind == JsonValueKind.Array && selection.GetArrayLength() == 1 &&
                selection[0].GetInt32() != active)
                throw new InvalidOperationException("所选对象已改变，请重新选择。");
            if (data.TryGetProperty("viewKeys",out _)) ValidateLocalIds([active],active,data);
            if (op == "layer")
            {
                var target = Scene.Objects[active];
                var previous = new LayerState(active, ViewId(target), target.Layer, Selected, revision);
                target.Layer = data.GetProperty("value").GetInt32();
                Commit(previous);
                Selected = active;
                return true;
            }
            if (op == "property") return TryEditField(active,Scene.Objects[active],data,null);
            ids = [active];
        }
        if (op == "property") return TryEditField(active,Scene.Objects[active],data,ids);
        if (op == "layer")
        {
            int value = data.GetProperty("value").GetInt32();
            if ((uint)value >= 32) throw new ArgumentOutOfRangeException(nameof(value));
            var items = new BatchItem[ids.Length];
            for (int i=0;i<ids.Length;i++)
            {
                var node = Scene.Objects[ids[i]];
                items[i] = new(ids[i],ViewId(node),-1,node.Layer);
            }
            foreach (var id in ids) Scene.Objects[id].Layer = value;
            Commit(new BatchState(items,null,active,Selected,revision));
        }
        else
        {
            bool enabled = op == "enabled" && data.GetProperty("value").GetBoolean();
            var previous = CaptureTransforms(ids) with { ActiveAfter = active };
            foreach (var id in ids)
            {
                var node = Scene.Objects[id];
                if (op == "enabled") node.Enabled = enabled;
                else
                {
                    node.Position = node.Rotation = Vector3.Zero;
                    node.Scale = Vector3.One;
                }
            }
            Commit(previous);
        }
        affected = ids;
        Selected = active;
        return true;
    }

    // Only isolated value properties can be replayed without invalidating a
    // different inspector, changing a link, or creating a reference target.
    // New properties and scripts continue to take the transactional snapshot.
    bool TryEditField(int index, GameObject owner, JsonElement data, int[]? ids)
    {
        int slot = data.GetProperty("index").GetInt32();
        if ((uint)slot >= owner.Components.Count) return false;
        var component = owner.Components[slot];
        string name = data.GetProperty("name").GetString() ?? "";
        bool isolated = component switch
        {
            MeshRendererComponent => name is "ReceiveShadows" or "CastShadows" or "Enabled",
            LightComponent => name is "Intensity" or "Range" or "CastShadows" or "InnerAngle" or "OuterAngle",
            LocalLightComponent => name is "Intensity" or "Range" or "CastShadows" ||
                component is SpotLightComponent && name is ("InnerAngle" or "OuterAngle"),
            CameraComponent => name is "FieldOfView" or "NearPlane" or "FarPlane" or "Orthographic" or "OrthographicSize",
            RigidBodyComponent => name is "Gravity" or "Drag" or "Mass",
            ColliderComponent => name is "Trigger" or "Static" or "Bounce",
            RotateComponent => name == "DegreesPerSecond",
            LodGroupComponent => name is "MediumDistance" or "FarDistance" or "CullDistance" or "VirtualGeometry" or "PixelError",
            _ => false
        };
        if (!isolated || component.GetType().GetProperty(name) is not { CanWrite: true } property ||
            !property.PropertyType.IsValueType) return false;
        if (ids != null)
        {
            var group = Array.ConvertAll(ids,id => Scene.Objects[id]);
            var matches = MatchingComponents(owner,group,slot);
            var items = new BatchItem[ids.Length];
            for (int i = 0; i < items.Length; i++)
            {
                var (node,c) = matches[i];
                items[i] = new(ids[i],ViewId(node),node.Components.IndexOf(c),property.GetValue(c)!);
            }
            var batch = new BatchState(items,property,index,Selected,revision);
            try { SetProperty(owner,group,data); }
            catch { ApplyBatch(batch); throw; }
            Commit(batch);
            TrackFlags(batch);
            Selected = index;
            affected = ids;
            localFields = true;
            return true;
        }
        var before = new FieldState(index, ViewId(owner), slot, property, property.GetValue(component)!, Selected, revision);
        // The same setter validates and normalizes edits as on the snapshot path.
        // Each allowlisted setter either succeeds or throws before changing state.
        SetProperty(owner, [owner], data);
        Commit(before);
        Selected = index;
        return true;
    }
    void ApplyBatch(BatchState batch)
    {
        foreach (ref readonly var item in batch.Items.AsSpan())
        {
            var owner = Scene.Objects[item.Index];
            if (batch.Property == null) owner.Layer = (int)item.Value;
            else batch.Property.SetValue(owner.Components[item.Slot], item.Value);
        }
    }

    // Adding an LOD is append-only. A script on another node may expose a
    // reference picker for this type, so keep the complete reply in that case.
    void MarkLodUpdate(int index)
    {
        Scene.NotifyStructureChanged();
        foreach (var node in Scene.Objects)
            foreach (var component in node.Components)
                if (component is ScriptComponent) return;
        localFields = true;
        affected = [index];
    }

    sealed record TransformState(LocalValues[] Values, int Selection, long Revision, bool Continuous = false,
        int? ActiveAfter = null)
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
        return new(values, Selected, revision, continuous, ids.Length > 1 ? Selected : null);
    }

    // Read the inverse on undo/redo, after the last sample of a continuous edit.
    // Check every target before writing any part of a multi-object change.
    HistoryEntry SwapFields(HistoryEntry entry)
    {
        if (entry is LodState lod)
        {
            var owner = HistoryNode(lod.Index,lod.Identity);
            var components = owner.Components;
            LodGroupComponent? removed = null;
            if (lod.Restore == null)
            {
                if (components.Count != lod.Slot+1 || components[lod.Slot] is not LodGroupComponent currentLod)
                    throw new InvalidOperationException("LOD 组件已改变，无法还原编辑。");
                removed = currentLod;
                components.RemoveAt(lod.Slot);
            }
            else
            {
                if (components.Count != lod.Slot || components.Any(c => c is LodGroupComponent))
                    throw new InvalidOperationException("LOD 组件已改变，无法还原编辑。");
                owner.Add(lod.Restore);
            }
            MarkLodUpdate(lod.Index);
            return lod with { Restore=removed, ActiveAfter=lod.Selection, Selection=lod.ActiveAfter, Revision=revision };
        }
        if (entry is BatchState batch)
        {
            var inverse = new BatchItem[batch.Items.Length];
            for (int i=0;i<inverse.Length;i++)
            {
                ref readonly var item = ref batch.Items[i];
                var node = HistoryNode(item.Index,item.Identity);
                if (batch.Property != null && ((uint)item.Slot >= node.Components.Count ||
                    node.Components[item.Slot].GetType() != batch.Property.ReflectedType))
                    throw new InvalidOperationException("组件已改变，无法还原编辑。");
                inverse[i] = item with { Value = batch.Property == null ? node.Layer :
                    batch.Property.GetValue(node.Components[item.Slot])! };
            }
            ApplyBatch(batch);
            TrackFlags(batch);
            affected = Array.ConvertAll(batch.Items,item => item.Index);
            if (affected.Contains(batch.Selection)) restoredGroup = affected;
            return new BatchState(inverse,batch.Property,batch.Selection,batch.ActiveAfter,revision);
        }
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
        var transform = (TransformState)entry;
        var values = transform.Values;
        var current = new LocalValues[values.Length];
        bool toggled = false, moved = false, anchored = false;
        for (int i = 0; i < values.Length; i++)
        {
            ref readonly var item = ref values[i];
            HistoryNode(item.Index, item.Identity);
            current[i] = ReadLocal(item.Index, item.Anchor.HasValue);
            toggled |= item.Enabled != current[i].Enabled;
            moved |= item.Position != current[i].Position || item.Rotation != current[i].Rotation ||
                item.Orientation != current[i].Orientation || item.Scale != current[i].Scale;
            anchored |= item.Anchor.HasValue;
        }
        foreach (ref readonly var item in values.AsSpan()) item.Apply(Scene.Objects[item.Index]);
        var ids = Array.ConvertAll(values,item => item.Index);
        if (ids.Length > 1 && ids.Contains(transform.Selection)) restoredGroup = ids;
        // Extra environment inspectors need fresh hints, not selection.
        affected = toggled ? ids.Union(EnvironmentIds()).ToArray() : ids;
        // UI anchors are component fields. A continuous edit may also have
        // changed both the transform and the enabled flag in one transaction.
        if (!anchored && !(toggled && moved))
            restoredFields = toggled ? EditFields.Enabled : EditFields.Transform;
        return new TransformState(current, transform.ActiveAfter ?? Selected, revision,
            ActiveAfter:transform.ActiveAfter == null ? null : transform.Selection);
    }
}
