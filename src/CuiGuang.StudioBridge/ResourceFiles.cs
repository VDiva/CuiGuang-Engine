using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Tables;

namespace CuiGuang.StudioBridge;

/// <summary>Disk-only assets. The selected object and scene history are never involved.</summary>
internal static class ResourceFiles
{
    static bool Logic(string ext) => ext is ".cgbp" or ".cgclip" or ".cgstate" or ".cgbt" or ".cgbb"
        or ".cgdialogue" or ".cgquest" or ".cgskill" or ".cgtable";
    static bool Classic(string ext) => ext is ".cganim" or ".cgfx" or ".cgphys" or ".cgnav" or ".cgplay"
        or ".cginput" or ".cgaudio" or ".cgdisplay" or ".cg2d" or ".xlsx";

    internal static string Create(ProjectDatabase project,string directory,string name,string ext,string? material,
        LogicAsset? template = null)
    {
        if (ext is not (".cgs" or ".cgmat" or ".cgmi" or ".cgvolume" or ".cgworld" or ".cgtimeline" or ".cgui" or ".prefab" or ".csv" or ".cgrig2d")
            && !Logic(ext) && !Classic(ext)) throw new InvalidDataException("不支持此资源类型。");
        if (name.EndsWith(ext,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请输入不带文件扩展名的资源名。");
        if (!string.IsNullOrEmpty(material) && ext!=".cgmi") throw new InvalidDataException("只有材质实例可指定父材质。");
        if (!Path.IsPathFullyQualified(directory)) throw new InvalidDataException("请选择项目中的资源目录。");
        string path=project.Destination(directory,name+ext);
        directory=Path.GetDirectoryName(path)!;
        if (!directory.Equals(project.AssetRoot,StringComparison.OrdinalIgnoreCase) && project.At(directory) is not { IsFolder:true })
        {
            project.Refresh();
            if (project.At(directory) is not { IsFolder:true }) throw new InvalidDataException("请选择可见的项目资源目录。");
        }
        if (Path.Exists(path) || Path.Exists(path+".meta")) throw new IOException("同名资源或元数据已存在，请换一个名称。");
        string parent="";
        if (!string.IsNullOrEmpty(material))
        {
            if (!Path.GetExtension(material).Equals(".cgmat",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择当前项目中的 .cgmat 父材质。");
            parent=LoadSurface(project,material).Id;
        }

        // Logic files and the external writers dispatch by extension. Keep that
        // extension while hiding the temporary file from both asset browsers.
        string temp=Path.Combine(directory,"."+Guid.NewGuid().ToString("N")+ext);
        try
        {
            if (ext == ".xlsx" && ProjectTables.InFolder(project.Root, path))
                FrameworkSheet.CreateTemplate(temp);
            else if (template != null) template.Save(temp,overwrite:false);
            else Write(temp,ext,name,project.Template,parent);
            if (!File.Exists(temp) || new FileInfo(temp).Length==0) throw new IOException("资源生成失败，文件为空。");
            if (Path.Exists(path+".meta")) throw new IOException("同名元数据已存在，已停止写入。");
            File.Move(temp,path,overwrite:false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        if (ext == ".xlsx" && ProjectTables.InFolder(project.Root, path))
        {
            try { ProjectTables.Sync(project.Root); }
            catch (Exception ex) { CuiGuang.Debug.Log("工作簿已保存  ·  " + ex.GetBaseException().Message); }
            project.Refresh(); // Also index generated scripts and tables.
        }
        else project.RefreshFile(path);
        return project.At(path)?.Path ?? throw new IOException("资源已写入，但未建立索引。请检查资源目录。");
    }

    sealed record Sidecar(string? Guid);
    static readonly JsonSerializerOptions SidecarJson=new() { PropertyNameCaseInsensitive=true };
    internal static string? ReadId(string path)
    {
        var meta=new FileInfo(path+".meta");
        // FileInfo caches the attributes and size needed below. Only a
        // non-file needs a second check to distinguish missing from invalid.
        if (!meta.Exists && !Path.Exists(meta.FullName)) return null;
        if (meta.Exists && meta.Length<=1024*1024 && !meta.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try
            {
                var sidecar=JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(meta.FullName),SidecarJson);
                if (Guid.TryParse(sidecar?.Guid,out var id) && id!=Guid.Empty) return id.ToString("N");
            }
            catch (JsonException) { }
        }
        throw new InvalidDataException($"资源元数据无效，已保留原文件 · {meta.Name}");
    }

    // ProjectDatabase owns GUID assignment. A missing sidecar can be rebuilt,
    // but invalid metadata must never be repaired by silently replacing it.
    static string Index(ProjectDatabase project,string path)
    {
        var id=ReadId(path);
        var known=project.At(path);
        if (id!=null && project.Find(id) is {} existing && existing!=known && File.Exists(existing.Path))
            throw new InvalidDataException($"资源标识重复，已保留原文件 · {Path.GetFileName(path)}.meta");
        if (id==null || known?.Id!=id)
        {
            known=project.RefreshFile(path);
        }
        if (known==null || known.IsFolder || (id!=null && known.Id!=id) || project.Find(known.Id)!=known)
            throw new InvalidDataException($"无法索引此资源，请检查项目元数据 · {Path.GetFileName(path)}");
        return known.Id;
    }

    internal static string EffectId(ProjectDatabase project,string path)
    {
        path=project.Destination(Path.GetDirectoryName(path)!,Path.GetFileName(path));
        return Index(project,path);
    }

    internal static (string Id,MaterialAsset Surface) LoadSurface(ProjectDatabase project,string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("请选择当前项目中的材质。");
        path=project.Destination(Path.GetDirectoryName(path)!,Path.GetFileName(path));
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".cgmat":
                var surface=MaterialAsset.Load(path);
                return (Index(project,path),surface);
            case ".cgmi":
                var instance=MaterialInstanceAsset.Load(path);
                var id=Index(project,path);
                if (instance.ParentId.Length!=0)
                {
                    if (!Guid.TryParse(instance.ParentId,out var guid) || guid==Guid.Empty)
                        throw new InvalidDataException("材质实例的父材质标识无效。");
                    instance=instance with { ParentId=guid.ToString("N") };
                    if (project.Find(instance.ParentId) is not {} parent || !File.Exists(parent.Path))
                        project.Refresh();
                    if (project.Find(instance.ParentId) is not {Extension:".cgmat"} source ||
                        Index(project,project.Destination(Path.GetDirectoryName(source.Path)!,source.Name))!=instance.ParentId)
                        throw new InvalidDataException("找不到父材质，请重新选择项目中的材质。");
                }
                // Resolve always loads the latest parent content, even after an
                // external in-place edit with unchanged size and timestamp.
                return (id,instance.Resolve(project));
            default: throw new InvalidDataException("请选择材质或材质实例。");
        }
    }

    static void Write(string temp,string ext,string name,string template,string parent)
    {
        switch (ext)
        {
            case ".cgs":
                var scene=ProjectStarter.NewScene(template);
                scene.Name=name;
                SceneFile.Save(scene,temp);
                break;
            case ".prefab":
                var tree=StudioDocument.Blank();
                var root=new GameObject(name);
                tree.Objects.Add(root);
                PrefabAsset.Save(tree,root,temp);
                break;
            case ".cgmat": MaterialAsset.Create().Save(temp); break;
            case ".cgvolume": new PostProcessProfile().Save(temp); break;
            case ".cgmi": new MaterialInstanceAsset { ParentId=parent }.Save(temp); break;
            case ".cgworld": new WorldAsset(WorldPlan.Generate(73)).Save(temp); break;
            case ".cgtimeline": new TimelineAsset(new TimelineComponent()).Save(temp); break;
            case ".cgrig2d": Rig2D.Sample().Save(temp, overwrite:false); break;
            case ".cgui": new HudAsset([new HudComponent()]).Save(temp); break;
            case ".csv":
                using (var csv=typeof(ResourceFiles).Assembly.GetManifestResourceStream("Items.csv")!)
                using (var reader=new StreamReader(csv))
                using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
                using (var writer=new StreamWriter(file,new UTF8Encoding(true))) writer.Write(reader.ReadToEnd());
                break;
            default:
                if (Classic(ext)) CreateWithClassic(temp);
                else LogicAsset.Create(ext).Save(temp,overwrite:false);
                break;
        }
    }

    static ProcessStartInfo ClassicCommand()
    {
        string editor=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","classic","CuiGuang.Editor.exe"));
        if (File.Exists(editor)) return new(editor) { WorkingDirectory=Path.GetDirectoryName(editor)! };
        // Only a source build inside StudioBridge/bin may run the sibling
        // project. A portable copy must use its packaged editor.
        for (var bin=new DirectoryInfo(AppContext.BaseDirectory); bin!=null; bin=bin.Parent)
        {
            if (!bin.Name.Equals("bin",StringComparison.OrdinalIgnoreCase) ||
                bin.Parent is not { Name:"CuiGuang.StudioBridge", Parent: { Name:"src", Parent:{} at } }) continue;
            string source=Path.Combine(at.FullName,"src","CuiGuang.Editor");
            var project=Path.Combine(source,"CuiGuang.Editor.csproj");
            if (!File.Exists(project) || !File.Exists(Path.Combine(at.FullName,"CuiGuangEngine.sln"))) continue;
            var info=new ProcessStartInfo(GameBuilder.DotnetHost()) { WorkingDirectory=at.FullName };
            var dll=new FileInfo(Path.Combine(source,"bin","Release","net10.0-windows","CuiGuang.Editor.dll"));
            if (dll.Exists && dll.LastWriteTimeUtc>=File.GetLastWriteTimeUtc(Path.Combine(source,"Studio.cs")) &&
                dll.LastWriteTimeUtc>=File.GetLastWriteTimeUtc(Path.Combine(source,"Documents","AssetCatalog.cs")))
                info.ArgumentList.Add(dll.FullName);
            else foreach(var arg in new[]{"run","--project",project,"-c","Release","--no-launch-profile","--"})
                info.ArgumentList.Add(arg);
            return info;
        }
        throw new FileNotFoundException("此类型需要经典版资源工具。请保留 Studio 随附的 classic 目录。");
    }

    static void CreateWithClassic(string temp)
    {
        var info=ClassicCommand();
        info.CreateNoWindow=true;
        info.WindowStyle=ProcessWindowStyle.Hidden;
        info.UseShellExecute=false;
        info.RedirectStandardOutput=info.RedirectStandardError=true;
        info.StandardErrorEncoding=Encoding.UTF8;
        info.ArgumentList.Add("--create-asset-file");
        info.ArgumentList.Add(temp);
        using var proc=Process.Start(info) ?? throw new IOException("无法启动资源工具。");
        var output=proc.StandardOutput.ReadToEndAsync();
        var errors=proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(120000))
        {
            proc.Kill(entireProcessTree:true);
            proc.WaitForExit();
            throw new IOException("资源工具响应超时。");
        }
        var reason=errors.GetAwaiter().GetResult().Trim();
        var log=output.GetAwaiter().GetResult().Trim();
        if (proc.ExitCode!=0)
            throw new IOException("资源生成失败。"+(reason.Length==0 ? log : reason));
    }
}
