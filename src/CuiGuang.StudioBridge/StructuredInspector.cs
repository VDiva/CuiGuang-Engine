using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using CuiGuang.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.StudioBridge;

internal sealed partial class ScriptProperties
{
    sealed record Shape(string Kind,string? Class=null,Shape? Element=null,Dictionary<string,(Shape Type,ExpressionSyntax? Value)>? Fields=null)
    {
        public bool Leaf => Kind is not ("array" or "record" or "asset");
    }

    Shape? ShapeOf(CompilationUnitSyntax tree,TypeSyntax syntax,int depth)
    {
        if(depth>=7) return null;
        if(syntax is NullableTypeSyntax nullable) syntax=nullable.ElementType;
        if(syntax is QualifiedNameSyntax qualified) syntax=qualified.Right;
        TypeSyntax? element=syntax switch
        {
            ArrayTypeSyntax arr when arr.RankSpecifiers.Count==1 && arr.RankSpecifiers[0].Rank==1 => arr.ElementType,
            GenericNameSyntax list when list.Identifier.ValueText=="List" && list.TypeArgumentList.Arguments.Count==1
                => list.TypeArgumentList.Arguments[0],
            _=>null
        };
        if(element!=null) return ShapeOf(tree,element,depth+1) is {} child ? new("array",Element:child) : null;
        string name=syntax.ToString();
        if(name is "int" or "float" or "bool" or "string") return new(name);
        if(name is "Vector2" or "Vector3" or "Quaternion")
        {
            var components=new Dictionary<string,(Shape,ExpressionSyntax?)>();
            foreach (char axis in name=="Vector2" ? "xy" : name=="Vector3" ? "xyz" : "xyzw")
                components.Add(axis.ToString(),(new Shape("float"),null));
            return new("record",name,Fields:components);
        }
        if(ReferenceChoices.Native(name)) return new("ref",name);
        TypeDeclarationSyntax? Find(CompilationUnitSyntax file) => file.DescendantNodes().OfType<TypeDeclarationSyntax>()
            .FirstOrDefault(t=>t.Identifier.ValueText==name);
        var type=Find(tree);
        if(type==null && paths.TryGetValue("class:"+name,out var source) && new FileInfo(source) is {Exists:true,Length:<4194304} info
            && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            tree=CSharpSyntaxTree.ParseText(File.ReadAllText(source)).GetCompilationUnitRoot();
            type=Find(tree);
        }
        if (type==null) return null;
        if (type.BaseList?.Types.Any(t=>t.Type.ToString().Split('.').Last()=="ScriptableObject")==true)
            return new("asset",name);
        if (!type.AttributeLists.SelectMany(a=>a.Attributes).Any(a=>AttributeName(a)=="Serializable"))
            return new("ref",name);
        var fields=new Dictionary<string,(Shape,ExpressionSyntax?)>(StringComparer.Ordinal);
        foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
        {
            var attrs=field.AttributeLists.SelectMany(a=>a.Attributes).Select(AttributeName).ToArray();
            var mods=field.Modifiers;
            if (mods.Any(SyntaxKind.ReadOnlyKeyword) || mods.Any(SyntaxKind.ConstKeyword) || mods.Any(SyntaxKind.StaticKeyword) ||
                attrs.Contains("NonSerialized") || attrs.Contains("HideInInspector") ||
                !(mods.Any(SyntaxKind.PublicKeyword) || attrs.Contains("SerializeField"))) continue;
            if(ShapeOf(tree,field.Declaration.Type,depth+1) is not {} shape) continue;
            foreach (var variable in field.Declaration.Variables)
                fields[variable.Identifier.ValueText]=(shape,variable.Initializer?.Value);
        }
        return new("record",name,Fields:fields);
    }

    static JsonNode? DefaultNode(Shape shape,ExpressionSyntax? init)
    {
        var expressions=init switch
        {
            ArrayCreationExpressionSyntax a => a.Initializer,
            ImplicitArrayCreationExpressionSyntax a => a.Initializer,
            BaseObjectCreationExpressionSyntax obj => obj.Initializer,
            InitializerExpressionSyntax other => other,
            _=> null
        };
        if(shape.Element is {} element)
        {
            var array=new JsonArray();
            if(expressions!=null)
                foreach(var expr in expressions.Expressions.Take(1024)) array.Add(DefaultNode(element,expr));
            else if(init is ArrayCreationExpressionSyntax a && Literal(a.Type.RankSpecifiers.First().Sizes.First()) is int n && n is >0 and <=1024)
                while(array.Count<n) array.Add(DefaultNode(element,null));
            else if(init is CollectionExpressionSyntax collection)
                foreach(var expr in collection.Elements.OfType<ExpressionElementSyntax>().Take(1024)) array.Add(DefaultNode(element,expr.Expression));
            return array;
        }
        if(shape.Fields is {} fields)
        {
            var data=new JsonObject();
            int i=0;
            foreach(var (key,(type,value)) in fields)
            {
                var expr=expressions?.Expressions.OfType<AssignmentExpressionSyntax>().FirstOrDefault(a=>a.Left.ToString()==key)?.Right;
                if (shape.Class is "Vector2" or "Vector3" or "Quaternion" &&
                    init is BaseObjectCreationExpressionSyntax {ArgumentList:{} args} && args.Arguments.Count>i)
                    expr=args.Arguments[i++].Expression;
                data[key]=DefaultNode(type,expr??value);
            }
            return data;
        }
        if(shape.Kind is "asset" or "ref") return null;
        Type scalar=shape.Kind switch {"int"=>typeof(int),"float"=>typeof(float),"bool"=>typeof(bool),_=>typeof(string)};
        return JsonSerializer.SerializeToNode(Initial(scalar,init,null)??Initial(scalar,null,null));
    }

    static JsonNode? Structure(ScriptComponent script,Field field)
    {
        if (!script.Fields.TryGetValue(field.Name,out var raw))
            foreach(var old in field.Aliases) if(script.Fields.TryGetValue(old,out raw)) break;
        if(raw!=null)
        {
            if(raw.StartsWith("@a:",StringComparison.Ordinal)) return JsonValue.Create(raw);
            try {return JsonNode.Parse(raw,nodeOptions:new JsonNodeOptions{PropertyNameCaseInsensitive=true});}
            catch(JsonException) { }
        }
        return (field.Initial as JsonNode)?.DeepClone();
    }

    static string[] AssetNames(string root,string type)
    {
        const string none="（无）";
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\",StringComparison.Ordinal)) return [none];
        try
        {
            return [none, .. RuntimeAssets.ScriptAddresses(root)
                .Where(x=>x.Type.Split('.').Last()==type)
                .Select(x=>x.Alias is null or none ? x.Path : x.Alias)
                .Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return [none]; }
    }

    static IEnumerable<InspectorProperty> StructureRows(string name,Shape shape,JsonNode? node,ReferenceChoices refs,string root)
    {
        if(shape.Element is {} element)
        {
            var list=node as JsonArray;
            yield return new(name+".Size",(list?.Count??0).ToString(Invariant),"int");
            if(list!=null)
                for(int i=0;i<Math.Min(1024,list.Count);i++)
                    foreach(var row in StructureRows($"{name}[{i}]",element,list[i],refs,root)) yield return row;
        }
        else if(shape.Fields is {} fields)
        {
            foreach(var (key,(type,expr)) in fields)
                foreach(var row in StructureRows(name+"."+key,type,(node as JsonObject)?[key]??DefaultNode(type,expr),refs,root)) yield return row;
        }
        else if(shape.Kind=="asset")
        {
            var key="asset:ScriptableObject:"+shape.Class;
            if (!refs.Options.TryGetValue(key,out var options))
                refs.Options[key]=options=AssetNames(root,shape.Class!);
            var raw=node?.ToString();
            string current=raw?.StartsWith("@a:",StringComparison.Ordinal)==true ? raw[3..] : options[0];
            if (current.EndsWith(".asset",StringComparison.OrdinalIgnoreCase) &&
                !current.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) &&
                !options.Contains(current,StringComparer.OrdinalIgnoreCase))
                current=current[..^6];
            yield return new(name,current,key);
        }
        else if(shape.Kind=="ref") yield return refs.Describe(name,shape.Class!,node?.ToString());
        else yield return new(name,node?.ToString()??"",shape.Kind);
    }

    static JsonNode? SetNode(Shape shape,JsonNode? data,ReadOnlySpan<char> path,string text,ReferenceChoices refs,string root)
    {
        if(shape.Element is {} element)
        {
            var array=data as JsonArray??new JsonArray();
            if(path.SequenceEqual(".Size"))
            {
                if(!int.TryParse(text,out var count) || count is <0 or >1024)
                    throw new InvalidDataException("检视面板支持编辑 0 至 1024 个元素。");
                while(array.Count>count) array.RemoveAt(array.Count-1);
                while(array.Count<count) array.Add(DefaultNode(element,null));
            }
            else
            {
                int end=path.IndexOf(']');
                if(end<2 || path[0]!='[' || !int.TryParse(path[1..end],out int index) || (uint)index>=array.Count)
                    throw new InvalidDataException("无效数组下标。");
                var item=SetNode(element,array[index],path[(end+1)..],text,refs,root);
                if(item!=array[index]) array[index]=item;
            }
            return array;
        }
        if(shape.Fields is {} fields)
        {
            if(path.Length<2 || path[0]!='.') throw new InvalidDataException("无效数据字段。");
            var obj=data as JsonObject??(JsonObject)DefaultNode(shape,null)!;
            int end=path[1..].IndexOfAny('.','[');
            string key=path.Slice(1,end<0?path.Length-1:end).ToString();
            if(!fields.TryGetValue(key,out var member)) throw new InvalidDataException("字段不存在。");
            var value=SetNode(member.Type,obj[key]??DefaultNode(member.Type,member.Value),path[(1+key.Length)..],text,refs,root);
            if(value!=obj[key]) obj[key]=value;
            return obj;
        }
        if(!path.IsEmpty) throw new InvalidDataException("无效字段路径。");
        if(shape.Kind=="asset")
        {
            var options=AssetNames(root,shape.Class!);
            if(!options.Contains(text)) throw new InvalidDataException("资源已改变。");
            return text==options[0]?null:JsonValue.Create("@a:"+text);
        }
        if(shape.Kind=="ref") return JsonValue.Create(refs.Bind(shape.Class!,text));
        var type=shape.Kind switch {"float"=>typeof(float),"int"=>typeof(int),"bool"=>typeof(bool),_=>typeof(string)};
        return JsonSerializer.SerializeToNode(Parse(type,null,"",text));
    }
}
