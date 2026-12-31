using System.Security.Cryptography;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

public enum Finding { Error, Warning, Duplicate, Link }
public sealed record AuditRow(Finding Level, string Document, string Owner, string Kind, string Target,
    string Detail, int ObjectIndex = -1, string? AssetPath = null);

/// <summary>Read-only analysis of the supplied asset index. Never opens user code or runs behaviours.</summary>
public static class ProjectAudit
{
    public const string Active = "当前场景";
    public static IReadOnlyList<AuditRow> Scan(Scene current, string? scenePath, string? root,
        ProjectAsset[] assets, CancellationToken token = default)
    {
        var rows = new List<AuditRow>();
        var files = assets.Where(x=>!x.IsFolder).ToArray();
        var byId = files.ToDictionary(a=>a.Id,StringComparer.OrdinalIgnoreCase);
        var byPath = files.ToDictionary(a=>a.Path,StringComparer.OrdinalIgnoreCase);
        var resourceNames = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string Short(string path) => root == null ? path : Path.GetRelativePath(root,path);
        void Inspect(Scene scene, string doc)
        {
            var names = scene.Objects.GroupBy(o=>o.Name).ToDictionary(g=>g.Key,g=>g.Count());
            for (int index=0;index<scene.Objects.Count;index++)
            {
                token.ThrowIfCancellationRequested();
                var item = scene.Objects[index];
                var label = item.Name;
                for (var p=item.Parent; p != null && label.Length<150; p=p.Parent) label=p.Name+" / "+label;
                void Add(Finding level,string kind,string target,string detail,string? path=null) =>
                    rows.Add(new(level,doc,label,kind,target,detail,doc==Active ? index : -1,path));
                void Reference(string id,string kind,Func<ProjectAsset,bool> valid,bool embedded=true)
                {
                    if (string.IsNullOrEmpty(id)) return;
                    if (byId.TryGetValue(id,out var asset) && valid(asset))
                        Add(Finding.Link,kind,Short(asset.Path),"资源引用",asset.Path);
                    else if (root == null) Add(Finding.Warning,kind,id,"打开项目后可验证此引用");
                    else Add(embedded ? Finding.Warning : Finding.Error,kind,id,
                        embedded ? "源文件失联，场景仍保留内嵌数据" : "找不到对应的项目资源");
                }
                void Target(string? name,string kind)
                {
                    if (string.IsNullOrWhiteSpace(name)) return;
                    int count = names.GetValueOrDefault(name);
                    if (count == 0) Add(Finding.Warning,kind,name,"场景内未找到，可能由脚本或外部场景提供");
                    else if (count > 1) Add(Finding.Warning,kind,name,$"存在 {count} 个同名目标");
                    else Add(Finding.Link,kind,name,"对象引用");
                }
                Reference(item.AssetId,"模型",a=>a.IsModel);
                Reference(item.MaterialId,"材质",a=>a.Extension is ".cgmat" or ".cgmi");
                foreach (var (extension, id) in item.AssetLinks)
                    Reference(id,extension,a=>a.Extension==extension);
                Reference(item.PrefabId,"预制体",a=>a.Extension==".prefab");
                foreach (var c in item.Components)
                {
                    switch (c)
                    {
                        case ScriptComponent s:
                            Reference(s.AssetPath,"脚本",a=>a.Extension==".cs",false);
                            if (string.IsNullOrWhiteSpace(s.ClassName)) Add(Finding.Error,"脚本","—","缺少脚本类名");
                            else if (string.IsNullOrEmpty(s.AssetPath)) Add(Finding.Link,"脚本",s.ClassName,"按类名绑定，需编译验证");
                            break;
                        case AudioSourceComponent a when !string.IsNullOrWhiteSpace(a.File):
                            if (RuntimeAssets.AudioPath(root,a.File) is { } path && byPath.ContainsKey(path))
                                Add(Finding.Link,"音频",Short(path),"资源引用",path);
                            else Add(Finding.Error,"音频",a.File,"项目音频缺失、重名或路径无效，请使用完整的 Assets/ 路径");
                            break;
                        case VideoPlayerComponent v when !string.IsNullOrWhiteSpace(v.File):
                            if (RuntimeAssets.VideoPath(root,v.File) is { } video && byPath.ContainsKey(video))
                                Add(Finding.Link,"视频",Short(video),"资源引用",video);
                            else Add(Finding.Error,"视频",v.File,"项目视频缺失、重名或路径无效，请使用完整的 Assets/ 路径");
                            break;
                        case CameraFollowComponent f: Target(f.Target,"跟随"); break;
                        case NavAgentComponent n: Target(n.Target,"导航"); break;
                        case TimelineComponent t when t.Rig!=CameraRig.Keyframes: Target(t.Target,"运镜"); break;
                        case VisualLogicComponent rule when rule.Action.UsesTarget(): Target(rule.Target,"事件"); break;
                        case HudComponent h when h.Kind==HudKind.Button && h.Click.UsesTarget(): Target(h.Target,"按钮"); break;
                        case PickupComponent pickup: Target(pickup.Collector,"收集者"); break;
                    }
                }
            }
        }
        Inspect(current,Active);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (root != null && RuntimeAssets.ResourceName(Short(file.Path).Replace('\\','/')) is { } key &&
                FrameWork.AssetIndex.KindOf(file.Extension) is { } kind)
            {
                string address = kind.FullName + "/" + Path.ChangeExtension(key,null);
                if (!resourceNames.TryAdd(address,file.Path))
                    rows.Add(new(Finding.Warning,Short(file.Path),"—","Resources",key,
                        $"运行时加载地址重名，另一个文件为 {Short(resourceNames[address])}", AssetPath:file.Path));
            }
            if (StringComparer.OrdinalIgnoreCase.Equals(scenePath,file.Path)) continue;
            try
            {
                if (file.Extension is ".cgs" or ".prefab") Inspect(SceneFile.Load(file.Path),Short(file.Path));
                else if (file.Extension == ".gltf")
                {
                    foreach (var reference in RuntimeAssets.GltfReferences(file.Path))
                        rows.Add(byPath.ContainsKey(reference)
                            ? new(Finding.Link,Short(file.Path),"—","glTF",Short(reference),"图像或缓冲区",AssetPath:reference)
                            : new(Finding.Error,Short(file.Path),"—","glTF",Short(reference),"找不到项目内的图像或缓冲区",AssetPath:file.Path));
                }
                else if (file.Extension==".cgmat") _=MaterialAsset.Load(file.Path);
                else if (file.Extension == ".cgmi")
                {
                    var id = MaterialInstanceAsset.Load(file.Path).ParentId;
                    if (id == "") continue;
                    if (byId.TryGetValue(id, out var parent) && parent.Extension == ".cgmat")
                        rows.Add(new(Finding.Link, Short(file.Path), "—", "父材质", Short(parent.Path), "材质实例", AssetPath:parent.Path));
                    else rows.Add(new(Finding.Error, Short(file.Path), "—", "父材质", id, "缺少父材质", AssetPath:file.Path));
                }
                else if (file.Extension == ".cgworld") _ = WorldAsset.Load(file.Path);
                else if (file.Extension == ".cgtimeline") _ = TimelineAsset.Load(file.Path);
                else if (file.Extension == ".cgui") _ = HudAsset.Load(file.Path);
                else if (file.Extension is ".cgbp" or ".cgclip" or ".cgstate" or ".cgbt" or ".cgbb" or ".cgdialogue" or ".cgquest" or ".cgskill" or ".cgtable")
                    _ = LogicAsset.Load(file.Path);
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            { rows.Add(new(Finding.Error,Short(file.Path),"—","文件",file.Name,e.Message,AssetPath:file.Path)); }
        }
        foreach (var group in files.Where(f=>f.Size>0).GroupBy(a=>a.Size).Where(g=>g.Count()>1))
        {
            Dictionary<string,string> first = [];
            foreach (var file in group)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var stream=File.OpenRead(file.Path);
                    string hash=Convert.ToHexString(SHA256.HashData(stream));
                    if (!first.TryAdd(hash,file.Path))
                        rows.Add(new(Finding.Duplicate,Short(file.Path),"—","相同内容",Short(first[hash]),
                            $"{file.Size:N0} 字节，删除前请核实引用",AssetPath:file.Path));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { rows.Add(new(Finding.Warning,Short(file.Path),"—","读取",file.Name,e.Message)); }
            }
        }
        return rows.OrderBy(r=>r.Level).ThenBy(r=>r.Target).ToList();
    }
}
