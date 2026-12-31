using System.Data;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CuiGuang.Tables;

internal sealed record Field(string Name, string Kind, string? Target)
{
    public string Header => Name + ":" + (Target is null ? Kind : "ref(" + Target + ")");
    public static Field Parse(string spec, bool framework = false)
    {
        var parts = spec.Split(':', 2, StringSplitOptions.TrimEntries);
        ValidateName(parts[0]);
        var kind = parts.Length == 1 ? "string" : parts[1];
        if (framework) return new(parts[0], FrameworkSheet.Kind(kind) ??
            throw new InvalidDataException($"不支持的字段类型「{kind}」。"), null);
        if (kind is "int" or "float" or "string" or "bool") return new(parts[0], kind, null);
        if (kind.StartsWith("ref(", StringComparison.Ordinal) && kind.EndsWith(')'))
        {
            var name = kind[4..^1];
            ValidateName(name);
            return new(parts[0], "string", name);
        }
        throw new InvalidDataException($"列 {spec} 类型不支持。请使用 int、float、string、bool 或 ref(表名)。");
    }

    public static void ValidateName(string name)
    {
        if (!Regex.IsMatch(name, @"\A[\p{L}_][\p{L}_0-9]{0,79}\z"))
            throw new InvalidDataException($"名称「{name}」请使用中英文、下划线或数字，不能以数字开头，至多 80 字。");
    }
    public static string SuggestName(string text)
    {
        var s = Regex.Replace(text, @"[^\p{L}_0-9]", "_");
        if (s.Length == 0 || char.IsDigit(s[0])) s = "_" + s;
        return s[..Math.Min(s.Length, 80)];
    }

    public object ConvertValue(string raw)
    {
        var s = raw.Trim();
        return Kind switch
        {
            "string" => raw,
            "int" when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
            "float" when float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n) => n,
            "bool" when bool.TryParse(s, out var b) => b,
            "bool" when s == "1" => true,
            "bool" when s == "0" => false,
            _ => throw new FormatException($"「{raw}」不是有效的 {Kind} 值")
        };
    }
}

internal sealed class Sheet
{
    public string Name { get; }
    public Field[] Schema { get; }
    // Non-null only for Unity workbooks with description, type and field name rows.
    public string[]? Descriptions { get; }
    public DataTable Data { get; } = new() { Locale = CultureInfo.InvariantCulture };
    public string Header => string.Join(",", Schema.Select(f => f.Header));

    public Sheet(string name, IEnumerable<string> header, string[]? descriptions = null)
    {
        Field.ValidateName(name);
        Name = name;
        Schema = header.Select(spec => Field.Parse(spec, descriptions != null)).ToArray();
        Descriptions = descriptions == null ? null : Schema.Select((field,i) =>
            i < descriptions.Length ? descriptions[i] : field.Name).ToArray();
        if (Schema.Length is 0 or > Formats.MaxCols)
            throw new InvalidDataException($"列数须在 1 到 {Formats.MaxCols} 之间。");
        if (Descriptions == null && (Schema[0].Kind is not ("string" or "int") || Schema[0].Target != null))
            throw new InvalidDataException("首列为主键，须为 string 或 int。");
        if (Schema.DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Count() != Schema.Length)
            throw new InvalidDataException("列名重复。");
        foreach (var field in Schema) Data.Columns.Add(field.Name, typeof(string)).DefaultValue = "";
    }

    public static Sheet FromRows(string name, IEnumerable<string[]> source, string[]? descriptions = null)
    {
        using var iter = source.GetEnumerator();
        if (!iter.MoveNext()) throw new InvalidDataException(name + " 没有表头。");
        var result = new Sheet(name, iter.Current, descriptions);
        while (iter.MoveNext())
        {
            var row = iter.Current;
            if (row.Length > result.Schema.Length)
                throw new InvalidDataException($"{name} 第 {result.Data.Rows.Count + 2} 行超出列数。");
            if ((long)(result.Data.Rows.Count + 1) * result.Schema.Length > Formats.MaxCells)
                throw new InvalidDataException("单张表最多支持 50 万格。");
            result.Data.Rows.Add(row);
        }
        return result;
    }

    public IEnumerable<string[]> Rows() => Data.Rows.Cast<DataRow>().Where(x => x.RowState != DataRowState.Deleted)
        .Select(row => row.ItemArray.Select(v => v?.ToString() ?? "").ToArray());

    public string Csv()
    {
        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var text = new StringBuilder(Header).AppendLine();
        foreach (var row in Rows()) text.AppendLine(string.Join(",", row.Select(Quote)));
        return text.ToString();
    }
    public bool FormulaRisk() => Rows().Any(row => row.Any(s => s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@'
        && !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)));

    public IEnumerable<string> Compare(Sheet prior)
    {
        if (Header != prior.Header) yield return $"字段变化\n原    {prior.Header}\n现    {Header}";
        static Dictionary<string,string[]> Index(Sheet sheet)
        {
            var found = new Dictionary<string,string[]>(StringComparer.Ordinal);
            foreach (var row in sheet.Rows())
                if (string.IsNullOrWhiteSpace(row[0]) || !found.TryAdd(row[0], row))
                    throw new InvalidDataException($"{sheet.Name} 有空白或重复主键，无法逐行比较。");
            return found;
        }
        var before = Index(prior);
        var now = Index(this);
        foreach (var key in before.Keys.Except(now.Keys)) yield return $"−  删除 {key}";
        var map = Schema.Select(f => Array.FindIndex(prior.Schema, o => o.Name == f.Name)).ToArray();
        foreach (var (key, row) in now)
        {
            if (!before.TryGetValue(key, out var old)) { yield return $"+  新增 {key}"; continue; }
            for (int i = 0; i < Schema.Length; i++)
                if (map[i] >= 0 && old[map[i]] != row[i]) yield return $"~  {key} · {Schema[i].Name}    {old[map[i]]}  →  {row[i]}";
        }
    }
}

internal static class Catalog
{
    public static Sheet[] Sample() =>
    [
        Sheet.FromRows("Enemies", Formats.Csv("Id:string,Name:string,Hp:int,Attack:int,Armor:int,Gold:int,Drop:ref(Items)\nwolf,山狼,75,14,2,8,fur\ngolem,石卫,220,23,9,24,stone\nwarden,守塔人,380,35,14,40,ring")),
        Sheet.FromRows("Items", Formats.Csv("Id:string,Name:string,Price:int,Tradable:bool,Weight:float\nfur,狼皮,3,true,0.6\nstone,岩晶,11,true,1.8\nring,铜戒,32,false,0.2"))
    ];

    public static Dictionary<string,List<Dictionary<string,object>>> Validate(IEnumerable<Sheet> sheets)
    {
        var issues = new List<string>();
        void Issue(string message) { if (issues.Count < 50) issues.Add(message); }
        var all = sheets.ToList();
        var keys = new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        var typed = new Dictionary<string,List<Dictionary<string,object>>>(StringComparer.Ordinal);
        foreach (var sheet in all)
        {
            if (!keys.TryAdd(sheet.Name, new(StringComparer.Ordinal))) throw new InvalidDataException("表名重复 " + sheet.Name);
            var rows = typed[sheet.Name] = [];
            int r = 1;
            foreach (var row in sheet.Rows())
            {
                r++;
                if (string.IsNullOrWhiteSpace(row[0]) || row[0].Trim() != row[0]) Issue($"{sheet.Name} 第 {r} 行主键为空或首尾有空格");
                else if (!keys[sheet.Name].Add(row[0])) Issue($"{sheet.Name} 第 {r} 行主键重复 {row[0]}");
                var data = new Dictionary<string,object>();
                for (int i = 0; i < row.Length; ++i)
                {
                    var field = sheet.Schema[i];
                    try
                    {
                        var value = field.ConvertValue(row[i]);
                        if (i == 0 && value is int id && id.ToString(CultureInfo.InvariantCulture) != row[i])
                            Issue($"{sheet.Name} 第 {r} 行整数主键须使用标准十进制写法");
                        data.Add(field.Name, value);
                    }
                    catch (FormatException e) { Issue($"{sheet.Name} 第 {r} 行 · {field.Name}  {e.Message}"); }
                }
                rows.Add(data);
            }
        }
        foreach (var sheet in all)
        foreach (var field in sheet.Schema.Where(f => f.Target != null))
        {
            if (!keys.TryGetValue(field.Target!, out var valid)) { Issue($"{sheet.Name}.{field.Name} 找不到表 {field.Target}"); continue; }
            int r = 1;
            foreach (var row in typed[sheet.Name])
            {
                r++;
                if (!valid.Contains((string)row[field.Name])) Issue($"{sheet.Name} 第 {r} 行 · {field.Name}  {field.Target} 中没有主键「{row[field.Name]}」");
            }
        }
        if (issues.Count > 0) throw new InvalidDataException("校验失败，最多显示 50 处问题\n\n" + string.Join("\n", issues));
        return typed;
    }
}
