using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class PlayInspector
{
    // Inspect() refreshes the visible slots. Only components present before Awake
    // can be written back, even if a script added another of the same type.
    readonly Component[][] originalSlots;
    public int OriginalSlot(int id, Component component) =>
        (uint)id < originalSlots.Length ? Array.IndexOf(originalSlots[id],component) : -1;

    public sealed record ManualField(long Ticket, int Slot, Component Component,
        string Name, string Type, string Caption, string Before, string After);
    static long nextTicket;
    readonly Dictionary<int,Dictionary<(int slot,string name),ManualField>> edits = [];
    public void RecordField(int id,int slot,Component component,string name,string caption,
        InspectorProperty? before,InspectorProperty? after)
    {
        var key = (slot,name);
        edits.TryGetValue(id,out var fields);
        fields?.Remove(key);
        if (before == null || after == null || before.value == after.value || before.type != after.type) return;
        // Runtime references and collections can point to temporary objects or
        // reordered elements. Never reinterpret their indices in the document.
        if (name.Contains('[') || before.type is not ("int" or "float" or "bool" or "enum" or "string" or "rgb" or "argb")) return;
        fields ??= edits[id] = [];
        fields[key] = new(Interlocked.Increment(ref nextTicket),slot,component,name,
            before.type,caption,before.value,after.value);
    }

    public ManualField[] Fields(int id) => edits.TryGetValue(id,out var fields)
        ? fields.Values.OrderBy(e=>e.Ticket).ToArray() : [];
    public object[] PendingFields(int id) => !edits.ContainsKey(id) ? [] : Fields(id)
        .Select(e=>(object)new { ticket=e.Ticket, name=e.Caption, before=e.Before, after=e.After }).ToArray();
    public void Forget(int id,IEnumerable<ManualField> fields)
    {
        if (!edits.TryGetValue(id,out var pending)) return;
        foreach(var e in fields) pending.Remove((e.Slot,e.Name));
        if (pending.Count==0) edits.Remove(id);
    }
}

internal sealed partial class StudioDocument
{
    InspectorProperty? TunedProperty(GameObject owner,Component component,string name,PlayInspector? play=null) =>
        properties.Describe(component,ProjectRoot,Asset,new ReferenceChoices(play?.Session.Scene ?? Scene,play),
            owner.Get<RectTransformComponent>()!=null,owner,play?.Session.Scripts).FirstOrDefault(row=>row.name==name);

    void TrackPlayEdit(PlayInspector play,GameObject live,Component component,string name)
    {
        int id=play.Id(live), slot=play.OriginalSlot(id,component);
        if (slot<0 || (uint)id>=Scene.Objects.Count) return;
        var owner=Scene.Objects[id];
        if (slot>=owner.Components.Count || owner.Components[slot].GetType()!=component.GetType()) return;
        var saved=owner.Components[slot];
        var before=TunedProperty(owner,saved,name);
        var after=TunedProperty(live,component,name,play);
        string label=saved is ScriptComponent script ? script.ClassName : ComponentName(owner,saved);
        if (owner.Components.Count(c=>c.GetType()==saved.GetType())>1)
            label+=$" #{slot+1}";
        play.RecordField(id,slot,component,name,$"{label} · {before?.caption ?? name}",before,after);
    }

    public int KeepPlayEdits(PlayInspector play,int id,long[] tickets)
    {
        if (tickets.Length==0 || (uint)id>=play.Initial.Length || play.Initial.Length!=Scene.Objects.Count)
            throw new InvalidOperationException("请选中原场景对象和要保留的手调参数。");
        var selected=tickets.ToHashSet();
        var changes=play.Fields(id).Where(e=>selected.Contains(e.Ticket)).ToArray();
        if (changes.Length!=tickets.Length) throw new InvalidOperationException("手调参数已更新，请重新选择。");
        var source=play.Require(id);
        var target=Scene.Objects[id];
        foreach(var e in changes)
        {
            if (source.Parent!=(target.Parent==null ? null : play.Initial[Scene.Objects.IndexOf(target.Parent)]) ||
                e.Slot>=target.Components.Count || !source.Components.Contains(e.Component) ||
                play.OriginalSlot(id,e.Component)!=e.Slot || target.Components[e.Slot].GetType()!=e.Component.GetType() ||
                e.Component is ScriptComponent script && ((ScriptComponent)target.Components[e.Slot]).ClassName!=script.ClassName ||
                TunedProperty(target,target.Components[e.Slot],e.Name) is not {} current ||
                current.type!=e.Type || current.value!=e.Before)
                throw new InvalidOperationException("对象、组件或字段已改变，未保留任何参数。");
        }
        var before=Capture(true);
        try
        {
            // Replay the submitted values instead of taking a later snapshot,
            // which would capture incidental script and simulation changes.
            foreach(var e in changes)
                properties.Set(target.Components[e.Slot],e.Name,e.After,ProjectRoot,Asset,Scene,target);
            foreach(var e in changes)
                if (TunedProperty(target,target.Components[e.Slot],e.Name)?.value!=e.After)
                    throw new InvalidOperationException("参数受其他字段约束，未保留任何参数。");
        }
        catch { Restore(before); throw; }
        Commit(before);
        Selected=id;
        play.Forget(id,changes);
        return changes.Length;
    }
}
