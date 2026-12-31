using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.StudioBridge;

internal sealed class AssetTemplates
{
    internal sealed record Config(string title, string file, string type, int order, Dictionary<string,object> fields);

    static bool IsAssetMenuAttribute(INamedTypeSymbol? attr) =>
        attr?.ToDisplayString() == "CuiGuang.AssetMenuAttribute";

    static bool IsDataAssetType(INamedTypeSymbol type)
    {
        for (var parent = type.BaseType; parent != null; parent = parent.BaseType)
            if (parent.ToDisplayString() == "CuiGuang.DataAsset") return true;
        return false;
    }

    // Analyze the same source set as Play without loading the project assembly.
    public static Config[] Configs(string root)
    {
        if(string.IsNullOrEmpty(root)) throw new InvalidOperationException("请先打开项目。");
        string[] files=Runtime.RuntimeAssets.GameScripts(root);
        var compilation=GameCompiler.Analyze(files,GameCompiler.ScriptOptions.From(ProjectSettings.Load(root)));
        var choices=new Dictionary<string,Config>();
        foreach(var tree in compilation.SyntaxTrees)
        {
            var model=compilation.GetSemanticModel(tree);
            foreach(var decl in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if(model.GetDeclaredSymbol(decl) is not INamedTypeSymbol type || type.IsAbstract || type.IsGenericType ||
                    type.ContainingType!=null || !type.InstanceConstructors.Any(c=>c.Parameters.Length==0)) continue;
                var menu=type.GetAttributes().FirstOrDefault(a=>IsAssetMenuAttribute(a.AttributeClass));
                if(menu==null || !IsDataAssetType(type)) continue;
                object? Option(string name, string alt, int positional)
                {
                    foreach (var kv in menu.NamedArguments)
                        if (kv.Key == name || kv.Key == alt) return kv.Value.Value;
                    return positional < menu.ConstructorArguments.Length ? menu.ConstructorArguments[positional].Value : null;
                }
                string label=Option("menuName", "MenuName", 0) as string ?? "";
                string stem=Option("fileName", "FileName", 1) as string ?? "";
                if(stem.EndsWith(".asset",StringComparison.OrdinalIgnoreCase)) stem=stem[..^6];
                if(string.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars())>=0) stem=type.Name;
                var name=type.ToDisplayString();
                var literals=new Dictionary<string,object>();
                foreach(var field in type.GetMembers().OfType<IFieldSymbol>())
                {
                    if(field.IsStatic || field.IsConst || field.IsReadOnly ||
                        field.GetAttributes().Any(a=>a.AttributeClass?.ToDisplayString()=="System.NonSerializedAttribute") ||
                        field.DeclaredAccessibility!=Microsoft.CodeAnalysis.Accessibility.Public &&
                        !field.GetAttributes().Any(a=>a.AttributeClass?.Name is "Serialize" or "SerializeAttribute")) continue;
                    if(field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax {Initializer.Value:{} expr} ||
                       expr is not (LiteralExpressionSyntax or PrefixUnaryExpressionSyntax {Operand:LiteralExpressionSyntax})) continue;
                    var value=compilation.GetSemanticModel(expr.SyntaxTree).GetConstantValue(expr);
                    if(value.HasValue && value.Value is string or int or bool or float or double &&
                       (value.Value is not float f || float.IsFinite(f)) && (value.Value is not double d || double.IsFinite(d)))
                        literals[field.Name]=value.Value;
                }
                choices[name]=new(string.IsNullOrWhiteSpace(label)?type.Name:label,stem,name,Option("order", "Order", 2) as int? ?? 0,literals);
            }
        }
        return choices.Values.OrderBy(x=>x.order).ThenBy(x=>x.title,StringComparer.Ordinal).ThenBy(x=>x.type,StringComparer.Ordinal).ToArray();
    }

    public static string Configuration(string root,string requested)
    {
        var selected=Configs(root).SingleOrDefault(c=>c.type==requested) ??
            throw new InvalidOperationException("找不到该配置类型，请重新选择脚本配置。");
        return JsonSerializer.Serialize(new {selected.type,selected.fields},new JsonSerializerOptions { WriteIndented=true });
    }

    readonly List<(string Name,GameObject Owner,Component? Component)> bindings=[];

    public string UIBindings(Scene scene,GameObject target,string className)
    {
        var code=new StringBuilder("using CuiGuang;\nusing CuiGuang.Core;\n\npublic sealed class ").Append(className).AppendLine(" : Behaviour").AppendLine("{");
        var names=new HashSet<string>{className};
        foreach(var node in scene.DescendantsOf(target).Prepend(target))
        {
            foreach(var component in node.Components)
            {
                (string? type, string? suffix)=component switch
                {
                    RectTransformComponent=>("CuiGuang.Core.RectTransformComponent","RectTransform"),
                    CanvasComponent=>("CuiGuang.Core.CanvasComponent","Canvas"),
                    UiControllerComponent controller=>("CuiGuang.Core.UiControllerComponent",controller.Kind.ToString()),
                    HudComponent { Widget:{} widget }=>("CuiGuang.Core.HudComponent",widget.Kind.ToString()),
                    HudComponent { Kind:HudKind.Button }=>("CuiGuang.Core.HudComponent","Button"),
                    HudComponent { Kind:HudKind.Label }=>("CuiGuang.Core.HudComponent","Text"),
                    _=>((string?)null,(string?)null)
                };
                if(type==null || suffix==null) continue;
                string safe=new(node.Name.Take(56).Select(c=>char.IsLetterOrDigit(c)?c:'_').ToArray());
                string stem="ui_"+safe+"_"+suffix, name=stem;
                for(int n=2;!names.Add(name);n++) name=stem+"_"+n;
                code.Append("    public global::").Append(type).Append(' ').Append(name).AppendLine(";");
                bindings.Add((name,node,component));
            }
        }
        if(bindings.Count==0) throw new InvalidOperationException("所选对象和子节点没有可绑定的 UI 组件。");
        return code.AppendLine("}").ToString();
    }

    // Allocate reference IDs only after writing the new file and taking an undo snapshot.
    public void Bind(ScriptComponent script)
    {
        foreach(var item in bindings)
            script.Fields[item.Name]=item.Component==null ? ScriptLibrary.Reference(item.Owner,true) : ScriptLibrary.Reference(item.Component);
    }
}
