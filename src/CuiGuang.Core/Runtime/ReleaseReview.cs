using System.Text;
using System.Text.Json;
using System.IO.Compression;
using System.Security.Cryptography;
using CuiGuang.Core;
using CuiGuang.Networking;

namespace CuiGuang.Runtime;

public sealed record PackageFile(string Path, long Size);
public sealed record ReleaseReview(string Platform, PackageFile[] Files, string[] Diagnostics,
    string[] Unreferenced, PackageFile[]? Previous)
{
    public long Total => Files.Sum(file=>file.Size);
    public sealed record DuplicateGroup(long BytesPerCopy, string[] Paths)
    {
        public long ExtraBytes => BytesPerCopy * (Paths.Length-1);
    }
    public DuplicateGroup[] Duplicates { get; init; } = [];
    public long DuplicateBytes => Duplicates.Sum(g=>g.ExtraBytes);
    public long LinkedBytes { get; init; }

    // Only scan size collisions. Matching payloads can have different import settings,
    // addresses or sidecar files, so these are suggestions and never a deletion list.
    static DuplicateGroup[] FindDuplicates(string root,PackageFile[] files,HashSet<string> notes,CancellationToken token)
    {
        var result=new List<DuplicateGroup>();
        var buffer=new byte[64*1024];
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var group in files.Where(f=>f.Size>0).GroupBy(f=>f.Size).Where(g=>g.Count()>1))
        {
            var matches=new Dictionary<string,List<string>>();
            foreach (var file in group)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var input=RuntimeAssets.OpenStream(root,file.Path);
                    long length=0;
                    int read;
                    while ((read=input.Read(buffer))!=0)
                    {
                        token.ThrowIfCancellationRequested();
                        length+=read;
                        hash.AppendData(buffer,0,read);
                    }
                    var key=Convert.ToHexString(hash.GetHashAndReset());
                    if (length!=file.Size) { notes.Add($"检查期间资源发生变化    {file.Path}"); continue; }
                    if (!matches.TryGetValue(key,out var names)) matches.Add(key,names=[]);
                    names.Add(file.Path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    hash.GetHashAndReset();
                    notes.Add($"重复内容检查跳过    {file.Path}    {e.Message}");
                }
            }
            foreach (var names in matches.Values.Where(list=>list.Count>1))
                result.Add(new(group.Key,names.ToArray()));
        }
        return result.OrderByDescending(g=>g.ExtraBytes).ToArray();
    }
    public sealed record OutputTotals(long Bytes,long? Previous);
    public static OutputTotals? LastBuild(string root,string target)
    {
        var path=Baseline(root,target)+".size";
        return File.Exists(path)?JsonSerializer.Deserialize<OutputTotals>(File.ReadAllBytes(path)):null;
    }

    // Read the published payload, not a second snapshot of a potentially changed project.
    public static void RecordOutput(string root,string target,string output)
    {
        long? old=null;
        try { old=LastBuild(root,target)?.Bytes; }
        catch(JsonException) { }
        PackageFile[] files;
        if (target=="Windows")
        {
            using var mount=GameFiles.Mount(output);
            files=Inventory(output);
        }
        else
        {
            var web=target=="Web"?output:Path.Combine(output,"wwwroot");
            using var content=PortablePackage.Read(Path.Combine(web,"game.cgdata"));
            using var archive=new ZipArchive(content,ZipArchiveMode.Read);
            files=archive.Entries.Where(e=>e.FullName.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) &&
                !e.FullName.EndsWith(".meta",StringComparison.OrdinalIgnoreCase) && e.Name.Length>0)
                .Select(e=>new PackageFile(e.FullName,e.Length)).OrderByDescending(f=>f.Size).ToArray();
        }
        var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
        long bytes=new DirectoryInfo(output).EnumerateFiles("*",options).Sum(f=>f.Length);
        RecordBuild(root,target,files);
        ProjectDatabase.Write(Baseline(root,target)+".size",new OutputTotals(bytes,old));
    }
    static string Baseline(string root,string platform)
    {
        if (platform is not ("Windows" or "Web" or "Linux" or "Android" or "iOS"))
            throw new ArgumentException("未知目标平台。");
        return ProjectDatabase.Inside(root,Path.Combine(root,"Library","BuildReports",platform+".json"));
    }

    public static PackageFile[] Inventory(string root) => RuntimeAssets.Enumerate(root)
        .Select(a=>new PackageFile(a.Relative,GameFiles.Length(a.FullName)))
        .OrderByDescending(f=>f.Size).ThenBy(f=>f.Path,StringComparer.Ordinal).ToArray();

    public static void RecordBuild(string root,string target,PackageFile[] files)
    {
        string path=Baseline(root,target);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(files));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    public static ReleaseReview Scan(Scene scene,string? root,string target,CancellationToken token=default)
    {
        var notes=new HashSet<string>(StringComparer.Ordinal);
        var linked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(Scene current,string name)
        {
            foreach(var obj in current.Objects)
            {
                token.ThrowIfCancellationRequested();
                if (target=="Windows") continue;
                void Warn(string detail) => notes.Add($"{name} / {obj.Name}    {detail}");
                foreach(var component in obj.Components)
                {
                    if (!component.Enabled) continue;
                    switch(component)
                    {
                        case VideoPlayerComponent: Warn("视频组件依赖桌面播放器，便携端不播放。"); break;
                        case NetworkRoomComponent room when room.Mode is not (NetworkMode.Offline or NetworkMode.WebSocketClient):
                            Warn($"联机 {room.Mode} 需要替代实现，浏览器建议使用 WebSocket 客户端。"); break;
                        case BakedSurfaceComponent or BakedProbesComponent: Warn("静态光照贴图与探针仅在桌面渲染器生效。"); break;
                        case EnvironmentComponent or MaterialGraphComponent: Warn("便携端光照、材质与后处理会简化。"); break;
                        case LodGroupComponent {VirtualGeometry:true}: Warn("便携端使用原始网格，请检查三角形数量。"); break;
                    }
                }
            }
        }
        Visit(scene,"启动场景");
        var files=Array.Empty<PackageFile>();
        PackageFile[]? previous=null;
        try { _=RuntimeAssets.Collect(scene,root); }
        catch(Exception e) when(e is not OperationCanceledException) { notes.Add("导出依赖错误    "+e.GetBaseException().Message); }
        if(root!=null)
        {
            try { new ProjectPackages(root).Validate(); }
            catch(Exception e) { notes.Add("插件依赖    "+e.GetBaseException().Message); }
            files=Inventory(root);
            var saved=Baseline(root,target);
            if(File.Exists(saved))
            {
                try
                {
                    var old=JsonSerializer.Deserialize<PackageFile[]>(File.ReadAllBytes(saved));
                    if(old!=null && old.All(f=>f!=null && !string.IsNullOrEmpty(f.Path) && f.Size>=0)) previous=old;
                }
                catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
                { notes.Add("无法读取上版体积记录，已跳过比较。"); }
            }
            foreach(var row in ProjectAudit.References(scene,scene.SourcePath,root,token))
            {
                if(row.Level==Finding.Link && row.AssetPath!=null)
                    linked.Add(Path.GetRelativePath(root,row.AssetPath).Replace('\\','/'));
                else if(row.Level==Finding.Error) notes.Add($"{row.Document} / {row.Owner}    {row.Kind}  {row.Target}  {row.Detail}");
            }
            foreach(var file in files)
            {
                token.ThrowIfCancellationRequested();
                var ext=Path.GetExtension(file.Path).ToLowerInvariant();
                if(ext is not (".cgs" or ".prefab") || target=="Windows") continue;
                // Inventory uses forward slashes even on Windows. Compare the actual document paths.
                string path=Path.GetFullPath(Path.Combine(root,file.Path));
                if(string.Equals(scene.SourcePath,path,StringComparison.OrdinalIgnoreCase)) continue;
                try { Visit(SceneFile.Load(path),file.Path); }
                catch(Exception e) { notes.Add($"{file.Path}    {e.GetBaseException().Message}"); }
            }
            if(target!="Windows") foreach (var script in RuntimeAssets.GameScripts(root))
            {
                token.ThrowIfCancellationRequested();
                var text=File.ReadAllText(script);
                foreach(var key in new[]{"DllImport","LibraryImport","System.Net.Sockets","Steamworks","Microsoft.Win32","System.Diagnostics.Process"})
                    if(text.Contains(key,StringComparison.Ordinal)) notes.Add($"{Path.GetRelativePath(root,script)}    请核对平台调用 {key}（文本匹配）");
            }
        }
        var duplicates=root==null ? [] : FindDuplicates(root,files,notes,token);
        return new(target,files,notes.ToArray(),files.Where(f=>!linked.Contains(f.Path) &&
            Path.GetExtension(f.Path).ToLowerInvariant() is not (".cgs" or ".meta")).Select(f=>f.Path).ToArray(),previous)
        {
            Duplicates=duplicates,
            LinkedBytes=files.Where(f=>linked.Contains(f.Path)).Sum(f=>f.Size)
        };
    }

    public string Report()
    {
        static string Size(long n) => Math.Abs(n)<1024 ? $"{n:N0} B" : Math.Abs(n)<1048576 ? $"{n/1024d:N1} KiB" : $"{n/1048576d:N2} MiB";
        var s=new StringBuilder();
        s.AppendLine($"{Platform}    {Files.Length} 个资源    {Size(Total)}");
        s.AppendLine("按导出规则统计原始资源，不含播放器、快照、程序集、元数据与压缩开销。");
        s.AppendLine().AppendLine($"兼容性与依赖检查    {Diagnostics.Length} 项");
        foreach(var note in Diagnostics) s.AppendLine(note);
        if(Previous!=null)
        {
            long delta=Total-Previous.Sum(f=>f.Size);
            s.AppendLine().AppendLine($"与上次成功构建相比    {(delta>0?"+":"")}{Size(delta)}");
            var changes=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in Previous) changes[f.Path]=-f.Size;
            foreach(var f in Files) changes[f.Path]=changes.GetValueOrDefault(f.Path)+f.Size;
            foreach(var (name,value) in changes.Where(p=>p.Value!=0).OrderByDescending(p=>Math.Abs(p.Value)))
                s.AppendLine($"{(value>0?"+":"")}{Size(value)}    {name}");
        }
        else s.AppendLine().AppendLine("尚无同平台构建记录，成功构建后可对比体积。");
        s.AppendLine().AppendLine("按类型统计");
        foreach(var group in Files.GroupBy(f=>Path.GetExtension(f.Path).ToLowerInvariant()).OrderByDescending(g=>g.Sum(f=>f.Size)))
            s.AppendLine($"{group.Key}    {group.Count()} 个    {Size(group.Sum(f=>f.Size))}");
        s.AppendLine().AppendLine("体积最大的十个资源");
        foreach(var f in Files.Take(10)) s.AppendLine($"{Size(f.Size)}    {f.Path}");
        s.AppendLine().AppendLine($"静态引用指向的资源合计    {Size(LinkedBytes)}（按路径去重）");
        s.AppendLine($"重复内容    {Duplicates.Length} 组    多余副本原始体积 {Size(DuplicateBytes)}");
        if (Duplicates.Length>0) s.AppendLine("合并前请核对资源标识、脚本路径和导入设置。检查不会修改资源。");
        foreach (var g in Duplicates)
        {
            s.AppendLine($"每份 {Size(g.BytesPerCopy)}    {g.Paths.Length} 份    可核查 {Size(g.ExtraBytes)}");
            foreach (string path in g.Paths) s.AppendLine("    "+path);
        }
        s.AppendLine().AppendLine($"未找到静态引用    {Unreferenced.Length} 个（可能由脚本加载或为间接引用，仍会打包）");
        foreach(var path in Unreferenced) s.AppendLine(path);
        s.AppendLine().AppendLine("完整资源清单");
        foreach(var f in Files) s.AppendLine($"{Size(f.Size)}    {f.Path}");
        return s.ToString();
    }
}
