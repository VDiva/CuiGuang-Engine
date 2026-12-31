using System.Text.Json;

namespace CuiGuang.Core;

/// <summary>Called only when someone explicitly runs a trusted tool from Studio's plugin menu.</summary>
public interface IStudioTool
{
    void Open(string projectRoot, nint ownerWindow);
}

public sealed record StudioTool(string Title, string Assembly, string Type);
public sealed record PackageManifest(string Id, string Name, string Version,
    Dictionary<string,string>? Dependencies = null, StudioTool[]? Tools = null,
    Dictionary<string,string>? Templates = null);
public sealed record InstalledPackage(PackageManifest Manifest,string Folder,bool Enabled);

/// <summary>Manage source and managed plugins without evaluating any plugin code.</summary>
public sealed class ProjectPackages
{
    readonly string root, active, inactive;
    public const string ManifestName="Editor/cuiguang.plugin.json";
    static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
    public ProjectPackages(string projectRoot)
    {
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        if(!Directory.Exists(Path.Combine(root,"Assets"))) throw new IOException("请打开已创建的项目。");
        active=ProjectDatabase.Inside(root,Path.Combine(root,"Assets","Plugins"));
        inactive=ProjectDatabase.Inside(root,Path.Combine(root,"Packages","Disabled"));
    }

    static void CheckId(string id)
    {
        if(string.IsNullOrEmpty(id) || id.Length>96 || !char.IsAsciiLetter(id[0]) ||
            id.EndsWith('.') || id.Contains("..") || id.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
            Names.Equals(id,"Editor") || id.EndsWith(".meta",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("插件标识须以英文字母开头，仅含字母、数字、点、下划线与短横线。");
    }

    public static string EditorPath(string folder,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) throw new InvalidDataException("请填写相对路径。");
        var editor=ProjectDatabase.Inside(folder,Path.Combine(folder,"Editor"));
        return ProjectDatabase.Inside(editor,Path.Combine(editor,relative));
    }

    public static PackageManifest Inspect(string source)
    {
        source=Path.GetFullPath(source);
        if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0) throw new IOException("不支持链接目录。");
        var path=ProjectDatabase.Inside(source,Path.Combine(source,ManifestName));
        if(!File.Exists(path) || new FileInfo(path).Length>256*1024) throw new InvalidDataException("缺少或无法读取 "+ManifestName);
        var manifest=JsonSerializer.Deserialize<PackageManifest>(File.ReadAllBytes(path),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
            ?? throw new InvalidDataException("插件描述为空。");
        CheckId(manifest.Id);
        if(!Version.TryParse(manifest.Version,out _) || string.IsNullOrWhiteSpace(manifest.Name))
            throw new InvalidDataException("请检查插件名称及版本号。");
        foreach(var (key,minimum) in manifest.Dependencies??[])
        {
            CheckId(key);
            if(Names.Equals(key,manifest.Id) || !Version.TryParse(minimum,out _)) throw new InvalidDataException("依赖无效 · "+key);
        }
        foreach(var tool in manifest.Tools??[])
            if(tool==null || string.IsNullOrWhiteSpace(tool.Title) || string.IsNullOrWhiteSpace(tool.Type) ||
                !Names.Equals(Path.GetExtension(tool.Assembly),".dll") || !File.Exists(EditorPath(source,tool.Assembly)))
                throw new InvalidDataException("编辑器工具入口无效。");
        foreach(var (name,location) in manifest.Templates??[])
            if(string.IsNullOrWhiteSpace(name) || !Directory.Exists(Path.Combine(EditorPath(source,location),"Assets")))
                throw new InvalidDataException("项目模板缺少 Assets · "+name);
        return manifest;
    }

    public InstalledPackage[] List()
    {
        var packages=new Dictionary<string,InstalledPackage>(Names);
        foreach(var folder in new[]{active,inactive})
        {
            if(!Directory.Exists(folder)) continue;
            foreach(var dir in Directory.EnumerateDirectories(folder))
            {
                if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0 || !File.Exists(Path.Combine(dir,ManifestName))) continue;
                var manifest=Inspect(dir);
                if(!Names.Equals(Path.GetFileName(dir),manifest.Id) || !packages.TryAdd(manifest.Id,new(manifest,dir,folder==active)))
                    throw new InvalidDataException("插件目录与标识不一致或重复 · "+dir);
            }
        }
        return packages.Values.OrderBy(p=>p.Manifest.Name).ToArray();
    }

    static void Validate(IEnumerable<PackageManifest> packages)
    {
        var enabled=packages.ToDictionary(p=>p.Id,Names);
        var done=new HashSet<string>(Names);
        var visiting=new HashSet<string>(Names);
        void Visit(PackageManifest m)
        {
            if(done.Contains(m.Id)) return;
            if(!visiting.Add(m.Id)) throw new InvalidDataException("循环依赖 · "+m.Id);
            foreach(var (key,min) in m.Dependencies??[])
            {
                if(!enabled.TryGetValue(key,out var dependency) || Version.Parse(dependency.Version)<Version.Parse(min))
                    throw new InvalidDataException($"{m.Name} 需要已启用的 {key} {min} 或更高版本。");
                Visit(dependency);
            }
            visiting.Remove(m.Id);
            done.Add(m.Id);
        }
        foreach(var p in enabled.Values) Visit(p);
    }

    public void Validate() => Validate(List().Where(p=>p.Enabled).Select(p=>p.Manifest));

    static void CopyTree(string source,string target)
    {
        var root=Path.GetFullPath(source);
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) throw new IOException("插件文件不能是链接。");
        string dest=Path.GetFullPath(target);
        if(Names.Equals(root,dest) || dest.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("目标不能放在源文件夹里。");
        void Copy(string folder,string output)
        {
            Directory.CreateDirectory(output);
            foreach(var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                string name=Path.GetFileName(entry);
                if(name.StartsWith('.') || name is "obj" or "bin" or "Library" || name.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)) continue;
                var attrs=File.GetAttributes(entry);
                if((attrs&FileAttributes.ReparsePoint)!=0) throw new IOException("插件不能包含链接 · "+name);
                var path=Path.Combine(output,name);
                if((attrs&FileAttributes.Directory)!=0) Copy(entry,path);
                else File.Copy(entry,path,false);
            }
        }
        Copy(root,dest);
    }

    string Backup(string id)
    {
        var path=ProjectDatabase.Inside(root,Path.Combine(root,"Library","RemovedPackages",id+"-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    // The directory and its metadata move together. No untracked project folder can be replaced.
    static void Relocate(string from,string to)
    {
        if(Directory.Exists(to) || File.Exists(to) || File.Exists(to+".meta")) throw new IOException("目标已存在 · "+to);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from,to);
        try { if(File.Exists(from+".meta")) File.Move(from+".meta",to+".meta"); }
        catch { Directory.Move(to,from); throw; }
    }

    public InstalledPackage Install(string source)
    {
        var m=Inspect(source);
        var all=List();
        var old=all.SingleOrDefault(p=>Names.Equals(p.Manifest.Id,m.Id));
        if(old!=null && Version.Parse(old.Manifest.Version)>=Version.Parse(m.Version))
            throw new InvalidDataException("当前已有相同或更高版本。");
        bool enabled=old?.Enabled??true;
        var desired=all.Where(p=>p.Enabled && p!=old).Select(p=>p.Manifest);
        Validate(enabled?desired.Append(m):desired);
        var target=ProjectDatabase.Inside(root,Path.Combine(enabled?active:inactive,m.Id));
        string stage=ProjectDatabase.Inside(root,Path.Combine(root,"Library","PackageStage",Guid.NewGuid().ToString("N")));
        CopyTree(source,stage);
        var staged=Inspect(stage);
        if(staged.Id!=m.Id || staged.Version!=m.Version) throw new IOException("复制时插件清单发生变化。");
        string? backup=null;
        if(old!=null)
        {
            // Preserve generated asset identifiers when an update ships without sidecars.
            var options=new EnumerationOptions { RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint };
            foreach(var sidecar in Directory.EnumerateFiles(old.Folder,"*.meta",options))
            {
                var to=ProjectDatabase.Inside(stage,Path.Combine(stage,Path.GetRelativePath(old.Folder,sidecar)));
                if(File.Exists(to[..^5]) || Directory.Exists(to[..^5])) File.Copy(sidecar,to,true);
            }
            if(File.Exists(old.Folder+".meta")) File.Copy(old.Folder+".meta",stage+".meta");
            backup=Backup(m.Id);
            Relocate(old.Folder,backup);
        }
        try { Relocate(stage,target); }
        catch { if(backup!=null) Relocate(backup,old!.Folder); throw; }
        return new(staged,target,enabled);
    }

    public void SetEnabled(string id,bool enabled) => Move(id,enabled);
    public void Uninstall(string id) => Move(id,null);

    void Move(string id,bool? enabled)
    {
        var all=List();
        var item=all.Single(p=>Names.Equals(p.Manifest.Id,id));
        if(item.Enabled==enabled) return;
        Validate(all.Where(p=>p==item?enabled==true:p.Enabled).Select(p=>p.Manifest));
        var dest=enabled==null?Backup(item.Manifest.Id):Path.Combine(enabled.Value?active:inactive,item.Manifest.Id);
        Relocate(item.Folder,ProjectDatabase.Inside(root,dest));
    }

    public string CreateProject(string id,string template,string destination)
    {
        var item=List().Single(p=>p.Enabled && Names.Equals(p.Manifest.Id,id));
        string source=EditorPath(item.Folder,item.Manifest.Templates![template]);
        string dir=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string name=ProjectDatabase.ValidName(Path.GetFileName(dir));
        if(Directory.Exists(dir)||File.Exists(dir)) throw new IOException("请为新项目选择尚不存在的目录。");
        string staging=dir+"."+Guid.NewGuid().ToString("N")+".tmp";
        CopyTree(Path.Combine(source,"Assets"),Path.Combine(staging,"Assets"));
        if(Directory.Exists(Path.Combine(source,"ProjectSettings")))
            CopyTree(Path.Combine(source,"ProjectSettings"),Path.Combine(staging,"ProjectSettings"));
        var project=Path.Combine(staging,name+".cgproject");
        var definition=Directory.EnumerateFiles(source,"*.cgproject").SingleOrDefault();
        var mode="3d";
        if(definition!=null)
        {
            using var data=JsonDocument.Parse(File.ReadAllBytes(ProjectDatabase.Inside(source,definition)));
            if(data.RootElement.TryGetProperty("Template",out var value) && value.GetString()=="2d") mode="2d";
        }
        File.WriteAllText(Path.Combine(staging,".gitignore"),"/Library/\n/Build/\n*.tmp\n");
        File.WriteAllBytes(project,JsonSerializer.SerializeToUtf8Bytes(new {Version=1,Name=name,Template=mode}));
        var created=ProjectDatabase.Open(project);
        var preferred=ProjectSettings.Load(created.Root).StartScene;
        var first=string.IsNullOrEmpty(preferred)?ProjectSettings.Scenes(created.Root).FirstOrDefault():preferred;
        if(!string.IsNullOrEmpty(first))
        {
            var entry=ProjectDatabase.Inside(created.AssetRoot,Path.Combine(created.Root,first));
            _=SceneFile.Load(entry);
            created.RememberScene(entry);
        }
        Directory.Move(staging,dir);
        return Path.Combine(dir,name+".cgproject");
    }
}
