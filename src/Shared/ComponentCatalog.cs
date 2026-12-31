using System.IO;
using CuiGuang.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.Editor;

/// <summary>Read project declarations without executing game code. Rebuild when the source set changes.</summary>
internal sealed class ComponentCatalog
{
    internal sealed record MenuItem(string title, string className, string path, int order);
    sealed record Script(string Type, string Path, string Id, bool Concrete, string[] Bases, string[] Requires,
        string[] Unique, string Menu, int Order);
    readonly Dictionary<string,Script> types = new(StringComparer.Ordinal);
    (string path,string id,long stamp,long size)[]? version;
    public MenuItem[] Menu { get; private set; } = [];

    public void Refresh(IEnumerable<ProjectAsset> assets)
    {
        var files=assets.Where(a=>a.Extension==".cs" && !a.IsFolder)
            .OrderBy(a=>a.Path,StringComparer.OrdinalIgnoreCase).ToArray();
        var current=files.Select(a=>(a.Path,a.Id,a.Modified,a.Size)).ToArray();
        if (version!=null && version.SequenceEqual(current)) return;
        Dictionary<string,Script> found = new(StringComparer.Ordinal);
        if (files.Length>0)
        {
            var compilation = GameCompiler.Analyze(files.Select(f=>f.Path));
            var byPath = files.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);
            foreach (var tree in compilation.SyntaxTrees)
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var decl in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol type || type.IsGenericType || type.ContainingType!=null) continue;
                    string key=type.ToDisplayString();
                    if (found.ContainsKey(key)) continue;
                    List<string> bases=[], dependencies=[], exclusive=[];
                    string menu="脚本/"+type.Name;
                    int order=0;
                    bool valid=false;
                    for (var at=type; at!=null && bases.Count<128; at=at.BaseType)
                    {
                        var name=at.ToDisplayString();
                        if (name is "CuiGuang.Behaviour" or "UnityEngine.MonoBehaviour") {valid=true;break;}
                        bases.Add(name);
                        foreach (var attr in at.GetAttributes())
                        {
                            switch (attr.AttributeClass?.ToDisplayString())
                            {
                                case "UnityEngine.RequireComponent":
                                    foreach (var arg in attr.ConstructorArguments)
                                        if (arg.Value is ITypeSymbol t) dependencies.Add(t.ToDisplayString());
                                    break;
                                case "UnityEngine.DisallowMultipleComponent":
                                    exclusive.Add(name);
                                    break;
                                case "UnityEngine.AddComponentMenu" when SymbolEqualityComparer.Default.Equals(type,at):
                                    if (attr.ConstructorArguments.Length>0 && attr.ConstructorArguments[0].Value is string title) menu=title;
                                    if (attr.ConstructorArguments.Length>1 && attr.ConstructorArguments[1].Value is int weight) order=weight;
                                    break;
                            }
                        }
                    }
                    if (!valid) continue;
                    var source=type.DeclaringSyntaxReferences.Select(r=>byPath[r.SyntaxTree.FilePath])
                        .FirstOrDefault(f=>Path.GetFileNameWithoutExtension(f.Path)==type.Name) ?? byPath[tree.FilePath];
                    bool concrete=!type.IsAbstract && type.InstanceConstructors.Any(c=>c.Parameters.Length==0 && c.DeclaredAccessibility==Microsoft.CodeAnalysis.Accessibility.Public);
                    found.Add(key,new(key,source.Path,source.Id,concrete,bases.ToArray(),dependencies.Distinct().ToArray(),exclusive.ToArray(),menu,order));
                }
            }
        }
        types.Clear();
        foreach (var item in found) types.Add(item.Key,item.Value);
        version=current;
        Menu=found.Values.Where(t=>t.Concrete && !string.IsNullOrWhiteSpace(t.Menu) && !t.Menu.StartsWith('/'))
            .Select(t=>new MenuItem(t.Menu,t.Type,t.Path,t.Order))
            .OrderBy(t=>t.order).ThenBy(t=>t.title,StringComparer.Ordinal).ThenBy(t=>t.className,StringComparer.Ordinal).ToArray();
    }

    Script? Resolve(string name)
    {
        if (types.TryGetValue(name,out var exact)) return exact;
        var list=types.Values.Where(t=>t.Type.EndsWith("."+name,StringComparison.Ordinal)).Take(2).ToArray();
        return list.Length==1 ? list[0] : null;
    }

    public ScriptComponent FromFile(string path,string? selected)
    {
        var choices=types.Values.Where(t=>t.Concrete && t.Path.Equals(path,StringComparison.OrdinalIgnoreCase)).ToArray();
        var item = string.IsNullOrEmpty(selected) ?
            choices.FirstOrDefault(t=>t.Type.Split('.').Last()==Path.GetFileNameWithoutExtension(path)) ??
                (choices.Length==1 ? choices[0] : null)
            : choices.FirstOrDefault(t=>t.Type==selected);
        if (item==null) throw new InvalidOperationException(choices.Length>1 ?
            "文件里有多个组件，请在「添加组件」中按类名选择。" : "脚本中没有可挂载的 MonoBehaviour 或 Behaviour。");
        return new ScriptComponent { ClassName=item.Type,AssetPath=item.Id };
    }

    bool Matches(Component c,string type) => c switch
    {
        ScriptComponent s => Resolve(s.ClassName)?.Bases.Contains(type)==true,
        RigidBodyComponent => type=="UnityEngine.Rigidbody",
        AnimatorComponent => type=="UnityEngine.Animator",
        RectTransformComponent => type=="UnityEngine.RectTransform",
        CanvasComponent => type=="UnityEngine.Canvas",
        UiControllerComponent ui => UiWidgets.FullName(ui.Kind.ToString())==type,
        HudComponent { Widget:{} widget } => UiWidgets.FullName(widget.Kind.ToString())==type,
        HudComponent {Kind:HudKind.Button} => type=="UnityEngine.UI.Button",
        ColliderComponent col => type=="UnityEngine.Collider" || type==(col.Shape==CollisionShape.Sphere?"UnityEngine.SphereCollider":"UnityEngine.BoxCollider"),
        VideoPlayerComponent => type=="FrameWork.Video.FrameworkVideoPlayer",
        HudComponent {Kind:HudKind.Label} => type is "UnityEngine.UI.Text" or "TMPro.TMP_Text" or "TMPro.TextMeshProUGUI",
        _ => false
    };

    // First plan the whole change. Undo and cancellation must never leave a half-added dependency tree.
    public Component[] Plan(GameObject owner, ScriptComponent requested)
    {
        List<Component> added = [];
        List<Script> stack = [];
        bool Satisfies(string required) => required=="UnityEngine.Transform" ||
            (required=="UnityEngine.Camera" && UiLayout.HasCamera(owner)) ||
            owner.Components.Concat(added).Any(c=>Matches(c,required)) ||
            stack.Any(s=>s.Bases.Contains(required));
        void Visit(Script item,ScriptComponent script)
        {
            if (!item.Concrete || stack.Count>=128) throw new InvalidOperationException("组件不可实例化或依赖过深   "+item.Type);
            if (item.Unique.Any(Satisfies)) throw new InvalidOperationException("此对象已经挂载同类或派生组件   "+item.Type);
            stack.Add(item);
            foreach (var required in item.Requires)
            {
                if (Satisfies(required)) continue;
                if (Resolve(required) is {} other)
                {
                    Visit(other,new ScriptComponent { ClassName=other.Type,AssetPath=other.Id });
                    continue;
                }
                string shortType = required[(required.LastIndexOf('.')+1)..];
                if (UiWidgets.FullName(shortType)==required && UiWidgets.Create(shortType) is {} widget)
                {
                    if (UiWidgets.NeedsRect(shortType) && !Satisfies("UnityEngine.RectTransform")) added.Add(new RectTransformComponent());
                    if (shortType=="GraphicRaycaster" && !Satisfies("UnityEngine.Canvas")) added.Add(new CanvasComponent());
                    if (shortType=="StandaloneInputModule" && !Satisfies("UnityEngine.EventSystems.EventSystem"))
                        added.Add(new UiControllerComponent {Kind=UiControllerKind.EventSystem});
                    added.Add(widget);
                    continue;
                }
                if (required == "UnityEngine.Canvas" && !Satisfies("UnityEngine.RectTransform"))
                    added.Add(new RectTransformComponent());
                Component native=required switch
                {
                    "UnityEngine.RectTransform"=>new RectTransformComponent(),
                    "UnityEngine.Canvas"=>new CanvasComponent(),
                    "UnityEngine.UI.Button"=>new HudComponent {Kind=HudKind.Button,Text="Button"},
                    "UnityEngine.Rigidbody"=>new RigidBodyComponent(),
                    "UnityEngine.Animator"=>new AnimatorComponent(),
                    "UnityEngine.BoxCollider"=>new ColliderComponent(),
                    "UnityEngine.SphereCollider"=>new ColliderComponent{Shape=CollisionShape.Sphere},
                    "UnityEngine.UI.Text" or "TMPro.TMP_Text" or "TMPro.TextMeshProUGUI"=>new HudComponent{Kind=HudKind.Label},
                    "FrameWork.Video.FrameworkVideoPlayer"=>new VideoPlayerComponent(),
                    _=>throw new InvalidOperationException($"{item.Type} 需要组件 {required}，请先添加兼容组件。")
                };
                added.Add(native);
            }
            stack.RemoveAt(stack.Count-1);
            added.Add(script);
        }
        var type=Resolve(requested.ClassName) ?? throw new InvalidOperationException("找不到组件声明   "+requested.ClassName);
        Visit(type,requested);
        return added.ToArray();
    }

    public void CheckRemoval(GameObject owner,Component remove)
    {
        if (remove is RectTransformComponent && owner.Components.Any(c=>c is CanvasComponent or HudComponent {Kind:HudKind.Button or HudKind.Label} or HudComponent {Widget:not null}
            || c is UiControllerComponent u && UiWidgets.NeedsRect(u.Kind.ToString())))
            throw new InvalidOperationException("请先移除依赖 RectTransform 的 UI 组件。");
        if (remove is CanvasComponent && owner.Components.Any(c => c is UiControllerComponent { Kind:UiControllerKind.GraphicRaycaster }))
            throw new InvalidOperationException("请先移除依赖画布的 Graphic Raycaster。");
        if (remove is UiControllerComponent { Kind:UiControllerKind.EventSystem } &&
            owner.Components.Any(c => c is UiControllerComponent { Kind:UiControllerKind.StandaloneInputModule }))
            throw new InvalidOperationException("请先移除依赖事件系统的 Standalone Input Module。");
        foreach (var script in owner.Components.OfType<ScriptComponent>())
        {
            if (script==remove || Resolve(script.ClassName) is not {} type) continue;
            foreach (string required in type.Requires)
                if (Matches(remove,required) && !owner.Components.Any(c=>c!=remove && Matches(c,required)))
                    throw new InvalidOperationException($"请先移除依赖 {required} 的 {type.Type}。");
        }
    }
}
