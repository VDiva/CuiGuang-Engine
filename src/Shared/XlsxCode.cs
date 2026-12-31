using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using CuiGuang.Core;
using CuiGuang.Tables;

namespace CuiGuang.Editor;

internal static class XlsxCode
{
    // Only these names and types may become C# tokens. String keys outside
    // the identifier subset are still accessible through ByKeyGetValue.
    static bool Identifier(string value) => Regex.IsMatch(value, @"\A[\p{L}_][\p{L}_0-9]{0,79}\z");

    static string CodeType(string type) => type switch
    {
        "string" or "int" or "bool" or "float" or "long" or "double" or "int[]" or "float[]" or "string[]" => type,
        "Vector2" or "Vector3" => "UnityEngine." + type,
        _ => throw new InvalidDataException($"不支持的配置表类型「{type}」。")
    };

    static void Validate(FrameworkSheet sheet)
    {
        if (sheet.Names.Length == 0 || sheet.Types.Length != sheet.Names.Length)
            throw new InvalidDataException("配置表的字段名和类型数目不匹配。");
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < sheet.Names.Length; i++)
        {
            var field = sheet.Names[i];
            if (!Identifier(field) || field == "value__" || !fields.Add(field))
                throw new InvalidDataException($"配置表第 {i+1} 列的字段名「{field}」无效、保留或重复。");
            CodeType(sheet.Types[i]);
        }
        foreach (var cells in sheet.Rows)
            if (cells.Length != sheet.Names.Length || string.IsNullOrWhiteSpace(cells[0]))
                throw new InvalidDataException("配置表数据列数不匹配或首列主键为空。");
    }

    internal static TableAsset CreateTable(FrameworkSheet sheet)
    {
        Validate(sheet);
        var table = new TableAsset
        {
            Columns = sheet.Names.Select((name, i) => new TableColumn
            {
                Name = name,
                Kind = sheet.Types[i] switch
                {
                    "int" or "float" or "long" or "double" => CellKind.Number,
                    "bool" => CellKind.Flag,
                    _ => CellKind.Text
                }
            }).ToList(),
            Rows = new(sheet.Rows.Length)
        };

        // TableAsset requires unique row IDs. Reserve real keys first so a
        // synthetic ID can never take a later key's place. Cells stay intact.
        var reserved = sheet.Rows.Select(r => r[0]).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int sequence = 0;
        foreach (var cells in sheet.Rows)
        {
            string id = cells[0];
            if (id.Trim() != id || !seen.Add(id))
            {
                do { id = $"#row{++sequence}"; } while (!reserved.Add(id));
            }
            table.Rows.Add(new TableRow { Id = id, Cells = cells.ToList() });
        }
        table.Validate();
        return table;
    }

    static string ReadCell(string type, int index)
    {
        string cell = $"r.Cells[{index}]";
        switch (type)
        {
            case "string": return cell;
            case "bool": return $"bool.Parse({cell})";
            case "Vector2":
            case "Vector3":
                var args = Enumerable.Range(0, type == "Vector2" ? 2 : 3)
                    .Select(n => $"float.Parse(v{index}[{n}], CultureInfo.InvariantCulture)");
                return $"{cell}.Length == 0 ? default : new {CodeType(type)}({string.Join(", ", args)})";
            case "int[]":
            case "float[]":
            case "string[]":
                string element = CodeType(type)[..^2];
                string convert = element == "string" ? "s.Trim()" : $"{element}.Parse(s, CultureInfo.InvariantCulture)";
                return $"{cell}.Length == 0 ? System.Array.Empty<{element}>() : System.Array.ConvertAll({cell}.Split(','), s => {convert})";
            default:
                return $"{CodeType(type)}.Parse({cell}, CultureInfo.InvariantCulture)";
        }
    }

    internal static string GenerateQuery(string name, FrameworkSheet sheet)
    {
        Validate(sheet);
        if (!Regex.IsMatch(name, @"\A[\p{L}_0-9]{1,80}\z"))
            throw new InvalidDataException("表名需要为 1 到 80 个字母、数字或下划线。");
        string row = "Xlsx_" + name;
        if (sheet.Names.Any(n => n == row || n == row + "_Type"))
            throw new InvalidDataException($"字段名不能与生成的类 {row} 或枚举 {row}_Type 同名。");
        var keys = sheet.Rows.Select(r => r[0]).Where(k => Identifier(k) && k != row + "_Key" && k != "value__")
            .Distinct(StringComparer.Ordinal);
        var code = new StringBuilder();
        code.AppendLine("using System.Collections.Generic;");
        code.AppendLine("using System.Globalization;");
        code.AppendLine("using FrameWork;");
        code.AppendLine("namespace Xlsx;");
        code.AppendLine($"public enum {row}_Key {{ {string.Join(", ", keys.Select(k => "@" + k))} }}");
        code.AppendLine($"public enum {row}_Type {{ {string.Join(", ", sheet.Names.Select(n => "@" + n))} }}");
        code.AppendLine($"public sealed class {row} : UnityEngine.ScriptableObject {{");
        for (int i = 0; i < sheet.Names.Length; i++)
        {
            if (i < sheet.Descriptions.Length && !string.IsNullOrWhiteSpace(sheet.Descriptions[i]))
            {
                // A line separator in a cell must never terminate the comment.
                var text = Regex.Replace(sheet.Descriptions[i], @"[\p{Cc}\p{Zl}\p{Zp}]+", " ");
                code.AppendLine($"    /// <summary>{SecurityElement.Escape(text)}</summary>");
            }
            code.AppendLine($"    public {CodeType(sheet.Types[i])} @{sheet.Names[i]};");
        }
        code.AppendLine("}");
        code.AppendLine($"public sealed class XlsxAsset_{name} : UnityEngine.ScriptableObject, IXlsxAsset {{");
        code.AppendLine($"    public List<{row}> Rows = new();");
        code.AppendLine("    public void Read(CuiGuang.Core.TableAsset table) {");
        code.AppendLine($"        var next = new List<{row}>(table.Rows.Count);");
        code.AppendLine("        foreach (var r in table.Rows) {");
        for (int i = 0; i < sheet.Types.Length; i++)
            if (sheet.Types[i] is "Vector2" or "Vector3")
                code.AppendLine($"            var v{i} = r.Cells[{i}].Split(',');");
        code.AppendLine($"            next.Add(new {row} {{");
        for (int i = 0; i < sheet.Names.Length; i++)
            code.AppendLine($"                @{sheet.Names[i]} = {ReadCell(sheet.Types[i], i)},");
        code.AppendLine("            });");
        code.AppendLine("        }");
        code.AppendLine("        Rows = next;");
        code.AppendLine("    }");
        code.AppendLine("}");
        string first = CodeType(sheet.Types[0]);
        string pair = sheet.Types.Length > 1 ? $"XlsxData<{first},{CodeType(sheet.Types[1])},{row}>" : "";
        code.AppendLine($"public static class {row}_Query {{");
        code.AppendLine("    static long version = -1;");
        code.AppendLine($"    static List<{row}> rows;");
        code.AppendLine($"    static XlsxData<{first},{row}> one;");
        code.AppendLine("    static void EnsureLoaded() { if (version != ABMrg.IndexVersion) Update(); }");
        code.AppendLine($"    public static List<{row}> data {{ get {{ EnsureLoaded(); return rows; }} }}");
        code.AppendLine($"    public static XlsxData<{first},{row}> XlsxDataAsOneKey {{ get {{ EnsureLoaded(); return one; }} }}");
        if (pair.Length > 0)
        {
            // "Tow" is the original public API spelling. Duplicate composite
            // keys only affect callers that actually request this index.
            code.AppendLine($"    static System.Lazy<{pair}> pair;");
            code.AppendLine($"    public static {pair} XlsxDataAsTowKey {{ get {{ EnsureLoaded(); return pair.Value; }} }}");
        }
        code.AppendLine("    public static void Update() {");
        code.AppendLine($"        var next = Tool.LoadXlsxAsset<XlsxAsset_{name}>(\"XlsxAsset_{name}\").Rows;");
        code.AppendLine($"        one = new XlsxData<{first},{row}>(r => r.@{sheet.Names[0]}, next);");
        if (pair.Length > 0)
            code.AppendLine($"        pair = new(() => new {pair}(r => r.@{sheet.Names[0]}, r => r.@{sheet.Names[1]}, next));");
        code.AppendLine("        rows = next;");
        code.AppendLine("        version = ABMrg.IndexVersion;");
        code.AppendLine("    }");
        code.AppendLine("}");
        return code.ToString();
    }
}
