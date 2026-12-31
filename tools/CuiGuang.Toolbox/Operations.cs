using System.Diagnostics;
using System.Text;

namespace CuiGuang.Toolbox;

sealed class ProjectPanel : UserControl
{
    readonly TextBox output=Viewer("选择同一场景的两个版本，或两份预制体，查看对象、组件和网格变更。\n\n备份会写入新文件，恢复会在所选目录中新建子目录。");
    readonly TextBox from=Field(), to=Field();
    const string Documents="场景和预制体|*.cgs;*.prefab";
    const string Backup="淬光项目备份|*.cgbak";
    public ProjectPanel()
    {
        var compare=Row(Btn("比较文件",()=>Run(()=> {
            var a=from.Text; var b=to.Text;
            return ()=>ProjectInspect.Compare(a,b);
        }),true),Click("互换",()=> (from.Text,to.Text)=(to.Text,from.Text)),
        Click("保存报告",()=>Write(Save("场景对比.txt","文本|*.txt"),output.Text)),
        Btn("备份项目",()=>Run(BackupJob)),Btn("恢复到新目录",()=>Run(RestoreJob)),
        Btn("导出 C# API 文档",()=>Run(DocJob)));
        Content=Layout(output,SelectFile("原文件",from),SelectFile("新文件",to),compare);
    }
    static void Write(string path,string content)
    {
        using var stream=File.Open(path,FileMode.CreateNew,FileAccess.Write);
        using var writer=new StreamWriter(stream,new UTF8Encoding(true)); writer.Write(content);
    }
    static DockPanel SelectFile(string title,TextBox field)
    {
        var row=new DockPanel();
        var pick=Click("浏览…",()=>field.Text=Open(title,Documents));
        DockPanel.SetDock(pick,Dock.Right);
        row.Children.Add(pick); row.Children.Add(Label(title)); row.Children.Add(field);
        return row;
    }
    static Func<string> DocJob()
    {
        var path=Save("CuiGuang-API.md","Markdown|*.md");
        return ()=> {var md=ProjectInspect.ApiMarkdown(); Write(path,md); return path+"\n\n"+md;};
    }
    static Func<string> BackupJob()
    {
        var source=Folder("选择项目根目录");
        var id=DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path=Save("项目-"+id+".cgbak",Backup);
        if(!Ask($"备份 {source} ？\n包含项目文件和资源。跳过版本库元数据、临时文件与根目录的 Library、构建和缓存目录。\n请先保存编辑器中的修改。")) throw new OperationCanceledException();
        return ()=>"已备份  "+Packages.Pack(source,path,id,project:true).Summary+"\n"+path;
    }
    static Func<string> RestoreJob()
    {
        var path=Open("选择项目备份",Backup); var parent=Folder("选择恢复位置，将创建新目录");
        return ()=> {
            var m=Packages.Install(path,parent,true);
            return "已校验并恢复  "+m.Summary+"\n"+Path.Combine(parent,"恢复-"+m.Version);
        };
    }
    async Task Run(Func<Func<string>> prepare)
    {
        var job=prepare(); IsEnabled=false;
        try { output.Text="正在处理…"; output.Text=await Task.Run(job); output.ScrollToHome(); }
        catch(Exception e) {output.Text=e.GetBaseException().Message;}
        finally {IsEnabled=true;}
    }
}

sealed class ReleasePanel : UserControl
{
    record Build(string State,string Version,string Date,int Count,string Space,string Basis);
    static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuiGuang","Toolbox");
    static readonly string LibraryPath=Path.Combine(Home,"library-path.txt");
    string library=Path.Combine(Home,"Library");
    readonly TextBlock location=Label("");
    readonly TextBox tag=Field(120);
    readonly TextBox output=Viewer();
    readonly DataGrid grid=ListGrid(("状态","State",64),("版本","Version",0),("生成日期","Date",99),("文件","Count",58),("大小","Space",84),("基于","Basis",74));
    const string Filter="淬光游戏包|*.cgpack";
    string Picked => (grid.SelectedItem as Build)?.Version ?? throw new InvalidOperationException("请先选择一个已安装的版本。");

    public ReleasePanel()
    {
        if(File.Exists(LibraryPath))
        {
            var prior=File.ReadAllText(LibraryPath);
            if(Path.IsPathFullyQualified(prior) && Directory.Exists(prior)) library=prior;
        }
        tag.Text="1.0.0";
        grid.SelectionMode=DataGridSelectionMode.Single;
        var manage=Row(Click("切换游戏库",()=> {
                var path=Folder("每款游戏单独选择一个本地目录");
                _=Packages.Active(path);
                Directory.CreateDirectory(Home);
                File.WriteAllText(LibraryPath,path);
                library=path;
                Refresh();
            }),
            Click("刷新",Refresh), Btn("安装游戏包",Install,true), Btn("校验所选",Verify),Btn("启用 / 回退",Activate),
            Btn("启动当前游戏",Launch,true));
        var build=Row(Label("目标版本"),tag,Btn("制作完整包",()=>Pack(false)),Btn("基于所选制作增量包",()=>Pack(true)));
        Content=Layout(Split(grid,output,.6),location,manage,build);
        Refresh();
    }
    void Refresh()
    {
        location.Text="游戏库    "+library; location.ToolTip=library;
        var dir=Path.Combine(library,"versions");
        var active=Packages.Active(library);
        List<Build> rows=[];
        output.Text="每款游戏使用独立的游戏库。首次使用时，选择引擎导出的游戏目录制作完整包，安装后点击「启用 / 回退」。\n\n制作更新时，先选中旧版，再指定新版目录。安装增量包会创建一个新版本，并保留旧版。";
        output.TextWrapping=TextWrapping.Wrap;
        if(Directory.Exists(dir))
            foreach(var path in Directory.EnumerateDirectories(dir).OrderDescending())
            {
                if(Path.GetFileName(path).StartsWith('.')) continue;
                try
                {
                    var m=Packages.Installed(library,Path.GetFileName(path));
                    rows.Add(new(active==m.Version?"当前":"可用",m.Version,m.Time.LocalDateTime.ToString("yyyy-MM-dd"),m.Files.Length,
                        $"{m.Files.Sum(x=>x.Size)/1048576d:N1} MB",m.BaseVersion??"完整包"));
                }
                catch(Exception e){ output.AppendText("\n\n"+e.Message); }
            }
        grid.ItemsSource=rows;
        grid.SelectedItem=rows.FirstOrDefault(r=>r.Version==active)??rows.FirstOrDefault();
    }

    async Task Job(Func<string> work,bool refresh=false)
    {
        IsEnabled=false; output.Text="正在处理文件并校验内容…";
        try {var result=await Task.Run(work); if(refresh) Refresh(); output.Text=result;}
        catch(Exception e) { output.Text="未完成\n\n"+e.GetBaseException().Message; }
        finally {IsEnabled=true;}
    }
    Task Pack(bool delta)
    {
        var basis=delta?Picked:null;
        var version=Packages.Segment(tag.Text.Trim());
        var folder=Folder("选择含 Game.exe 和 Game.cgs 的新版本目录");
        Packages.Outside(folder,library);
        var outFile=Save($"Game-{version}{(delta?"-delta":"")}.cgpack",Filter);
        return Job(()=>{
            Manifest? previous=basis==null?null:Packages.Installed(library,basis);
            var m=Packages.Pack(folder,outFile,version,previous);
            return $"已生成  {m.Summary}\n\n包内新增或修改 {m.Files.Except(previous?.Files??[]).Count()} 个文件\n包大小 {new FileInfo(outFile).Length/1048576d:N2} MiB\n\n{outFile}";
        });
    }
    Task Install()
    {
        var file=Open("选择可信的游戏包",Filter);
        return Job(()=> {
            var m=Packages.Install(file,library);
            return "已安装  "+m.Summary+"\n\n请选择该版本，点击「启用 / 回退」。";
        },true);
    }
    Task Activate()
    {
        var version=Picked;
        return Job(()=>{Packages.Activate(library,version); return $"当前版本已切换为 {version}。其他版本均已保留。";},true);
    }
    Task Verify()
    {
        var version=Picked;
        return Job(()=>{Packages.Verify(library,version); return version+"  全部文件通过 SHA-256 校验。";});
    }
    async Task Launch()
    {
        var version=Packages.Active(library)??throw new InvalidOperationException("先启用一个已安装的版本。");
        string folder=Packages.GameFolder(library,version);
        if(!Ask($"启动 {folder}\\Game.exe？\n请确认游戏包来自可信的开发者。文件校验无法验证发布者身份。")) return;
        IsEnabled=false;
        try
        {
            output.Text="正在校验游戏…";
            await Task.Run(()=>Packages.Verify(library,version));
            var proc=Start(folder);
            output.Text=$"游戏正在运行    {version}\n进程号  {proc.Id}\n\n请保持工具箱开启以记录退出状态。";
            var report=await Monitor(proc,version);
            output.Text="游戏已经退出。报告已写入\n"+report;
        }
        finally { IsEnabled=true; }
    }

    internal static Process Start(string folder, bool check=false)
    {
        var p=new ProcessStartInfo(Path.Combine(folder,"Game.exe")){ WorkingDirectory=folder,UseShellExecute=false };
        if(check) p.ArgumentList.Add("--check");
        return Process.Start(p) ?? throw new IOException("游戏进程未能启动。");
    }
    internal static async Task<string> Monitor(Process proc,string version,string? reports=null)
    {
        using (proc)
        {
            var dir=Directory.CreateDirectory(reports??Path.Combine(Home,"Reports"));
            string report=Path.Combine(dir.FullName,$"Run-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{proc.Id}.log");
            File.WriteAllText(report,$"[INFO] {DateTime.Now:O}  Version={version}  PID={proc.Id}\n");
            await proc.WaitForExitAsync();
            File.AppendAllText(report,$"[{(proc.ExitCode==0?"INFO":"ERROR")}] {DateTime.Now:O}  ExitCode={proc.ExitCode}\n");
            var source=Path.Combine(Path.GetTempPath(),$"CuiGuangPlayer-{proc.Id}.log");
            if(File.Exists(source) && File.GetLastWriteTimeUtc(source)>=proc.StartTime.ToUniversalTime())
            {
                using var file=File.OpenRead(source);
                if(file.Length>4194304) file.Position=file.Length-4194304;
                using var reader=new StreamReader(file);
                File.AppendAllText(report,await reader.ReadToEndAsync());
            }
            return report;
        }
    }
}
