using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

namespace CuiGuang.Toolbox;

enum Vcs { Git, Svn }
record Change(string State, string Path, string Detail, string? OldPath = null);
record Revision(string Id, string Author, string Date, string Message);
record Snapshot(string Caption, List<Change> Changes);

sealed class Repository(string directory, Vcs kind)
{
    public string Root { get; } = Path.GetFullPath(directory);
    public Vcs Kind { get; } = kind;
    public bool Git => Kind == Vcs.Git;
    public string Client => Git ? "git" : "svn";

    public static string? Executable(string tool)
    {
        string file = tool + ".exe";
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] known = [Path.Combine(AppContext.BaseDirectory, "Subversion", "bin"),
            Path.Combine(pf, "Git", "cmd"), Path.Combine(pf, "TortoiseSVN", "bin"),
            Path.Combine(pf, "VisualSVN Server", "bin")];
        return known.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            .Select(d => d.Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
    }

    public static Repository? Detect(string folder, Vcs? required = null)
    {
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
        {
            if (required != Vcs.Svn && Path.Exists(Path.Combine(dir.FullName, ".git"))) return new(dir.FullName, Vcs.Git);
            if (required != Vcs.Git && Directory.Exists(Path.Combine(dir.FullName, ".svn"))) return new(dir.FullName, Vcs.Svn);
        }
        return null;
    }

    // Resolve executables outside the working copy. Paths are always separate arguments.
    internal static Task<string> Run(string folder, string tool, params string[] args) => Execute(folder,tool,args,null);

    static async Task<string> Execute(string folder, string tool, string[] args, Stream? binary)
    {
        var exe = Executable(tool) ?? throw new FileNotFoundException($"未找到 {tool}.exe。请安装命令行工具，或使用 TortoiseSVN 窗口。");
        var info = new ProcessStartInfo(exe) {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (tool == "git")
        {
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GCM_INTERACTIVE"] = "never";
            if(args[0]=="status") info.Environment["GIT_OPTIONAL_LOCKS"]="0";
            foreach (string opt in new[]{"--no-pager","--literal-pathspecs","-c","core.quotepath=false","-c","color.ui=false"})
                info.ArgumentList.Add(opt);
        }
        else if (tool == "svn") info.ArgumentList.Add("--non-interactive");
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var output = binary==null ? Read(process.StandardOutput.BaseStream, tool != "git")
            : CopyFile(process.StandardOutput.BaseStream,binary);
        var error = Read(process.StandardError.BaseStream, tool != "git");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            throw new TimeoutException("命令超过三分钟，请刷新并检查仓库状态。");
        }
        var result = await output;
        var message = await error;
        if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(message) ? result : message.Trim());
        return result;
    }

    static async Task<string> CopyFile(Stream source,Stream destination)
    {
        long bytes=0;
        var buffer=new byte[81920];
        int count;
        while((count=await source.ReadAsync(buffer))>0)
        {
            bytes+=count;
            if(bytes<=536870912) await destination.WriteAsync(buffer.AsMemory(0,count));
        }
        if(bytes>536870912) throw new InvalidDataException("历史文件超过 512 MiB。");
        return "";
    }

    static async Task<string> Read(Stream source, bool svn)
    {
        const int max = 8 * 1024 * 1024;
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await source.ReadAsync(buffer)) > 0)
            if (bytes.Length <= max) bytes.Write(buffer, 0, n);
        if (bytes.Length > max) throw new InvalidDataException("输出超过 8 MiB，请缩小范围或使用原生客户端。");
        var data=bytes.GetBuffer();
        var length=(int)bytes.Length;
        if (!svn) return Encoding.UTF8.GetString(data,0,length);
        // SVN on Windows can mix native-encoded headers with UTF-8 hunks.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var native=Encoding.GetEncoding(0);
        var utf8=new UTF8Encoding(false,true);
        var text=new StringBuilder();
        for (int p=0; p<length;)
        {
            int end=Array.IndexOf(data,(byte)'\n',p,length-p);
            int count=(end<0?length:end+1)-p;
            try { text.Append(utf8.GetString(data,p,count)); }
            catch (DecoderFallbackException) { text.Append(native.GetString(data,p,count)); }
            p+=count;
        }
        return text.ToString();
    }
    Task<string> Cmd(params string[] args) => Run(Root, Client, args);

    public async Task<Snapshot> Status()
    {
        var rows = new List<Change>();
        if (Git)
        {
            var items = (await Cmd("status", "--porcelain=v1", "--branch", "-z", "-uall")).Split('\0');
            for (int i = 1; i < items.Length && items[i].Length > 2; i++)
            {
                var state = items[i][..2];
                var path = items[i][3..];
                string? old = state.IndexOfAny(['R','C']) >= 0 ? items[++i] : null;
                var label = state switch
                {
                    "??" => "未跟踪", "DD" or "UU" or "UD" or "DU" or "AA" or "AU" or "UA" => "冲突",
                    _ when old != null => "改名 / 复制",
                    _ when state.Contains('D') => "删除",
                    _ when state[1] == ' ' => "已暂存",
                    _ when state[0] != ' ' => "部分暂存",
                    _ => "修改"
                };
                rows.Add(new(label, path, state, old));
            }
            return new(items[0].TrimStart('#', ' '), rows);
        }
        var xml = XDocument.Parse(await Cmd("status", "--xml", "--ignore-externals", "."));
        foreach (var item in xml.Descendants("entry"))
        {
            var wc = item.Element("wc-status")!;
            string code = (string?)wc.Attribute("item") ?? "";
            if (code is "ignored" or "external") continue;
            if ((string?)wc.Attribute("tree-conflicted") == "true" || (string?)wc.Attribute("props") == "conflicted") code = "conflicted";
            string label = code switch
            {
                "unversioned" => "未跟踪", "missing" => "缺失", "added" => "已添加", "deleted" => "删除",
                "conflicted" => "冲突", "modified" => "修改", "normal" => "属性变化", "replaced" => "替换", _ => code
            };
            if(wc.Element("lock")!=null) label=code=="normal"?"已锁定":label+" · 锁";
            rows.Add(new(label, (string)item.Attribute("path")!, code));
        }
        var info = XDocument.Parse(await Cmd("info", "--xml", ".")).Descendants("entry").First();
        return new($"{info.Element("relative-url")?.Value}    r{info.Attribute("revision")?.Value}", rows);
    }

    static string Target(string path) => path.Contains('@') ? path + "@" : path;
    public async Task<List<Revision>> History(string? file = null)
    {
        if (Git)
        {
            var output = await Cmd("log", "-60", "--date=short", "-z", "--format=%h%x00%an%x00%ad%x00%s", "--", file ?? ".");
            var fields = output.Split('\0');
            var result = new List<Revision>();
            for (int i = 0; i+3 < fields.Length; i += 4) result.Add(new(fields[i], fields[i+1], fields[i+2], fields[i+3]));
            return result;
        }
        var xml = XDocument.Parse(await Cmd("log","--xml","-l","60","-r","HEAD:1","--",Target(file ?? ".")));
        return xml.Descendants("logentry").Select(e => new Revision((string)e.Attribute("revision")!,
            e.Element("author")?.Value ?? "", (e.Element("date")?.Value ?? "").Split('T')[0], e.Element("msg")?.Value ?? "")).ToList();
    }

    public Task<string> RevisionDiff(Revision revision) => Git
        ? Cmd("show","--no-ext-diff","--no-textconv","--stat","--patch",revision.Id, "--")
        : Cmd("diff","--internal-diff","-c",revision.Id,"--",".");

    public async Task<string> Diff(Change item)
    {
        if (item.State == "未跟踪") return "未跟踪，尚无基准版本。添加后可查看差异。";
        string ext=Path.GetExtension(item.Path).ToLowerInvariant();
        if (ext is ".cgs" or ".prefab" && item.Detail is "modified" or " M" or "M " or "MM" or "R ")
        {
            var file=Path.Combine(Root,item.Path);
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) throw new IOException("无法比较链接文件。");
            var tmp=Path.Combine(Path.GetTempPath(),"cg-diff-"+Guid.NewGuid().ToString("N")+ext);
            try
            {
                string[] args=Git ? ["show","--no-textconv","HEAD:"+(item.OldPath??item.Path)]
                    : ["cat","-r","BASE","--",Target(item.Path)];
                await using(var dst=File.Open(tmp,FileMode.CreateNew,FileAccess.Write))
                    await Execute(Root,Client,args,dst);
                string heading=(Git?"Git HEAD":"SVN BASE")+"  →  工作区    "+item.Path;
                return await Task.Run(()=>ProjectInspect.Compare(tmp,file,heading));
            }
            finally {if(File.Exists(tmp)) File.Delete(tmp);}
        }
        if (!Git) return await Cmd("diff","--internal-diff","--old="+Target(item.Path));
        string[] paths = item.OldPath == null ? [item.Path] : [item.Path, item.OldPath];
        var staged = await Cmd(["diff","--no-ext-diff","--no-textconv","--cached","--",..paths]);
        var local = await Cmd(["diff","--no-ext-diff","--no-textconv","--",..paths]);
        return (staged != "" ? "【已暂存】\n" + staged : "") + (local != "" ? "\n【工作区】\n" + local : "");
    }

    string[] Paths(Change[] items)
    {
        var paths=items.SelectMany(i => i.OldPath!=null && i.Detail.Contains('R')
            ? new[]{i.Path,i.OldPath} : new[]{i.Path}).Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length==0 || paths.Any(p=>Directory.Exists(Path.Combine(Root,p))))
            throw new InvalidOperationException("请选择单个或多个文件。目录与子模块请通过 Git 客户端操作。");
        return paths;
    }
    public Task<string> Add(Change[] items)
    {
        if (!Git && items.Any(i => i.Detail != "unversioned"))
            throw new InvalidOperationException("SVN 仅需添加未跟踪的文件或目录。");
        return Git ? Cmd(["add","--",..Paths(items)])
            : Cmd(["add","--parents","--",..items.Select(i => Target(i.Path))]);
    }
    public async Task<string> Unstage(Change[] items)
    {
        if (!Git || items.Any(i=>i.Detail[0] is ' ' or '?' || i.State=="冲突"))
            throw new InvalidOperationException("请只选择已暂存且无冲突的文件。");
        var paths=Paths(items);
        var head=await Cmd("rev-parse","--revs-only","HEAD");
        if (string.IsNullOrWhiteSpace(head) && items.All(i=>i.Detail[0]=='A'))
            return await Cmd(["rm","--cached","--",..paths]);
        return await Cmd(["restore","--staged","--",..paths]);
    }

    public async Task<string> Commit(Change[] items, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new InvalidOperationException("先填写提交说明。");
        if (items.Length == 0 || items.Any(i => i.State is "冲突" or "未跟踪" or "缺失" or "已锁定" || i.Detail=="conflicted"))
            throw new InvalidOperationException("请选择已跟踪、无冲突的变更。");
        if (!Git) return await Cmd(["commit", "--depth","empty","-m",message,"--",..items.Select(i => Target(i.Path))]);
        if (items.Any(i => i.Detail[1] != ' ' || i.Detail[0] == ' '))
            throw new InvalidOperationException("含未暂存的修改。请先暂存选中文件，以免意外提交工作区内容。");
        var paths=Paths(items);
        var scope=await Cmd(["diff","--cached","--name-only","--no-renames","-z","--",..paths]);
        if (!paths.ToHashSet(StringComparer.Ordinal).SetEquals(scope.Split('\0',StringSplitOptions.RemoveEmptyEntries))
            || (await Cmd(["diff","--name-only","-z","--",..paths])).Length!=0)
            throw new InvalidOperationException("提交范围或工作区已变化，请刷新后重新选择。");
        return await Cmd(["commit","--only","-m",message,"--",..paths]);
    }
    public Task<string> Update() => Git ? Cmd("pull","--ff-only") : Cmd("update","--ignore-externals",".");
    public Task<string> Lock(string file,bool take) => !Git ?
        Cmd(take?"lock":"unlock","--",Target(file)) : throw new InvalidOperationException();
    public async Task<(string Branch,string Remote,string Target)> Destination()
    {
        var branch=(await Cmd("symbolic-ref","--short","HEAD")).Trim();
        var tracking=(await Cmd("for-each-ref","--format=%(upstream:remotename)%00%(upstream:remoteref)","refs/heads/"+branch)).Trim().Split('\0');
        string remote=tracking[0].Length==0?"origin":tracking[0];
        string target=tracking.Length>1 && tracking[1].StartsWith("refs/heads/")?tracking[1][11..]:branch;
        if(!(await Cmd("remote")).Split(['\r','\n']).Contains(remote)) throw new InvalidOperationException("没有找到推送目标，请先配置 Git 远端。");
        return (branch,remote,target);
    }
    public Task<string> Push((string Branch,string Remote,string Target) dest) =>
        Cmd("push","--set-upstream","--",dest.Remote,$"refs/heads/{dest.Branch}:refs/heads/{dest.Target}");
    public Task<string> Branches() => Cmd("branch","-avv");
    public Task<string> Branch(string name, bool create) => create ? Cmd("switch","-c",name) : Cmd("switch","--",name);

    public static void Tortoise(string root, string verb)
    {
        var exe = Executable("TortoiseProc") ?? throw new FileNotFoundException("没有找到 TortoiseSVN。");
        Process.Start(new ProcessStartInfo(exe) {
            UseShellExecute = false, ArgumentList = { "/command:" + verb, "/path:" + root, "/closeonend:0" }
        });
    }
}
