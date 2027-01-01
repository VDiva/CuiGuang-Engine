using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// The outliner keeps document IDs. Scripts can remove or reorder objects in
// Awake, so capture the identity mapping before starting the simulation.
internal sealed partial class PlayInspector
{
    public PlaySession Session { get; }
    public GameObject[] Initial { get; }
    readonly Dictionary<GameObject,int> ids;
    readonly Dictionary<GameObject, Component[]> slots;
    public HashSet<int> Touched { get; } = [];
    // Play-mode property polling must not rescan the project on every frame.
    public ReferenceChoices.AssetFiles? AssetFiles { get; set; }

    public PlayInspector(PlaySession session, int selected = -1)
    {
        Session = session;
        Initial = session.Scene.Objects.ToArray();
        ids = Initial.Select((node,i) => (node,i)).ToDictionary(x => x.node,x => x.i);
        slots = Initial.ToDictionary(node => node, node => node.Components.ToArray());
        originalSlots = Initial.Select(node => slots[node]).ToArray();
        Selected = selected;
    }

    public int Id(GameObject node) => ids.GetValueOrDefault(node,-1);
    public GameObject? Find(int id)
    {
        var node = (uint)id < Initial.Length ? Initial[id] :
            (uint)(id - Initial.Length) < extra.Length ? extra[id - Initial.Length] : null;
        return node != null && Session.Scene.Objects.Contains(node) ? node : null;
    }
    public GameObject Require(int id) => Find(id) ??
        throw new InvalidOperationException("对象已销毁或场景已切换，无法修改。");

    public GameObject? Inspect(int id)
    {
        if ((uint)id < Initial.Length) Touched.Add(id);
        var node = Find(id);
        if (node != null) slots[node] = node.Components.ToArray();
        return node;
    }

    public void Validate(int[] selection, bool components = false)
    {
        foreach (int id in selection)
        {
            var node = Require(id);
            if (components && (!slots.TryGetValue(node,out var previous) || !node.Components.SequenceEqual(previous)))
                throw new InvalidOperationException("运行中的组件已改变，请确认属性后重试。");
        }
        Touched.UnionWith(selection.Where(i => (uint)i < Initial.Length));
    }
}

internal sealed partial class StudioDocument
{
    static bool SetAnchorPreset(GameObject target, JsonElement data) =>
        UiLayout.ApplyAnchorPreset(target,data.GetProperty("horizontal").GetInt32(),data.GetProperty("vertical").GetInt32(),
            data.GetProperty("width").GetSingle(),data.GetProperty("height").GetSingle(),
            data.TryGetProperty("reset",out var reset) && reset.GetBoolean());

    void SetProperty(GameObject target, IReadOnlyList<GameObject> group, JsonElement data, PlayInspector? play = null)
    {
        int slot = data.GetProperty("index").GetInt32();
        string name = data.GetProperty("name").GetString() ?? "";
        string value = data.GetProperty("value").ToString();
        if (slot == -1)
        {
            InspectorColors.SetMesh(group,name,value);
            return;
        }
        var matches = MatchingComponents(target,group,slot);
        if (data.TryGetProperty("importMedia",out var import) && import.GetBoolean())
        {
            if (play != null || ProjectRoot.Length == 0 ||
                SceneAssetField.Describe(target.Components[slot],name) is not { Kind: "AudioClip" or "VideoClip" } media)
                throw new InvalidOperationException("请在项目编辑模式中将媒体文件拖到音频或视频剪辑字段。");
            // Resolve every target first and make just one copy for a multi-object edit.
            value = media.ImportMedia(ResourceDatabase(),value);
        }
        foreach (var (obj,component) in matches)
            properties.Set(component,name,value,ProjectRoot,Asset,play?.Session.Scene ?? Scene,obj,play,ResourceDatabase);
        if (play != null)
            foreach (var (obj,component) in matches) TrackPlayEdit(play,obj,component,name);
    }

    static (GameObject obj, Component component)[] MatchingComponents(GameObject target, IReadOnlyList<GameObject> group, int slot)
    {
        if ((uint)slot >= target.Components.Count) throw new InvalidOperationException("组件已不存在。");
        var source = target.Components[slot];
        // Match repeated components by their occurrence, even when other
        // components occupy different slots in the selected objects.
        bool Same(GameObject owner, Component component) =>
            component.GetType() == source.GetType() && ComponentName(owner,component) == ComponentName(target,source) &&
            (source is not ScriptComponent script || component is ScriptComponent other && other.ClassName == script.ClassName);
        int ordinal = target.Components.Take(slot).Count(c => Same(target,c));
        return group.Select(obj => (obj, component: obj == target ? source :
            obj.Components.Where(c => Same(obj,c)).ElementAtOrDefault(ordinal)
                ?? throw new InvalidOperationException("所选对象没有共同的组件。"))).ToArray();
    }

    public int[] ChangeDuringPlay(PlayInspector play, string op, JsonElement data)
    {
        int id = data.TryGetProperty("id",out var targetId) ? targetId.GetInt32() : play.Selected >= 0 ? play.Selected : Selected;
        int[] ids = data.TryGetProperty("ids",out var batch) && batch.GetArrayLength() > 0
            ? batch.EnumerateArray().Select(i => i.GetInt32()).Distinct().ToArray() : [id];
        if (!ids.Contains(id)) throw new InvalidOperationException("所选对象已改变。");
        play.Validate(ids,op == "property");
        var target = play.Require(id);
        var group = ids.Select(play.Require).ToArray();
        switch (op)
        {
            case "enabled":
                bool enabled = data.GetProperty("value").GetBoolean();
                foreach (var obj in group) obj.Enabled = enabled;
                break;
            case "persistent":
                if (group.Length != 1 || target.Parent != null)
                    throw new InvalidOperationException("请选中一个根对象设置跨场景常驻。");
                target.Persistent = data.GetProperty("value").GetBoolean();
                break;
            case "layer":
                int layer = data.GetProperty("value").GetInt32();
                foreach (var obj in group) obj.Layer = layer;
                break;
            case "anchorPreset" when group.Length == 1:
                SetAnchorPreset(target,data);
                break;
            case "property":
                SetProperty(target,group,data,play);
                break;
            default: throw new InvalidOperationException("运行时不支持此操作。");
        }
        if (op == "enabled" || op == "property" && data.GetProperty("name").GetString() == "Enabled")
            foreach (var root in LevelSelection.Roots(group)) play.Session.Scripts.RefreshTree(root);
        return ids;
    }
}
