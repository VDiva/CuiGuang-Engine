using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.StudioBridge.Modeling;

namespace CuiGuang.StudioBridge;

// Decode large sources away from the viewport. The background thread receives
// file metadata only. Object selection, picking, history and scene mutations
// stay on the viewport thread, including a release before the first hover.
internal sealed record PreparedModel(ProjectAsset Asset, ModelPart? Part, GameObject Item, ModelImportReport Report)
{
    // Drag/drop and watcher refreshes share the same memory/concurrency budget.
    internal static readonly SemaphoreSlim Decoders = new(2);

    internal static bool NeedsWorker(ProjectAsset source) => source.Extension is ".fbx" or ".gltf" or ".cgmodel" ||
        source.IsModel && source.Size >= 2L * 1024 * 1024;

    internal static async Task<PreparedModel> Read(string root, ProjectAsset asset, ModelPart? part, CancellationToken token)
    {
        await Decoders.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                part?.Check(asset.Path);
                var item = ModelImports.Load(root,asset.Path,out var report);
                token.ThrowIfCancellationRequested();
                if (part?.kind is "clip" or "mesh") part.Prepare(root,asset.Path,item);
                return new PreparedModel(asset,part,item,report);
            },token).ConfigureAwait(false);
        }
        finally { Decoders.Release(); }
    }
}

internal sealed partial class StudioDocument
{
    internal ProjectAsset ModelSource(string path) => Asset(path);

    internal void PlacePrepared(string op, JsonElement data, FlyCamera camera, PreparedModel prepared)
    {
        if (prepared.Asset != Asset(data.GetProperty("path").GetString()!) || ModelPart.From(data) != prepared.Part)
            throw new InvalidOperationException("加载期间模型已更改，请重新放置。");
        Change(op,data,camera,null,prepared);
    }
}

static partial class Program
{
    sealed partial class Viewport
    {
        sealed record Decoding(Scene Scene, long Revision, ProjectAsset Asset, ModelPart? Part,
            CancellationTokenSource Cancel, Task<PreparedModel> Task);
        sealed record ModelRequest(string Operation, JsonElement Data, ulong? Id, PlacementSample? Drop);
        Decoding? decoding;
        ModelRequest? modelRequest;

        bool QueueRead(string path, ModelPart? part)
        {
            if (decoding is { } active && active.Part == part && active.Asset.Path.Equals(path,StringComparison.OrdinalIgnoreCase))
                return true;
            if (modelRequest != null) throw new InvalidOperationException("请等待当前模型加载完成。");
            CancelRead();
            if (Path.GetExtension(path).ToLowerInvariant() is not (".fbx" or ".glb" or ".gltf" or ".obj" or ".cgmodel")) return false;
            var asset = doc.ModelSource(path);
            if (!PreparedModel.NeedsWorker(asset)) return false;
            var cancel = new CancellationTokenSource();
            var task = PreparedModel.Read(doc.ProjectRoot,asset,part,cancel.Token);
            // If a drag is cancelled during decoding there will be no reader.
            _ = task.ContinueWith(t => { _ = t.Exception; },TaskContinuationOptions.OnlyOnFaulted);
            decoding = new(doc.Scene,doc.EditRevision,asset,part,cancel,task);
            return true;
        }

        void CancelRead()
        {
            if (decoding == null) return;
            decoding.Cancel.Cancel();
            decoding.Cancel.Dispose();
            decoding = null;
            if (modelRequest is { } previous)
            {
                modelRequest = null;
                Reply(new { kind = "error", message = "模型加载已取消。" }, previous.Id);
            }
        }

        bool QueueCommit(string op, JsonElement data, ulong? id, PlacementSample? drop = null)
        {
            if (modelRequest != null) throw new InvalidOperationException("请等待当前模型加载完成。");
            if (drop is { } pointer && (pointer.Shape != null || Matches(pointer))) return false;
            var path = data.GetProperty("path").GetString()!;
            if (!QueueRead(path,ModelPart.From(data))) return false;
            modelRequest = new(op,data.Clone(),id,drop);
            placementPointer = null;
            Reply(new { kind = "log", message = "正在后台载入模型 · " + Path.GetFileName(path) });
            return true;
        }

        void CompleteModelRead()
        {
            if (decoding is not { Task.IsCompleted:true } loading) return;
            var request = modelRequest;
            modelRequest = null;
            decoding = null;
            loading.Cancel.Dispose();
            dirty = handlesDirty = true;
            try
            {
                var ready = loading.Task.GetAwaiter().GetResult();
                if (doc.Scene != loading.Scene || doc.EditRevision != loading.Revision || session != null ||
                    ready.Asset != doc.ModelSource(ready.Asset.Path))
                    throw new InvalidOperationException("模型或场景在加载期间已更改，请重试。");
                if (request is { Drop:null })
                {
                    doc.PlacePrepared(request.Operation,request.Data,camera,ready);
                    Bind(doc.Scene);
                }
                else if ((request?.Drop ?? placementPointer) is { } sample)
                {
                    if (!sample.Path.Equals(ready.Asset.Path,StringComparison.OrdinalIgnoreCase) || sample.Part != ready.Part)
                        throw new IOException("模型拖放目标已更改。");
                    placement = doc.PreviewPlacement(sample.Path,VisibleScene,sample.Part,ready);
                    if (request == null) return;
                    Place(sample);
                }
                else return;
                Reply(doc.Message("changed", Device),request.Id);
            }
            catch (Exception error)
            {
                if (request == null)
                {
                    placement = null;
                    invalidPreview = loading.Asset.Path;
                    Reply(new { kind = "log",message = "模型预览失败 · " + error.GetBaseException().Message });
                }
                else
                {
                    CancelPlacement();
                    if (scene != doc.Scene) Bind(doc.Scene);
                    Reply(new { kind = "error", message = error.GetBaseException().Message }, request.Id);
                }
            }
        }
    }
}
