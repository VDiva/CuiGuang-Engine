using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace CuiGuang.Tables;

internal static class Formats
{
    internal const int MaxCols = 256, MaxCells = 500_000;
    const int FileLimit = 16 * 1024 * 1024;

    public static List<Sheet> Load(string file)
    {
        if (new FileInfo(file).Length > FileLimit) throw new InvalidDataException("输入文件超过 16 MiB。");
        if (Path.GetExtension(file).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return Excel(file);
        using var stream = new StreamReader(file, new UTF8Encoding(false, true), true);
        return [Sheet.FromRows(Field.SuggestName(Path.GetFileNameWithoutExtension(file)), Csv(stream.ReadToEnd()))];
    }

    public static IEnumerable<string[]> Csv(string text, bool preserveBlankRows = false)
    {
        int i = 0;
        var row = new List<string>();
        while (i < text.Length)
        {
            if (row.Count == 0 && text[i] is '\r' or '\n')
            {
                if (text[i++] == '\r' && i < text.Length && text[i] == '\n') i++;
                if (preserveBlankRows) yield return [""];
                continue;
            }
            string cell;
            if (text[i] == '"')
            {
                i++;
                var sb = new StringBuilder();
                for (;;)
                {
                    if (i == text.Length) throw new InvalidDataException("CSV 引号未闭合。");
                    char c = text[i++];
                    if (c != '"') { sb.Append(c); continue; }
                    if (i == text.Length || text[i] != '"') break;
                    sb.Append('"'); i++;
                }
                if (i < text.Length && text[i] is not (',' or '\r' or '\n')) throw new InvalidDataException("CSV 引号后应为分隔符或换行。");
                cell = sb.ToString();
            }
            else
            {
                int start = i;
                while (i < text.Length && text[i] is not (',' or '\r' or '\n'))
                {
                    if (text[i] == '"') throw new InvalidDataException("CSV 字段内出现未转义的引号。");
                    i++;
                }
                cell = text[start..i];
            }
            row.Add(cell);
            if (row.Count > MaxCols) throw new InvalidDataException("表格超过 256 列。");
            if (i < text.Length && text[i] == ',')
            {
                if (++i < text.Length) continue;
                row.Add("");
            }
            if (i < text.Length && text[i++] == '\r' && i < text.Length && text[i] == '\n') i++;
            yield return row.ToArray();
            row.Clear();
        }
    }

    internal static List<Sheet> Excel(string file, bool preview = false, bool framework = false)
    {
        if (new FileInfo(file).Length > FileLimit) throw new InvalidDataException("输入文件超过 16 MiB。");
        // Excel and WPS may keep the saved file open while the editor reimports it.
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        long budget = 64L * 1024 * 1024;
        XDocument Read(string path)
        {
            var entry = zip.GetEntry(path) ?? throw new InvalidDataException("Excel 缺少工作簿内容 " + path);
            if ((budget -= entry.Length) < 0) throw new InvalidDataException("Excel 解压数据超过 64 MiB。");
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024
            });
            return XDocument.Load(reader);
        }
        var wb = Read("xl/workbook.xml");
        var ns = wb.Root!.Name.Namespace;
        var relationships = Read("xl/_rels/workbook.xml.rels").Root!.Elements()
            .Where(x => (string?)x.Attribute("TargetMode") != "External" &&
                        ((string?)x.Attribute("Type"))?.EndsWith("/worksheet", StringComparison.Ordinal) == true)
            .ToDictionary(x => (string)x.Attribute("Id")!, x => (string)x.Attribute("Target")!);
        string Rich(XElement element) => string.Concat(element.Descendants(ns + "t").Select(x => x.Value));
        var strings = zip.GetEntry("xl/sharedStrings.xml") == null ? [] :
            Read("xl/sharedStrings.xml").Descendants(ns + "si").Select(Rich).ToArray();
        var results = new List<Sheet>();
        foreach (var item in wb.Descendants(ns + "sheet"))
        {
            string id = item.Attributes().First(a => a.Name.LocalName == "id").Value;
            if (!relationships.TryGetValue(id, out string? target)) continue;
            var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
            var doc = Read(path);
            var name = Field.SuggestName((string)item.Attribute("name")!);
            var numbers = new List<int>();
            var rows = Rows(doc, numbers, name).ToList();
            if (rows.Count == 0) continue;
            try
            {
                results.Add(framework || preview && FrameworkSheet.IsTemplate(rows, numbers)
                    ? FrameworkSheet.Parse(name, rows, numbers, framework)
                    : Sheet.FromRows(name, rows));
            }
            catch (InvalidDataException) when (preview) { results.Add(AsValues(name, rows)); }
        }
        if (results.Count == 0) throw new InvalidDataException("工作簿无数据。");
        return results;

        IEnumerable<string[]> Rows(XDocument doc, List<int> numbers, string name)
        {
            int cells = 0, number = 0;
            foreach (var row in doc.Descendants(ns + "row"))
            {
                number = int.TryParse((string?)row.Attribute("r"), out var indexInFile) ? indexInFile : number + 1;
                var values = new List<string>();
                foreach (var c in row.Elements(ns + "c"))
                {
                    var address = (string?)c.Attribute("r");
                    int col = 0;
                    if (address != null)
                    {
                        foreach (char ch in address.TakeWhile(char.IsAsciiLetter))
                        {
                            col = col * 26 + char.ToUpperInvariant(ch) - 'A' + 1;
                            if (col > MaxCols) throw new InvalidDataException("Excel 超过 256 列。");
                        }
                    }
                    else col = values.Count + 1;
                    if (col <= values.Count || col > MaxCols) throw new InvalidDataException("Excel 列号异常。");
                    string? raw = c.Element(ns + "v")?.Value;
                    if (raw == null && c.Element(ns + "f") is { } formula)
                    {
                        if (!preview) throw new InvalidDataException($"{name} 公式 {address} 没有缓存值，请先在 Excel 中计算并保存。");
                        raw = "=" + formula.Value;
                    }
                    string v = ((string?)c.Attribute("t")) switch
                    {
                        "s" when int.TryParse(raw, out int index) && index >= 0 && index < strings.Length => strings[index],
                        "e" when preview => raw ?? "#ERROR!",
                        "s" or "e" => throw new InvalidDataException($"{name} Excel 单元格错误 {address}"),
                        "inlineStr" => Rich(c),
                        "b" => raw == "1" ? "true" : "false",
                        _ => raw ?? ""
                    };
                    while (values.Count < col-1) values.Add("");
                    values.Add(v);
                }
                while (values.Count != 0 && values[^1] == "") values.RemoveAt(values.Count-1);
                if (values.Count == 0) continue;
                if ((cells += values.Count) > MaxCells) throw new InvalidDataException("Excel 单表超过 50 万格。");
                numbers.Add(number);
                yield return values.ToArray();
            }
        }
    }

    internal static Sheet AsValues(string name, List<string[]> rows)
    {
        int count = rows.Count == 0 ? 1 : rows.Max(r => r.Length);
        var header = Enumerable.Range(1, count).Select(i => "Column" + i).ToArray();
        return Sheet.FromRows(name, rows.Prepend(header));
    }

    public static void Save(string path, string contents, bool replace = false, bool bom = false)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, contents, new UTF8Encoding(bom));
            File.Move(temp, path, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
