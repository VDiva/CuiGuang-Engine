using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

// One option table per requested reference type and per scene revision. A list per
// field would result in quadratic messages for crowd scenes with many scripts.
internal sealed class ReferenceChoices(Scene scene, PlayInspector? play = null)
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
    // Edit-mode choices last for one reply. Play mode retains its runtime index.
    internal sealed class AssetFiles(string root,bool editing = true)
    {
        readonly Lazy<Runtime.AssetIndex> index = new(() => new(root));
        readonly Lazy<IReadOnlyDictionary<string,string>?> guids = new(() => SceneGuidIndex.RuntimePaths(root));
        readonly Dictionary<(string Kind,string Value),string> addresses = [];
        readonly Dictionary<string,string[]> choices = [];
        string[]? files;

        string[] Files()
        {
            if (root.Length == 0) return [];
            try
            {
                string assets = Path.Combine(root,"Assets");
                if (Directory.Exists(assets) && Runtime.RuntimeAssets.LocalRoot(assets))
                    return SceneAssetField.PickerFiles(assets).Select(path=>Path.GetRelativePath(root,path).Replace('\\','/'))
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return [];
        }

        public string[] Choices(SceneAssetField field)
        {
            if (!choices.TryGetValue(field.Kind,out var options))
                choices[field.Kind] = options = [None, .. (files ??= Files()).Where(field.Accepts)];
            return options;
        }

        public string Label(SceneAssetField field, string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return None;
            var address = (field.Kind,raw);
            if (!addresses.TryGetValue(address,out var path))
                addresses[address] = path = Resolve(field,raw);
            return path;
        }

        string Resolve(SceneAssetField field,string raw)
        {
            // Only a unique, visible GUID of the requested type outranks every
            // alias. In particular, a missing GUID may still be a valid filename.
            if (editing && !index.IsValueCreated && field.Kind is "Skeleton2D" or "Stage2D" &&
                Guid.TryParse(raw,out var guid) && guids.Value?.GetValueOrDefault(guid.ToString("N")) is {} relative)
            {
                var options = Choices(field);
                int i = Array.BinarySearch(options,1,options.Length-1,relative,StringComparer.OrdinalIgnoreCase);
                if (i >= 0 && options[i] == relative) return relative;
            }
            return field.Resolve(raw,root,index);
        }
    }

    AssetFiles? files;

    public InspectorProperty Asset(SceneAssetField field, string? raw, string root)
    {
        string key = "asset:" + field.Kind;
        files ??= play == null ? new(root) : play.AssetFiles ??= new(root,editing:false);
        Options.TryAdd(key,files.Choices(field));
        return new(field.Name,files.Label(field,raw),key)
        {
            caption = field.Caption, assetExtensions = field.Extensions,
            tooltip = $"支持 {string.Join("、",field.Extensions)}。"
        };
    }

    (GameObject? Light, bool Solid, bool DriveSun)? sky;

    public InspectorProperty Panorama(EnvironmentComponent environment, GameObject? owner)
    {
        // Resolve scene-wide dependencies just once for all rows in this inspector update.
        var context = sky ??= (World.FindPrimaryLight(scene),
            World.FindMainCamera(scene)?.Get<CameraComponent>()?.SolidBackground == true,
            ClimateComponent.Find(scene)?.DriveSun == true);
        var map = environment.Panorama;
        string name = map == null ? "" : string.IsNullOrWhiteSpace(map.Name) ? "已嵌入全景图" : map.Name;
        return new(nameof(EnvironmentComponent.Panorama), name, "panorama")
        {
            caption = "全景贴图", primaryLight = owner != null && context.Light == owner,
            solidBackground = context.Solid, driveSun = context.DriveSun,
            tooltip = map == null ? "当前使用程序天空。可导入 2∶1 经纬全景图或六张方形贴图。" :
                $"{name} · {map.Width} × {map.Height} · {(map.Radiance ? "HDR" : "sRGB")} · 随场景保存"
        };
    }

    public InspectorProperty Picture(UiWidget widget, string projectRoot)
    {
        const string key = "asset:Texture2D";
        if (!Options.ContainsKey(key)) Options[key] = [None, .. UiPictureAsset.Names(projectRoot)];
        string label = widget.Picture == null ? None : widget.PictureName ?? "已嵌入图片";
        return new("Picture",label,key) { assetExtensions=[".png",".jpg",".jpeg",".bmp"],
            tooltip="选择 Assets 下的 PNG、JPEG 或 BMP，图片副本随场景保存。最大 4 MiB，宽高各不超过 4096 像素。" };
    }
    public static bool Native(string type) => type is "Transform" or "GameObject" ||
        ComponentRegistry.TryResolveType(type, out var component) && component?.Name == type;
    static bool Matches(Component component,string type) => component is ScriptComponent script
        ? script.ClassName.Split('.').Last()==type : component.GetType().Name == type;

    IEnumerable<Pick> Targets(string type)
    {
        for (int i=0; i<scene.Objects.Count; i++)
        {
            var owner=scene.Objects[i];
            // Dragging from the outliner uses its original ID, even after
            // another object has been destroyed or moved in the runtime list.
            int id = play?.Id(owner) ?? i;
            if (id < 0) continue;
            var name=owner.Name.Replace('\t',' ').Replace('\n',' ').Replace('\r',' ');
            if (type is "GameObject" or "Transform" || type == "Camera" && UiLayout.HasCamera(owner))
                yield return new($"{name}   #{id+1}",owner,null,type == "Transform");
            else for (int j=0;j<owner.Components.Count;j++)
                if (Matches(owner.Components[j],type))
                    yield return new($"{name}   #{id+1}.{j+1}",owner,owner.Components[j],false);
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
