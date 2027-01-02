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
        Runtime.AssetIndex.ByteAliases? byteAliases;
        readonly Lazy<SceneGuidIndex.RuntimeLookup?> guids = new(() => SceneGuidIndex.RuntimeEntries(root));
        HashSet<Guid>? guidFileNames;
        readonly Dictionary<(string Kind,string Value),string> addresses = [];
        readonly Dictionary<string,string[]> choices = [];
        Dictionary<string,string?>? audioNames, videoNames;
        string[]? files;
        string[]? otherBytes;

        // Plain media names use their own resolver. A GUID-shaped stem also
        // participates in the byte lookup, even after the supplement overflows.
        static Guid? GuidFileName(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path.AsSpan());
            return name.Length == 32 && Guid.TryParseExact(name,"N",out var id) ? id : null;
        }

        Runtime.AssetIndex.ByteAliases Aliases => byteAliases ??= new(root,index,
            otherBytes == null ? files?.Where(path => SceneAssetField.AliasTarget(path) ||
                GuidFileName(path) != null).ToArray() : files,otherBytes);

        string[] Files()
        {
            if (root.Length == 0) return [];
            try
            {
                string assets = Path.Combine(root,"Assets");
                if (Directory.Exists(assets) && Runtime.RuntimeAssets.LocalRoot(assets))
                    return SceneAssetField.PickerPaths(root,editing,out otherBytes);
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

        Dictionary<string,string?> MediaNames(SceneAssetField field)
        {
            ref var names = ref (field.Kind == "AudioClip" ? ref audioNames : ref videoNames);
            if (names != null) return names;
            var options = Choices(field);
            names = new(options.Length-1,StringComparer.OrdinalIgnoreCase);
            for (int i=1;i<options.Length;i++) // skip None
            {
                string key = Path.GetFileName(options[i]);
                if (!names.TryAdd(key,options[i])) names[key] = null;
            }
            return names;
        }

        bool HasGuidFileName(Guid id)
        {
            if (guidFileNames == null)
            {
                guidFileNames = [];
                // A bare normalized ID can only match a selectable file after
                // stripping its final extension. The runtime still ranks all
                // byte assets if there is a possible match.
                foreach (string file in files ??= Files())
                    if (GuidFileName(file) is {} candidate) guidFileNames.Add(candidate);
            }
            return guidFileNames.Contains(id);
        }

        string Resolve(SceneAssetField field,string raw)
        {
            // Never retain a name lookup beyond this edit-mode reply. Legacy
            // short names can become ambiguous as soon as a file is imported.
            if (editing && field.Kind is "AudioClip" or "VideoClip" &&
                !raw.AsSpan().ContainsAny('/','\\') && field.Accepts(raw))
                return field.Resolve(raw,root,index,MediaNames(field));
            if (editing && !index.IsValueCreated && field.Kind is "Texture" or "Panorama" or "Skeleton2D" or "Stage2D" &&
                !raw.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith(@"Assets\",StringComparison.OrdinalIgnoreCase) && !Guid.TryParse(raw,out _))
            {
                return field.Resolve(raw,root,Aliases.For(raw));
            }
            // Mounted archives and inconclusive disk scans still use the
            // full runtime index. A duplicate affects only the requested ID.
            if (editing && !index.IsValueCreated && field.Kind is
                    "Skeleton2D" or "Stage2D" or "Texture" or "Panorama" or "AudioClip" or "VideoClip" &&
                Guid.TryParse(raw,out var guid) && guids.Value is {} lookup)
            {
                string id = guid.ToString("N");
                string? relative;
                if (lookup.Conflicts?.TryGetValue(id,out var conflict) == true)
                {
                    if (conflict.NeedsFallback) return field.Resolve(raw,root,index);
                    if (conflict.Ambiguous) return SceneAssetField.Missing;
                    relative = conflict.BytePath;
                    if (relative != null && !field.Accepts(relative)) return SceneAssetField.Missing;
                }
                else relative = lookup.Unique.GetValueOrDefault(id);
                // Non-byte IDs cannot win a byte[] lookup. A matching file
                // name may still exist, just as it can for an absent ID.
                if (relative == null ||
                    Runtime.AssetIndex.KindOf(Path.GetExtension(relative)) != typeof(byte[]))
                {
                    if (!HasGuidFileName(guid)) return SceneAssetField.Missing;
                    return field.Resolve(raw,root,Aliases.For(id));
                }
                // A visible byte asset wins even when this particular field
                // rejects its extension. Never fall through to a lower alias.
                var available = files ??= Files();
                int i = Array.BinarySearch(available,relative,StringComparer.OrdinalIgnoreCase);
                if (i >= 0 && available[i] == relative)
                    return field.Accepts(relative) ? relative : SceneAssetField.Missing;
                if (!field.Accepts(relative) && !HasGuidFileName(guid)) return SceneAssetField.Missing;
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
