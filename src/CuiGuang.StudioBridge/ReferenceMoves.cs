using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.StudioBridge;

internal static partial class SettingsHost
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int MessageBoxW(nint window,string text,string caption,uint flags);
    internal static bool ConfirmChange(nint viewport,string title,string message) =>
        MessageBoxW(OwnerOf(viewport),message,title,0x124)==6;
}

static partial class Program
{
    sealed partial class Viewport
    {
        CancellationTokenSource? referenceWarmup;
        void WarmReferences(string root)
        {
            referenceWarmup?.Cancel(); referenceWarmup?.Dispose(); referenceWarmup=null;
            if(string.IsNullOrEmpty(root)) return;
            referenceWarmup=new();
            var token=referenceWarmup.Token;
            _=Task.Run(async ()=>{
                try {
                    await Task.Delay(350,token);
                    _=ProjectAudit.References(new Scene(),null,root,token);
                }
                catch(Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                { /* Foreground validation remains authoritative. */ }
            },token);
        }
    }
}

internal static partial class AssetOrganizer
{
    sealed record Patch(string Path,byte[] Before,byte[] After);
    internal static void ExchangeFile(string path,byte[] original,byte[] updated)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,updated);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) throw new IOException("文件已在外部修改，请重新检查引用。"+path);
            File.Replace(temp,path,null);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }

    static string RepairMove(ProjectDatabase db,ProjectAsset item,string folder,string name,Scene scene,
        string openScene,List<AuditRow> affected,Func<string,bool> confirm,Action? refreshed,IEnumerable<Scene>? history)
    {
        string source=item.Path;
        string destination=db.Destination(folder,name);
        string Map(string path) => !Within(path,source) ? path : destination+path[source.Length..];
        string Short(string path) => Path.GetRelativePath(db.Root,path).Replace('\\','/');
        string? RemapMedia(string? file,bool video)
        {
            var path=video ? RuntimeAssets.VideoPath(db.Root,file) : RuntimeAssets.AudioPath(db.Root,file);
            return path!=null && Within(path,source) ? Short(Map(path)) : null;
        }
        var patches=new List<Patch>();
        var assignments=new List<Action>();
        var changes=new List<string>();
        bool openChanged=false;
        foreach(var group in affected.GroupBy(x=>x.Document,StringComparer.OrdinalIgnoreCase))
        {
            var count=0;
            if(group.Key==ProjectAudit.Active)
            {
                foreach(var component in scene.Objects.SelectMany(o=>o.Components))
                {
                    if(component is AudioSourceComponent a && RemapMedia(a.File,false) is {} audio)
                        assignments.Add(()=>a.File=audio);
                    if(component is VideoPlayerComponent v && RemapMedia(v.File,true) is {} video)
                        assignments.Add(()=>v.File=video);
                }
                count=assignments.Count;
            }
            else
            {
                string path=ProjectDatabase.Inside(db.AssetRoot,Path.Combine(db.Root,group.Key));
                if(new FileInfo(path).Length>64*1024*1024) throw new IOException("引用文件较大，请手动调整后再移动。"+group.Key);
                var original=File.ReadAllBytes(path);
                var json=JsonNode.Parse(new MemoryStream(original))?.AsObject() ?? throw new InvalidDataException("未识别的资源文件。");
                if(path.EndsWith(".gltf",StringComparison.OrdinalIgnoreCase))
                {
                    foreach(var key in new[]{"images","buffers"})
                    foreach(var entry in json[key]?.AsArray() ?? [])
                    {
                        if(entry?["uri"]?.GetValue<string>() is not {} uri || uri.StartsWith("data:",StringComparison.OrdinalIgnoreCase)) continue;
                        string old=ProjectDatabase.Inside(db.AssetRoot,Path.GetFullPath(Uri.UnescapeDataString(uri),Path.GetDirectoryName(path)!));
                        if(Within(old,source)==Within(path,source)) continue;
                        var relative=Path.GetRelativePath(Path.GetDirectoryName(Map(path))!,Map(old));
                        entry["uri"]=string.Join("/",relative.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
                        count++;
                    }
                }
                else
                {
                    foreach(var obj in json["objects"]?.AsArray() ?? [])
                    foreach(var c in obj?["Components"]?.AsArray() ?? [])
                    {
                        var type=c?["$component"]?.GetValue<string>();
                        if(type is "audio" or "video" && RemapMedia(c!["File"]?.GetValue<string>(),type=="video") is {} next)
                        { c["File"]=next; count++; }
                    }
                }
                if(openScene.Equals(path,StringComparison.OrdinalIgnoreCase)) openChanged=true;
                patches.Add(new(path,original,JsonSerializer.SerializeToUtf8Bytes(json,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping})));
            }
            if(count==0 || count<group.Count()) throw new IOException("无法安全重写所有引用，请先手动处理 "+group.Key);
            changes.Add($"{group.Key}   ·   {count} 处");
        }
        if(!confirm($"{Short(source)}\n→  {Short(destination)}\n\n同时更新下列引用文件并保留资源标识？\n\n"+
            string.Join("\n",changes.Take(14))+(changes.Count>14 ? $"\n共 {changes.Count} 项" : "")))
            throw new IOException("已取消移动，资源未修改。");
        foreach(var old in history ?? [])
        foreach(var component in old.Objects.SelectMany(o=>o.Components))
        {
            if(component is AudioSourceComponent a && RemapMedia(a.File,false) is {} audio) assignments.Add(()=>a.File=audio);
            if(component is VideoPlayerComponent v && RemapMedia(v.File,true) is {} video) assignments.Add(()=>v.File=video);
        }
        var applied=new Stack<Patch>();
        try
        {
            foreach(var patch in patches)
            {
                ProjectDatabase.Inside(db.AssetRoot,patch.Path);
                ExchangeFile(patch.Path,patch.Before,patch.After);
                applied.Push(patch);
            }
            var result=db.Move(item,folder,name);
            foreach(var set in assignments) set();
            if(openChanged) refreshed?.Invoke();
            return result.Path;
        }
        catch(Exception cause)
        {
            var failures=new List<Exception>{cause};
            if(!File.Exists(source) && !Directory.Exists(source) && ResourceFiles.ReadId(destination)==item.Id)
            {
                try { db.Refresh(); db.Move(db.Find(item.Id)!,Path.GetDirectoryName(source)!,item.Name); }
                catch(Exception error) { failures.Add(error); }
            }
            foreach(var change in applied)
                try { ExchangeFile(change.Path,change.After,change.Before); }
                catch(Exception error) { failures.Add(error); }
            if(failures.Count>1) throw new AggregateException("回滚遇到外部修改，请检查引用文件。",failures);
            throw;
        }
    }
}
