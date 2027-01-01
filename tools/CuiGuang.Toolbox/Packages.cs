using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CuiGuang.Toolbox;

record Entry(string Path, long Size, string Hash);
record Manifest(string Kind,string Version,DateTimeOffset Time,Entry[] Files,string? BaseVersion=null,string? BaseHash=null,string[]? Folders=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Id => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Files)));
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => $"{Version}    ·    {Time.LocalDateTime:yyyy-MM-dd HH:mm}    ·    {Files.Length} 个文件    ·    {Files.Sum(f=>f.Size)/1048576d:N2} MiB";
}

// A delta is a complete target manifest plus only the new/changed files.
// Files absent in the target never get copied to the next installation.
static class Packages
{
    const long Limit=64L*1024*1024*1024;
    const int CountLimit=100000;
    static readonly StringComparer IgnoreCase=StringComparer.OrdinalIgnoreCase;
    const string Header="manifest.json";
    static readonly HashSet<string> Skip = new([".git",".svn",".vs",".idea","bin","obj","work","build","artifacts","outputs","Library"],IgnoreCase);
    static readonly Regex Device = new(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    public static string Segment(string name)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Length>240 || name.EndsWith('.') || name.EndsWith(' ') ||
           name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || Device.IsMatch(name))
            throw new InvalidDataException("不支持的名称  "+name);
        return name;
    }
    static string Tag(string version)
    {
        if(version.Length>72 || !Regex.IsMatch(version,@"^[\p{L}\p{Nd}][\p{L}\p{Nd}_.-]*$"))
            throw new InvalidDataException("版本号以文字或数字开头，仅可包含文字、数字、点、横线或下划线。");
        return Segment(version);
    }
    static void Normal(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("不支持符号链接或目录联接  "+path);
    }
    static string Within(string root, string relative)
    {
        if (relative.Length>2048) throw new InvalidDataException("路径过长。");
        foreach(var part in relative.Split('/')) Segment(part);
        return Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));
    }
    public static void Outside(string source,string target)
    {
        string folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string path=Path.GetRelativePath(folder,Path.GetFullPath(target));
        if (!Path.IsPathRooted(path) && path!=".." && !path.StartsWith("..\\",StringComparison.Ordinal))
            throw new IOException("目标必须放在源目录之外，避免重复收录。");
    }
    static IEnumerable<string> Walk(string root,bool project,List<string>? folders=null)
    {
        var stack=new Stack<string>();
        stack.Push(root);
        while(stack.TryPop(out var folder))
        {
            Normal(folder);
            foreach(string path in Directory.EnumerateFileSystemEntries(folder))
            {
                if(Directory.Exists(path))
                {
                    if(project && (Path.GetFileName(path) is ".git" or ".svn" ||
                        folder==root && Skip.Contains(Path.GetFileName(path)))) continue;
                    if(folders!=null)
                    {
                        if(folders.Count>=CountLimit) throw new InvalidDataException("目录数量超限。");
                        folders.Add(Path.GetRelativePath(root,path).Replace('\\','/'));
                    }
                    stack.Push(path);
                }
                else
                {
                    Normal(path);
                    if(project && (Path.GetFileName(path) is ".git" || path.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase))) continue;
                    yield return Path.GetRelativePath(root,path).Replace('\\','/');
                }
            }
        }
    }
    static Entry Record(string root,string relative)
    {
        using var file=File.OpenRead(Within(root,relative));
        return new(relative,file.Length,Convert.ToHexString(SHA256.HashData(file)));
    }
    static void Validate(Manifest m,string type)
    {
        if (m.Kind!=type || m.Files is not {Length:<=CountLimit} || m.Folders?.Length>CountLimit || (type=="project" && m.BaseVersion!=null))
            throw new InvalidDataException("包类型或文件数量不正确。");
        Tag(m.Version);
        if (m.BaseVersion!=null) Tag(m.BaseVersion);
        long total=0;
        var seen=new HashSet<string>(IgnoreCase);
        foreach(var folder in m.Folders??[]) Within(".",folder);
        foreach(var f in m.Files)
        {
            Within(".",f.Path);
            if(!seen.Add(f.Path) || f.Size<0 || f.Size>Limit-total || !Regex.IsMatch(f.Hash,"^[0-9A-F]{64}$"))
                throw new InvalidDataException("文件清单无效或超过 64 GiB。");
            total+=f.Size;
        }
        if(type=="game" && (!seen.Contains("Game.exe") || !seen.Contains("Game_Data/resources.cgdata") && !seen.Contains("Game.cgs")))
            throw new InvalidDataException("请选择包含 Game.exe 和游戏数据的淬光导出目录。");
    }
    static Manifest Scan(string root,bool project,string version,Manifest? basis)
    {
        Tag(version);
        if (!project && (!File.Exists(Path.Combine(root,"Game.exe")) ||
            !File.Exists(Path.Combine(root,"Game_Data","resources.cgdata")) && !File.Exists(Path.Combine(root,"Game.cgs"))))
            throw new InvalidDataException("找不到 Game.exe 或游戏数据。请选择完整游戏导出目录。");
        List<string> folders=[];
        var files=Walk(root,project,folders).Take(CountLimit+1).Order(IgnoreCase).Select(p=>Record(root,p)).ToArray();
        var m=new Manifest(project?"project":"game",version,DateTimeOffset.Now,files,basis?.Version,basis?.Id,[..folders]);
        Validate(m,m.Kind); return m;
    }
    public static Manifest Pack(string root, string output,string version,Manifest? basis=null,bool project=false)
    {
        Outside(root,output);
        if (File.Exists(output) || IgnoreCase.Equals(basis?.Version,version)) throw new IOException("请使用新的包名和版本号。");
        var m=Scan(root,project,version,basis);
        var old=basis?.Files.ToHashSet() ?? [];
        string temp=output+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                var header=JsonSerializer.SerializeToUtf8Bytes(m);
                if(header.Length>33554432) throw new InvalidDataException("清单超过 32 MiB，请缩小范围。");
                using(var stream=zip.CreateEntry(Header).Open()) stream.Write(header);
                foreach(var f in m.Files)
                {
                    if(old.Contains(f)) continue;
                    using var src=File.OpenRead(Within(root,f.Path));
                    using var dest=zip.CreateEntry("data/"+f.Path,CompressionLevel.Fastest).Open();
                    Transfer(src,dest,f);
                }
            }
            File.Move(temp,output); return m;
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    static Manifest Parse(Stream stream,string kind)
    {
        var m=JsonSerializer.Deserialize<Manifest>(stream) ?? throw new InvalidDataException("清单为空。");
        Validate(m,kind); return m;
    }
    static Manifest HeaderOf(ZipArchive zip,string kind)
    {
        if(zip.Entries.Count>CountLimit+1 || zip.GetEntry(Header) is not {Length:>0 and <=33554432} item)
            throw new InvalidDataException("无法读取包清单。");
        using var stream=item.Open(); return Parse(stream,kind);
    }
    static void Transfer(Stream src, Stream dest,Entry f)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buf=System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long left=f.Size;
            int n;
            while((n=src.Read(buf))>0)
            {
                if((left-=n)<0) throw new InvalidDataException("文件长度错误  "+f.Path);
                hash.AppendData(buf,0,n); dest.Write(buf,0,n);
            }
            if(left!=0 || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()),f.Hash,StringComparison.Ordinal))
                throw new InvalidDataException("校验失败  "+f.Path);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
    }
    public static string Location(string library,string tag)=>Path.Combine(library,"versions",Tag(tag));
    public static string GameFolder(string library,string tag)=>Path.Combine(Location(library,tag),"game");
    public static Manifest Installed(string library,string tag)
    {
        var dir=Location(library,tag);
        Normal(library); Normal(Path.Combine(library,"versions")); Normal(dir);
        string file=Path.Combine(dir,Header);
        Normal(file);
        using var stream=File.OpenRead(file);
        var manifest=Parse(stream,"game");
        if(!IgnoreCase.Equals(manifest.Version,tag)) throw new InvalidDataException("版本与目录不一致。");
        return manifest;
    }
    public static string? Active(string library)
    {
        var path=Path.Combine(library,"active.txt");
        if(!File.Exists(path)) return null;
        Normal(path);
        return Tag(File.ReadAllText(path).Trim());
    }
    public static void Verify(string library,string version)
    {
        var m=Installed(library,version);
        var root=GameFolder(library,version);
        var expected=m.Files.ToDictionary(f=>f.Path,IgnoreCase);
        foreach (var p in Walk(root,false))
        {
            if(!expected.Remove(p,out var f)) throw new InvalidDataException("存在清单外文件  "+p);
            using var stream=File.OpenRead(Within(root,p));
            Transfer(stream,Stream.Null,f);
        }
        if(expected.Count>0) throw new InvalidDataException("缺少文件  "+expected.Keys.First());
    }
    public static void Activate(string library,string version)
    {
        Verify(library,version);
        string tmp=Path.Combine(library,Guid.NewGuid()+".tmp");
        try
        {
            File.WriteAllText(tmp,version);
            File.Move(tmp,Path.Combine(library,"active.txt"),true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
    public static Manifest Install(string package,string library,bool project=false)
    {
        using var zip=ZipFile.OpenRead(package);
        var m=HeaderOf(zip,project?"project":"game");
        Directory.CreateDirectory(library); Normal(library);
        var parent=project?library:Directory.CreateDirectory(Path.Combine(library,"versions")).FullName;
        Normal(parent);
        var target=project?Path.Combine(parent,"恢复-"+m.Version):Location(library,m.Version);
        if(Path.Exists(target)) throw new IOException("目标已存在，未覆盖  "+target);
        var old=new HashSet<Entry>();
        if(m.BaseVersion is { } tag)
        {
            var basis=Installed(library,tag);
            if(m.BaseHash!=basis.Id) throw new InvalidDataException("此增量包需要匹配的基础版  "+tag);
            Verify(library,tag);
            old=basis.Files.ToHashSet();
        }
        var entries=zip.Entries.ToDictionary(e=>e.FullName,StringComparer.Ordinal);
        entries.Remove(Header);
        string stage=Directory.CreateDirectory(Path.Combine(parent,".incoming-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var content=project?stage:Directory.CreateDirectory(Path.Combine(stage,"game")).FullName;
            foreach(var folder in m.Folders??[]) Directory.CreateDirectory(Within(content,folder));
            foreach(var f in m.Files)
            {
                string file=Within(content,f.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var dest=File.Open(file,FileMode.CreateNew,FileAccess.Write);
                if(old.Contains(f))
                {
                    using var src=File.OpenRead(Within(GameFolder(library,m.BaseVersion!),f.Path));
                    Transfer(src,dest,f);
                }
                else
                {
                    if(!entries.Remove("data/"+f.Path,out var e) || e.Length!=f.Size)
                        throw new InvalidDataException("包内文件缺失或长度不匹配  "+f.Path);
                    using var src=e.Open();
                    Transfer(src,dest,f);
                }
            }
            if(entries.Count!=0) throw new InvalidDataException("包中有清单外条目。");
            if(!project) File.WriteAllBytes(Path.Combine(stage,Header),JsonSerializer.SerializeToUtf8Bytes(m));
            Directory.Move(stage,target);
        }
        finally { if(Directory.Exists(stage)) Directory.Delete(stage,true); }
        return m;
    }
}
