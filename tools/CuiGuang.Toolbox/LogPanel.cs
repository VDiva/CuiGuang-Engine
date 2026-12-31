using System.Text;
using System.Text.RegularExpressions;

namespace CuiGuang.Toolbox;

internal sealed class LogPanel : UserControl
{
    const int MaxBytes = 8 * 1024 * 1024, MaxLines = 50000;
    const string FileTypes = "日志和报告|*.log;*.txt|日志|*.log|文本|*.txt";
    static readonly string Reports = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CuiGuang", "Toolbox", "Reports");
    static readonly Regex Stamp = MatchPattern(@"^\s*\[?(?:\d{4}[-/]\d\d[-/]\d\d[T ]+)?\d\d:\d\d:\d\d(?:[.,]\d+)?(?:Z|[+-]\d\d:\d\d)?\]?\s*");
    static readonly Regex Exit = MatchPattern(@"(?:\bexit\s*code|退出(?:代)?码)\s*[:：=]?\s*(-?\d+)");
    static readonly Regex Severe = MatchPattern(@"\b(?:fatal|crash|panic|unhandled)\b|崩溃|未处理的异常|异常退出");
    static readonly Regex Error = MatchPattern(@"\b(?:[\w.]*Exception|error|err|failed|failure)\b|异常|失败|错误|缺失|无法|未找到");
    static readonly Regex Warning = MatchPattern(@"\b(?:warn|warning)\b|警告|注意|回退|已恢复");
    static readonly string[] Levels = ["全部级别", "崩溃", "错误", "警告", "信息"];
    static Regex MatchPattern(string pattern) => new(pattern,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    sealed record Source(string File, DateTime Time, string Origin)
    {
        public string Caption => $"{Time:MM-dd HH:mm}   {Origin}   {Path.GetFileName(File)}";
    }
    sealed record Entry(int Line, string Level, string Text, string Key);
    sealed record Snapshot(List<Entry> Items, bool Truncated, string Original = "");
    sealed record Group(Entry Entry, int Count, int LastLine)
    {
        public string Level => Entry.Level;
        public int Line => Entry.Line;
        public string Message => Entry.Key.Split('\n', 2)[0];
        public string Detail => (Count == 1 ? $"第 {Line} 行" : $"首次第 {Line} 行    最后第 {LastLine} 行    共 {Count} 次") +
            "    " + Level + "\n\n" + Entry.Text;
    }

    readonly ComboBox recent = new() { DisplayMemberPath = "Caption", Width = 365, Margin = new(0,4,8,4) };
    readonly ComboBox level = new() { ItemsSource = Levels, SelectedIndex = 0, Width = 110, Margin = new(0,4,8,4) };
    readonly TextBox search = Field(220);
    readonly TextBlock fileName = Label(""), info = Label("", 14);
    readonly CheckBox grouped = new() { Content = "合并重复消息", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    readonly DataGrid events = ListGrid(("级别","Level",64), ("行号","Line",70), ("次数","Count",60), ("消息","Message",0));
    readonly TextBox details = Viewer();
    readonly HashSet<string> manual = new(StringComparer.OrdinalIgnoreCase);
    Snapshot snapshot = new([], false);
    List<Group> visible = [];
    int serial;
    bool updating;

    public LogPanel()
    {
        var toolbar = Row(Btn("打开日志", () => Refresh(Open("选择日志或崩溃报告", FileTypes)), true),
            recent, Btn("重新读取", () => Refresh((recent.SelectedItem as Source)?.File)),
            Btn("最近报告", () => Refresh(null, reportsOnly:true)), Click("导出筛选结果", SaveFiltered));
        var options = Row(Label("搜索"), search, level, grouped);
        var right = Layout(details, Row(Label("事件详情",14), Click("复制详情", () =>
        {
            if (events.SelectedItem is Group) Clipboard.SetText(details.Text);
        }), Click("显示原文", () =>
        {
            if (snapshot.Items.Count == 0) return;
            details.Text = snapshot.Original;
            details.ScrollToHome();
        })));
        details.TextWrapping = TextWrapping.Wrap;
        info.ToolTip = "级别依据关键词和退出码推断。非零退出码归为错误，不能单独证明进程崩溃。";
        details.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        events.SelectionMode = DataGridSelectionMode.Single;
        Content = Layout(Split(Layout(events, options), right, .57), toolbar, fileName, info);
        recent.SelectionChanged += async (_,_) => { if (!updating && recent.SelectedItem is Source item) await Read(item); };
        events.SelectionChanged += (_,_) => ShowSelected();
        events.MouseDoubleClick += (_,_) => ShowSelected();
        search.TextChanged += (_,_) => Filter();
        level.SelectionChanged += (_,_) => Filter();
        grouped.Checked += (_,_) => Filter();
        grouped.Unchecked += (_,_) => Filter();
        Loaded += OnLoaded;
    }
    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try { await Refresh(null); }
        catch (Exception ex) { details.Text = ex.Message; }
    }

    static IEnumerable<string> LocalFiles(string path, string pattern)
    {
        try
        {
            return Directory.GetFiles(path, pattern, new EnumerationOptions
                { IgnoreInaccessible=true, AttributesToSkip=FileAttributes.ReparsePoint });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
    async Task Refresh(string? selected, bool reportsOnly = false)
    {
        if (selected != null && !reportsOnly && recent.Items.OfType<Source>().All(x => x.File != selected))
            manual.Add(selected);
        var reports = LocalFiles(Reports,"*.log").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = reports.Concat(LocalFiles(Path.GetTempPath(), "CuiGuangPlayer-*.log")).Concat(manual)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists)
            .Select(x => new Source(x,File.GetLastWriteTime(x), reports.Contains(x) ? "运行报告" : manual.Contains(x) ? "本地文件" : "播放器"))
            .OrderByDescending(x => x.Time).ToList();
        var next = reportsOnly ? files.FirstOrDefault(x => reports.Contains(x.File)) :
            files.FirstOrDefault(x => x.File.Equals(selected,StringComparison.OrdinalIgnoreCase)) ?? files.FirstOrDefault();
        if (reportsOnly && next == null) { Alert("尚未找到启动器生成的退出报告。\n" + Reports); return; }
        updating = true;
        recent.ItemsSource = files;
        recent.SelectedItem = next;
        updating = false;
        if (next != null) { await Read(next); return; }
        serial++;
        snapshot = new([],false);
        Filter();
        fileName.Text = "暂未发现日志。可打开本地 .log 或 .txt 文件。";
        details.Text = "自动扫描播放器和启动器输出\n\n" + Path.Combine(Path.GetTempPath(),"CuiGuangPlayer-*.log") +
            "\n\n" + Path.Combine(Reports,"*.log") + "\n\n日志只在本机查看。读取后可通过级别和关键词过滤，双击一行查看调用栈。";
    }
    async Task Read(Source source)
    {
        int request = ++serial;
        fileName.Text = source.File;
        fileName.ToolTip = source.File;
        snapshot = new([], false);
        search.Clear(); level.SelectedIndex = 0; Filter();
        info.Text = "正在读取…";
        try
        {
            var content = await Task.Run(() => ReadFile(source.File));
            if (request != serial) return;
            snapshot = content;
            Filter();
        }
        catch (Exception ex)
        {
            if (request == serial) { info.Text = "日志读取失败"; details.Text = ex.Message; }
        }
    }
    static Snapshot ReadFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool truncated = file.Length > MaxBytes;
        int size = (int)Math.Min(file.Length,MaxBytes);
        var data = new byte[size];
        Encoding encoding = Encoding.UTF8;
        if (truncated)
        {
            Span<byte> bom = stackalloc byte[2];
            file.ReadExactly(bom);
            if (bom[0]==255 && bom[1]==254) encoding = Encoding.Unicode;
            if (bom[0]==254 && bom[1]==255) encoding = Encoding.BigEndianUnicode;
            file.Position = file.Length - size;
        }
        file.ReadExactly(data);
        using var reader = new StreamReader(new MemoryStream(data), encoding, detectEncodingFromByteOrderMarks:true);
        var tail = new Queue<string>();
        bool dropped = truncated;
        if (truncated)
        {
            var first = reader.ReadLine();
            if (reader.EndOfStream && first != null) tail.Enqueue(first);
        }
        while (reader.ReadLine() is { } line)
        {
            if (tail.Count == MaxLines) { tail.Dequeue(); dropped = true; }
            tail.Enqueue(line);
        }
        var items = new List<Entry>();
        var message = new StringBuilder();
        int number = 0, start = 0;
        void Flush()
        {
            if (message.Length == 0) return;
            string original = message.ToString();
            string key = Stamp.Replace(original,"",1);
            items.Add(new Entry(start, Classify(key), original, key));
            message.Clear();
        }
        foreach (string line in tail)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var s = line.TrimStart();
            if (message.Length > 0 && (s.StartsWith("at ",StringComparison.Ordinal) || s.StartsWith("在 ",StringComparison.Ordinal) ||
                s.StartsWith("---", StringComparison.Ordinal) || s.StartsWith("内部异常",StringComparison.Ordinal)))
                message.Append('\n').Append(line);
            else { Flush(); start = number; message.Append(line); }
        }
        Flush();
        return new(items,dropped,string.Join("\n",tail));
    }
    static string Classify(string text)
    {
        var code = Exit.Match(text);
        if (code.Success && code.Groups[1].Value != "0") return "错误";
        return Severe.IsMatch(text) ? "崩溃" : Error.IsMatch(text) ? "错误" : Warning.IsMatch(text) ? "警告" : "信息";
    }
    static List<Group> Select(Snapshot input, int level, string term, bool grouped)
    {
        var entries = input.Items.Where(e => (level <= 0 || e.Level == Levels[level]) &&
            e.Text.Contains(term, StringComparison.OrdinalIgnoreCase));
        return grouped
            ? entries.GroupBy(e => e.Key, StringComparer.Ordinal)
                .Select(g => new Group(g.First(),g.Count(),g.Last().Line)).OrderByDescending(g => g.Count).ToList()
            : entries.Select(e => new Group(e,1,e.Line)).ToList();
    }
    void Filter()
    {
        visible = Select(snapshot, level.SelectedIndex, search.Text.Trim(), grouped.IsChecked == true);
        events.ItemsSource = visible;
        var totals = snapshot.Items.GroupBy(e => e.Level).ToDictionary(g => g.Key, g => g.Count());
        info.Text = $"共 {snapshot.Items.Count:N0} 条    崩溃 {totals.GetValueOrDefault("崩溃")}    错误 {totals.GetValueOrDefault("错误")}    警告 {totals.GetValueOrDefault("警告")}" +
            $"    显示 {visible.Count:N0} 行" + (snapshot.Truncated ? "    仅读取末尾 8 MiB / 5 万行，行号从截取处起算" : "");
        if (visible.Count != 0)
        {
            var top = visible.FirstOrDefault(g => g.Level is "崩溃" or "错误") ?? visible[0];
            events.SelectedItem = top;
            events.ScrollIntoView(top);
        }
        ShowSelected();
    }
    void ShowSelected()
    {
        details.Text = events.SelectedItem is Group selected ? selected.Detail :
            snapshot.Items.Count == 0 ? "暂无可显示事件。" : "没有符合筛选条件的事件。";
        details.ScrollToHome();
    }
    void SaveFiltered()
    {
        if (visible.Count == 0) throw new InvalidOperationException("没有可导出的筛选结果。");
        var file = Save("淬光日志分析.txt","文本文件|*.txt");
        using var stream = new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(true));
        stream.WriteLine(info.Text);
        foreach (var row in visible) { stream.WriteLine(); stream.WriteLine(row.Detail); }
    }

    public static void SelfTest(string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        string path = Path.Combine(tempDir, "test-"+Guid.NewGuid().ToString("N")+".log");
        using (var file = new FileStream(path,FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
        {
            using var w = new StreamWriter(file,Encoding.UTF8);
            w.WriteLine("01:20:01 [WARN] 资源回退");
            w.WriteLine("01:20:02 [WARN] 资源回退");
            w.WriteLine("System.InvalidOperationException: 错误");
            w.WriteLine("   at Demo.Update()");
            w.WriteLine("ExitCode=0");
            w.WriteLine("ExitCode=-1");
            w.WriteLine("FATAL: Unhandled exception");
            w.Flush();
            var sample = ReadFile(path);
            if (sample.Items.Count != 6 || sample.Truncated || Select(sample, 0, "",true).Count != 5 ||
                Select(sample, 3, "WARN", true).Single().Count != 2 || Select(sample, 2, "update", false).Single().Line != 3 ||
                Select(sample, 2, "", false).Count != 2 || Select(sample,1,"",false).Count != 1 ||
                Select(sample,4,"",false).Single().Entry.Text != "ExitCode=0")
                throw new InvalidDataException("日志筛选、分组或异常堆栈识别失败。");
        }
    }
}

