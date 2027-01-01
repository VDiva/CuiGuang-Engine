using System.IO;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.Editor;

partial class Studio
{
    // Keep an independent revision for each asset. A project command can refresh
    // the index before the delayed filesystem notification arrives.
    readonly Dictionary<string,ProjectAsset> artRevisions = [];
    readonly Dictionary<string,(ProjectAsset File,Scene? Target)> pendingArt = [];
    readonly DispatcherTimer artRetry = new() { Interval=TimeSpan.FromMilliseconds(600) };
    static bool ArtSource(ProjectAsset file) =>
        !file.IsFolder && file.Extension is ".cgmat" or ".cgmi" or ".cgfx" or ".cgrig2d";
    static bool SameRevision(ProjectAsset a, ProjectAsset b) => a.Size==b.Size && a.Modified==b.Modified;

    void ResetArtTracking()
    {
        artRetry.Stop();
        artRetry.Tick -= RetryArtChanges;
        artRevisions.Clear();
        pendingArt.Clear();
        if(project==null)return;
        foreach(var file in project.Items.Where(ArtSource))artRevisions[file.Id]=file;
        artRetry.Tick += RetryArtChanges;
    }

    void AcknowledgeArtSave(ProjectAsset file)
    {
        if(!ArtSource(file))return;
        artRevisions[file.Id]=file;
        pendingArt.Remove(file.Id);
    }

    void SyncExternalArt()
    {
        if(project==null || closingWorkspace)return;
        foreach(var file in project.Items.Where(ArtSource))
        {
            if(artRevisions.TryGetValue(file.Id,out var previous) &&
                file.Extension==previous.Extension && !SameRevision(previous,file))
                pendingArt[file.Id]=(file,loadedScene);
            artRevisions[file.Id]=file;
        }
        foreach(var id in artRevisions.Keys.Where(id=>project.Find(id)==null).ToArray())
        {
            artRevisions.Remove(id);
            pendingArt.Remove(id);
        }
        if(pendingArt.Count>0)ApplyArtChanges();
    }

    void RetryArtChanges(object? sender,EventArgs e)
    {
        artRetry.Stop();
        if(!closingWorkspace && project!=null && pendingArt.Count>0)ApplyArtChanges();
    }

    void ApplyArtChanges()
    {
        if(project==null || closingWorkspace)return;
        // Modal dialogs, unfinished numeric input and drag gestures can have a
        // live value that has not entered the document's undo history yet.
        if(playing || ComponentDispatcher.IsThreadModal || Mouse.Captured!=null ||
            Keyboard.FocusedElement is TextBoxBase && (inspector.IsKeyboardFocusWithin ||
                documents.Any(d=>d.Asset!=null && pendingArt.ContainsKey(d.Asset.Id) && d.Frame.IsKeyboardFocusWithin)))
        {
            artRetry.Start();
            return;
        }
        var batch=pendingArt.Values.ToArray();
        pendingArt.Clear();
        var excluded=batch.Where(e=>e.File.Extension==".cgmi").Select(e=>e.File.Id).ToHashSet();
        foreach(var d in documents)
            if(d.Asset is {Extension:".cgmi"} instance && d.Page.Dirty())excluded.Add(instance.Id);
        foreach(var (file,target) in batch)
        {
            if(project.Find(file.Id)!=file)continue;
            try
            {
                var document=documents.Find(d=>d.Asset?.Id==file.Id);
                if(document!=null)
                {
                    if(document.Page.Dirty())
                    {
                        Log($"外部修改与未保存的草稿冲突，已保留草稿和场景实例  ·  {file.Name}");
                        continue;
                    }
                    if(!SameRevision(document.Asset!,file))ReloadArtDocument(document,file);
                }
                // Never cause deferred scenes to load. A delayed event must not
                // spill into a different scene after a project or scene switch.
                if(target!=null && target==loadedScene && !playing)
                    RefreshInstances(file,excludedInstances:excluded);
            }
            catch(Exception ex)
            {
                Log($"外部资源更新失败  ·  {file.Name}  ·  {ex.GetBaseException().Message}");
            }
        }
        UpdateDocumentNames();
    }

    void ValidateArtUpdate(ProjectAsset file)
    {
        switch(file.Extension)
        {
            case ".cgmat": MaterialAsset.Load(file.Path);break;
            case ".cgrig2d": Rig2D.Load(file.Path);break;
            case ".cgmi": MaterialInstanceAsset.Load(file.Path).Resolve(project);break;
            case ".cgfx":
                if(!FxGraph.Load(file.Path).Layers.Any(l=>l.Draw.Enabled))
                    throw new InvalidDataException("请先启用一个渲染输出。");
                break;
        }
    }

    void ReloadArtDocument(Document document,ProjectAsset file)
    {
        // Keep the existing tab, floating window and split arrangement. Build
        // the replacement first so an invalid external write leaves the old page intact.
        var replacement=EditAsset(AssetKindOf(file.Extension)!,file);
        var previous=document.Page;
        var content=document.View.Content;
        try
        {
            document.View.Content=DocumentContent(document.Extension,replacement);
            ScaleDocument(document.View);
        }
        catch
        {
            document.View.Content=content;
            replacement.Dispose();
            throw;
        }
        document.Page=replacement;
        document.Asset=file;
        previous.Dispose();
        Log("已重新载入外部修改  ·  "+file.Name);
    }
}
