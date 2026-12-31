using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace CuiGuang.Tables;

// Every editable value is a string. Saving explicit inline strings preserves leading zeros
// and keeps data that starts with '=' from turning into active spreadsheet formulas.
internal static class Workbook
{
    static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    static readonly XNamespace Mime = "http://schemas.openxmlformats.org/package/2006/content-types";

    static string Column(int index) => index < 26 ? ((char)('A' + index)).ToString()
        : Column(index / 26 - 1) + (char)('A' + index % 26);

    public static void Save(IReadOnlyList<Sheet> all, string path, bool replace = false)
    {
        if (all.Any(x => x.Name.Length > 31 || x.Name.Equals("History", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Excel 工作表名不能超过 31 个字符或使用保留名称 History。请缩短表名或分表保存 CSV。");
        if (all.Any(x => ((long)x.Data.DefaultView.Count + (x.Descriptions == null ? 1 : 3)) * x.Schema.Length > Formats.MaxCells))
            throw new InvalidDataException("单个 Excel 工作表不能超过 50 万格。请拆分数据。");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create)) Write(zip, all);
            using (var check = ZipFile.OpenRead(temporary))
            {
                if (new FileInfo(temporary).Length > 16L * 1024 * 1024 ||
                    check.Entries.Any(x => x.Length > 32L * 1024 * 1024) ||
                    check.Entries.Sum(x => x.Length) > 64L * 1024 * 1024)
                    throw new InvalidDataException("工作簿过大，超出导入限制。请拆分保存。");
            }
            File.Move(temporary, path, replace);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    // Only treat the file as editable if the exporter reproduces every part.
    // Checking extension/producer alone could discard formulas, styles or drawings.
    internal static bool CanRebuild(string path, IReadOnlyList<Sheet> sheets)
    {
        using var source = ZipFile.OpenRead(path);
        if (source.Entries.Count != sheets.Count + 4) return false;
        using var buffer = new MemoryStream();
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, true)) Write(output, sheets);
        buffer.Position = 0;
        using var expected = new ZipArchive(buffer, ZipArchiveMode.Read);
        var left = new byte[32768];
        var right = new byte[left.Length];
        foreach (var part in expected.Entries)
        {
            var input = source.GetEntry(part.FullName);
            if (input == null || input.Length != part.Length) return false;
            using var a = input.Open();
            using var b = part.Open();
            for (long remaining = part.Length; remaining > 0; remaining -= left.Length)
            {
                int count = (int)Math.Min(remaining, left.Length);
                a.ReadExactly(left, 0, count);
                b.ReadExactly(right, 0, count);
                if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
            }
        }
        return true;
    }

    static void Write(ZipArchive zip, IReadOnlyList<Sheet> all)
    {
        void Xml(string name, XElement root)
        {
            using var stream = zip.CreateEntry(name).Open();
            root.Save(stream, SaveOptions.DisableFormatting);
        }
        XElement Link(int i, string type, string target) => new(Package + "Relationship",
            new XAttribute("Id", "rId" + i), new XAttribute("Type", Rel.NamespaceName + "/" + type), new XAttribute("Target", target));
        const string prefix = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
        XElement Part(string filename, string type) => new(Mime + "Override", new XAttribute("PartName", filename),
            new XAttribute("ContentType", prefix + type + "+xml"));
        var types = new XElement(Mime + "Types",
            new XElement(Mime + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Mime + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Part("/xl/workbook.xml", "sheet.main"));
        Xml("_rels/.rels", new XElement(Package + "Relationships", Link(1, "officeDocument", "xl/workbook.xml")));
        var rels = new XElement(Package + "Relationships");
        var sheets = new XElement(Main + "sheets");
        for (int i = 1; i <= all.Count; i++)
        {
            var data = all[i-1];
            string file = $"worksheets/sheet{i}.xml";
            types.Add(Part("/xl/" + file, "worksheet"));
            rels.Add(Link(i, "worksheet", file));
            sheets.Add(new XElement(Main + "sheet", new XAttribute("name", data.Name), new XAttribute("sheetId", i), new XAttribute(Rel + "id", "rId" + i)));
            using var stream = zip.CreateEntry("xl/" + file).Open();
            using var writer = XmlWriter.Create(stream, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize });
            writer.WriteStartElement("worksheet", Main.NamespaceName);
            writer.WriteStartElement("sheetData", Main.NamespaceName);
            int r = 0;
            var content = data.Descriptions == null
                ? data.Rows().Prepend(data.Schema.Select(x => x.Header).ToArray())
                : data.Rows().Prepend(data.Schema.Select(x => x.Name).ToArray())
                    .Prepend(data.Schema.Select(x => x.Kind).ToArray()).Prepend(data.Descriptions);
            foreach (var row in content)
            {
                writer.WriteStartElement("row", Main.NamespaceName);
                writer.WriteAttributeString("r", (++r).ToString());
                for (int col = 0; col < row.Length; col++)
                {
                    if (row[col].Length > 32767) throw new InvalidDataException($"{data.Name} 的 {Column(col)}{r} 超过 Excel 单元格长度。");
                    writer.WriteStartElement("c", Main.NamespaceName);
                    writer.WriteAttributeString("r", Column(col) + r);
                    writer.WriteAttributeString("t", "inlineStr");
                    writer.WriteStartElement("is", Main.NamespaceName);
                    writer.WriteStartElement("t", Main.NamespaceName);
                    writer.WriteAttributeString("xml", "space", XNamespace.Xml.NamespaceName, "preserve");
                    writer.WriteString(row[col]);
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        Xml("xl/workbook.xml", new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel), sheets));
        Xml("xl/_rels/workbook.xml.rels", rels);
        Xml("[Content_Types].xml", types);
    }
}

