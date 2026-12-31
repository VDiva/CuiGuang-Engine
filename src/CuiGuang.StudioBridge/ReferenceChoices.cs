using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// One option table per requested reference type and per scene revision. A list per
// field would result in quadratic messages for crowd scenes with many scripts.
internal sealed class ReferenceChoices(Scene scene)
{
    const string None = "无";
    sealed record Pick(string Label, GameObject Owner, Component? Component, bool Transform)
    {
        public string? Existing => Component != null
            ? Component.ScriptId == null ? null : "@c:" + Component.ScriptId
            : Owner.ScriptId == null ? null : (Transform ? "@t:" : "@g:") + Owner.ScriptId;
        public string Bind() => Component == null ? ScriptLibrary.Reference(Owner,Transform) : ScriptLibrary.Reference(Component);
    }

    readonly Dictionary<string,Dictionary<string,string>> labels = [];
    public Dictionary<string,string[]> Options { get; } = [];

    public InspectorProperty Picture(UiWidget widget, string projectRoot)
    {
        const string key = "asset:Texture2D";
        if (!Options.ContainsKey(key)) Options[key] = [None, .. UiPictureAsset.Names(projectRoot)];
        string label = widget.Picture == null ? None : widget.PictureName ?? "已嵌入图片";
        return new("Picture",label,key) { tooltip="选择 Assets 下的 PNG、JPEG 或 BMP，图片副本随场景保存。最大 4 MiB，宽高各不超过 4096 像素。" };
    }
    public static bool Native(string type) => type is "Transform" or "GameObject" or "Camera" or "Rigidbody"
        or "Collider" or "BoxCollider" or "SphereCollider" or "Text" or "TMP_Text" or "TextMeshProUGUI" or "Animator"
        or "FrameworkVideoPlayer" or "RectTransform" or "Canvas" or "Button" || UiWidgets.Known(type);
    static bool Matches(Component component,string type) => component switch
    {
        RigidBodyComponent => type=="Rigidbody",
        AnimatorComponent => type=="Animator",
        CanvasComponent => type=="Canvas",
        UiControllerComponent ui => ui.Kind.ToString()==type,
        HudComponent { Widget:{} widget } => widget.Kind.ToString()==type,
        HudComponent { Kind:HudKind.Button } => type=="Button",
        ColliderComponent collider => type=="Collider" ||
            (collider.Shape==CollisionShape.Sphere ? type=="SphereCollider" : type=="BoxCollider"),
        HudComponent { Kind:HudKind.Label } => type is "Text" or "TMP_Text" or "TextMeshProUGUI",
        VideoPlayerComponent => type=="FrameworkVideoPlayer",
        ScriptComponent script => script.ClassName.Split('.').Last()==type,
        _ => false
    };

    IEnumerable<Pick> Targets(string type)
    {
        for (int i=0; i<scene.Objects.Count; i++)
        {
            var owner=scene.Objects[i];
            var name=owner.Name.Replace('\t',' ').Replace('\n',' ').Replace('\r',' ');
            if (type is "GameObject" or "Transform" || type=="Camera" && UiLayout.HasCamera(owner) ||
                type=="RectTransform" && owner.Get<RectTransformComponent>() != null)
                yield return new($"{name}   #{i+1}",owner,null,type is "Transform" or "RectTransform");
            else for (int j=0;j<owner.Components.Count;j++)
                if (Matches(owner.Components[j],type))
                    yield return new($"{name}   #{i+1}.{j+1}",owner,owner.Components[j],false);
        }
    }

    public InspectorProperty Describe(string field,string type,string? raw)
    {
        var key="ref:"+type;
        if (!labels.TryGetValue(key,out var table))
        {
            labels[key]=table=new();
            var menu=new List<string>{None};
            foreach (var pick in Targets(type))
            {
                menu.Add(pick.Label);
                if (pick.Existing is {} id) table.TryAdd(id,pick.Label);
            }
            Options[key]=menu.ToArray();
        }
        var label=raw is null or "" or "null" ? None+" ("+type+")" : table.GetValueOrDefault(raw,"引用丢失 ("+type+")");
        return new(field,label,key);
    }

    public string Bind(string type,string value)
    {
        if (value==None) return "null";
        return Targets(type).FirstOrDefault(p=>p.Label==value)?.Bind()
            ?? throw new InvalidDataException("对象已移除或组件类型不匹配，请重新选择。");
    }
}
