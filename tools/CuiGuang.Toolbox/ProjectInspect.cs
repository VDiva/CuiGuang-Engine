using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Toolbox;

internal static class ProjectInspect
{
    static readonly JsonSerializerOptions Data = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };

    sealed record Entry(GameObject Item, string Path, int Order);

    static (Scene scene, Entry[] entries) Read(string file)
    {
        var scene = SceneFile.Load(file);
        if (Path.GetExtension(file).Equals(".prefab", StringComparison.OrdinalIgnoreCase))
            scene.Objects.RemoveAll(o => o.Source is World.Light or World.Camera);
        var groups = scene.Objects.ToLookup(o => o.Parent);
        var entries = new List<Entry>();
        var pending = new Stack<(GameObject? parent, string path)>();
        pending.Push((null, ""));
        long chars = 0;
        while (pending.TryPop(out var group))
        {
            int order = 0;
            foreach (var item in groups[group.parent])
            {
                // Escape in the style of JSON Pointer, so a literal slash cannot mimic a hierarchy.
                var name = item.Name.Replace("~","~0").Replace("/","~1").Replace("\r","\\r").Replace("\n","\\n");
                string path = group.path + "/" + name;
                if ((chars += path.Length) > 16_000_000) throw new InvalidDataException("层级路径过长，无法安全生成报告。");
                entries.Add(new(item, path, ++order));
                pending.Push((item, path));
            }
        }
        return (scene, entries.ToArray());
    }

    public static string Compare(string a, string b, string? title=null)
    {
        var (before, left) = Read(a);
        var (after, right) = Read(b);
        var report = new StringBuilder();
        var pathsA = left.ToLookup(x => x.Path);
        var pathsB = right.ToLookup(x => x.Path);
        var namesA = left.ToLookup(x => x.Item.Name);
        var namesB = right.ToLookup(x => x.Item.Name);
        var used = new HashSet<Entry>();
        int edits = 0, removed = 0, added = 0, uncertain = 0;
        if (before.Name != after.Name) report.AppendLine($"名称  {before.Name} → {after.Name}");
        if (before.SunIntensity != after.SunIntensity) report.AppendLine($"光照强度  {before.SunIntensity} → {after.SunIntensity}");
        if (before.Shadows != after.Shadows) report.AppendLine($"阴影  {before.Shadows} → {after.Shadows}");
        var ambiguous = pathsA.Concat(pathsB).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        bool Unclear(string path)
        {
            if (ambiguous.Count == 0) return false;
            if (ambiguous.Contains(path)) return true;
            for (int i = path.IndexOf('/', 1); i > 0; i = path.IndexOf('/', i + 1))
                if (ambiguous.Contains(path[..i])) return true;
            return false;
        }
        foreach (var path in ambiguous.Order())
        {
            report.AppendLine($"? 同名歧义  {path}  ·  {pathsA[path].Count()} → {pathsB[path].Count()} 个，跳过该分支的自动配对");
            uncertain++;
        }
        foreach (var x in left)
        {
            if (Unclear(x.Path)) continue;
            var y = pathsB[x.Path].SingleOrDefault();
            if (y == null && namesA[x.Item.Name].Count() == 1 && namesB[x.Item.Name].Count() == 1)
                y = namesB[x.Item.Name].Single();
            if (y != null && Unclear(y.Path)) continue;
            if (y == null)
            {
                removed++;
                report.AppendLine("− 删除  " + x.Path);
                continue;
            }
            used.Add(y);
            var delta = Changes(x, y).ToArray();
            if (delta.Length == 0) continue;
            edits++;
            report.AppendLine("~ 修改  " + x.Path);
            foreach (string line in delta) report.AppendLine("    " + line);
        }
        foreach (var y in right)
            if (!used.Contains(y) && !Unclear(y.Path))
            {
                added++;
                report.AppendLine("+ 新增  " + y.Path);
            }
        return (title ?? $"{Path.GetFileName(a)}  →  {Path.GetFileName(b)}") + "\n\n" +
            $"对象 {left.Length} → {right.Length}    新增 {added}    删除 {removed}    修改 {edits}    歧义 {uncertain}\n\n" +
            (report.Length == 0 ? "未发现差异。" : report.ToString()) +
            (removed+added+uncertain==0 ? "" : "\n按层级路径和唯一名称推测移动。重命名可能显示为删除和新增。");
    }

    static IEnumerable<string> Changes(Entry from, Entry to)
    {
        var a = from.Item; var b = to.Item;
        if (from.Path != to.Path) yield return "层级移至  " + to.Path;
        else if (from.Order != to.Order) yield return $"同级顺序  {from.Order} → {to.Order}";
        if (a.Enabled != b.Enabled) yield return $"启用状态  {a.Enabled} → {b.Enabled}";
        if (a.Position != b.Position) yield return $"局部位置  {a.Position} → {b.Position}";
        if (a.Rotation != b.Rotation) yield return $"局部旋转  {a.Rotation} → {b.Rotation}";
        if (a.Scale != b.Scale) yield return $"局部缩放  {a.Scale} → {b.Scale}";
        if (a.Source != b.Source || a.AssetId != b.AssetId || a.PrefabId != b.PrefabId) yield return "模型来源或预制体引用变化";
        if (a.MaterialId != b.MaterialId || a.Tint != b.Tint || a.Roughness != b.Roughness || a.Metallic != b.Metallic)
            yield return "对象材质引用、颜色、粗糙度或金属度变化";
        foreach (int slot in a.MaterialSlots.Keys.Union(b.MaterialSlots.Keys).Order())
            if (!Same(a.MaterialSlots.GetValueOrDefault(slot), b.MaterialSlots.GetValueOrDefault(slot)))
                yield return $"材质槽 {slot} 参数或贴图变化";
        for (int i = 0; i < Math.Max(a.Components.Count, b.Components.Count); i++)
        {
            var ac = a.Components.ElementAtOrDefault(i); var bc = b.Components.ElementAtOrDefault(i);
            if (ac?.GetType() != bc?.GetType())
                yield return $"组件 {i + 1}  {ac?.GetType().Name ?? "无"} → {bc?.GetType().Name ?? "无"}";
            else if (!Same(ac, bc))
                yield return $"组件 {i + 1}  {ac!.GetType().Name}  参数变化";
        }
        if (a.Meshes.Count != b.Meshes.Count) yield return $"几何网格数  {a.Meshes.Count} → {b.Meshes.Count}";
        for (int i = 0; i < Math.Min(a.Meshes.Count, b.Meshes.Count); i++)
        {
            var m = a.Meshes[i]; var n = b.Meshes[i];
            if (m.Material != n.Material || m.TextureWidth != n.TextureWidth || m.TextureHeight != n.TextureHeight ||
                !m.BaseColorBgra.AsSpan().SequenceEqual(n.BaseColorBgra))
                yield return $"网格 {i} 材质或底色贴图变化";
            if (!m.Vertices.AsSpan().SequenceEqual(n.Vertices) || !m.Indices.AsSpan().SequenceEqual(n.Indices))
                yield return $"几何 {i}  顶点 {m.Vertices.Length} → {n.Vertices.Length}，三角形 {m.Indices.Length / 3} → {n.Indices.Length / 3}，顶点或索引数据变化";
        }
    }

    static bool Same<T>(T a, T b)
    {
        if (a == null || b == null) return a == null && b == null;
        return JsonSerializer.SerializeToUtf8Bytes(a, Data).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(b, Data));
    }

    static string Friendly(Type type)
    {
        if (type.IsByRef) return Friendly(type.GetElementType()!);
        if (type.IsArray) return Friendly(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (Nullable.GetUnderlyingType(type) is { } value) return Friendly(value) + "?";
        if (type.IsGenericType) return type.Name.Split('`')[0] + "<" + string.Join(", ", type.GetGenericArguments().Select(Friendly)) + ">";
        return type.FullName switch
        {
            "System.Void" => "void", "System.Single" => "float", "System.Boolean" => "bool", "System.Double" => "double",
            "System.String" => "string", "System.Int32" => "int", "System.Int64" => "long", "System.Byte" => "byte",
            "System.Object" => "object", _ => type.Name
        };
    }

    static string Args(ParameterInfo[] args) => string.Join(", ", args.Select(p =>
        (p.IsOut ? "out " : p.ParameterType.IsByRef ? p.IsIn ? "in " : "ref " : p.GetCustomAttribute<ParamArrayAttribute>() != null ? "params " : "") +
        Friendly(p.ParameterType) + " " + p.Name +
        (p.HasDefaultValue ? " = " + (p.DefaultValue == null ? "default" : p.DefaultValue is string s ? JsonSerializer.Serialize(s) :
            p.DefaultValue is bool flag ? flag ? "true" : "false" : p.DefaultValue.ToString()) : "")));

    public static string ApiMarkdown()
    {
        var assembly = typeof(SceneFile).Assembly;
        var doc = new StringBuilder($"# 淬光引擎 Core API\n\n程序集版本 {assembly.GetName().Version}\n\n列出当前工具箱所引用版本直接声明的公共成员。继承的成员请查阅基类。\n");
        const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var group in assembly.GetExportedTypes().OrderBy(t => t.FullName, StringComparer.Ordinal).GroupBy(t => t.Namespace))
        {
            doc.AppendLine().Append("## ").AppendLine(group.Key);
            foreach (var t in group)
            {
                var kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" :
                    t.IsAbstract && t.IsSealed ? "static class" : t.IsAbstract ? "abstract class" : "class";
                var parent = t.BaseType != null && t.IsClass && t.BaseType != typeof(object) ? " : " + Friendly(t.BaseType) : "";
                string name = (t.DeclaringType != null ? Friendly(t.DeclaringType) + "." : "") + Friendly(t);
                doc.AppendLine().Append("### `").Append(kind).Append(' ').Append(name).Append(parent).AppendLine("`");
                doc.AppendLine().AppendLine("```csharp");
                if (t.IsEnum)
                {
                    foreach (string item in Enum.GetNames(t)) doc.AppendLine($"{item} = {Enum.Format(t, Enum.Parse(t, item), "D")}");
                }
                else
                {
                    foreach (var ctor in t.GetConstructors(declared)) doc.AppendLine($"{Friendly(t)}({Args(ctor.GetParameters())})");
                    foreach (var field in t.GetFields(declared))
                        doc.AppendLine($"{(field.IsLiteral ? "const " : field.IsStatic ? "static " : "")}{Friendly(field.FieldType)} {field.Name}");
                    foreach (var prop in t.GetProperties(declared))
                    {
                        var label = prop.GetIndexParameters().Length > 0 ? "this[" + Args(prop.GetIndexParameters()) + "]" : prop.Name;
                        doc.AppendLine($"{((prop.GetMethod ?? prop.SetMethod)!.IsStatic ? "static " : "")}{Friendly(prop.PropertyType)} {label} {{ " +
                            (prop.GetMethod?.IsPublic == true ? "get; " : "") + (prop.SetMethod?.IsPublic == true ? "set; " : "") + "}");
                    }
                    foreach (var ev in t.GetEvents(declared)) doc.AppendLine($"event {Friendly(ev.EventHandlerType!)} {ev.Name}");
                    foreach (var m in t.GetMethods(declared).Where(m => !m.IsSpecialName && !m.Name.StartsWith('<')).OrderBy(m => m.Name, StringComparer.Ordinal))
                    {
                        var generic = m.IsGenericMethod ? "<" + string.Join(", ", m.GetGenericArguments().Select(Friendly)) + ">" : "";
                        doc.AppendLine($"{(m.IsStatic ? "static " : "")}{Friendly(m.ReturnType)} {m.Name}{generic}({Args(m.GetParameters())})");
                    }
                }
                doc.AppendLine("```");
            }
        }
        return doc.ToString();
    }

    public static void SelfTest(string tempDir)
    {
        var dir = Directory.CreateDirectory(Path.Combine(tempDir, "inspect-" + Guid.NewGuid().ToString("N"))).FullName;
        string a = Path.Combine(dir, "a.cgs"), b = Path.Combine(dir, "b.cgs");
        string p = Path.Combine(dir, "a.prefab"), q = Path.Combine(dir, "b.prefab");
        var scene = World.Create(false);
        var cube = World.Primitive("立方体");
        var group = new GameObject("组");
        scene.Objects.AddRange([cube, group]);
        var rotation = cube.Add(new RotateComponent());
        SceneFile.Save(scene, a);
        PrefabAsset.Save(scene, cube, p);
        var before = File.ReadAllBytes(a);
        if (!Compare(a, a).Contains("未发现差异")) throw new InvalidDataException("相同场景出现差异。");
        rotation.DegreesPerSecond += 10;
        cube.Metallic = .75f;
        cube.Position = new(2, 3, 4);
        cube.Meshes.AddRange(World.Primitive("球体").Meshes);
        scene.Reparent(cube, group, false);
        scene.Objects.AddRange([new("同名"), new("同名")]);
        SceneFile.Save(scene, b);
        PrefabAsset.Save(scene, cube, q);
        string report = Compare(a, b);
        if (!new[] { "层级移至", "局部位置", "组件", "材质", "几何", "同名歧义" }.All(report.Contains)
            || !Compare(p, q).Contains("组件") || !File.ReadAllBytes(a).SequenceEqual(before))
            throw new InvalidDataException("场景或预制体对比失败。");
        var api = ApiMarkdown();
        if (!api.Contains("class SceneFile") || !api.Contains("Scene Load(")) throw new InvalidDataException("Core API 导出失败。");
    }
}
