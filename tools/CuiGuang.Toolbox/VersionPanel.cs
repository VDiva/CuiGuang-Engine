namespace CuiGuang.Toolbox;

sealed class VersionPanel : UserControl
{
    readonly DataGrid files = ListGrid(("状态","State",88),("路径","Path",0),("标记","Detail",102));
    readonly DataGrid logs = ListGrid(("版本","Id",86),("日期","Date",94),("作者","Author",90),("说明","Message",0));
    readonly TextBlock caption = Label("选择含 .git 或 .svn 的工作目录",14);
    readonly TextBox preview = Viewer("选择文件查看差异，支持 Ctrl / Shift 多选。\n双击历史记录可查看该版本的变更。");
    readonly TextBox message = Field(), search = Field(180), branch = Field(150);
    readonly StackPanel tools = new();
    readonly TabControl tabs = new();
    readonly TabItem history = new() { Header="  提交历史  " };
    readonly TextBlock path = Label("");
    readonly CheckBox assets = new(){ Content="仅 Assets", VerticalAlignment=VerticalAlignment.Center };
    Repository? current;
    List<Change> changes = [];
    int serial;
    bool busy;

    public VersionPanel()
    {
        path.ToolTip = "当前工作副本";
        message.ToolTip="提交说明";
        search.ToolTip="按文件路径筛选";
        search.TextChanged+=(_,_)=>Filter();
        assets.Checked+=(_,_)=>Filter(); assets.Unchecked+=(_,_)=>Filter();
        files.SelectionChanged+=async(_,_) =>
        {
            if (current == null || files.SelectedItem is not Change row || busy) return;
            int seq = ++serial;
            try
            {
                var diff=await current.Diff(row);
                if(seq==serial) Show(diff.Length==0 ? "没有可显示的文本差异。" : diff);
            }
            catch(Exception e) { if(seq==serial) Show(e.Message); }
        };
        logs.MouseDoubleClick+=async(_,_)=>{
            if (logs.SelectedItem is Revision rev && current!=null)
                await Work(async r=>Show(await r.RevisionDiff(rev)));
        };
        var submit = new DockPanel { Margin=new(0,6,0,0) };
        var send=Btn("提交所选",Submit,true);
        DockPanel.SetDock(send,Dock.Right);
        var label=Label("提交说明");
        submit.Children.Add(send); submit.Children.Add(label); submit.Children.Add(message);
        var list=new DockPanel();
        DockPanel.SetDock(submit,Dock.Bottom);
        list.Children.Add(submit); list.Children.Add(Layout(files,Row(Label("筛选"),search,assets)));
        tabs.Items.Add(new TabItem { Header="  工作区  ",Content=list });
        history.Content=Layout(logs, Row(Btn("全部历史",()=>History(null)),Label("双击版本查看差异")));
        tabs.Items.Add(history);
        var menu = Row(Btn("打开工作副本",()=>Select(Folder("选择可信的 Git 或 SVN 工作目录")),true),
            Btn("刷新",()=>Work(Refresh)), Btn("历史记录",()=>History(null)), Btn("文件历史",FileHistory),
            Btn("克隆 Git",()=>Checkout(true)), Btn("检出 SVN",()=>Checkout(false)),Btn("初始化 Git",Init));
        var right=Layout(preview,Row(Label("差异与操作结果",14),Click("复制",()=>Clipboard.SetText(preview.Text))));
        Content=Layout(Split(tabs,right,.53), menu,path,caption,tools);
        var start = Repository.Detect(Environment.CurrentDirectory);
        if(start!=null) Loaded+=Start;

        async void Start(object sender,RoutedEventArgs e) { Loaded-=Start; await Select(start!.Root); }
    }

    async Task Init()
    {
        var folder=Folder("选择新 Git 仓库位置");
        if (Repository.Detect(folder)!=null) throw new InvalidOperationException("该目录已在工作副本内。");
        if (!Ask($"在以下目录初始化 Git 仓库？\n{folder}")) return;
        await Repository.Run(folder,"git","init");
        await Select(folder);
    }
    async Task Checkout(bool git)
    {
        if (busy) return;
        var url = Field();
        var dialog = new Window { Owner=Window.GetWindow(this), WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Title=git?"克隆 Git 仓库":"检出 SVN 工作副本", Width=540, SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize };
        dialog.Content=new Border {Padding=new(20),Child=Layout(Row(Click("选择空目录",()=>dialog.DialogResult=true,true)),
            Label("仓库地址  ·  https:// 或 file:///  ·  凭据由本机客户端管理"),url)};
        if (dialog.ShowDialog()!=true) return;
        string remote = url.Text.Trim();
        if (!Uri.TryCreate(remote,UriKind.Absolute,out var uri) || uri.Scheme is not ("https" or "file" or "svn") ||
            uri.UserInfo.Length>0 || (git && uri.Scheme=="svn")) throw new InvalidDataException("请输入支持的仓库地址，请勿嵌入账号、密码。");
        string dir=Folder("选择空目录");
        if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new IOException("请选择空目录。");
        if (!Ask($"仅检出可信的仓库。\n{remote}\n→ {dir}")) return;
        IsEnabled=false;
        try { Show(git ? await Repository.Run(dir,"git","clone","--",remote,".")
            : await Repository.Run(dir,"svn","checkout","--ignore-externals","--",remote,".")); }
        finally { IsEnabled=true; }
        await Select(dir);
    }

    internal async Task Select(string folder)
    {
        var repo=Repository.Detect(folder) ?? throw new InvalidDataException("未找到 Git 或 SVN 工作副本。");
        if (busy) return;
        current=repo;
        changes=[]; Filter(); logs.ItemsSource=null; message.Clear(); search.Clear(); branch.Clear();
        assets.IsChecked=false; tools.Children.Clear();
        path.Text=repo.Root; path.ToolTip=repo.Root;
        caption.Text=repo.Client.ToUpperInvariant();
        Show("选择文件查看差异。提交仅包含选中项。");
        bool git=repo.Git;
        var buttons=Row(Btn(git?"暂存所选":"添加所选",()=>ChangeFiles(true)),Btn(git?"拉取快进":"更新工作副本",()=>Sync(false)));
        if (git)
        {
            buttons.Children.Insert(1,Btn("取消暂存",()=>ChangeFiles(false)));
            buttons.Children.Add(Btn("推送",()=>Sync(true)));
            buttons.Children.Add(Btn("分支列表",()=>Work(async r=>Show(await r.Branches()))));
            buttons.Children.Add(Label("分支")); buttons.Children.Add(branch);
            buttons.Children.Add(Btn("切换",()=>Switch(false))); buttons.Children.Add(Btn("新建",()=>Switch(true)));
        }
        else
        {
            buttons.Children.Add(Btn("锁定文件",()=>SvnLock(true)));
            buttons.Children.Add(Btn("解锁",()=>SvnLock(false)));
        }
        if(!git && Repository.Executable("TortoiseProc") != null)
        {
            buttons.Children.Add(Label("TortoiseSVN"));
            foreach(var (title,verb) in new[]{("检查修改","repostatus"),("版本日志","log"),("提交窗口","commit"),("版本库浏览","repobrowser")})
                buttons.Children.Add(Click(title,()=>Repository.Tortoise(repo.Root,verb)));
        }
        tools.Children.Add(buttons);
        await Work(Refresh);
    }

    string ChooseFile()
    {
        if(current==null) throw new InvalidOperationException("请先打开工作副本。");
        if(tabs.SelectedIndex==0 && files.SelectedItem is Change selected) return selected.Path;
        var dialog=new Microsoft.Win32.OpenFileDialog { InitialDirectory=current.Root, Title="在当前仓库内选择文件" };
        if(dialog.ShowDialog()!=true) throw new OperationCanceledException();
        var file=Path.GetRelativePath(current.Root,dialog.FileName);
        if(Path.IsPathRooted(file) || file.StartsWith("..\\",StringComparison.Ordinal))
            throw new InvalidOperationException("文件必须位于当前工作副本。");
        return file.Replace('\\','/');
    }
    Task FileHistory() => History(ChooseFile());
    Task SvnLock(bool take)
    {
        var file=ChooseFile();
        return Work(async r=>{
            if(!Ask($"{(take?"在 SVN 服务器锁定":"解除 SVN 文件锁定")}？\n{file}")) return;
            Show(await r.Lock(file,take)); await Refresh(r);
        });
    }
    Change[] Selected()
    {
        if (tabs.SelectedIndex!=0 || files.SelectedItems.Count==0) throw new InvalidOperationException("请在工作区选中变更项。");
        return files.SelectedItems.Cast<Change>().ToArray();
    }
    void Filter()
    {
        files.ItemsSource=changes.Where(c=>
            (assets.IsChecked!=true || ("/"+c.Path.Replace('\\','/')).Contains("/Assets/", StringComparison.OrdinalIgnoreCase))
            && c.Path.Contains(search.Text,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    void Show(string text)
    {
        bool scene=text.StartsWith("Git HEAD  →") || text.StartsWith("SVN BASE  →");
        preview.TextWrapping=scene?TextWrapping.Wrap:TextWrapping.NoWrap;
        preview.FontFamily=scene?new FontFamily("Microsoft YaHei UI"):new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
        preview.Text=text; preview.ScrollToHome();
    }
    internal void SelectPath(string name) => files.SelectedItem=changes.First(c=>c.Path==name);
    async Task Work(Func<Repository,Task> job)
    {
        if (busy) return;
        if(current==null) { Show("请先打开工作副本。"); return; }
        serial++; busy=true; IsEnabled=false;
        var save=caption.Text; caption.Text="正在读取或执行操作…";
        try { await job(current); }
        catch(Exception e) { Show(e.GetBaseException().Message); }
        finally { if (caption.Text=="正在读取或执行操作…") caption.Text=save; IsEnabled=true; busy=false; }
    }
    async Task Refresh(Repository r)
    {
        var state=await r.Status();
        changes=state.Changes;
        Filter(); tabs.SelectedIndex=0;
        caption.Text=$"{r.Client.ToUpperInvariant()}    ·    {state.Caption}    ·    {changes.Count} 项变更";
    }
    Task History(string? path) => Work(async r=>{
        var result=await r.History(path);
        history.Header=path==null?"  提交历史  ":"  文件历史  ";
        logs.ItemsSource=result; tabs.SelectedIndex=1;
        Show($"{path ?? r.Root}\n最近 {result.Count} 条记录。双击一行查看整个提交的差异。");
    });
    Task ChangeFiles(bool add) => Work(async r=>{
        var picked=Selected();
        if(add && r.Git && picked.Any(i=>i.State=="冲突") && !Ask("这会将选中的冲突项标记为已解决，确认已处理冲突？")) return;
        if (!r.Git && picked.Any(i=>Directory.Exists(Path.Combine(r.Root,i.Path))) && !Ask("SVN 将递归添加所选目录的内容，继续？")) return;
        await (add?r.Add(picked):r.Unstage(picked));
        Show($"已处理 {picked.Length} 项。"); await Refresh(r);
    });
    static string[] Fingerprints(Repository r,Change[] items) => items.Select(c=>{
        var path=Path.Combine(r.Root,c.Path);
        if(!File.Exists(path)) return "";
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("链接文件请使用原生客户端提交。");
        using var stream=File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }).ToArray();
    Task Submit()=>Work(async r=>{
        var picked=Selected();
        if(string.IsNullOrWhiteSpace(message.Text)) throw new InvalidOperationException("先填写提交说明。");
        var before=await Task.Run(()=>Fingerprints(r,picked));
        string names=string.Join("\n",picked.Take(10).Select(c=>c.Path))+(picked.Length>10?"\n…":"");
        if(!Ask($"{(r.Git?"提交至本地 Git 仓库":"直接提交至 SVN 服务器")}？共 {picked.Length} 项\n{r.Root}\n{names}\n\n{message.Text}")) return;
        var latest=(await r.Status()).Changes;
        if(picked.Any(c=>!latest.Contains(c)) || !Enumerable.SequenceEqual(before,await Task.Run(()=>Fingerprints(r,picked))))
            throw new InvalidOperationException("工作区状态已变化，请刷新并重新选择。");
        Show(await r.Commit(picked,message.Text)); message.Clear(); await Refresh(r);
    });
    Task Sync(bool push)=>Work(async r=>{
        if(push)
        {
            var target=await r.Destination();
            if(!Ask($"推送 {target.Branch} 至 {target.Remote}/{target.Target} 并设置上游？\n{r.Root}")) return;
            await r.Push(target); Show($"已推送至 {target.Remote}/{target.Target}。");
        }
        else
        {
            if(!Ask($"{(r.Git?"仅快进拉取 Git 变更":"更新 SVN 工作副本")}？\n{r.Root}")) return;
            Show(await r.Update());
        }
        await Refresh(r);
    });
    Task Switch(bool create)=>Work(async r=>{
        var name=branch.Text.Trim();
        if(name.Length==0 || name.StartsWith('-')) throw new ArgumentException("请填写有效的分支名。");
        if(!Ask($"{(create?"创建并切换":"切换")}至 {name}？")) return;
        await r.Branch(name,create); await Refresh(r); Show("当前分支  "+name);
    });
}
