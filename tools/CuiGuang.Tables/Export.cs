using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace CuiGuang.Tables;

internal static class Export
{
    public static string Json(List<Sheet> sheets) => JsonSerializer.Serialize(Catalog.Validate(sheets),
        new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static string Source(List<Sheet> sheets)
    {
        using var sr = new StreamReader(typeof(Export).Assembly.GetManifestResourceStream("HotConfig.cs")!);
        var sb = new StringBuilder(sr.ReadToEnd());
        void Line(string s) => sb.AppendLine(s);
        Line("\nnamespace CuiGuang.Config\n{");
        foreach (var sheet in sheets)
        {
            Line($"    public sealed class Row_{sheet.Name}\n    {{");
            foreach (var f in sheet.Schema)
            {
                Line($"        [JsonPropertyName(\"{f.Name}\")]");
                Line($"        public required {f.Kind} F_{f.Name} {{ get; init; }}");
            }
            Line("    }");
        }
        Line("    public sealed class GameData : ITableSet\n    {");
        foreach (var sheet in sheets)
        {
            Line($"        [JsonPropertyName(\"{sheet.Name}\")]");
            Line($"        public required Row_{sheet.Name}[] T_{sheet.Name} {{ get; init; }}");
        }
        Line("        public void Validate()\n        {");
        foreach (var sheet in sheets)
        {
            string s = sheet.Name;
            var key = sheet.Schema[0];
            Line($"            var keys_{s} = new HashSet<string>(StringComparer.Ordinal);");
            Line($"            if (T_{s} == null) throw new FormatException(\"{s} 不能为空。\");");
            Line($"            foreach (var row in T_{s})\n            {{");
            Line($"                if (row == null) throw new FormatException(\"{s} 存在空行。\");");
            foreach (var field in sheet.Schema.Where(x => x.Kind == "string"))
                Line($"                if (row.F_{field.Name} == null) throw new FormatException(\"{s}.{field.Name} 不可为 null。\");");
            foreach (var field in sheet.Schema.Where(x => x.Kind == "float"))
                Line($"                if (!float.IsFinite(row.F_{field.Name})) throw new FormatException(\"{s}.{field.Name} 溢出。\");");
            Line($"                string id = row.F_{key.Name}" + (key.Kind == "int" ? ".ToString(CultureInfo.InvariantCulture);" : ";"));
            Line($"                if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || !keys_{s}.Add(id)) throw new FormatException(\"{s} 主键无效或重复 \" + id);");
            Line("            }");
        }
        foreach (var sheet in sheets)
        foreach (var field in sheet.Schema.Where(x => x.Target != null))
            Line($"            foreach (var row in T_{sheet.Name}) if (!keys_{field.Target}.Contains(row.F_{field.Name})) throw new FormatException(\"{sheet.Name}.{field.Name} 引用缺失 \" + row.F_{field.Name});");
        Line("        }\n    }\n}");
        return sb.ToString();
    }
}

internal static class Balance
{
    public static string Forecast(Dictionary<string, List<Dictionary<string, object>>> db, int hp, int attack,
        int defense, int fights, int cost)
    {
        if (hp < 1 || attack < 1 || defense < 0 || fights is < 1 or > 1000000 || cost < 0)
            throw new InvalidDataException("生命与攻击必须大于 0，防御与支出不能为负，战斗次数需在 1 至 100 万之间。");
        const string hint = "需有 Enemies 表及 Hp、Attack、Armor、Gold 四个整数列。可载入示例体验。";
        if (!db.TryGetValue("Enemies", out var enemies) || enemies.Count == 0) throw new InvalidDataException(hint);
        var items = new Dictionary<string, int>();
        if (db.TryGetValue("Items", out var loot))
            foreach (var item in loot)
                if (item.TryGetValue("Id", out var id) && item.TryGetValue("Price", out var price) && price is int value
                    && item.GetValueOrDefault("Tradable") is not false)
                    items[id.ToString()!] = value;
        var lines = new List<string>();
        foreach (var enemy in enemies)
        {
            long Stat(string key) => enemy.GetValueOrDefault(key) is int n && n >= 0 ? n : throw new InvalidDataException(hint);
            long monster = Stat("Hp");
            if (monster < 1) throw new InvalidDataException("怪物生命值必须为正。");
            long hit = Math.Max(1, attack - Stat("Armor"));
            long received = Math.Max(1, Stat("Attack") - defense);
            long rounds = (monster + hit - 1) / hit;
            long remaining = hp - received * (rounds - 1);
            long gold = Stat("Gold");
            long price = items.GetValueOrDefault(enemy.GetValueOrDefault("Drop")?.ToString() ?? "");
            long net = ((remaining > 0 ? gold + price : 0) - cost) * fights;
            string outcome = remaining > 0 ? $"{rounds} 回合胜出，余 {remaining} 生命" : $"第 {(hp + received - 1) / received} 回合落败";
            lines.Add($"{enemy.GetValueOrDefault("Name") ?? enemy.Values.First()}    {outcome}\n{fights} 次净收入  {net:+#,0;-#,0;0} 金币");
        }
        return string.Join("\n\n", lines) + "\n\n每场满血先攻，最低伤害 1。胜利获得金币并出售可交易掉落物，每次尝试扣除支出。";
    }
}
