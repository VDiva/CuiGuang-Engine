using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CuiGuang.Tables;

// A panel hosted by the editor owns a single file. The parameterless constructor
// retains the toolbox's independent multi-file workflow and close notifications.
public sealed partial class TablesPanel
{
    sealed record PageData(string Name, string Header, string[][] Rows, string[]? Descriptions);
    readonly List<string> undo = [], redo = [];
    bool workbookAsset, rawCsv, editing, tracking, projectStyle;
    string last = "", saved = "";

    public bool ReadOnlyAsset { get; private set; }
    public bool AssetDirty() => !ReadOnlyAsset &&
        (editing || grid.CurrentItem is System.Data.DataRowView { IsEdit: true } || PendingFields() || last != saved);

    void StyleProjectPanel(Panel body)
    {
        projectStyle = true;
        var fg = Ink("#DCE0E6");
        var muted = Ink("#A4ABB7");
        var dark = Ink("#1A1C20");
        var edge = Ink("#3B414A");
        void Visit(UIElement el)
        {
            switch (el)
            {
                case Panel panel:
                    foreach (UIElement child in panel.Children) Visit(child);
                    break;
                case Border frame:
                    frame.Background = frame.Child == null ? edge : Ink("#292C32");
                    frame.BorderBrush = edge;
                    frame.CornerRadius = new(4);
                    if (frame.Child != null) Visit(frame.Child);
                    break;
                case TextBlock label:
                    label.Foreground = label.Foreground == Muted ? muted : fg;
                    break;
                case Button button:
                    button.Background = button.Background == Blue ? Ink("#8D4C27") : Ink("#363B44");
                    button.BorderBrush = edge;
                    button.Foreground = fg;
                    break;
                case TextBox input:
                    input.Foreground = fg;
                    input.Background = dark;
                    input.BorderBrush = edge;
                    break;
            }
        }
        Visit(body);
        Foreground = fg;
        Background = Ink("#23262B");
        report.Height = double.NaN;
        report.VerticalContentAlignment = VerticalAlignment.Top;
        report.Background = Ink("#292C32");
        tabs.Foreground = TextInk;
        grid.Foreground = fg;
        grid.Background = grid.RowBackground = dark;
        grid.AlternatingRowBackground = Ink("#242830");
        grid.HorizontalGridLinesBrush = grid.BorderBrush = edge;
        var header = new Style(typeof(DataGridColumnHeader));
        header.Setters.Add(new Setter(BackgroundProperty, Ink("#343A43")));
        header.Setters.Add(new Setter(ForegroundProperty, fg));
        header.Setters.Add(new Setter(BorderBrushProperty, edge));
        header.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        header.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 0, 8, 0)));
        grid.ColumnHeaderStyle = header;
    }

    public static void CreateAsset(string path)
    {
        if (Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            Workbook.Save(Catalog.Sample(), path);
        else
            Formats.Save(path, Catalog.Sample()[1].Csv(), bom: true);
    }

    void OpenAsset(string path)
    {
        pristineDemo = false;
        workbookAsset = Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
        if (workbookAsset)
        {
            sheets = Formats.Excel(path, preview: true);
            ReadOnlyAsset = !Workbook.CanRebuild(path, sheets);
            return;
        }
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("输入文件超过 16 MiB。");
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), true);
        var name = Field.SuggestName(Path.GetFileNameWithoutExtension(path));
        var records = new List<string[]>();
        int width = 0;
        foreach (var row in Formats.Csv(reader.ReadToEnd(), preserveBlankRows: true))
        {
            width = Math.Max(width, row.Length);
            if ((long)(records.Count + 1) * width > Formats.MaxCells) throw new InvalidDataException("单张表最多支持 50 万格。");
            records.Add(row);
        }
        if (records.Count != 0 && records[0].All(h => h.Contains(':')))
        {
            try
            {
                var typed = Sheet.FromRows(name, records);
                if (records[0].SequenceEqual(typed.Schema.Select(f => f.Header)))
                {
                    sheets = [typed];
                    return;
                }
            }
            catch (InvalidDataException) { /* Arbitrary CSV values remain editable. */ }
        }
        rawCsv = true;
        sheets = [Formats.AsValues(name, records)];
    }

    public void SaveAsset(string path)
    {
        if (!Commit()) throw new InvalidDataException("请结束当前单元格编辑。");
        if (PendingFields()) throw new InvalidDataException("请先点击「应用」确认字段修改。");
        if (!Path.GetExtension(path).Equals(workbookAsset ? ".xlsx" : ".csv", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("表格格式与目标扩展名不匹配。");
        if (workbookAsset)
        {
            bool exists = File.Exists(path);
            if (exists && (ReadOnlyAsset || !Workbook.CanRebuild(path, Formats.Excel(path, preview: true))))
                throw new InvalidDataException("外部工作簿只能预览，请另存为新文件。");
            if (sheets.Any(sheet => sheet.Rows().Any(row => row.All(string.IsNullOrEmpty))))
                throw new InvalidDataException("工作簿包含完全空白的数据行，请填写或删除后再保存。");
            Workbook.Save(sheets, path, exists);
        }
        else
        {
            var sheet = sheets.Single();
            if (sheet.FormulaRisk() && !Ask("有单元格可能被 Excel 识别为公式。仅在信任这些数据时继续保存原值。是否继续？"))
                throw new InvalidDataException("未保存 CSV。");
            if ((long)sheet.Data.DefaultView.Count * sheet.Schema.Length > Formats.MaxCells)
                throw new InvalidDataException("单张表最多支持 50 万格。");
            var csv = sheet.Csv();
            if (rawCsv) csv = csv[(csv.IndexOf('\n') + 1)..];
            if (Encoding.UTF8.GetByteCount(csv) + 3 > 16 * 1024 * 1024) throw new InvalidDataException("输出文件超过 16 MiB。");
            Formats.Save(path, csv, replace: true, bom: true);
        }
        RecordAsset();
        saved = last;
        unsaved.Clear();
        Result("已保存", Path.GetFileName(path));
    }

    string Snapshot() => JsonSerializer.Serialize(sheets.Select(s => new PageData(s.Name, s.Header, s.Rows().ToArray(), s.Descriptions)));

    void TrackAsset()
    {
        if (ReadOnlyAsset) return;
        grid.PreparingCellForEdit += (_, _) => editing = true;
        grid.CellEditEnding += (_, _) => editing = false;
        last = saved = Snapshot();
        tracking = true;
    }

    void RecordAsset()
    {
        if (!tracking) return;
        string now = Snapshot();
        if (last == now) return;
        redo.Clear();
        undo.Add(last);
        while (undo.Count > 1 && (undo.Count > 24 || undo.Sum(s => (long)s.Length) > 6_000_000)) undo.RemoveAt(0);
        last = now;
    }

    public void UndoAsset() => Restore(undo, redo);
    public void RedoAsset() => Restore(redo, undo);

    void Restore(List<string> from, List<string> to)
    {
        if (!tracking || !Commit()) return;
        if (PendingFields())
        {
            Result("字段定义尚未应用", "请先应用字段，或在字段输入框内撤销。", true);
            return;
        }
        if (from.Count == 0) return;
        string name = current!.Name;
        to.Add(last);
        last = from[^1];
        from.RemoveAt(from.Count - 1);
        sheets = JsonSerializer.Deserialize<PageData[]>(last)!.Select(page =>
            Sheet.FromRows(page.Name, page.Rows.Prepend(page.Header.Split(',')), page.Descriptions)).ToList();
        unsaved.Clear();
        Bind(sheets.Find(x => x.Name == name) ?? sheets[0]);
        if (last != saved) unsaved.Add(current!);
        Result("已恢复", "当前数据已恢复，请按需重新校验或模拟。");
    }
}
