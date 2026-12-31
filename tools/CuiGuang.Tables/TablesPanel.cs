using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace CuiGuang.Tables;

public sealed partial class TablesPanel : UserControl
{
    static SolidColorBrush Ink(string color) => new((Color)ColorConverter.ConvertFromString(color));
    static readonly Brush TextInk = Ink("#172B46"), Muted = Ink("#566A85"), Blue = Ink("#1858B8"), Line = Ink("#D9E3EF");
    readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = true, CanUserDeleteRows = false, CanUserReorderColumns = false,
        CanUserSortColumns = false, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        HeadersVisibility = DataGridHeadersVisibility.Column, HorizontalGridLinesBrush = Ink("#ECF1F8"),
        AlternatingRowBackground = Ink("#F6F9FE"), RowBackground = Brushes.White, Background = Brushes.White,
        Foreground = TextInk, BorderBrush = Line, RowHeight = 34, ColumnHeaderHeight = 34,
        Margin = new(0, 10, 0, 10), EnableRowVirtualization = true
    };
    readonly ComboBox tabs = new() { DisplayMemberPath = "Name", MinWidth = 138, Height = 32, Margin = new(0,0,6,0) };
    readonly TextBox schema = Box(""), table = Box("");
    readonly TextBox health = Box("120"), attack = Box("26"), armor = Box("6"), times = Box("10"), fee = Box("2");
    readonly TextBlock count = Label("", 12), state = Label("", 12), title = Label("", 15, true);
    readonly TextBox report = new()
    {
        TextWrapping = TextWrapping.Wrap, IsReadOnly = true, Foreground = TextInk, Background = Brushes.Transparent,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(0), FontSize = 13,
        Padding = new(0), Margin = new(0,8,0,0)
    };
    List<Sheet> sheets = Catalog.Sample().ToList();
    Sheet? current;
    readonly HashSet<Sheet> unsaved = [];
    Window? host;
    bool binding, pristineDemo = true;

    public TablesPanel() : this(null) { }

    public TablesPanel(string? assetPath)
    {
        bool embedded = assetPath != null;
        if (assetPath != null) OpenAsset(assetPath);
        bool template = sheets.Any(s => s.Descriptions != null);
        Foreground = TextInk;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        var body = new DockPanel { Margin = new(12), MinWidth = 836, MinHeight = 510 };
        var commands = new WrapPanel();
        if (!embedded)
        {
            commands.Children.Add(Command("导入 Excel / CSV", Import, true));
            commands.Children.Add(Command("保存工作簿", SaveWorkbook));
            commands.Children.Add(Command("另存 CSV", SaveCsv));
        }
        commands.Children.Add(Command("校验全部", Check));
        commands.Children.Add(Command("对比旧表", Compare));
        if (!template)
        {
            commands.Children.Add(Command("生成 C# 类", () => Publish(true)));
            commands.Children.Add(Command("发布 JSON", () => Publish(false), true));
        }
        if (!embedded) commands.Children.Add(Command("载入示例", Samples));
        Put(body, commands, Dock.Top);
        var right = new DockPanel();
        var side = Card(right);
        side.Width = 278;
        side.Margin = new(12,8,0,0);
        Put(body, side, Dock.Right);
        Put(right, Label(template ? "配置表" : "战斗与收益模拟", 15, true), Dock.Top);
        Put(right, Label(template ? "保留说明、字段类型、字段名三行表头。保存 Assets/Xlsx 中的工作簿后，代码和数据会生成到 Assets/Auto/autoXlsx。" :
            "使用 Enemies 表，可关联 Items 掉落物。", 12), Dock.Top);
        var stats = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new(0,6,0,0) };
        foreach (var (name, box) in new[] { ("玩家生命",health), ("攻击",attack), ("防御",armor), ("战斗次数",times), ("每次支出",fee) })
        {
            var cell = new StackPanel { Margin = new(0,0,5,5) };
            cell.Children.Add(Label(name, 12)); cell.Children.Add(box);
            stats.Children.Add(cell);
        }
        var run = Command("模拟", Simulate, true);
        run.Margin = new(0,18,0,5);
        run.VerticalAlignment = VerticalAlignment.Bottom;
        stats.Children.Add(run);
        if (!template) Put(right, stats, Dock.Top);
        Put(right, new Border { Background = Line, Height = 1, Margin = new(0,10,0,12) }, Dock.Top);
        Put(right, title, Dock.Top);
        right.Children.Add(report);

        var left = new DockPanel();
        var content = Card(left);
        content.Margin = new(0,8,0,0);
        body.Children.Add(content);
        var tools = new WrapPanel();
        tools.Children.Add(tabs);
        if (!ReadOnlyAsset)
        {
            if (!embedded || workbookAsset)
            {
                tools.Children.Add(Command("新表", NewSheet));
                tools.Children.Add(Command("移除表", Remove));
            }
            tools.Children.Add(Command("添加行", Add));
            tools.Children.Add(Command("删除行", Delete));
        }
        count.Margin = new(4,7,0,0);
        tools.Children.Add(count);
        Put(left, tools, Dock.Top);
        Put(left, Label(ReadOnlyAsset ? "外部工作簿 · 只读预览。另存为新工作簿仅导入单元格值，不复制格式、公式或图表。" :
            template ? "双击编辑数据，首列为查询键。按 Ctrl+S 保存工作簿。" :
            rawCsv ? "普通 CSV · 首行也可编辑。Column 为临时列名，不会写入文件。" :
            "双击编辑，首列为唯一主键。保存工作簿包含全部表，CSV 仅保存当前表。", 12), Dock.Top);
        var bottom = new StackPanel();
        if (!ReadOnlyAsset) bottom.Children.Add(Label("表名与字段定义", 14, true));
        var fields = new DockPanel { Margin = new(0,6,0,0) };
        table.Width = 107;
        table.Margin = new(0,0,6,0);
        Put(fields, table, Dock.Left);
        var apply = Command("应用", Apply);
        apply.Margin = new(6,0,0,0);
        Put(fields, apply, Dock.Right);
        fields.Children.Add(schema);
        if (!ReadOnlyAsset)
        {
            bottom.Children.Add(fields);
            bottom.Children.Add(Label(rawCsv ? "用逗号增减临时字段可以调整列数。CSV 以 UTF-8 保存。" :
                template ? "支持 string、int、float、bool、long、double、Vector2、Vector3、string[]、int[]、float[]。" :
                "字段按位置保留数据。支持 string、int、float、bool 和 ref(表名)。", 12));
        }
        bottom.Children.Add(state);
        Put(left, bottom, Dock.Bottom);
        left.Children.Add(grid);
        Content = new ScrollViewer
        {
            Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        SizeChanged += (_, args) =>
        {
            body.Width = Math.Max(body.MinWidth, args.NewSize.Width - 26);
            body.Height = Math.Max(body.MinHeight, args.NewSize.Height - 26);
        };
        tabs.SelectionChanged += (_, _) =>
        {
            if (binding || tabs.SelectedItem is not Sheet item) return;
            if (!Commit() || !DiscardFields())
            {
                binding = true; tabs.SelectedItem = current; binding = false;
                return;
            }
            Show(item);
        };
        Bind(sheets[0]);
        if (embedded)
        {
            grid.IsReadOnly = ReadOnlyAsset;
            grid.CanUserAddRows = !ReadOnlyAsset;
            table.IsReadOnly = !workbookAsset;
            StyleProjectPanel(body);
            Result(ReadOnlyAsset ? "只读预览" : "已打开项目资源", ReadOnlyAsset
                ? "工作簿包含额外内容。只显示数据和已有的公式缓存值。另存为副本后可在引擎内编辑。"
                : "编辑后按 Ctrl+S 保存到项目。修改字段后请先点击「应用」。");
            TrackAsset();
            return;
        }
        Simulate();
        Loaded += (_, _) =>
        {
            var window = Window.GetWindow(this);
            if (window == null || window == host) return;
            if (host != null) host.Closing -= Closing;
            host = window;
            host.Closing += Closing;
        };
    }

    // The toolbox keeps panels alive while navigating. Continue protecting edits on other pages.
    void Closing(object? sender, System.ComponentModel.CancelEventArgs args)
    {
        if (args.Cancel || host == null) return;
        bool pending = !Commit() || PendingFields();
        if (unsaved.Count == 0 && !pending) return;
        string warning = "游戏数据表仍有未保存的修改。\n" +
            string.Join("、", unsaved.Select(s => s.Name).Take(12)) +
            (pending ? "\n当前单元格或字段定义尚未应用。" : "") +
            "\n\n确认放弃修改并关闭工具箱吗？选「否」返回并保存。";
        args.Cancel = MessageBox.Show(host, warning, "游戏数据表", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes;
    }

    static Border Card(UIElement element) => new()
    {
        Background = Brushes.White, BorderBrush = Line, BorderThickness = new(1), Padding = new(14),
        CornerRadius = new(10), Child = element
    };
    static void Put(DockPanel parent, UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        parent.Children.Add(element);
    }
    static TextBlock Label(string text, double size, bool bold = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = bold ? TextInk : Muted,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new(0,3,0,3)
    };
    static TextBox Box(string initial) => new()
    {
        Text = initial, Height = 31, VerticalContentAlignment = VerticalAlignment.Center, Padding = new(5,1,5,1),
        Background = Brushes.White, Foreground = TextInk, BorderBrush = Line
    };
    Button Command(string name, Action action, bool primary = false)
    {
        var b = new Button
        {
            Content = name, Margin = new(0,0,6,4), Height = 32, Padding = new(10,2,10,2),
            Background = primary ? Blue : Ink("#F6F9FF"), Foreground = primary ? Brushes.White : TextInk,
            BorderBrush = primary ? Blue : Line
        };
        b.Click += (_, _) =>
        {
            try
            {
                if (!Commit()) throw new InvalidDataException("请结束当前单元格编辑。");
                if (action != (Action)Apply && PendingFields())
                    throw new InvalidDataException("表名或字段定义尚未应用，请先点击「应用」或切换表格放弃更改。");
                action();
            }
            catch (Exception ex) { Result("操作未完成", ex.Message, true); }
        };
        return b;
    }
    bool Commit() => grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true);
    bool PendingFields() => current != null && (current.Header != schema.Text || current.Name != table.Text);
    bool DiscardFields() => !PendingFields() || Ask("当前字段定义尚未应用，要放弃字段修改吗？");
    bool Ask(string text) => MessageBox.Show(Window.GetWindow(this), text, "游戏数据表", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    void Result(string heading, string text, bool error = false)
    {
        title.Text = heading; report.Text = text; report.ScrollToHome();
        state.Foreground = title.Foreground = error ? Ink(projectStyle ? "#FCAC91" : "#A13B2C") : projectStyle ? Ink("#FFAA63") : Blue;
        state.Text = heading + "   ·   共 " + sheets.Count + " 张表" + (unsaved.Count == 0 ? "" : $"，{unsaved.Count} 张未保存");
    }
    void Bind(Sheet sheet)
    {
        binding = true;
        tabs.ItemsSource = null; tabs.ItemsSource = sheets;
        tabs.SelectedItem = sheet;
        binding = false;
        Show(sheet);
    }
    void Show(Sheet sheet)
    {
        if (current != null) { current.Data.RowChanged -= Changed; current.Data.RowDeleted -= Changed; }
        current = sheet;
        grid.ItemsSource = null; grid.Columns.Clear();
        var text = new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        text.Setters.Add(new Setter(MarginProperty, new Thickness(7, 0, 5, 0)));
        text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        foreach (var field in sheet.Schema)
        {
            var column = new DataGridTextColumn
            {
                Header = field.Header, Binding = new Binding($"[{field.Name}]") { Mode = BindingMode.TwoWay },
                MinWidth = 80, Width = DataGridLength.SizeToHeader, ElementStyle = text
            };
            grid.Columns.Add(column);
        }
        grid.ItemsSource = sheet.Data.DefaultView;
        sheet.Data.RowChanged += Changed; sheet.Data.RowDeleted += Changed;
        table.Text = sheet.Name; schema.Text = sheet.Header;
        count.Text = $"{sheet.Data.DefaultView.Count} 行";
    }
    void Changed(object? sender, DataRowChangeEventArgs e)
    {
        pristineDemo = false;
        if (current != null)
        {
            unsaved.Add(current);
            count.Text = $"{current.Data.DefaultView.Count} 行";
        }
        state.Foreground = projectStyle ? Ink("#FFAA63") : Blue; state.Text = "已修改   ·   请保存当前表，并重新校验或模拟";
        RecordAsset();
    }
    void Add()
    {
        var row = current!.Data.Rows.Add();
        var view = current.Data.DefaultView.Cast<DataRowView>().First(r => r.Row == row);
        grid.SelectedItem = view; grid.ScrollIntoView(view);
        grid.CurrentCell = new DataGridCellInfo(view, grid.Columns[0]);
        grid.Focus(); grid.BeginEdit();
    }
    void Delete()
    {
        var selected = grid.SelectedItems.OfType<DataRowView>().ToArray();
        if (selected.Length == 0) throw new InvalidDataException("请选择数据行。");
        if (!Ask($"从内存中移除 {selected.Length} 行数据？")) return;
        bool wasTracking = tracking;
        tracking = false;
        try { foreach (var row in selected) row.Delete(); }
        finally { tracking = wasTracking; RecordAsset(); }
    }
    void Apply()
    {
        var original = current!;
        var name = table.Text.Trim();
        if (sheets.Any(s => s != original && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("已存在同名表。");
        string[] columns = schema.Text.Split(',');
        bool shrink = columns.Length < original.Schema.Length;
        var updated = Sheet.FromRows(name, original.Rows().Select(x => x.Take(columns.Length).ToArray()).Prepend(columns), original.Descriptions);
        if (shrink && !Ask($"字段减少将移除最右侧 {original.Schema.Length - columns.Length} 列数据，继续吗？")) return;
        sheets[sheets.IndexOf(original)] = updated;
        unsaved.Remove(original);
        unsaved.Add(updated);
        pristineDemo = false;
        Bind(updated);
        RecordAsset();
        Result("已应用字段", updated.Descriptions != null ? "字段按位置更新，新增列使用字段名作为说明。" :
            "字段按位置更新。如有表名变动，请同步更新引用该表的 ref 字段。");
    }
    void Import()
    {
        var dialog = new OpenFileDialog { Filter = "数据表 (*.csv, *.xlsx)|*.csv;*.xlsx", Multiselect = true };
        if (dialog.ShowDialog() != true) return;
        var added = dialog.FileNames.SelectMany(Formats.Load).ToList();
        if (added.DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Count() != added.Count)
            throw new InvalidDataException("导入列表存在相同表名。请先更改文件名或工作表名。");
        var replaced = pristineDemo ? new List<Sheet>() : sheets.Where(s => added.Any(n => n.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (replaced.Count != 0 && !Ask($"将替换内存中的 {string.Join("、", replaced.Select(s => s.Name))}，尚未保存的更改将丢失。继续吗？")) return;
        sheets = pristineDemo ? added : sheets.Except(replaced).Concat(added).ToList();
        unsaved.ExceptWith(replaced);
        pristineDemo = false;
        Bind(added[0]);
        Result("导入完成", string.Join("\n", added.Select(s => $"{s.Name}    {s.Data.Rows.Count} 行")) +
            "\n\n切换左侧表名可查看其他表。未声明类型的列按 string 读取。");
    }
    void Remove()
    {
        if (!Ask($"从内存中移除 {current!.Name}？未保存的修改将丢失，磁盘文件保留。")) return;
        pristineDemo = false;
        unsaved.Remove(current);
        sheets.Remove(current);
        if (sheets.Count == 0) NewSheet(); else Bind(sheets[0]);
        RecordAsset();
        Result("已移除", "如该表被其他表引用，请更新字段定义。");
    }
    void NewSheet()
    {
        if (pristineDemo) sheets = [];
        pristineDemo = false;
        int i = 1;
        while (sheets.Any(x => x.Name.Equals("Table" + i, StringComparison.OrdinalIgnoreCase))) i++;
        var sheet = current?.Descriptions == null ? new Sheet("Table" + i, ["Id:string", "Name:string"])
            : new Sheet("Table" + i, ["Key:string", "Name:string"], ["主键", "名称"]);
        unsaved.Add(sheet);
        sheets.Add(sheet); Bind(sheet);
        RecordAsset();
        Result("已新建表", "修改下方表名和字段，点击「应用」后即可添加数据。");
    }
    void Samples()
    {
        if (!Ask("重新载入示例将替换内存中的全部表格，请先保存需要保留的修改。继续吗？")) return;
        unsaved.Clear();
        sheets = Catalog.Sample().ToList(); Bind(sheets[0]); pristineDemo = true; Simulate();
    }
    void SaveWorkbook()
    {
        var dialog = new SaveFileDialog { Filter = "Excel 工作簿|*.xlsx", FileName = "CuiGuangData.xlsx", OverwritePrompt = true };
        if (dialog.ShowDialog() != true) return;
        if (File.Exists(dialog.FileName) && !Ask("保存会重建工作簿。原有公式、格式、链接及其他内容不会保留。确认覆盖该文件吗？")) return;
        Workbook.Save(sheets, dialog.FileName, true);
        unsaved.Clear();
        Result("全部表已保存", dialog.FileName + "\n\n每张表保存为单独的工作表。数值与公式缓存值以文本形式保留。");
    }
    void SaveCsv()
    {
        var sheet = current!;
        if (sheet.FormulaRisk() && !Ask("内容含可能被 Excel 当作公式执行的字段。仅在确信数据可信时保存原值。继续吗？")) return;
        var d = new SaveFileDialog { Filter = "UTF-8 数据表|*.csv", FileName = sheet.Name + ".csv", OverwritePrompt = true };
        if (d.ShowDialog() != true) return;
        Formats.Save(d.FileName, sheet.Csv(), true, true);
        unsaved.Remove(sheet);
        Result("已保存当前表", d.FileName + "\n\nCSV 文件名用作表名。其他表请分别保存。");
    }
    void Check()
    {
        if (sheets.Any(s => s.Descriptions != null))
        {
            foreach (var sheet in sheets)
            {
                int number = sheet.Descriptions == null ? 2 : 4;
                foreach (var row in sheet.Rows()) FrameworkSheet.Normalize(sheet, row, number++);
            }
            Result("校验通过", "各表的查询键与字段类型有效。");
            return;
        }
        var typed = Catalog.Validate(sheets);
        Result("校验通过", string.Join("\n", typed.Select(t => $"{t.Key}    {t.Value.Count} 行")) + "\n\n字段类型、主键和跨表引用有效。");
    }
    void Compare()
    {
        var d = new OpenFileDialog { Filter = "数据表 (*.csv, *.xlsx)|*.csv;*.xlsx" };
        if (d.ShowDialog() != true) return;
        var prior = current?.Descriptions != null && Path.GetExtension(d.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            ? Formats.Excel(d.FileName, preview: true) : Formats.Load(d.FileName);
        var match = prior.Count == 1 ? prior[0] : prior.FirstOrDefault(x => x.Name == current!.Name)
            ?? throw new InvalidDataException("旧工作簿中找不到同名表。");
        var diff = current!.Compare(match).Take(501).ToArray();
        Result("旧表 → 当前表", diff.Length == 0 ? "未发现差异。" :
            string.Join("\n", diff.Take(500)) + (diff.Length > 500 ? "\n仅展示前 500 处差异。" : ""));
    }
    void Publish(bool code)
    {
        var json = Export.Json(sheets);
        var d = new SaveFileDialog
        {
            Filter = code ? "C# 脚本|*.cs" : "运行时配置|*.json",
            FileName = code ? "GameData.g.cs" : "GameData.json", OverwritePrompt = true
        };
        if (d.ShowDialog() != true) return;
        Formats.Save(d.FileName, code ? Export.Source(sheets) : json, true);
        Result(code ? "已生成数据类与加载器" : "已发布全部表", d.FileName + (code
            ? "\n\n将脚本放到项目 Assets/Scripts，另行发布 JSON。用 HotConfig<GameData>(文件路径) 创建加载器，定期调用 Poll()。"
            : "\n\n定期 Poll() 的游戏可加载新值。若表结构有变动，请重新生成 C# 类。"));
    }
    void Simulate()
    {
        int Read(TextBox field) => int.TryParse(field.Text, out var value) ? value : throw new InvalidDataException("模拟参数须为整数。");
        Result("模拟结果", Balance.Forecast(Catalog.Validate(sheets), Read(health), Read(attack), Read(armor), Read(times), Read(fee)));
    }
}

