using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Microsoft.CodeAnalysis;
using Component = CuiGuang.Core.Component;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.StudioBridge;

internal sealed record InspectorRange(double min, double max)
{
    public object ReadValue(string text, Type fieldType)
    {
        if (fieldType == typeof(int))
        {
            if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                throw new InvalidDataException("请输入有效整数。");
            return (int)Math.Clamp(n, (long)min, (long)max);
        }
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value))
            throw new InvalidDataException("请输入有限数值。");
        return Math.Clamp(value, (float)min, (float)max);
    }
}

internal sealed record InspectorProperty(string name, string value, string type, string[]? options = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? showIf { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? showValue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? caption { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? optionLabels { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? assetExtensions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? header { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? tooltip { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public InspectorRange? range { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? primaryLight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? solidBackground { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? driveSun { get; init; }
}

// Project scripts are inspected from syntax only. Never load or run user code
// to populate the inspector. Built-in defaults come from the engine itself.
internal sealed partial class ScriptProperties
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static readonly JsonSerializerOptions VectorJson = new() { IncludeFields = true, PropertyNameCaseInsensitive = true };
    readonly Dictionary<string,string> paths = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string file, string className),(DateTime date,long length,Field[] fields)> cache = [];
    bool indexed;
    CSharpParseOptions parseOptions = CSharpParseOptions.Default;

    public void SetParseOptions(CSharpParseOptions options)
    {
        if (options.Equals(parseOptions)) return;
        parseOptions = options;
        cache.Clear();
    }

    public void Reset()
    {
        paths.Clear();
        cache.Clear();
        indexed = false;
    }

    public void Remember(ProjectAsset file)
    {
        if (file.Id != "") paths[file.Id] = file.Path;
    }

    sealed record Field(string Name, Type Type, object? Initial, string[] Aliases, Dictionary<string,int>? Enum,
        string? Target, string? Header, string? Tooltip, InspectorRange? Range, Shape? Shape=null, string? Caption=null);
    Field[] Fields(ScriptComponent script, string root, Func<string,ProjectAsset> asset)
    {
        if (script.ClassName.Length == 0) return [];
        var builtin = ScriptLibrary.BuiltinType(script.ClassName);
        // Old projects may supply their own short-name script. Only the fully
        // qualified engine name can bypass looking for that source.
        if (root.Length == 0 || builtin?.FullName == script.ClassName) return BuiltinFields(builtin);
        try
        {
            if (!indexed)
            {
                foreach (string file in Runtime.RuntimeAssets.GameScripts(root))
                {
                    var source = asset(file);
                    Remember(source);
                    paths.TryAdd("class:" + Path.GetFileNameWithoutExtension(file),file);
                }
                indexed = true;
            }
            var name = script.ClassName.Split('.').Last();
            if (!paths.TryGetValue(script.AssetPath,out var path) &&
                !paths.TryGetValue("class:" + name,out path)) return BuiltinFields(builtin);
            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists || fileInfo.Length > 4*1024*1024 ||
                fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
            var key = (path,name);
            if (cache.TryGetValue(key,out var previous) && previous.date == fileInfo.LastWriteTimeUtc &&
                previous.length == fileInfo.Length) return previous.fields;
            var fields = Read(File.ReadAllText(path), name).ToArray();
            cache[key] = (fileInfo.LastWriteTimeUtc,fileInfo.Length,fields);
            return fields;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing source must not prevent a scene from opening.
            return [];
        }
    }

    static string AttributeName(AttributeSyntax attribute)
    {
        string name = attribute.Name.ToString().Split('.').Last();
        return name.EndsWith("Attribute",StringComparison.Ordinal) ? name[..^9] : name;
    }

    static string? AttributeText(AttributeSyntax[] attributes,string name)
    {
        var attr = attributes.FirstOrDefault(a => AttributeName(a) == name);
        if (attr?.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax value &&
            value.IsKind(SyntaxKind.StringLiteralExpression) && !string.IsNullOrWhiteSpace(value.Token.ValueText))
            return value.Token.ValueText.Trim();
        return null;
    }

    // Keep only literal numeric bounds. Do not evaluate user expressions in the inspector.
    static double? Bound(ExpressionSyntax expression)
    {
        double sign = 1;
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax p: expression = p.Expression; continue;
                case PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.UnaryMinusExpression):
                    sign = -sign; expression = p.Operand; continue;
                case PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.UnaryPlusExpression):
                    expression = p.Operand; continue;
                case LiteralExpressionSyntax n when n.IsKind(SyntaxKind.NumericLiteralExpression) && !n.ContainsDiagnostics:
                    if (double.TryParse(Convert.ToString(n.Token.Value,Invariant),NumberStyles.Float,Invariant,out var value)
                        && double.IsFinite(value) && float.IsFinite((float)value)) return sign * value;
                    return null;
                default: return null;
            }
        }
    }

    static InspectorRange? RangeOf(AttributeSyntax[] attributes,Type type)
    {
        if (type != typeof(int) && type != typeof(float)) return null;
        var attr = attributes.FirstOrDefault(a => AttributeName(a) == "Range");
        if (attr?.ArgumentList is not { Arguments.Count: 2 } list) return null;
        var first = list.Arguments[0];
        var second = list.Arguments[1];
        if (first.NameColon?.Name.Identifier.ValueText == "max") (first,second) = (second,first);
        if (Bound(first.Expression) is not double min || Bound(second.Expression) is not double max) return null;
        if (type == typeof(int))
        {
            min = Math.Max(int.MinValue,Math.Ceiling(min));
            max = Math.Min(int.MaxValue,Math.Floor(max));
        }
        return min <= max ? new(min,max) : null;
    }

    static object? Literal(ExpressionSyntax? expression) => expression switch
    {
        LiteralExpressionSyntax literal => literal.Token.Value,
        PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.UnaryMinusExpression)
            && p.Operand is LiteralExpressionSyntax n => "-" + Convert.ToString(n.Token.Value,Invariant),
        PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.UnaryPlusExpression)
            && p.Operand is LiteralExpressionSyntax n => n.Token.Value,
        _ => null
    };

    static Dictionary<string,int>? ReadEnum(CompilationUnitSyntax tree, string name)
    {
        var declaration = tree.DescendantNodes().OfType<EnumDeclarationSyntax>().FirstOrDefault(e=>e.Identifier.ValueText==name);
        if (declaration == null) return null;
        var values = new Dictionary<string,int>();
        int next = 0;
        foreach (var member in declaration.Members)
        {
            if (member.EqualsValue is { Value:var expr } &&
                !int.TryParse(Convert.ToString(Literal(expr),Invariant), NumberStyles.Integer,Invariant,out next)) return null;
            values[member.Identifier.ValueText]=next++;
        }
        return values.Count == 0 ? null : values;
    }

    static Vector3? VectorDefault(ExpressionSyntax? expression)
    {
        if (expression is MemberAccessExpressionSyntax member)
            return member.Name.ToString() switch
            {
                "one" or "One" => Vector3.One, "zero" or "Zero" => Vector3.Zero,
                "right" or "UnitX" => Vector3.UnitX, "up" or "UnitY" => Vector3.UnitY,
                "forward" or "UnitZ" => Vector3.UnitZ, _ => null
            };
        if (expression is not BaseObjectCreationExpressionSyntax { ArgumentList: {} list, Initializer:null }) return null;
        var args = list.Arguments;
        if (args.Count == 0) return Vector3.Zero;
        if (args.Count is not (1 or 3)) return null;
        Span<float> n = stackalloc float[3];
        for (int i=0; i<args.Count; i++)
            if (!float.TryParse(Convert.ToString(Literal(args[i].Expression),Invariant),NumberStyles.Float,Invariant,out n[i])
                || !float.IsFinite(n[i])) return null;
        return args.Count == 1 ? new Vector3(n[0]) : new Vector3(n[0],n[1],n[2]);
    }

    static object? Initial(Type type,ExpressionSyntax? expression,Dictionary<string,int>? choices)
    {
        if (expression == null || expression.IsKind(SyntaxKind.DefaultLiteralExpression) || expression is DefaultExpressionSyntax)
            return type == typeof(string) ? "" : type == typeof(float) ? 0f : type == typeof(bool) ? false :
                type == typeof(Vector3) ? Vector3.Zero : 0;
        if (type == typeof(Vector3)) return VectorDefault(expression);
        if (choices != null && choices.TryGetValue(expression.ToString().Split('.').Last(),out int v)) return v;
        if (Literal(expression) is not {} raw) return null;
        try { return Convert.ChangeType(raw,type,Invariant); }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
    }

    IEnumerable<Field> Read(string source,string className)
    {
        var tree = CSharpSyntaxTree.ParseText(source,parseOptions).GetCompilationUnitRoot();
        foreach (var cls in tree.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c=>c.Identifier.ValueText==className))
        foreach (var field in cls.Members.OfType<FieldDeclarationSyntax>())
        {
            var mods=field.Modifiers;
            var attrs=field.AttributeLists.SelectMany(a=>a.Attributes).ToArray();
            if (mods.Any(SyntaxKind.StaticKeyword) || mods.Any(SyntaxKind.ReadOnlyKeyword) || mods.Any(SyntaxKind.ConstKeyword)
                || attrs.Any(a=>AttributeName(a) is "HideInInspector" or "NonSerialized")
                || !(mods.Any(SyntaxKind.PublicKeyword) || attrs.Any(a=>AttributeName(a)=="Serialize"))) continue;
            var aliases=attrs.Where(a=>AttributeName(a)=="FormerlySerializedAs")
                .Select(a=>Literal(a.ArgumentList?.Arguments.FirstOrDefault()?.Expression)).OfType<string>().ToArray();
            string typeName=field.Declaration.Type.ToString().TrimEnd('?').Split('.').Last();
            Type? type = typeName switch
            {
                "int" or "Int32" => typeof(int), "bool" or "Boolean" => typeof(bool),
                "float" or "Single" => typeof(float), "string" or "String" => typeof(string),
                "Vector3" => typeof(Vector3), _=>null
            };
            var choices = type==null ? ReadEnum(tree,typeName) : null;
            // Legacy project copies reference the two engine enums rather than
            // declaring them in the script. Source-defined choices still win.
            if (choices == null && ScriptLibrary.BuiltinType(className) != null)
                choices = typeName switch
                {
                    nameof(FluidDisplay) => LiveFlowFields.Choices(typeof(FluidDisplay)),
                    nameof(FluidBrush) => LiveFlowFields.Choices(typeof(FluidBrush)),
                    _ => null
                };
            string? target = null;
            if (type==null && choices==null)
            {
                if (ShapeOf(tree,field.Declaration.Type,0) is { } shape && !shape.Leaf)
                {
                    foreach (var variable in field.Declaration.Variables)
                        yield return new(variable.Identifier.ValueText,typeof(string),DefaultNode(shape,variable.Initializer?.Value),
                            aliases,null,null,AttributeText(attrs,"Header"),AttributeText(attrs,"Tooltip"),null,shape);
                    continue;
                }
                if (!ReferenceChoices.Native(typeName) && !paths.ContainsKey("class:"+typeName) &&
                    !tree.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(x=>x.Identifier.ValueText==typeName)) continue;
                target=typeName;
                type=typeof(string);
            }
            type ??= typeof(int);
            var header = AttributeText(attrs,"Header");
            var tooltip = AttributeText(attrs,"Tooltip");
            var range = choices == null ? RangeOf(attrs,type) : null;
            foreach (var v in field.Declaration.Variables)
            {
                yield return new(v.Identifier.ValueText,type,Initial(type,v.Initializer?.Value,choices),aliases,choices,target,
                    header,tooltip,range);
                header = null; // A declaration can introduce several fields.
            }
        }
    }

    static object? Value(ScriptComponent script, Field field)
    {
        if (!script.Fields.TryGetValue(field.Name,out var raw))
            foreach (var alias in field.Aliases)
                if (script.Fields.TryGetValue(alias,out raw)) break;
        if (raw == null) return field.Initial;
        try
        {
            if (field.Type==typeof(bool) && raw is "0" or "1") return raw=="1";
            if (field.Type==typeof(string)) return raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) : raw;
            if (field.Enum!=null && field.Enum.TryGetValue(raw.Trim('"'),out int value)) return value;
            return JsonSerializer.Deserialize(raw,field.Type,VectorJson);
        }
        catch (JsonException) { return field.Initial; }
    }

    static readonly Dictionary<Type,PropertyInfo[]> nativeFields=[];
    static PropertyInfo[] Native(Component c)
    {
        var type=c.GetType();
        if (nativeFields.TryGetValue(type,out var fields)) return fields;
        return nativeFields[type]=type.GetProperties().Where(p=>p.GetMethod is { IsPublic:true } && p.SetMethod is { IsPublic:true }
            && p.GetIndexParameters().Length==0 && p.Name is not ("AssetPath" or "ClassName" or "GraphLayout" or "CameraId" or "ScriptId")
            && (p.PropertyType==typeof(int) || p.PropertyType==typeof(float) || p.PropertyType==typeof(bool)
                || p.PropertyType==typeof(string) || p.PropertyType==typeof(Vector3) || p.PropertyType==typeof(Vector2)
                || p.PropertyType == typeof(Vector4) && (c is Graphic2DComponent or RopeComponent or VisualComponent ||
                    c is UiControllerComponent && p.Name == nameof(UiControllerComponent.Padding))
                || p.PropertyType.IsEnum)).ToArray();
    }

    static IEnumerable<InspectorProperty> Rows(string name,Type type,object? value,Dictionary<string,int>? choices=null,
        string axes="RGBA")
    {
        if (type == typeof(Vector4) && value is Vector4 channels)
        {
            for (int i = 0; i < 4; i++) yield return new(name+"."+axes[i],channels[i].ToString(Invariant),"float");
            yield break;
        }
        if (type==typeof(Vector2) && value is Vector2 pair)
        {
            yield return new(name+".X",pair.X.ToString(Invariant),"float");
            yield return new(name+".Y",pair.Y.ToString(Invariant),"float");
            yield break;
        }
        if (type==typeof(Vector3))
        {
            if (value is not Vector3 v) yield break;
            yield return new(name+".X",v.X.ToString(Invariant),"float");
            yield return new(name+".Y",v.Y.ToString(Invariant),"float");
            yield return new(name+".Z",v.Z.ToString(Invariant),"float");
            yield break;
        }
        string text=Convert.ToString(value,Invariant) ?? "";
        if (choices!=null && value is int n) text=choices.FirstOrDefault(pair=>pair.Value==n).Key ?? text;
        var options=choices?.Keys.ToArray() ?? (type.IsEnum ? Enum.GetNames(type) : null);
        yield return new(name,text,options!=null ? "enum" : type==typeof(bool) ? "bool" :
            type==typeof(float) ? "float" : type==typeof(int) ? "int" : "string",options);
    }

    public IEnumerable<InspectorProperty> Describe(Component c,string root,Func<string,ProjectAsset> asset,
        ReferenceChoices references, bool anchored=false, GameObject? owner=null, ScriptRuntime? runtime=null)
    {
        if (c is EnvironmentComponent environment)
            yield return references.Panorama(environment, owner);
        if (c is CameraComponent cameraView)
        {
            var color = cameraView.ClearColor;
            static int Byte(float channel) => (int)MathF.Round(channel * 255);
            yield return new("ClearColor",$"#{Byte(color.X):X2}{Byte(color.Y):X2}{Byte(color.Z):X2}","rgb")
                { caption="背景色", tooltip="输入 #RRGGBB 设置纯色背景，关闭「纯色背景」可恢复天空。" };
        }
        var rich = c is HudComponent hud && anchored && hud.HasCanvasText() ? hud : null;
        foreach (var property in Native(c))
        {
            if (!SceneObjectFactory.ShowUIProperty(c,property.Name,anchored,owner)) continue;
            if (SceneAssetField.Describe(c, property.Name) is { } resource)
            {
                yield return references.Asset(resource, (string?)property.GetValue(c), root);
                continue;
            }
            if (c is Skeleton2DComponent { Clips: { Count: > 0 } clips } skeleton && property.Name == "Clip")
            {
                var names = clips.Select(clip => clip.Name).ToArray();
                yield return new("Clip", skeleton.Clip, "enum", ["", .. names])
                    { caption = "骨骼动作", optionLabels = [$"默认（{names[0]}）", .. names] };
                continue;
            }
            if (property.Name == "Color" && c is HudComponent or ParticlesComponent)
            {
                yield return new(property.Name, (string?)property.GetValue(c) ?? "", "argb")
                    { caption = rich != null ? "文字颜色" : "颜色", tooltip = UiTextInspector.ColorHint };
                continue;
            }
            if (InspectorColors.ColorField(c, property.Name) is { } colorField)
                yield return colorField;
            if (SceneComponentField.Describe(c, property.Name) is { } field)
            {
                bool padding = c is UiControllerComponent && property.Name == nameof(UiControllerComponent.Padding);
                foreach (var row in Rows(property.Name,property.PropertyType,property.GetValue(c),axes:padding ? "XYZW" : "RGBA"))
                    yield return row with
                    {
                        caption = padding ? SceneComponentField.PaddingCaption("XYZW".IndexOf(row.name[^1]))
                            : field.Caption + (row.name == property.Name ? "" : " " + row.name[^1]),
                        header = field.Header,
                        tooltip = field.Hint,
                        range = field.Range is { } range ? new(range.Min,range.Max) : null,
                        optionLabels = row.options?.Select(v => c is UiControllerComponent ? SceneComponentField.LayoutOption(v)
                            : c is FluidFieldComponent or FluidEmitterComponent ? SceneComponentField.FluidOption(v)
                            : c is ColliderComponent && v == "Box" ? "盒体" : SceneComponentField.Option(v)).ToArray()
                    };
                continue;
            }
            if (c is WaterFlowComponent && WaterFlowField.Describe(property.Name) is { } water)
            {
                foreach (var row in Rows(property.Name,property.PropertyType,property.GetValue(c)))
                    yield return row with { caption=water.Caption, tooltip=water.Hint,
                        range=water.Range is { } limits ? new(limits.Min,limits.Max) : null };
                continue;
            }
            if (rich != null && property.Name == "Text")
            {
                yield return new("Text",rich.Text.Replace("\\","\\\\").ReplaceLineEndings("\n"),"uiText")
                    { caption="文本",tooltip="按 Shift+Enter 或输入 \\n 换行，按 Enter 提交。反斜杠写作 \\\\。" };
                continue;
            }
            if (rich != null && property.Name == "FontSize")
            {
                foreach (var row in Rows(property.Name,property.PropertyType,property.GetValue(c)))
                    yield return row with { caption="字号", tooltip="启用自动字号后使用最小和最大字号。" };
                continue;
            }
            if (c is CanvasComponent canvas)
            {
                if (property.Name == "PlaneDistance")
                {
                    var camera = references.Describe("RenderCamera","Camera",canvas.CameraId == null ? null : "@g:"+canvas.CameraId);
                    yield return camera with {value=canvas.CameraId == null ? "无" : camera.value,
                        tooltip="未指定时使用主摄像机。"};
                }
                if (property.Name == "ScaleMode" || property.Name == "ScreenMatchMode")
                {
                    string[] options = property.Name == "ScaleMode" ? ["0","1"] : ["0","1","2"];
                    yield return new(property.Name,Convert.ToString(property.GetValue(c),Invariant)!,"enum",options);
                    continue;
                }
                if (property.Name == "MatchWidthOrHeight")
                {
                    yield return new(property.Name,canvas.MatchWidthOrHeight.ToString(Invariant),"float")
                        {range=new(0,1),tooltip="0 匹配宽度，1 匹配高度。"};
                    continue;
                }
            }
            foreach (var row in Rows(property.Name,property.PropertyType,property.GetValue(c))) yield return row;
        }
        if (rich != null)
            foreach (var row in TypographyRows(rich.TextStyle(),references,root)) yield return row;
        if (c is HudComponent { Widget.Kind: UiKind.Image or UiKind.RawImage } image)
            yield return references.Picture(image.Widget,root);
        if (c is HudComponent { Widget: {} widget })
            foreach (string name in SceneObjectFactory.WidgetProperties(widget.Kind))
            {
                if (name == "Direction")
                {
                    var direction = (SliderDirection)widget.Direction;
                    yield return new(name,direction.ToString(),"enum",Enum.GetNames<SliderDirection>());
                    continue;
                }
                var prop = typeof(UiWidget).GetProperty(name)!;
                var range = name switch
                {
                    "Value" when widget.Min < widget.Max => new InspectorRange(widget.Min,widget.Max),
                    "Fill" => new InspectorRange(0,1),
                    _ => null
                };
                var field = SceneComponentField.DescribeWidget(name);
                foreach (var row in Rows(name,prop.PropertyType,prop.GetValue(widget)))
                    yield return row with { range=range, caption=field?.Caption, tooltip=field?.Hint };
            }
        if (c is ScriptComponent script)
        {
            // Sampling a running script must not persist its simulation state into
            // the serialized overrides used by script reload.
            var snapshot = runtime == null ? script : (ScriptComponent)script.Clone();
            foreach (var f in Fields(script,root,asset))
            {
                if (runtime != null && runtime.TryReadField(script,f.Name,out var raw))
                    snapshot.Fields[f.Name] = raw;
                var name=f.Name=="Enabled" ? "script.Enabled" : f.Name;
                if (f.Shape is {} shape)
                {
                    var initial=Structure(snapshot,f);
                    bool first=true;
                    foreach(var row in StructureRows(name,shape,initial,references,root))
                    {
                        yield return row with {header=first ? f.Header : null,tooltip=f.Tooltip};
                        first=false;
                    }
                    continue;
                }
                var value = Value(snapshot,f);
                if (f.Target != null)
                {
                    yield return references.Describe(name,f.Target,value as string) with { header=f.Header, tooltip=f.Tooltip, caption=f.Caption };
                    continue;
                }
                var title=f.Header;
                foreach (var row in Rows(name,f.Type,value,f.Enum))
                {
                    yield return row with
                    {
                        header=title, tooltip=f.Tooltip, range=f.Range,
                        caption=f.Caption == null || row.name == name ? f.Caption : f.Caption + " " + row.name[^1],
                        optionLabels=f.Caption == null ? null : row.options?.Select(SceneComponentField.FluidOption).ToArray()
                    };
                    title=null;
                }
            }
        }
    }

    static IEnumerable<InspectorProperty> TypographyRows(UiTextStyle style,ReferenceChoices references,string root)
    {
        foreach (var field in UiTextInspector.Fields)
        {
            if (!field.Visible(style)) continue;
            string name = "Typography." + field.Name;
            if (field.Name == "FontFamily")
            {
                const string key = "font:system";
                references.Options.TryAdd(key,UiTextInspector.Families.Value);
                yield return new(name,style.FontFamily,key) { caption=field.Caption,header=field.Header,
                    tooltip="单击输入字体名或从列表选择。选择系统字体会移除当前嵌入的字体。" };
                continue;
            }
            if (field.Name == "FontFile")
            {
                const string key = "asset:Font";
                if (!references.Options.ContainsKey(key)) references.Options[key] = ["无",..UiTextInspector.FontFiles(root)];
                yield return new(name,style.FontFile ?? "无",key)
                    { caption=field.Caption,tooltip=UiTextInspector.FontHint,assetExtensions=[".ttf",".otf"] };
                continue;
            }
            foreach (var row in Rows(name,field.Property.PropertyType,field.Property.GetValue(style)))
                yield return row with
                {
                    type=field.Name.EndsWith("Color",StringComparison.Ordinal) ? "argb" : row.type,
                    header=field.Header,
                    caption=field.Caption + (row.name == name ? "" : " " + row.name[^1]),
                    optionLabels=row.options?.Select(UiTextInspector.Option).ToArray(),
                    tooltip=field.Name.EndsWith("Color",StringComparison.Ordinal) ? UiTextInspector.ColorHint :
                        field.Name == "MaxVisibleCharacters" ? "默认显示全部，设为 0 可隐藏所有字符。" : null
                };
        }
    }

    static object Parse(Type type,object? current,string axis,string text,string axes="RGBA")
    {
        if (type == typeof(Vector4) && current is Vector4 channels)
        {
            if (axis.Length != 1 || axes.IndexOf(axis[0]) < 0 || !float.TryParse(text,NumberStyles.Float,Invariant,out float n4) ||
                !float.IsFinite(n4)) throw new InvalidDataException(axes == "RGBA" ? "颜色通道必须为有限数值。" : "请输入有效的内边距。");
            channels[axes.IndexOf(axis[0])] = n4;
            return channels;
        }
        if (axis == "" && type.IsEnum && Enum.GetNames(type).Contains(text)) return Enum.Parse(type,text);
        if (type==typeof(Vector2))
        {
            if (current is not Vector2 pair || axis is not ("X" or "Y") ||
                !float.TryParse(text,NumberStyles.Float,Invariant,out float value2) || !float.IsFinite(value2))
                throw new InvalidDataException("请输入有效的二维坐标。");
            pair[axis[0]-'X']=value2;
            return pair;
        }
        if (type==typeof(Vector3) && current is Vector3 v && axis is "X" or "Y" or "Z")
        {
            float n=float.Parse(text,NumberStyles.Float,Invariant);
            if (!float.IsFinite(n)) throw new InvalidDataException("请输入有限数值。");
            v[axis[0]-'X']=n;
            return v;
        }
        if (axis!="" || type.IsEnum || type==typeof(Vector3)) throw new InvalidDataException("属性选项无效。");
        object value=Convert.ChangeType(text,type,Invariant);
        if (value is float number && !float.IsFinite(number)) throw new InvalidDataException("请输入有限数值。");
        return value;
    }

    public void Set(Component c,string name,string text,string root,Func<string,ProjectAsset> asset,Scene scene,GameObject? owner=null,
        PlayInspector? play=null, Func<ProjectDatabase>? database=null)
    {
        if (c is CameraComponent cameraView && name == "ClearColor")
        {
            string rgb = text.Trim().TrimStart('#');
            if (rgb.Length != 6 || !uint.TryParse(rgb, NumberStyles.AllowHexSpecifier, Invariant, out var encodedColor))
                throw new InvalidDataException("请输入 #RRGGBB 格式的背景色。");
            cameraView.ClearColor = new((encodedColor >> 16) / 255f, ((encodedColor >> 8) & 255) / 255f, (encodedColor & 255) / 255f, 1);
            cameraView.SolidBackground = true;
            return;
        }
        var parts=name.Split('.',2);
        string axis=parts.Length==2 ? parts[1] : "";
        if (c is HudComponent hud && hud.HasCanvasText() && owner?.Get<RectTransformComponent>() != null)
        {
            if (name == "Text") { hud.Text = UiTextInspector.DecodeText(text); return; }
            if (parts[0] == "Typography")
            {
                var style = hud.TextStyle();
                if (axis == "FontFile")
                    hud.Typography = UiTextInspector.Embed(style,root,text == "无" ? null : text);
                else
                {
                    var path = axis.Split('.',2);
                    var styleField = UiTextInspector.Fields.FirstOrDefault(f=>f.Name==path[0])
                        ?? throw new InvalidDataException("未知文字属性。");
                    var styleProperty = styleField.Property;
                    if (path.Length == 2 && styleProperty.PropertyType != typeof(Vector2))
                        throw new InvalidDataException("无效文字属性。");
                    var next = Parse(styleProperty.PropertyType,styleProperty.GetValue(style),path.Length == 2 ? path[1] : "",text);
                    hud.Typography = UiTextInspector.Change(style,styleField,next);
                }
                return;
            }
        }
        if (c is CanvasComponent canvas)
        {
            if (name == "RenderMode" && owner != null)
            {
                UiLayout.SetRenderMode(owner,canvas,(CuiGuang.Core.RenderMode)Parse(typeof(CuiGuang.Core.RenderMode),null,"",text));
                return;
            }
            if (name == "RenderCamera")
            {
                var reference = new ReferenceChoices(scene,play).Bind("Camera",text);
                canvas.CameraId = reference == "null" ? null : reference[3..];
                return;
            }
        }
        if (name == "Picture" && c is HudComponent { Widget: {} image })
        {
            UiPictureAsset.Assign(image,root,text == "无" ? null : text);
            return;
        }
        if (c is HudComponent {Widget:{} widget} && SceneObjectFactory.WidgetProperties(widget.Kind).Contains(name))
        {
            var prop = typeof(UiWidget).GetProperty(name)!;
            object next = name == "Direction"
                ? (int)(SliderDirection)Parse(typeof(SliderDirection),null,"",text)
                : Parse(prop.PropertyType,null,"",text);
            if (name == "Min" && (float)next > widget.Max || name == "Max" && (float)next < widget.Min)
                throw new InvalidDataException("滑动条最小值不能大于最大值。");
            prop.SetValue(widget,next);
            if (widget.Kind == UiKind.Slider)
                widget.Value = Math.Clamp(widget.WholeNumbers ? MathF.Round(widget.Value) : widget.Value,
                    widget.Min,Math.Max(widget.Min,widget.Max));
            if (name == "Fill") widget.Fill = Math.Clamp(widget.Fill,0,1);
            if (name == "CharacterLimit") widget.CharacterLimit = Math.Max(0,widget.CharacterLimit);
            return;
        }
        if (Native(c).FirstOrDefault(p=>p.Name==parts[0]) is {} property)
        {
            if (!SceneObjectFactory.ShowUIProperty(c,property.Name,false))
                throw new InvalidDataException("该 UI 组件不支持此属性。");
            if (SceneAssetField.Describe(c, property.Name) is { } resource)
            {
                if (name != property.Name) throw new InvalidDataException("无效的资源字段。");
                resource.Prepare(c,owner,root,text,database)();
                if (play != null) play.AssetFiles = null;
                return;
            }
            bool padding = c is UiControllerComponent && property.Name == nameof(UiControllerComponent.Padding);
            var next = axis == "" && InspectorColors.ColorField(c, name) is { } colorField
                ? InspectorColors.Parse(text, colorField.type == "argb")
                : Parse(property.PropertyType,property.GetValue(c),axis,text,padding ? "XYZW" : "RGBA");
            if (name == "Color" && c is HudComponent or ParticlesComponent)
            {
                InspectorColors.Parse(text, true);
                next = "#" + text.Trim().TrimStart('#');
            }
            if (SceneComponentField.Describe(c, property.Name) != null) next = SceneComponentField.Validate(c,property,next);
            if (c is ClimateComponent climate && property.Name == nameof(Component.Enabled) && next is true &&
                SceneComponentField.WeatherConflict(scene,climate) is { } conflict)
                throw new InvalidOperationException(conflict);
            if (c is AirFlowComponent air && property.Name == nameof(Component.Enabled) && next is true &&
                SceneComponentField.AirConflict(scene,air) is { } airConflict)
                throw new InvalidOperationException(airConflict);
            if (c is RectTransformComponent && owner != null && UiLayout.IsWorldRoot(owner) &&
                property.Name == "SizeDelta" && ((Vector2)next)[axis[0]-'X'] <= 0)
                throw new InvalidDataException("世界空间画布的宽高必须为正数。");
            if (c is CanvasComponent)
            {
                if ((name is "PlaneDistance" or "ScaleFactor" && (float)next <= 0) ||
                    (property.Name == "ReferenceResolution" && ((Vector2)next)[axis[0]-'X'] <= 0))
                    throw new InvalidDataException("平面距离、缩放系数和参考分辨率必须为正数。");
                if (name == "MatchWidthOrHeight") next = Math.Clamp((float)next,0,1);
            }
            if (c is PostProcessVolumeComponent volume)
            {
                var look = volume.Profile;
                property.SetValue(volume,next);
                if (!ReferenceEquals(look,volume.Profile)) owner?.AssetLinks.Remove(".cgvolume");
            }
            else property.SetValue(c,next);
            return;
        }
        if (c is not ScriptComponent script) throw new InvalidDataException("无效属性。");
        var runtime = play?.Session.Scripts;
        if (name=="script.Enabled") { parts[0]="Enabled"; axis=""; }
        var field=Fields(script,root,asset).FirstOrDefault(f=>f.Name==parts[0] || f.Shape!=null && name.StartsWith(f.Name+"[",StringComparison.Ordinal))
            ?? throw new InvalidDataException("脚本字段已改变。");
        void Write(string raw)
        {
            if (runtime == null) script.Fields[field.Name] = raw;
            else runtime.ApplyField(script,field.Name,raw);
        }
        // A script may have changed other axes or list elements since selection.
        var current = script;
        if (runtime != null && (field.Shape != null || axis != "") &&
            runtime.TryReadField(script,field.Name,out var live))
        {
            current = (ScriptComponent)script.Clone();
            current.Fields[field.Name] = live;
        }
        if(field.Shape is {} shape)
        {
            var data=Structure(current,field);
            var result=SetNode(shape,data,name.AsSpan(field.Name.Length),text,new ReferenceChoices(scene,play),root);
            Write(shape.Kind=="asset" ? result?.GetValue<string>() ?? "null" : result?.ToJsonString() ?? "null");
            return;
        }
        if (field.Target!=null)
        {
            Write(new ReferenceChoices(scene,play).Bind(field.Target,text));
            return;
        }
        if (field.Range is {} range)
        {
            if (axis != "") throw new InvalidDataException("属性选项无效。");
            var bounded = range.ReadValue(text,field.Type);
            if (field.Caption != null && field.Name == nameof(LiveFlowPreset.Resolution) && bounded is int resolution)
                bounded = resolution < 96 ? 64 : resolution < 192 ? 128 : 256;
            Write(ScriptLibrary.Serialize(bounded));
            return;
        }
        object value=field.Enum is {} choices ? choices.TryGetValue(text,out int n) ? n :
            throw new InvalidDataException("无效枚举选项。") : Parse(field.Type,Value(current,field),axis,text);
        Write(ScriptLibrary.Serialize(value));
    }
}
