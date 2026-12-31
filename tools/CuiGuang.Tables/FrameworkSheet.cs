using System.Globalization;
using System.IO;

namespace CuiGuang.Tables;

public sealed record FrameworkSheet(string Name, string[] Names, string[] Types, string[][] Rows)
{
    public string[] Descriptions { get; init; } = [];
    public static void CreateTemplate(string path)
    {
        var sheet = new Sheet("Sheet1", ["Key:string", "Name:string", "Count:int", "Rate:float", "Enabled:bool"],
            ["主键", "名称", "数量", "倍率", "是否启用"]);
        sheet.Data.Rows.Add("Test", "示例物品", "10", "1.5", "true");
        Workbook.Save([sheet], path);
    }

    public static FrameworkSheet[] Read(string path) =>
        Formats.Excel(path, framework:true).Select(sheet => new FrameworkSheet(sheet.Name,
            sheet.Schema.Select(x => x.Name).ToArray(), sheet.Schema.Select(x => x.Kind).ToArray(),
            sheet.Rows().ToArray()) { Descriptions = sheet.Descriptions ?? [] }).ToArray();

    // Only these canonical types can reach generated C#.
    internal static string? Kind(string type) => type.Trim().ToLowerInvariant() switch
    {
        "string" or "str" or "text" => "string",
        "int" or "int32" => "int",
        "boolean" or "bool" => "bool",
        "float" or "single" => "float",
        "long" or "int64" => "long",
        "double" => "double",
        "vector2" => "Vector2",
        "vector3" => "Vector3",
        "string[]" => "string[]",
        "int[]" => "int[]",
        "float[]" => "float[]",
        _ => null
    };

    internal static bool IsTemplate(List<string[]> rows, List<int> numbers)
    {
        // In native workbooks the first data row may itself be the word "string".
        // Descriptions with colons count as a native header only if every field parses.
        if (numbers[0] == 1 && rows[0].Any(cell => cell.Contains(':')))
        {
            try
            {
                foreach (var cell in rows[0]) Field.Parse(cell);
                return false;
            }
            catch (InvalidDataException) { }
        }
        int i = numbers.IndexOf(2);
        return i >= 0 && i+1 < rows.Count && numbers[i+1] == 3 && rows[i].All(cell => Kind(cell) != null);
    }

    internal static Sheet Parse(string name, List<string[]> rows, List<int> numbers, bool convert)
    {
        InvalidDataException Error(int row, int col, string why) =>
            new($"{name} 第 {row} 行、第 {col+1} 列，{why}");
        bool unity = IsTemplate(rows, numbers) || !rows[0].Any(cell => cell.Contains(':'));
        int fields = unity ? numbers.IndexOf(3) : 0;
        int types = unity ? numbers.IndexOf(2) : 0;
        if (fields < 0 || types < 0)
            throw Error(types < 0 ? 2 : 3, 0, "请检查说明、字段类型、字段名三行表头。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var header = new string[Math.Max(rows[fields].Length, rows[types].Length)];
        for (int i = 0; i < header.Length; i++)
        {
            string spec = rows[fields].ElementAtOrDefault(i)?.Trim() ?? "";
            if (unity)
            {
                string rawType = rows[types].ElementAtOrDefault(i) ?? "";
                string type = Kind(rawType) ?? throw Error(2, i, $"不支持的字段类型「{rawType}」。");
                spec += ":" + type;
            }
            try
            {
                var field = Field.Parse(spec, unity);
                if (!names.Add(field.Name)) throw new InvalidDataException($"重复字段名「{field.Name}」。");
                header[i] = field.Header;
            }
            catch (InvalidDataException ex) { throw Error(numbers[fields], i, ex.Message); }
        }
        string[]? comments = unity ? (numbers[0] == 1 ? rows[0] : []) : null;
        var sheet = new Sheet(name, header, comments);
        for (int r = fields + 1; r < rows.Count; r++)
        {
            if (rows[r].Length > header.Length) throw Error(numbers[r], header.Length, "数据超出字段列数。");
            if ((long)(r-fields) * header.Length > Formats.MaxCells) throw new InvalidDataException($"{name} 超过 50 万格。");
            sheet.Data.Rows.Add(convert ? Normalize(sheet, rows[r], numbers[r]) : rows[r]);
        }
        return sheet;
    }

    internal static string[] Normalize(Sheet sheet, string[] row, int number)
    {
        var result = new string[sheet.Schema.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var field = sheet.Schema[i];
            string raw = i < row.Length ? row[i] : "";
            try
            {
                if (i == 0 && string.IsNullOrWhiteSpace(raw)) throw new FormatException("主键不能为空。");
                result[i] = NormalizeValue(field, raw, sheet.Descriptions != null);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw new InvalidDataException($"{sheet.Name} 第 {number} 行、第 {i+1} 列 {field.Header}，{ex.Message}");
            }
        }
        return result;
    }

    static string NormalizeValue(Field field, string raw, bool unity)
    {
        var culture = CultureInfo.InvariantCulture;
        string Single(string text) => float.TryParse(text, NumberStyles.Float, culture, out float value) && float.IsFinite(value)
            ? value.ToString(culture) : throw new FormatException($"「{text}」不是有效的 float 值。");
        switch (field.Kind)
        {
            case "string": case "string[]": return raw;
            case "int[]": return raw == "" ? "" : string.Join(",", raw.Split(',').Select(s => int.Parse(s, culture).ToString(culture)));
            case "float[]": return raw == "" ? "" : string.Join(",", raw.Split(',').Select(Single));
            case "Vector2": case "Vector3":
                int size = field.Kind == "Vector2" ? 2 : 3;
                if (raw == "") return size == 2 ? "0,0" : "0,0,0";
                var parts = raw.Split(',');
                if (parts.Length != size) throw new FormatException($"需要 {size} 个用英文逗号分隔的分量。");
                return string.Join(",", parts.Select(Single));
            case "long": return raw == "" ? "0" : long.Parse(raw, culture).ToString(culture);
            case "double":
                if (raw == "") return "0";
                if (double.TryParse(raw, NumberStyles.Float, culture, out double n) && double.IsFinite(n)) return n.ToString(culture);
                throw new FormatException($"「{raw}」不是有效的 double 值。");
            default:
                return Convert.ToString(field.ConvertValue(unity && raw == "" ? "0" : raw), culture) ?? "";
        }
    }
}
