using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Editor;

sealed partial class ArtWindow
{
    sealed record EntryInfo(string File,string Tags="",bool Star=false)
    {
        public string Kind=>Path.GetExtension(File).ToLowerInvariant() switch {
            ".cgmat"=>"材质",".cgmi"=>"材质实例",".cgfx"=>"粒子特效",".cgcurve"=>"曲线",".cgfunc"=>"节点函数",_=>"纹理与遮罩"};
    }
    string CollectionFolder=>Path.Combine(Path.GetDirectoryName(folder)!,"Library");
    static readonly string[] LibraryTypes=[".cgmat",".cgmi",".cgfx",".cgcurve",".cgfunc",".jpg",".jpeg",".png",".tif",".tiff",".bmp"];
    static bool CanIndex(string file)=>LibraryTypes.Contains(Path.GetExtension(file),StringComparer.OrdinalIgnoreCase);
    string RecordFile(string path)=>Path.Combine(CollectionFolder,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))+".json");
    void Store(EntryInfo item)
    {
        Directory.CreateDirectory(CollectionFolder);
        var path=RecordFile(item.File);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(item));
        File.Move(tmp,path,true);
    }
    List<EntryInfo> Entries()
    {
        var result=new Dictionary<string,EntryInfo>(StringComparer.OrdinalIgnoreCase);
        if(Directory.Exists(CollectionFolder))
        foreach(string record in Directory.EnumerateFiles(CollectionFolder,"*.json"))
        {
            try
            {
                var item=JsonSerializer.Deserialize<EntryInfo>(File.ReadAllText(record));
                if(item?.File!=null&&CanIndex(item.File))result[item.File]=item;
            }
            catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
        }
        foreach(string name in new[]{"Material","VFX"})
        {
            var file=Path.Combine(Path.GetDirectoryName(folder)!,name,"recent.json");
            if(!File.Exists(file))continue;
            try
            {
                foreach(var path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))??[])
                    if(File.Exists(path)&&CanIndex(path))result.TryAdd(path,new(path,"最近"));
            }
            catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
        }
        var source=Path.Combine(AppContext.BaseDirectory,"Examples","Assets");
        if(Directory.Exists(source))
            foreach(string path in Directory.EnumerateFiles(source).Where(CanIndex))result.TryAdd(path,new(path,"示例"));
        return result.Values.OrderByDescending(e=>e.Star).ThenBy(e=>Path.GetFileName(e.File)).ToList();
    }
    static string? ParentFile(string asset,List<EntryInfo> library)
    {
        var id=MaterialInstanceAsset.Load(asset).ParentId;
        if(id=="")return null;
        for(var dir=Directory.GetParent(asset);dir!=null;dir=dir.Parent)
            if(dir.Name.Equals("Assets",StringComparison.OrdinalIgnoreCase) &&
                dir.Parent?.GetFiles("*.cgproject").FirstOrDefault() is {} project &&
                ProjectDatabase.Open(project.FullName).Find(id) is {Extension:".cgmat"} found)return found.Path;
        foreach(var item in library.Where(x=>x.Kind=="材质"&&File.Exists(x.File+".meta")))
        {
            using var meta=JsonDocument.Parse(File.ReadAllText(item.File+".meta"));
            if(meta.RootElement.TryGetProperty("Guid",out var key)&&key.GetString()==id)return item.File;
        }
        throw new InvalidDataException("找不到父材质。请将父材质和 .meta 放回项目或加入素材库。");
    }
    static IEnumerable<string> Dependencies(string file,List<EntryInfo> library)
    {
        if(file.EndsWith(".cgmi",StringComparison.OrdinalIgnoreCase) && ParentFile(file,library) is {} parent)yield return parent;
        if(file.EndsWith(".cgfx",StringComparison.OrdinalIgnoreCase))
            foreach(var layer in FxGraph.Load(file).Layers)
                foreach(string link in new[]{layer.Draw.MaterialPath,layer.Draw.TexturePath})
                    if(!string.IsNullOrWhiteSpace(link))yield return Path.GetFullPath(link,Path.GetDirectoryName(file)!);
    }
    static void ExportCollection(string destination,IEnumerable<EntryInfo> selectedItems,List<EntryInfo> library)
    {
        var selected=selectedItems.ToList();
        if(selected.Count==0)throw new InvalidOperationException("请先选择素材。");
        var sources=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Include(string raw)
        {
            var path=Path.GetFullPath(raw);
            if(sources.ContainsKey(path))return;
            if(!File.Exists(path)||!CanIndex(path))throw new InvalidDataException("缺少或不支持依赖文件 "+path);
            string name=Path.GetFileName(path);
            for(int i=2;!used.Add(name);i++)name=Path.GetFileNameWithoutExtension(path)+"-"+i+Path.GetExtension(path);
            sources.Add(path,name);
        }
        foreach(var item in selected)
        {
            Include(item.File);
            foreach(var dep in Dependencies(item.File,library))
            {
                // An untrusted asset must not silently pull unrelated local files into the archive.
                if(!string.Equals(Path.GetDirectoryName(item.File),Path.GetDirectoryName(dep),StringComparison.OrdinalIgnoreCase) &&
                    !library.Any(a=>string.Equals(a.File,dep,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("跨目录引用需要先加入素材库，请核对 "+dep);
                Include(dep);
            }
        }
        if(!destination.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))throw new IOException("请保存为 .zip 文件");
        var tmp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=ZipFile.Open(tmp,ZipArchiveMode.Create))
            {
                void Write(string name,byte[] bytes){using var stream=output.CreateEntry(name,CompressionLevel.Fastest).Open();stream.Write(bytes);}
                Write("Collection.cgproject",Encoding.UTF8.GetBytes("{\"Version\":1,\"Name\":\"淬光美术资源包\",\"Template\":\"3d\"}"));
                var manifest=new List<EntryInfo>();
                foreach(var (file,name) in sources)
                {
                    string path="Assets/"+name;
                    var record=library.FirstOrDefault(r=>r.File.Equals(file,StringComparison.OrdinalIgnoreCase));
                    manifest.Add(new(name,record?.Tags??"",record?.Star??false));
                    if(file.EndsWith(".cgfx",StringComparison.OrdinalIgnoreCase))
                    {
                        var graph=FxGraph.Load(file);
                        string Link(string link)=>string.IsNullOrWhiteSpace(link)?"":sources[Path.GetFullPath(link,Path.GetDirectoryName(file)!)];
                        foreach(var layer in graph.Layers)
                        {
                            layer.Draw.MaterialPath=Link(layer.Draw.MaterialPath);
                            layer.Draw.TexturePath=Link(layer.Draw.TexturePath);
                        }
                        graph.Validate();Write(path,graph.Snapshot());
                    }
                    else output.CreateEntryFromFile(file,path,CompressionLevel.Fastest);
                    if(File.Exists(file+".meta"))output.CreateEntryFromFile(file+".meta",path+".meta");
                }
                Write("Library.json",JsonSerializer.SerializeToUtf8Bytes(manifest));
            }
            File.Move(tmp,destination,true);
        }
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
