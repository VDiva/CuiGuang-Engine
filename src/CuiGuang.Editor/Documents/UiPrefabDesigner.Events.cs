using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using Microsoft.CodeAnalysis;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class UiPrefabDesigner
{
    sealed record Method(string Name, int Mode, string Caption);
    sealed record Target(GameObject Node, ScriptComponent? Script, string Label)
    {
        public string? CurrentId => Script == null ? Node.ScriptId == null ? null : "@g:" + Node.ScriptId :
            Script.ScriptId == null ? null : "@c:" + Script.ScriptId;
        public string Reference() => Script == null ? ScriptLibrary.Reference(Node) : ScriptLibrary.Reference(Script);
    }
    readonly Dictionary<string,List<(string Name,int Kind)>> signatures = [];
    ComponentCatalog? catalog;

    // Keep the runtime wire format of UiCall. 0 passes the dynamic value; 1 is
    // parameterless; 3..6 are int, float, string and bool constants respectively.
    void ReadSignatures(string name, INamedTypeSymbol type)
    {
        var methods = signatures[name] = [];
        for (var at = type; at != null && at.ToDisplayString() != "CuiGuang.Behaviour"; at = at.BaseType)
        {
            foreach (var method in at.GetMembers().OfType<IMethodSymbol>())
            {
                if (!method.ReturnsVoid || method.IsStatic || method.IsGenericMethod || method.Parameters.Length > 1 ||
                    method.DeclaredAccessibility != Microsoft.CodeAnalysis.Accessibility.Public || method.MethodKind != MethodKind.Ordinary) continue;
                int kind = method.Parameters.Length == 0 ? 1 : method.Parameters[0].RefKind != RefKind.None ? -1 :
                    method.Parameters[0].Type.SpecialType switch
                    {
                        SpecialType.System_Int32=>3, SpecialType.System_Single=>4, SpecialType.System_String=>5,
                        SpecialType.System_Boolean=>6, _=>-1
                    };
                if (kind > 0) methods.Add((method.Name,kind));
            }
        }
    }

    void ReadScripts()
    {
        if (project == null) return;
        catalog ??= new ComponentCatalog { InspectBehaviour = ReadSignatures };
        var files = project.Items.Where(a => !a.IsFolder && a.Extension == ".cs" &&
            Runtime.RuntimeAssets.IsGameScript(project.Root,a.Path));
        catalog.Refresh(files, ProjectSettings.Load(project.Root));
    }

    Method[] Methods(Target target, int input)
    {
        List<(string Name,int Kind)> source = [];
        if (target.Script == null) source = [("ToggleActive",1),("SetActive",6)];
        else if (signatures.TryGetValue(target.Script.ClassName,out var methods)) source = methods;
        else if (library()?.ScriptType(target.Script.ClassName) is {} type)
        {
            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
            {
                var pars = method.GetParameters();
                if (method.IsSpecialName || method.IsGenericMethod || method.ReturnType != typeof(void) || pars.Length > 1) continue;
                int kind = pars.Length == 0 ? 1 : pars[0].ParameterType.FullName switch
                {
                    "System.Int32"=>3, "System.Single"=>4, "System.String"=>5, "System.Boolean"=>6, _=>-1
                };
                if (kind > 0) source.Add((method.Name,kind));
            }
        }
        List<Method> result = [];
        foreach (var (name, kind) in source.Distinct())
        {
            string title = name switch { "ToggleActive"=>"切换显示", "SetActive"=>"设置显示", _=>name };
            if (input == kind && input > 1) result.Add(new(name,0,title + " (控件值)"));
            string parameter = kind switch { 3=>"整数", 4=>"小数", 5=>"文本", 6=>"开关", _=>"" };
            result.Add(new(name,kind,title + " (" + parameter + ")"));
        }
        return result.ToArray();
    }

    void Interaction(GameObject node, HudComponent[] elements)
    {
        Group("对象脚本");
        try { ReadScripts(); }
        catch (Exception e) { Hint("脚本索引不可用 · " + e.GetBaseException().Message); }
        foreach (var script in node.Components.OfType<ScriptComponent>()) Hint(script.ClassName);
        if (catalog?.Menu is { Length: >0 } items)
            properties.Children.Add(Choice(["＋ 挂载脚本",..items.Select(m => m.className)],0,i =>
            {
                if (i <= 0) return;
                Edit(() =>
                {
                    var m = items[i-1];
                    var script = catalog.FromFile(m.path,m.className);
                    node.Components.AddRange(catalog.Plan(node,script));
                });
            }));
        var targets = new List<Target>();
        foreach (var obj in Tree.Objects)
        {
            string label = obj.Name;
            for (var p = obj.Parent; p != null && p != Root; p = p.Parent) label = p.Name + "/" + label;
            targets.Add(new(obj,null,label));
            foreach (var script in obj.Components.OfType<ScriptComponent>())
                targets.Add(new(obj,script,label+" · "+script.ClassName));
        }
        if (!elements.Any(UiInput.Clickable)) Hint("请选择按钮、开关、滑动条或输入框设置事件。");
        foreach (var hud in elements.Where(UiInput.Clickable))
        {
            Group("输入");
            ValueField("允许交互", hud.Interactable, v => hud.Interactable = (bool)v);
            if (hud.Kind == HudKind.Button)
            {
                Field("点击动作", Choice(ActionNames,(int)hud.Click,i => Edit(() => hud.Click = (GameAction)i)));
                if (hud.Click.UsesTarget())
                    Field("目标名称",Entry(hud.Target,s => Edit(() => hud.Target = s.Trim())));
            }
            if (hud.Widget is not {} widget)
            {
                if (hud.Kind == HudKind.Button) properties.Children.Add(Btn("添加按钮回调","",
                    () => Edit(() => hud.Widget = new UiWidget { Kind = UiKind.Button })));
                continue;
            }
            ValueField("接受指针", widget.RaycastTarget, v => widget.RaycastTarget = (bool)v);
            int input = widget.Kind switch { UiKind.Slider=>4, UiKind.InputField=>5, UiKind.Toggle=>6, _=>1 };
            CallList(input == 1 ? "点击" : "值变化",widget.Calls,calls => widget.Calls = calls,targets,input);
            if (widget.Kind == UiKind.InputField)
                CallList("结束编辑",widget.EndEdit,calls => widget.EndEdit = calls,targets,input);
        }
    }

    void CallList(string name, UiCall[] calls, Action<UiCall[]> set, List<Target> targets, int input)
    {
        Group(name);
        for (int i = 0; i < calls.Length; i++)
        {
            int index = i;
            var call = calls[i];
            void Replace(UiCall next) => Edit(() =>
            {
                var copy = calls.ToArray();
                copy[index] = next;
                set(copy);
            });
            void Choose(Target item)
            {
                var method = Methods(item,input).FirstOrDefault();
                if (method == null) { Refresh(); Notice("目标没有可调用的公开方法。",true); return; }
                Edit(() =>
                {
                    var copy = calls.ToArray();
                    copy[index] = new(item.Reference(),method.Name,method.Mode,DefaultArgument(method.Mode));
                    set(copy);
                });
            }
            int current = targets.FindIndex(t => t.CurrentId == call.Target);
            var chooser = Choice(targets.Select(t => t.Label).ToArray(),current,n => Choose(targets[n]));
            chooser.AllowDrop = true;
            chooser.ToolTip = "选择目标或从层级拖入节点";
            chooser.Drop += (_,e) =>
            {
                if (e.Data.GetData(typeof(GameObject)) is GameObject node && targets.FirstOrDefault(t => t.Node == node) is {} target)
                { Choose(target); e.Handled = true; }
            };
            properties.Children.Add(Docked(null, Btn("移除","删除此回调",() =>
                Edit(() => set(calls.Where((_,j) => j != index).ToArray()))),chooser).Margin(0,3));
            if (current < 0) { Hint("目标缺失或来自外部对象 · " + call.Method); continue; }
            var methods = Methods(targets[current],input);
            int k = Array.FindIndex(methods, m => m.Name == call.Method && (m.Mode == call.Mode || input==1 && call.Mode==0 && m.Mode==1));
            Field("调用方法",Choice(methods.Select(m => m.Caption).ToArray(),k,n =>
            {
                var method = methods[n];
                Replace(call with { Method=method.Name, Mode=method.Mode, Argument=DefaultArgument(method.Mode) });
            }));
            if (k < 0) Hint("当前签名未匹配 · " + call.Method + "。原绑定将保留。");
            if (call.Mode == 6)
                Field("固定参数", Choice(["关","开"],call.Argument is "true" or "1" ? 1 : 0,n =>
                    Replace(call with { Argument=n == 0 ? "false" : "true" })));
            else if (call.Mode is 3 or 4 or 5)
                Field("固定参数",Entry(call.Argument,text =>
                {
                    string value = call.Mode switch
                    {
                        3 => int.Parse(text,CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                        4 => Parse(text).ToString(CultureInfo.InvariantCulture), _ => text
                    };
                    Replace(call with { Argument=value });
                }));
        }
        properties.Children.Add(Btn("+ 添加回调","默认切换本节点，可改为调用脚本方法",() =>
            Edit(() => set([..calls, new UiCall(ScriptLibrary.Reference(Current),"ToggleActive",1,"")]))));
    }

    static string DefaultArgument(int mode) => mode switch { 3 or 4 => "0", 6 => "true", _ => "" };
}
