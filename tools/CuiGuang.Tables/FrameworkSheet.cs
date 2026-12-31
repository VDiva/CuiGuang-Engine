using System.Globalization;

namespace CuiGuang.Tables;

public sealed record FrameworkSheet(string Name, string[] Names, string[] Types, string[][] Rows)
{
    public static FrameworkSheet[] Read(string path)
    {
        return Formats.Excel(path, framework:true).Select(sheet =>
        {
            var data = sheet.Rows().Select(row => row.Select((value,i) =>
                Convert.ToString(sheet.Schema[i].ConvertValue(value), CultureInfo.InvariantCulture) ?? "").ToArray()).ToArray();
            return new FrameworkSheet(sheet.Name, sheet.Schema.Select(x=>x.Name).ToArray(),
                sheet.Schema.Select(x=>x.Kind).ToArray(), data);
        }).ToArray();
    }
}
